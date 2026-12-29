using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What the appearance editor needs from the session: the worn wearables, live preview and saving.</summary>
    public interface IAppearanceEditorHost
    {
        IReadOnlyList<SecondLifeWornWearable> WornWearables { get; }

        SecondLifeVisualParamSex SelfSex { get; }

        /// <summary>Shows unsaved edits on the self avatar. <paramref name="geometry"/> and <paramref name="textures"/> say
        /// what the latest change touched so the host can skip the expensive half; <paramref name="changedParams"/> names
        /// the params that changed (null: anything may have, recompose every region).</summary>
        void PreviewWearables(
            IReadOnlyDictionary<Guid, SecondLifeWearable> edits,
            bool geometry,
            bool textures,
            IReadOnlyCollection<int>? changedParams = null,
            IReadOnlyCollection<int>? changedSlots = null);

        /// <summary>True for a local texture's client-only id (LLLocalBitmapMgr::isLocal): it previews but cannot be saved.</summary>
        bool IsLocalTexture(Guid textureId);

        Task SaveWearableAsync(SecondLifeWornWearable worn, SecondLifeWearable edited, string name);

        Task SaveWearableAsAsync(SecondLifeWornWearable worn, SecondLifeWearable edited, string name);

        /// <summary>Creates a default wearable of <paramref name="type"/>, wears it and returns the new item id once the
        /// outfit has been recomposed (LLAgentWearables::createWearable with wear_and_edit_cb).</summary>
        Task<Guid> CreateWearableAsync(int type);

        /// <summary>Removes a worn clothing item's outfit link (never the item) and recomposes.</summary>
        Task TakeOffWearableAsync(SecondLifeWornWearable worn);

        /// <summary>A small picture of a texture for a picker row (the official texture picker swatch); null when unavailable.</summary>
        Task<global::Avalonia.Media.Imaging.Bitmap?> LoadTextureThumbnailAsync(Guid textureId, CancellationToken cancellationToken);

        /// <summary>Called once when the editor closes: drops the preview and rebakes if anything was saved.</summary>
        void EndAppearanceEditing(bool saved);

        /// <summary>Called once when the editor opens (changeCameraToCustomizeAvatar: the customize turn animation).</summary>
        void BeginAppearanceEditing();

        /// <summary>Points the customize camera at a section of a wearable type (LLPanelEditWearable::changeCamera).</summary>
        void FocusCustomizeCamera(int type, string? editGroup);

        /// <summary>
        /// A slider thumbnail (LLVisualParamHint): the self avatar with one param at <paramref name="weight"/>, seen from the
        /// param's hint camera around the section's target joint. Null when the avatar cannot be drawn.
        /// </summary>
        Task<global::Avalonia.Media.Imaging.Bitmap?> RenderParamHintAsync(int type, Guid itemId, string? editGroup, int parameterId, float weight, CancellationToken cancellationToken);
    }

    /// <summary>
    /// The Edit Appearance panel (LLPanelEditWearable, llpaneleditwearable.cpp): pick a worn wearable, edit its visual params
    /// in the official subpart sections with live preview on the self avatar, then save over the item (modify permission),
    /// save as a new item (copy permission) or revert. Edits to several wearables can be pending at once, as the official
    /// keeps each wearable's unsaved values until saved or reverted.
    /// </summary>
    public sealed class AppearanceEditorViewModel : ObservableObject
    {
        private readonly IAppearanceEditorHost _host;
        private readonly Dictionary<Guid, Dictionary<int, float>> _edits = [];
        private readonly Dictionary<Guid, string> _names = [];
        private readonly Dictionary<Guid, Dictionary<int, Guid>> _textureEdits = [];
        private readonly Dictionary<(Guid Item, int Slot), Guid> _previousAlpha = [];
        private AppearanceWearableEntry? _selected;
        private string _name = string.Empty;
        private string _status = string.Empty;
        private bool _busy;
        private bool _savedAny;
        private bool _loading;
        private bool _batching;
        private CancellationTokenSource? _hintRun;

        /// <summary>
        /// Quiet time after the last change before the hints re-render. The official re-requests every hint on each change
        /// with staggered delay frames (llscrollingpanelparam.cpp:104-105); one pass after the slider settles costs less.
        /// </summary>
        private static readonly TimeSpan HintSettleDelay = TimeSpan.FromMilliseconds(300);

        /// <summary>
        /// ANIM_AGENT_CUSTOMIZE turns the body to face the customize camera as it eases in (live: settled by ~1.5 s), and the
        /// hints frame the body the way that camera does; passes wait for it so the first thumbnails are not mid-turn.
        /// </summary>
        private static readonly TimeSpan CustomizeTurnSettle = TimeSpan.FromSeconds(2);

        private readonly long _openedAt = System.Diagnostics.Stopwatch.GetTimestamp();

        /// <summary>Hint passes completed (diagnostics).</summary>
        public int HintPasses { get; private set; }

        public AppearanceEditorViewModel(IAppearanceEditorHost host)
        {
            _host = host;
            SaveCommand = new RelayCommand(() => _ = SaveAsync(saveAs: false));
            SaveAsCommand = new RelayCommand(() => _ = SaveAsync(saveAs: true));
            RevertCommand = new RelayCommand(Revert);
            RefreshCommand = new RelayCommand(Refresh);
            CreateCommand = new RelayCommand(() => _ = CreateAsync(_newType));
            TakeOffCommand = new RelayCommand(() => _ = TakeOffAsync());
            _host.BeginAppearanceEditing();
            Refresh();
        }

        public ObservableCollection<AppearanceWearableEntry> Wearables { get; } = [];

        public ObservableCollection<AppearanceEditSection> Sections { get; } = [];

        /// <summary>The selected wearable's texture pickers (LLTextureCtrl rows), in panel order.</summary>
        public ObservableCollection<AppearanceTextureRow> Textures { get; } = [];

        public bool HasTextures => Textures.Count > 0;

        public RelayCommand SaveCommand { get; }

        public RelayCommand SaveAsCommand { get; }

        public RelayCommand RevertCommand { get; }

        public RelayCommand RefreshCommand { get; }

        public RelayCommand CreateCommand { get; }

        public RelayCommand TakeOffCommand { get; }

        /// <summary>Clothing can be taken off; a body part can only be replaced (LLAgentWearables::canWearableBeRemoved).</summary>
        public bool CanTakeOff => _busy == false && _selected is { } selected && SecondLifeWearableTypes.IsBodyPart(selected.Worn.Type) == false;

        public async Task<bool> TakeOffAsync()
        {
            if (CanTakeOff == false || _selected is not { } selected)
            {
                return false;
            }

            var worn = selected.Worn;
            IsBusy = true;
            Status = $"Taking off {worn.Item.Name}…";
            try
            {
                await _host.TakeOffWearableAsync(worn);
                _edits.Remove(worn.ItemId);
                _textureEdits.Remove(worn.ItemId);
                _names.Remove(worn.ItemId);
                Refresh();
                PushPreview(geometry: true, textures: true);
                Status = $"Took off {worn.Item.Name}.";
                return true;
            }
            catch (Exception exception) when (exception is InvalidOperationException or LibFopSLop.Protocol.Http.GridException
                or TimeoutException or IOException)
            {
                Status = "Take off failed: " + exception.Message;
                return false;
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>The wearable types "New" can create, in LLWearableType order.</summary>
        public IReadOnlyList<AppearanceNewTypeEntry> NewTypes { get; } = Enumerable.Range(0, SecondLifeWearableTypes.Count)
            .Select(type => new AppearanceNewTypeEntry(type))
            .ToArray();

        private int _newType = SecondLifeWearableTypes.Shape;

        public AppearanceNewTypeEntry? SelectedNewType
        {
            get => NewTypes[_newType];
            set
            {
                if (value is not null && value.Type != _newType)
                {
                    _newType = value.Type;
                    OnPropertyChanged();
                }
            }
        }

        public bool CanCreate => _busy == false;

        /// <summary>
        /// Creates and wears a new wearable of <paramref name="type"/>, then selects it for editing. A body part replaces the
        /// worn one of its type; clothing is added on top (wear_and_edit_cb, llagentwearables.cpp:1546-1571).
        /// </summary>
        public async Task<bool> CreateAsync(int type)
        {
            if (_busy || (uint)type >= SecondLifeWearableTypes.Count)
            {
                return false;
            }

            IsBusy = true;
            Status = $"Creating {SecondLifeWearableTypes.NewName(type)}…";
            try
            {
                var itemId = await _host.CreateWearableAsync(type);
                Refresh();
                var selected = SelectItem(itemId);
                Status = selected
                    ? $"Created and wearing {SecondLifeWearableTypes.NewName(type)}."
                    : $"Created {SecondLifeWearableTypes.NewName(type)}; it will appear once the outfit reloads.";
                return true;
            }
            catch (Exception exception) when (exception is InvalidOperationException or LibFopSLop.Protocol.Http.GridException
                or TimeoutException or IOException or LibFopSLop.Client.AssetUploadException)
            {
                Status = "Create failed: " + exception.Message;
                return false;
            }
            finally
            {
                IsBusy = false;
            }
        }

        public AppearanceWearableEntry? SelectedWearable
        {
            get => _selected;
            set
            {
                if (SetProperty(ref _selected, value))
                {
                    LoadSelected();
                }
            }
        }

        /// <summary>The item name; a changed name is applied on Save (saveWearable renames) or used for Save As.</summary>
        public string Name
        {
            get => _name;
            set
            {
                if (SetProperty(ref _name, value) && _loading == false && _selected is { } selected)
                {
                    _names[selected.Worn.ItemId] = value;
                    RaiseState();
                }
            }
        }

        public string Status { get => _status; private set => SetProperty(ref _status, value); }

        public bool IsBusy
        {
            get => _busy;
            private set
            {
                if (SetProperty(ref _busy, value))
                {
                    RaiseState();
                }
            }
        }

        /// <summary>The names of the worn items with changes that are not saved, or null.</summary>
        public string? DescribeUnsaved()
        {
            var names = Wearables.Where(entry => IsItemDirty(entry.Worn)).Select(static entry => entry.Worn.Item.Name).ToArray();
            return names.Length == 0 ? null : string.Join(", ", names);
        }

        public bool IsDirty => _selected is { } selected && IsItemDirty(selected.Worn);

        public bool CanSave => _busy == false && IsDirty && _selected?.Worn.CanModify == true && HasLocalTexture == false;

        public bool CanSaveAs => _busy == false && _selected?.Worn.CanCopy == true && string.IsNullOrWhiteSpace(_name) == false && HasLocalTexture == false;

        /// <summary>
        /// True when a pending texture on the selected wearable is a local file. Saving would store a client-only id other
        /// residents can never fetch, so Save and Save As wait until an inventory texture replaces it.
        /// </summary>
        public bool HasLocalTexture => _selected is { } selected
            && _textureEdits.TryGetValue(selected.Worn.ItemId, out var slots)
            && slots.Values.Any(_host.IsLocalTexture);

        public bool CanRevert => _busy == false && IsDirty;

        public string PermissionNote => _selected is not { } selected
            ? string.Empty
            : HasLocalTexture
                ? "A local texture only previews in this viewer; pick an inventory texture to save."
            : selected.Worn.CanModify
                ? string.Empty
                : selected.Worn.CanCopy
                    ? "You can't modify this wearable; use Save As to keep a copy of your changes."
                    : "You can't modify or copy this wearable; changes only preview locally.";

        /// <summary>The number of wearables with unsaved edits (diagnostics).</summary>
        public int PendingEditCount => Wearables.Count(entry => HasEdits(entry.Worn.ItemId));

        /// <summary>True when the selected wearable is a shape: the Female/Male choice is shown (toggleTypeSpecificControls).</summary>
        public bool IsShape => _selected?.Worn.Type == SecondLifeWearableTypes.Shape;

        /// <summary>
        /// The shape's sex (onCommitSexChange, llpaneleditwearable.cpp:945-979): sets the "male" param on the shape and
        /// rebuilds the sex-filtered sections. Only a modifiable shape can change it.
        /// </summary>
        public bool IsMale
        {
            get => CurrentSex() == SecondLifeVisualParamSex.Male;
            set
            {
                if (_selected is not { } selected || IsShape == false || selected.Worn.CanModify == false || value == IsMale)
                {
                    OnPropertyChanged();
                    return;
                }

                var worn = selected.Worn;
                if (_edits.TryGetValue(worn.ItemId, out var edits) == false)
                {
                    edits = [];
                    _edits[worn.ItemId] = edits;
                }

                var weight = value ? 1f : 0f;
                var saved = worn.Wearable.Parameters.TryGetValue(MaleParameterId, out var original) ? original : 0f;
                if (MathF.Abs(saved - weight) < 0.0005f)
                {
                    edits.Remove(MaleParameterId);
                }
                else
                {
                    edits[MaleParameterId] = weight;
                }

                LoadSelected();
                // Sex switches morph targets and the sex-dependent layer sets: rebuild geometry and every region.
                PushPreview(geometry: true, textures: true);
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsFemale));
                RaiseState();
            }
        }

        public bool IsFemale
        {
            get => IsMale == false;
            set => IsMale = value == false;
        }

        public bool CanChangeSex => IsShape && _selected?.Worn.CanModify == true && _busy == false;

        private const int MaleParameterId = 80;

        /// <summary>The sex the editor filters by: a pending shape edit of "male" wins over the avatar's current sex.</summary>
        private SecondLifeVisualParamSex CurrentSex()
        {
            foreach (var entry in Wearables)
            {
                if (entry.Worn.Type != SecondLifeWearableTypes.Shape)
                {
                    continue;
                }

                if (_edits.TryGetValue(entry.Worn.ItemId, out var edits) && edits.TryGetValue(MaleParameterId, out var male))
                {
                    return male > 0.5f ? SecondLifeVisualParamSex.Male : SecondLifeVisualParamSex.Female;
                }
            }

            return _host.SelfSex;
        }

        /// <summary>Selects the first worn wearable of a type ("Shape..." in the self menu selects the shape).</summary>
        public bool SelectType(int type)
        {
            var match = Wearables.FirstOrDefault(entry => entry.Worn.Type == type);
            if (match is null)
            {
                return false;
            }

            SelectedWearable = match;
            return true;
        }

        public bool SelectItem(Guid itemId)
        {
            var match = Wearables.FirstOrDefault(entry => entry.Worn.ItemId == itemId);
            if (match is null)
            {
                return false;
            }

            SelectedWearable = match;
            return true;
        }

        /// <summary>Sets one param of the selected wearable, as dragging its slider does (diagnostics).</summary>
        public bool SetParam(int id, float value)
        {
            foreach (var section in Sections)
            {
                foreach (var row in section.Params)
                {
                    if (row.Id == id)
                    {
                        row.Value = value;
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>A thing its maker lets nobody copy or change does not leave in a file either.</summary>
        public bool CanSaveNumbers => _busy == false && _selected?.Worn is { CanModify: true, CanCopy: true };

        public bool CanLoadNumbers => _busy == false && _selected?.Worn.CanModify == true;

        /// <summary>The slider numbers as they are now, unsaved changes included (<see cref="WearableNumbersFile"/>).</summary>
        public string? WriteNumbers()
        {
            return CanSaveNumbers && _selected is { } selected
                ? WearableNumbersFile.Write(SecondLifeAvatarGeometryBuilder.Definition, selected.Worn.Type, Name, Apply(selected.Worn).Parameters)
                : null;
        }

        /// <summary>Sets the sliders to the numbers of a file. Nothing is saved yet.</summary>
        /// <exception cref="InvalidDataException">The file has none for this wearable.</exception>
        public int LoadNumbers(string text)
        {
            if (CanLoadNumbers == false || _selected is not { } selected)
            {
                return 0;
            }

            var worn = selected.Worn;
            var definition = SecondLifeAvatarGeometryBuilder.Definition;
            var numbers = WearableNumbersFile.Read(definition, worn.Type, text);
            if (_edits.TryGetValue(worn.ItemId, out var edits) == false)
            {
                edits = [];
                _edits[worn.ItemId] = edits;
            }

            foreach (var (id, value) in numbers)
            {
                var saved = worn.Wearable.Parameters.TryGetValue(id, out var original) ? original : definition.ParametersById[id].DefaultWeight;
                if (MathF.Abs(saved - value) < 0.0005f)
                {
                    edits.Remove(id);
                }
                else
                {
                    edits[id] = value;
                }
            }

            LoadSelected();
            PushPreview(geometry: true, textures: true);
            OnPropertyChanged(nameof(IsMale));
            OnPropertyChanged(nameof(IsFemale));
            Status = $"Took {numbers.Count} numbers from the file. Save to keep them.";
            return numbers.Count;
        }

        internal void Tell(string status) => Status = status;

        public SecondLifeWearable? EditedWearable(Guid itemId)
        {
            var worn = Wearables.FirstOrDefault(entry => entry.Worn.ItemId == itemId)?.Worn;
            return worn is null ? null : Apply(worn);
        }

        public void Close()
        {
            _hintRun?.Cancel();
            _hintRun = null;
            _host.EndAppearanceEditing(_savedAny);
        }

        /// <summary>
        /// Re-renders the slider thumbnails of the open sections once the edits settle (LLVisualParamHint::requestHintUpdates).
        /// A newer change cancels a pass in progress. Only params that move the skeleton have hints so far.
        /// </summary>
        internal void ScheduleHints()
        {
            _hintRun?.Cancel();
            _hintRun = null;
            if (_selected is not { } selected || selected.Worn.Type == SecondLifeWearableTypes.Physics)
            {
                return;
            }

            var run = new CancellationTokenSource();
            _hintRun = run;
            _ = RunHintsAsync(selected.Worn.Type, selected.Worn.ItemId, run.Token);
        }

        private async Task RunHintsAsync(int type, Guid itemId, CancellationToken cancellationToken)
        {
            try
            {
                var turnLeft = CustomizeTurnSettle - System.Diagnostics.Stopwatch.GetElapsedTime(_openedAt);
                await Task.Delay(turnLeft > HintSettleDelay ? turnLeft : HintSettleDelay, cancellationToken).ConfigureAwait(true);
                // Every hint is queued at once; the host draws them one per animation tick, in this order.
                var pending = new List<(AppearanceParamRow Row, bool Maximum, Task<global::Avalonia.Media.Imaging.Bitmap?> Image)>();
                foreach (var section in Sections.ToArray())
                {
                    if (section.IsExpanded == false)
                    {
                        continue;
                    }

                    foreach (var row in section.Params)
                    {
                        if (row.HasHints)
                        {
                            pending.Add((row, false, _host.RenderParamHintAsync(type, itemId, section.EditGroup, row.Id, row.Minimum, cancellationToken)));
                            pending.Add((row, true, _host.RenderParamHintAsync(type, itemId, section.EditGroup, row.Id, row.Maximum, cancellationToken)));
                        }
                    }
                }

                foreach (var (row, maximum, image) in pending)
                {
                    var bitmap = await image.ConfigureAwait(true);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (bitmap is null)
                    {
                        continue;
                    }

                    if (maximum)
                    {
                        row.HintMax = bitmap;
                    }
                    else
                    {
                        row.HintMin = bitmap;
                    }
                }

                HintPasses++;
            }
            catch (OperationCanceledException)
            {
                // A newer change or the editor closing replaced this pass.
            }
        }

        /// <summary>
        /// Sets one texture slot of the selected wearable (onTexturePickerCommit, llpaneleditwearable.cpp:981-1023). IMG_DEFAULT
        /// and None become IMG_DEFAULT_AVATAR, which the bake treats as no texture. Returns false for a slot the wearable's
        /// type has no picker for.
        /// </summary>
        public bool SetTexture(int slot, Guid textureId)
        {
            if (_selected is not { } selected
                || SecondLifeWearableEditing.TexturePickers(selected.Worn.Type).Any(picker => picker.Slot == slot) == false)
            {
                return false;
            }

            if (textureId == Guid.Empty || textureId == LocalTextureRegistry.DefaultTexture)
            {
                textureId = SecondLifeWearableTypes.DefaultAvatarTexture;
            }

            var worn = selected.Worn;
            if (_textureEdits.TryGetValue(worn.ItemId, out var slots) == false)
            {
                slots = [];
                _textureEdits[worn.ItemId] = slots;
            }

            if (SavedTexture(worn, slot) == textureId)
            {
                slots.Remove(slot);
            }
            else
            {
                slots[slot] = textureId;
            }

            foreach (var row in Textures)
            {
                if (row.Slot == slot)
                {
                    row.Refresh(textureId, _host.IsLocalTexture(textureId));
                }
            }

            PushPreview(geometry: false, textures: true, changedParams: [], changedSlots: [slot]);
            RaiseState();
            return true;
        }

        /// <summary>
        /// The alpha wearable's invisible checkbox (onInvisibleAlphaCheck, llpaneleditwearable.cpp:1600-1656): checking
        /// remembers the slot's texture and sets IMG_INVISIBLE; unchecking restores it, or UIImgDefaultAlphaUUID.
        /// </summary>
        public bool SetAlphaInvisible(int slot, bool invisible)
        {
            if (_selected is not { } selected || slot is < 21 or > 25)
            {
                return false;
            }

            var key = (selected.Worn.ItemId, slot);
            var current = CurrentTexture(selected.Worn, slot);
            if (invisible)
            {
                if (current == SecondLifeAvatarTextureIds.Invisible)
                {
                    return true;
                }

                _previousAlpha[key] = current;
                return SetTexture(slot, SecondLifeAvatarTextureIds.Invisible);
            }

            if (current != SecondLifeAvatarTextureIds.Invisible)
            {
                // Already visible: the checkbox was not checked, so there is nothing to restore.
                return true;
            }

            var previous = _previousAlpha.TryGetValue(key, out var stored) ? stored : Guid.Empty;
            if (previous == Guid.Empty || previous == SecondLifeAvatarTextureIds.Invisible)
            {
                previous = SecondLifeWearableEditing.DefaultPickerTexture;
            }

            return SetTexture(slot, previous);
        }

        /// <summary>
        /// Swaps a texture id in every pending edit (a local file's id changed when the file was saved again, or it was
        /// removed and IMG_DEFAULT stands in) and previews the result. Returns how many slots changed.
        /// </summary>
        public int ReplaceTextureId(Guid oldId, Guid newId)
        {
            var changed = new HashSet<int>();
            foreach (var slots in _textureEdits.Values)
            {
                foreach (var slot in slots.Keys.ToArray())
                {
                    if (slots[slot] == oldId)
                    {
                        slots[slot] = newId == LocalTextureRegistry.DefaultTexture ? SecondLifeWearableTypes.DefaultAvatarTexture : newId;
                        changed.Add(slot);
                    }
                }
            }

            if (changed.Count == 0)
            {
                return 0;
            }

            if (_selected is { } selected)
            {
                foreach (var row in Textures)
                {
                    var id = CurrentTexture(selected.Worn, row.Slot);
                    row.Refresh(id, _host.IsLocalTexture(id));
                }
            }

            PushPreview(geometry: false, textures: true, changedParams: [], changedSlots: changed);
            RaiseState();
            return changed.Count;
        }

        private static Guid SavedTexture(SecondLifeWornWearable worn, int slot)
        {
            return worn.Wearable.Textures.TryGetValue(slot, out var id) ? id : SecondLifeWearableTypes.DefaultTexture(slot);
        }

        private Guid CurrentTexture(SecondLifeWornWearable worn, int slot)
        {
            return _textureEdits.TryGetValue(worn.ItemId, out var slots) && slots.TryGetValue(slot, out var id) ? id : SavedTexture(worn, slot);
        }

        private bool HasEdits(Guid itemId)
        {
            return (_edits.TryGetValue(itemId, out var edits) && edits.Count > 0)
                || (_textureEdits.TryGetValue(itemId, out var slots) && slots.Count > 0);
        }

        internal void OnParamChanged(AppearanceParamRow row)
        {
            if (_loading || _selected is not { } selected)
            {
                return;
            }

            var worn = selected.Worn;
            if (_edits.TryGetValue(worn.ItemId, out var edits) == false)
            {
                edits = [];
                _edits[worn.ItemId] = edits;
            }

            var saved = worn.Wearable.Parameters.TryGetValue(row.Id, out var original) ? original : row.Default;
            if (MathF.Abs(saved - row.Value) < 0.0005f)
            {
                edits.Remove(row.Id);
            }
            else
            {
                edits[row.Id] = row.Value;
            }

            if (_batching)
            {
                return;
            }

            var definition = SecondLifeAvatarGeometryBuilder.Definition;
            PushPreview(
                SecondLifeWearableEditing.AffectsGeometry(definition, row.Id),
                SecondLifeWearableEditing.AffectsTextures(definition, row.Id),
                [row.Id]);
            RaiseState();
            ScheduleHints();
        }

        /// <summary>
        /// Sets a fabric colour from the swatch: the three colour params take the red, green and blue channels directly
        /// (LLWearable::setClothesColor, llwearable.cpp:713-723), recorded as one edit and previewed in one pass.
        /// </summary>
        internal void SetFabricColor(AppearanceEditSection section, float red, float green, float blue)
        {
            if (section.Params.Count < 3)
            {
                return;
            }

            _batching = true;
            try
            {
                section.Params[0].Value = red;
                section.Params[1].Value = green;
                section.Params[2].Value = blue;
            }
            finally
            {
                _batching = false;
            }

            PushPreview(geometry: false, textures: true, [section.Params[0].Id, section.Params[1].Id, section.Params[2].Id]);
            RaiseState();
        }

        private void Refresh()
        {
            var previous = _selected?.Worn.ItemId;
            Wearables.Clear();
            foreach (var worn in _host.WornWearables)
            {
                Wearables.Add(new AppearanceWearableEntry(worn));
            }

            // Drop pending edits for wearables no longer worn.
            foreach (var itemId in _edits.Keys.ToArray())
            {
                if (Wearables.Any(entry => entry.Worn.ItemId == itemId) == false)
                {
                    _edits.Remove(itemId);
                    _names.Remove(itemId);
                }
            }

            foreach (var itemId in _textureEdits.Keys.ToArray())
            {
                if (Wearables.Any(entry => entry.Worn.ItemId == itemId) == false)
                {
                    _textureEdits.Remove(itemId);
                }
            }

            SelectedWearable = Wearables.FirstOrDefault(entry => entry.Worn.ItemId == previous) ?? Wearables.FirstOrDefault();
            Status = Wearables.Count == 0 ? "No worn wearables have loaded yet." : string.Empty;
        }

        private void LoadSelected()
        {
            _loading = true;
            try
            {
                Sections.Clear();
                Textures.Clear();
                if (_selected is not { } selected)
                {
                    Name = string.Empty;
                    return;
                }

                var worn = selected.Worn;
                foreach (var picker in SecondLifeWearableEditing.TexturePickers(worn.Type))
                {
                    var id = CurrentTexture(worn, picker.Slot);
                    Textures.Add(new AppearanceTextureRow(this, picker, id, _host.IsLocalTexture(id)));
                }

                Name = _names.TryGetValue(worn.ItemId, out var pendingName) ? pendingName : worn.Item.Name;
                var definition = SecondLifeAvatarGeometryBuilder.Definition;
                var current = Apply(worn).Parameters;
                var sex = CurrentSex();
                foreach (var section in SecondLifeWearableEditing.SectionsFor(worn.Type, sex))
                {
                    var parameters = SecondLifeWearableEditing.ParamsInGroup(definition, worn.Type, section.EditGroup, sex);
                    if (parameters.Count == 0)
                    {
                        continue;
                    }

                    var isColor = string.Equals(section.EditGroup, "colorpicker", StringComparison.Ordinal);
                    var colorIds = SecondLifeWearableEditing.FabricColorParams(worn.Type).ToArray();
                    if (isColor && colorIds.Length == 3)
                    {
                        // Red, green, blue in teToColorParams order so the swatch reads channels by position.
                        parameters = parameters.OrderBy(parameter => Array.IndexOf(colorIds, parameter.Id) is var at && at < 0 ? int.MaxValue : at).ToArray();
                    }

                    var rows = new List<AppearanceParamRow>(parameters.Count);
                    var hints = worn.Type != SecondLifeWearableTypes.Physics;
                    foreach (var parameter in parameters)
                    {
                        var value = current.TryGetValue(parameter.Id, out var weight) ? weight : parameter.DefaultWeight;
                        rows.Add(new AppearanceParamRow(
                            this,
                            parameter,
                            value,
                            hints && (definition.AffectsSkeleton(parameter.Id)
                                || definition.AffectsMorph(parameter.Id)
                                || SecondLifeWearableEditing.AffectsTextures(definition, parameter.Id))));
                    }

                    Sections.Add(new AppearanceEditSection(this, section.EditGroup, section.Title, isColor && colorIds.Length == 3, rows) { IsExpanded = Sections.Count == 0 });
                }
            }
            finally
            {
                _loading = false;
            }

            // A newly shown wearable frames its first subpart (showWearable -> changeCamera(0), llpaneleditwearable.cpp:1289).
            if (_selected is { } shown)
            {
                _host.FocusCustomizeCamera(shown.Worn.Type, Sections.Count > 0 ? Sections[0].EditGroup : null);
            }

            RaiseState();
            ScheduleHints();
        }

        /// <summary>An accordion section opened: frame its subpart (onTabExpandedCollapsed, llpaneleditwearable.cpp:1292-1306).</summary>
        /// <summary>Loads a picker row's swatch; a later texture change on the row wins over a slower earlier load.</summary>
        internal async void RequestThumbnail(AppearanceTextureRow row)
        {
            var id = row.TextureId;
            try
            {
                var bitmap = await _host.LoadTextureThumbnailAsync(id, CancellationToken.None).ConfigureAwait(true);
                if (row.TextureId == id)
                {
                    row.Thumbnail = bitmap;
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or OperationCanceledException)
            {
                // No swatch; the row still shows the UUID and the Default/None/Local label.
            }
        }

        internal void OnSectionExpanded(AppearanceEditSection section)
        {
            if (_loading == false && _selected is { } selected)
            {
                ScheduleHints();
                _host.FocusCustomizeCamera(selected.Worn.Type, section.EditGroup);
            }
        }

        private SecondLifeWearable Apply(SecondLifeWornWearable worn)
        {
            var result = worn.Wearable;
            if (_edits.TryGetValue(worn.ItemId, out var edits) && edits.Count > 0)
            {
                var parameters = new Dictionary<int, float>(worn.Wearable.Parameters);
                foreach (var pair in edits)
                {
                    parameters[pair.Key] = pair.Value;
                }

                result = result with { Parameters = parameters };
            }

            if (_textureEdits.TryGetValue(worn.ItemId, out var slots) && slots.Count > 0)
            {
                var textures = new Dictionary<int, Guid>(worn.Wearable.Textures);
                foreach (var pair in slots)
                {
                    textures[pair.Key] = pair.Value;
                }

                result = result with { Textures = textures };
            }

            return result;
        }

        private Dictionary<Guid, SecondLifeWearable> BuildEdits()
        {
            var result = new Dictionary<Guid, SecondLifeWearable>();
            foreach (var entry in Wearables)
            {
                if (HasEdits(entry.Worn.ItemId))
                {
                    result[entry.Worn.ItemId] = Apply(entry.Worn);
                }
            }

            return result;
        }

        private void PushPreview(bool geometry, bool textures, IReadOnlyCollection<int>? changedParams = null, IReadOnlyCollection<int>? changedSlots = null)
        {
            _host.PreviewWearables(BuildEdits(), geometry, textures, changedParams, changedSlots);
        }

        private bool IsItemDirty(SecondLifeWornWearable worn)
        {
            return HasEdits(worn.ItemId)
                || (_names.TryGetValue(worn.ItemId, out var name) && string.Equals(name, worn.Item.Name, StringComparison.Ordinal) == false);
        }

        private void Revert()
        {
            if (_selected is not { } selected)
            {
                return;
            }

            var hadParams = _edits.Remove(selected.Worn.ItemId) | _textureEdits.Remove(selected.Worn.ItemId);
            _names.Remove(selected.Worn.ItemId);
            LoadSelected();
            if (hadParams)
            {
                PushPreview(geometry: true, textures: true);
            }

            Status = "Reverted.";
        }

        private async Task SaveAsync(bool saveAs)
        {
            if (_selected is not { } selected || _busy)
            {
                return;
            }

            var worn = selected.Worn;
            var edited = Apply(worn);
            var name = string.IsNullOrWhiteSpace(_name) ? worn.Item.Name : _name.Trim();
            IsBusy = true;
            Status = saveAs ? "Saving a copy…" : "Saving…";
            try
            {
                if (saveAs)
                {
                    await _host.SaveWearableAsAsync(worn, edited, name);
                }
                else
                {
                    await _host.SaveWearableAsync(worn, edited, name);
                }

                _savedAny = true;
                _edits.Remove(worn.ItemId);
                _textureEdits.Remove(worn.ItemId);
                _names.Remove(worn.ItemId);
                // The host recomposed from the outfit, so the saved values are now the worn ones; rebind the list
                // (a copy replaced the original) and keep previewing edits still pending on other wearables.
                var keep = saveAs ? (Guid?)null : worn.ItemId;
                Refresh();
                if (keep is { } itemId)
                {
                    SelectItem(itemId);
                }

                PushPreview(geometry: true, textures: true);
                Status = saveAs ? $"Saved a copy as {name}." : $"Saved {name}.";
            }
            catch (Exception exception) when (exception is InvalidOperationException or LibFopSLop.Protocol.Http.GridException
                or TimeoutException or IOException or LibFopSLop.Client.AssetUploadException)
            {
                Status = "Save failed: " + exception.Message;
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void RaiseState()
        {
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(CanSaveAs));
            OnPropertyChanged(nameof(CanSaveNumbers));
            OnPropertyChanged(nameof(CanLoadNumbers));
            OnPropertyChanged(nameof(CanRevert));
            OnPropertyChanged(nameof(PermissionNote));
            OnPropertyChanged(nameof(PendingEditCount));
            OnPropertyChanged(nameof(IsShape));
            OnPropertyChanged(nameof(CanCreate));
            OnPropertyChanged(nameof(CanTakeOff));
            OnPropertyChanged(nameof(HasTextures));
            OnPropertyChanged(nameof(HasLocalTexture));
            OnPropertyChanged(nameof(CanChangeSex));
            OnPropertyChanged(nameof(IsMale));
            OnPropertyChanged(nameof(IsFemale));
        }
    }

    public sealed class AppearanceNewTypeEntry(int type)
    {
        public int Type { get; } = type;

        public string Display => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(SecondLifeWearableTypes.Name(Type));

        public override string ToString() => Display;
    }

    public sealed class AppearanceWearableEntry(SecondLifeWornWearable worn)
    {
        public SecondLifeWornWearable Worn { get; } = worn;

        public string Display => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(SecondLifeWearableTypes.Name(Worn.Type)) + ": " + Worn.Item.Name;

        public override string ToString() => Display;
    }

    /// <summary>
    /// One accordion section. A colour section (the three fabric colour params) also exposes a swatch colour and an
    /// editable #RRGGBB value, standing in for the official LLColorSwatchCtrl.
    /// </summary>
    public sealed class AppearanceEditSection : ObservableObject
    {
        private readonly AppearanceEditorViewModel _owner;

        private bool _isExpanded;

        internal AppearanceEditSection(AppearanceEditorViewModel owner, string editGroup, string title, bool isColor, IReadOnlyList<AppearanceParamRow> rows)
        {
            _owner = owner;
            EditGroup = editGroup;
            Title = title;
            IsColor = isColor;
            Params = rows;
            if (isColor)
            {
                foreach (var row in rows)
                {
                    row.PropertyChanged += (_, args) =>
                    {
                        if (args.PropertyName == nameof(AppearanceParamRow.Value))
                        {
                            OnPropertyChanged(nameof(SwatchColor));
                            OnPropertyChanged(nameof(SwatchMediaColor));
                            OnPropertyChanged(nameof(Hex));
                        }
                    };
                }
            }
        }

        /// <summary>
        /// The swatch colour as a plain struct. The view owns one brush and recolours it through this binding, so dragging a
        /// slider allocates nothing and the view model creates no AvaloniaObject (which would bind the UI dispatcher to the
        /// creating thread).
        /// </summary>
        public Color SwatchMediaColor => Color.FromUInt32(0xFF000000 | SwatchColor);

        public string EditGroup { get; }

        public string Title { get; }

        public bool IsColor { get; }

        public IReadOnlyList<AppearanceParamRow> Params { get; }

        /// <summary>The first section starts open, like the official accordion's first tab; opening one moves the camera.</summary>
        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (SetProperty(ref _isExpanded, value) && value)
                {
                    _owner.OnSectionExpanded(this);
                }
            }
        }

        /// <summary>The fabric colour as 0xRRGGBB (getClothesColor: each channel is its param's weight).</summary>
        public uint SwatchColor => IsColor && Params.Count >= 3
            ? (uint)(Channel(Params[0].Value) << 16 | Channel(Params[1].Value) << 8 | Channel(Params[2].Value))
            : 0;

        public string Hex
        {
            get => IsColor ? "#" + SwatchColor.ToString("X6", CultureInfo.InvariantCulture) : string.Empty;
            set
            {
                var text = (value ?? string.Empty).Trim().TrimStart('#');
                if (IsColor && text.Length == 6
                    && uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
                {
                    _owner.SetFabricColor(this, ((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f);
                }
            }
        }

        private static int Channel(float weight) => (int)MathF.Round(Math.Clamp(weight, 0, 1) * 255);

        /// <summary>The colour params' weights as 0..1 channels (R, G, B), for the colour picker.</summary>
        public (float Red, float Green, float Blue) ColorChannels => IsColor && Params.Count >= 3
            ? (Math.Clamp(Params[0].Value, 0, 1), Math.Clamp(Params[1].Value, 0, 1), Math.Clamp(Params[2].Value, 0, 1))
            : (0, 0, 0);

        /// <summary>Sets the three colour params in one preview pass (the picker's apply).</summary>
        public void SetColor(float red, float green, float blue)
        {
            if (IsColor)
            {
                _owner.SetFabricColor(this, red, green, blue);
            }
        }
    }

    /// <summary>
    /// One texture picker (LLTextureCtrl): the slot's current texture id, an editable UUID box, Default and None, and for
    /// alpha slots the invisible checkbox. Inventory and Local picking are window actions that call <see cref="Set"/>.
    /// </summary>
    public sealed class AppearanceTextureRow : ObservableObject
    {
        private readonly AppearanceEditorViewModel _owner;
        private Guid _textureId;
        private bool _isLocal;

        internal AppearanceTextureRow(AppearanceEditorViewModel owner, SecondLifeWearableTexturePicker picker, Guid textureId, bool isLocal)
        {
            _owner = owner;
            Picker = picker;
            _textureId = textureId;
            _isLocal = isLocal;
            DefaultCommand = new RelayCommand(() => Set(picker.DefaultTexture));
            NoneCommand = new RelayCommand(() => Set(Guid.Empty));
            owner.RequestThumbnail(this);
        }

        private global::Avalonia.Media.Imaging.Bitmap? _thumbnail;

        /// <summary>The texture's swatch (64 px decode), or null while loading or when it can't be fetched.</summary>
        public global::Avalonia.Media.Imaging.Bitmap? Thumbnail
        {
            get => _thumbnail;
            internal set => SetProperty(ref _thumbnail, value);
        }

        public SecondLifeWearableTexturePicker Picker { get; }

        public int Slot => Picker.Slot;

        public string Label => Picker.Label;

        public bool AllowNone => Picker.AllowNone;

        public bool IsAlpha => Picker.IsAlpha;

        public RelayCommand DefaultCommand { get; }

        public RelayCommand NoneCommand { get; }

        public Guid TextureId => _textureId;

        public bool IsLocal => _isLocal;

        /// <summary>True when the slot has no texture (IMG_DEFAULT_AVATAR), as None leaves it.</summary>
        public bool IsNone => _textureId == SecondLifeWearableTypes.DefaultAvatarTexture;

        public string Description => IsNone
            ? "None"
            : _textureId == SecondLifeAvatarTextureIds.Invisible
                ? "Invisible"
                : _isLocal ? "Local texture" : _textureId == Picker.DefaultTexture ? "Default" : "Texture";

        /// <summary>The UUID box; a valid UUID typed here commits like picking it.</summary>
        public string Text
        {
            get => _textureId.ToString("D");
            set
            {
                if (Guid.TryParse((value ?? string.Empty).Trim(), out var id) && id != _textureId)
                {
                    Set(id);
                }
            }
        }

        public bool IsInvisible
        {
            get => _textureId == SecondLifeAvatarTextureIds.Invisible;
            set
            {
                if (value != IsInvisible)
                {
                    _owner.SetAlphaInvisible(Slot, value);
                }
            }
        }

        public void Set(Guid textureId) => _owner.SetTexture(Slot, textureId);

        internal void Refresh(Guid textureId, bool isLocal)
        {
            var changed = textureId != _textureId;
            _textureId = textureId;
            _isLocal = isLocal;
            OnPropertyChanged(nameof(TextureId));
            OnPropertyChanged(nameof(Text));
            OnPropertyChanged(nameof(IsLocal));
            OnPropertyChanged(nameof(IsNone));
            OnPropertyChanged(nameof(IsInvisible));
            OnPropertyChanged(nameof(Description));
            if (changed)
            {
                Thumbnail = null;
                _owner.RequestThumbnail(this);
            }
        }
    }

    /// <summary>One slider (LLScrollingPanelParam): label, end labels and the param's weight range.</summary>
    public sealed class AppearanceParamRow : ObservableObject
    {
        private readonly AppearanceEditorViewModel _owner;
        private float _value;

        /// <summary>Weight change per second while a hint is held (FULL_BLEND_TIME 2 s, llscrollingpanelparam.cpp:241).</summary>
        private const float HintHoldWeightPerSecond = 0.5f;

        private global::Avalonia.Media.Imaging.Bitmap? _hintMin;
        private global::Avalonia.Media.Imaging.Bitmap? _hintMax;

        internal AppearanceParamRow(AppearanceEditorViewModel owner, SecondLifeVisualParamDefinition parameter, float value, bool hasHints = false)
        {
            _owner = owner;
            HasHints = hasHints;
            Id = parameter.Id;
            Label = parameter.Editor?.Label is { Length: > 0 } label ? label : parameter.Name;
            LabelMin = parameter.Editor?.LabelMin ?? string.Empty;
            LabelMax = parameter.Editor?.LabelMax ?? string.Empty;
            Minimum = parameter.MinWeight;
            Maximum = parameter.MaxWeight;
            Default = parameter.DefaultWeight;
            _value = Math.Clamp(value, Minimum, Maximum);
        }

        public int Id { get; }

        public string Label { get; }

        public string LabelMin { get; }

        public string LabelMax { get; }

        public float Minimum { get; }

        public float Maximum { get; }

        public float Default { get; }

        /// <summary>The weight. The official sliders show 0-100 over the param range; <see cref="Percent"/> mirrors that.</summary>
        public float Value
        {
            get => _value;
            set
            {
                var clamped = Math.Clamp(value, Minimum, Maximum);
                if (SetProperty(ref _value, clamped))
                {
                    OnPropertyChanged(nameof(Percent));
                    _owner.OnParamChanged(this);
                }
            }
        }

        /// <summary>True when the row shows min/max thumbnails (LLScrollingPanelParam's less/more hint buttons).</summary>
        public bool HasHints { get; }

        /// <summary>The avatar with this param at its minimum weight; null until rendered.</summary>
        public global::Avalonia.Media.Imaging.Bitmap? HintMin
        {
            get => _hintMin;
            internal set => SetProperty(ref _hintMin, value);
        }

        /// <summary>The avatar with this param at its maximum weight; null until rendered.</summary>
        public global::Avalonia.Media.Imaging.Bitmap? HintMax
        {
            get => _hintMax;
            internal set => SetProperty(ref _hintMax, value);
        }

        /// <summary>
        /// A short click on a hint steps a tenth of the range toward it (onHintMinMouseUp/onHintMaxMouseUp,
        /// llscrollingpanelparam.cpp:276-330). The official refuses a step that would reach the end; this clamps to it.
        /// </summary>
        public void StepTowardHint(bool maximum)
        {
            var step = (Maximum - Minimum) / 10f;
            Value += maximum ? step : -step;
        }

        /// <summary>Holding a hint morphs toward it at half a weight unit per second (onHintHeldDown).</summary>
        public void HoldTowardHint(bool maximum, float seconds)
        {
            var delta = Math.Max(0f, seconds) * HintHoldWeightPerSecond;
            Value += maximum ? delta : -delta;
        }

        /// <summary>The slider position 0-100, as LLScrollingPanelParam maps a weight onto its slider.</summary>
        public double Percent
        {
            get => Maximum > Minimum ? Math.Round((_value - Minimum) / (Maximum - Minimum) * 100.0) : 0;
            set => Value = Minimum + (float)(Math.Clamp(value, 0, 100) / 100.0) * (Maximum - Minimum);
        }
    }
}
