using System.Collections.ObjectModel;
using System.Globalization;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Client.Animations;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A key or modifier the editor offers for a gesture.</summary>
    public sealed record GestureKeyChoice(string Label, uint Value)
    {
        public override string ToString() => Label;
    }

    /// <summary>A built-in animation the editor offers.</summary>
    public sealed record GestureAnimationChoice(string Label, Guid Id)
    {
        public override string ToString() => Label;
    }

    /// <summary>One editable gesture step.</summary>
    public sealed class GestureStepViewModel : ObservableObject
    {
        private string _name = string.Empty;
        private string _assetIdText = string.Empty;
        private string _chatText = string.Empty;
        private string _waitSecondsText = "1";

        public GestureStepViewModel(GestureStepKind kind, uint flags = 0)
        {
            Kind = kind;
            Flags = flags;
        }

        public GestureStepKind Kind { get; }
        public uint Flags { get; private set; }

        /// <summary>The animation step ends the animation instead of starting it.</summary>
        public bool StopsAnimation
        {
            get => HasFlag(GestureClient.AnimFlagStop);
            set => SetFlag(GestureClient.AnimFlagStop, value);
        }

        public bool StartsAnimation
        {
            get => StopsAnimation == false;
            set => StopsAnimation = value == false;
        }

        public bool WaitsForKey
        {
            get => HasFlag(GestureClient.WaitFlagKeyRelease);
            set => SetFlag(GestureClient.WaitFlagKeyRelease, value);
        }

        public bool WaitsForAnimations
        {
            get => HasFlag(GestureClient.WaitFlagAllAnimations);
            set => SetFlag(GestureClient.WaitFlagAllAnimations, value);
        }

        public bool WaitsForTime
        {
            get => HasFlag(GestureClient.WaitFlagTime);
            set => SetFlag(GestureClient.WaitFlagTime, value);
        }

        private bool HasFlag(uint flag) => (Flags & flag) != 0;

        private void SetFlag(uint flag, bool value)
        {
            if (HasFlag(flag) == value)
            {
                return;
            }

            Flags = value ? Flags | flag : Flags & ~flag;
            OnPropertyChanged(nameof(Flags));
            OnPropertyChanged(nameof(StopsAnimation));
            OnPropertyChanged(nameof(StartsAnimation));
            OnPropertyChanged(nameof(WaitsForKey));
            OnPropertyChanged(nameof(WaitsForAnimations));
            OnPropertyChanged(nameof(WaitsForTime));
            OnPropertyChanged(nameof(Summary));
        }

        public bool IsAnimation => Kind == GestureStepKind.Animation;
        public bool IsSound => Kind == GestureStepKind.Sound;
        public bool IsChat => Kind == GestureStepKind.Chat;
        public bool IsWait => Kind == GestureStepKind.Wait;
        public override string ToString() => Summary;

        public string KindText => Kind switch
        {
            GestureStepKind.Animation => "Animation",
            GestureStepKind.Sound => "Sound",
            GestureStepKind.Chat => "Chat",
            GestureStepKind.Wait => "Wait",
            _ => "Step",
        };

        public string Name
        {
            get => _name;
            set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(Summary));
                }
            }
        }

        public string AssetIdText
        {
            get => _assetIdText;
            set
            {
                if (SetProperty(ref _assetIdText, value))
                {
                    OnPropertyChanged(nameof(Summary));
                }
            }
        }

        /// <summary>An asset whose id is not shown, because this resident has it without full permissions; an id typed here takes its place.</summary>
        public Guid HiddenAssetId { get; private set; }

        public string? AssetIdHint => HiddenAssetId == Guid.Empty ? null : ShownAssetId.HiddenText;

        /// <summary>The asset the step uses, or empty when there is none or the text is no id.</summary>
        public Guid AssetId
        {
            get
            {
                if (string.IsNullOrWhiteSpace(AssetIdText))
                {
                    return HiddenAssetId;
                }

                return Guid.TryParse(AssetIdText.Trim(), out var id) ? id : Guid.Empty;
            }
        }

        public void SetAsset(Guid assetId, bool mayShow)
        {
            HiddenAssetId = mayShow ? Guid.Empty : assetId;
            OnPropertyChanged(nameof(AssetIdHint));
            AssetIdText = mayShow ? assetId.ToString("D") : string.Empty;
        }

        public string ChatText
        {
            get => _chatText;
            set
            {
                if (SetProperty(ref _chatText, value))
                {
                    OnPropertyChanged(nameof(Summary));
                }
            }
        }

        public string WaitSecondsText
        {
            get => _waitSecondsText;
            set
            {
                if (SetProperty(ref _waitSecondsText, value))
                {
                    OnPropertyChanged(nameof(Summary));
                }
            }
        }

        public string Summary => Kind switch
        {
            GestureStepKind.Animation => $"{(StopsAnimation ? "Stop" : "Start")} animation: {Display(Name)}",
            GestureStepKind.Sound => $"Sound: {Display(Name)}",
            GestureStepKind.Chat => $"Chat: {Display(ChatText)}",
            GestureStepKind.Wait => DescribeWait(),
            _ => KindText,
        };

        /// <summary>Everything a user can change in the step, also when it is not valid yet.</summary>
        internal string Content => $"{Kind}|{Flags}|{Name.Trim()}|{AssetIdText.Trim()}|{HiddenAssetId}|{ChatText.Trim()}|{WaitSecondsText.Trim()}";

        public GestureStep ToStep()
        {
            return Kind switch
            {
                GestureStepKind.Animation => new GestureAnimationStep(
                    NameOr("Animation"), RequireAsset("Choose an animation."), Flags),
                GestureStepKind.Sound => new GestureSoundStep(
                    NameOr("Sound"), RequireAsset("Choose a sound."), Flags),
                GestureStepKind.Chat => new GestureChatStep(RequireChat(ChatText), Flags),
                GestureStepKind.Wait => new GestureWaitStep(WaitsForTime ? RequireWait(WaitSecondsText) : WaitOrZero(WaitSecondsText), Flags),
                _ => throw new InvalidOperationException("Unknown gesture step kind."),
            };
        }

        private string DescribeWait()
        {
            var reasons = new List<string>(3);
            if (WaitsForKey)
            {
                reasons.Add("until the key is released");
            }

            if (WaitsForTime)
            {
                reasons.Add($"{Display(WaitSecondsText)} seconds");
            }

            if (WaitsForAnimations)
            {
                reasons.Add("until animations are done");
            }

            return reasons.Count == 0 ? "Wait: (nothing to wait for)" : $"Wait: {string.Join(", ", reasons)}";
        }

        private static string Display(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? "(not set)" : value.Trim();
        }

        private string NameOr(string kind) => string.IsNullOrWhiteSpace(Name) ? kind : Name.Trim();

        private static string RequireChat(string value)
        {
            // A line break would end the field in the asset; one pasted in becomes a space
            var line = value.ReplaceLineEndings(" ").Trim();
            return line.Length == 0 ? throw new InvalidOperationException("Write what to say.") : line;
        }

        private Guid RequireAsset(string missing)
        {
            if (AssetId != Guid.Empty)
            {
                return AssetId;
            }

            throw new InvalidOperationException(string.IsNullOrWhiteSpace(AssetIdText) ? missing : "The asset UUID is not valid.");
        }

        /// <summary>The seconds do not count without the time box, so they need not be right.</summary>
        private static float WaitOrZero(string value) =>
            float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && float.IsFinite(seconds) && seconds >= 0 ? seconds : 0;

        private static float RequireWait(string value)
        {
            if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) == false
                || float.IsFinite(seconds) == false
                || seconds < 0)
            {
                throw new InvalidOperationException("Wait seconds must be a non-negative number.");
            }

            return seconds;
        }
    }

    /// <summary>Reads, edits, and saves a personal gesture. Library gestures are read-only.</summary>
    public sealed class GestureEditorViewModel : ObservableObject, IDisposable
    {
        private readonly MainViewModel _owner;
        private readonly Guid _itemId;
        private readonly InventorySource _source;
        private readonly ObjectItemTarget? _inObject;
        private readonly SoundPreviewService _preview = new();
        private GestureStepViewModel? _selectedStep;
        private string _title = string.Empty;
        private string _trigger = string.Empty;
        private string _replaceText = string.Empty;
        private string _status = "Loading gesture…";
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private bool _isPreviewingSound;
        private GestureKeyChoice _selectedKey;
        private GestureKeyChoice _selectedModifier;

        public GestureEditorViewModel(MainViewModel owner, Guid itemId, string name, InventorySource source, ObjectItemTarget? inObject = null)
        {
            _owner = owner;
            _inObject = inObject;
            _itemId = itemId;
            _source = source;
            _title = name;
            _selectedKey = KeyChoices[0];
            _selectedModifier = ModifierChoices[0];
            PlayCommand = new AsyncRelayCommand(PlayAsync, () => IsBusy == false, ReportError);
            StopCommand = new RelayCommand(StopPlaying);
            SaveCommand = new AsyncRelayCommand(() => SaveAsync(), () => CanSave, ReportError);
            AddAnimationCommand = new RelayCommand(() => AddStep(new GestureStepViewModel(GestureStepKind.Animation)));
            AddSoundCommand = new RelayCommand(() => AddStep(new GestureStepViewModel(GestureStepKind.Sound)));
            AddChatCommand = new RelayCommand(() => AddStep(new GestureStepViewModel(GestureStepKind.Chat)));
            AddWaitCommand = new RelayCommand(() => AddStep(new GestureStepViewModel(GestureStepKind.Wait, GestureClient.WaitFlagTime)));
            RemoveStepCommand = new RelayCommand(RemoveSelected, () => SelectedStep is not null);
            MoveStepUpCommand = new RelayCommand(() => MoveSelected(-1), () => CanMove(-1));
            MoveStepDownCommand = new RelayCommand(() => MoveSelected(1), () => CanMove(1));
            PreviewSoundCommand = new AsyncRelayCommand(
                PreviewSoundAsync,
                () => SelectedIsSound && IsBusy == false && IsPreviewingSound == false,
                ReportError);
            StopSoundPreviewCommand = new RelayCommand(StopSoundPreview, () => IsPreviewingSound);
            _preview.PlaybackStopped += OnPreviewStopped;
        }

        public string Title
        {
            get => _title;
            private set => SetProperty(ref _title, value);
        }

        public string ItemIdText => _itemId.ToString("D");
        public bool IsLibrary => _source == InventorySource.Library;
        public bool IsEditable => _inObject is { } target ? target.CanSave : IsLibrary == false;
        public bool IsReadOnly => IsEditable == false;
        public bool CanSave => IsEditable && IsBusy == false;
        public ObservableCollection<GestureStepViewModel> Steps { get; } = [];

        public GestureStepViewModel? SelectedStep
        {
            get => _selectedStep;
            set
            {
                if (SetProperty(ref _selectedStep, value))
                {
                    OnPropertyChanged(nameof(HasSelectedStep));
                    OnPropertyChanged(nameof(SelectedIsAnimation));
                    OnPropertyChanged(nameof(SelectedIsSound));
                    OnPropertyChanged(nameof(SelectedIsChat));
                    OnPropertyChanged(nameof(SelectedIsWait));
                    OnPropertyChanged(nameof(SelectedBuiltIn));
                    RaiseEditCommands();
                }
            }
        }

        public bool HasSelectedStep => SelectedStep is not null;
        public bool SelectedIsAnimation => SelectedStep?.IsAnimation == true;
        public bool SelectedIsSound => SelectedStep?.IsSound == true;
        public bool SelectedIsChat => SelectedStep?.IsChat == true;
        public bool SelectedIsWait => SelectedStep?.IsWait == true;
        public bool IsPreviewingSound
        {
            get => _isPreviewingSound;
            private set
            {
                if (SetProperty(ref _isPreviewingSound, value))
                {
                    RaisePreviewCommands();
                }
            }
        }

        /// <summary>No key, F2 to F12 (LLPreviewGesture::addKeys), and the gesture's own key when it is another one.</summary>
        public ObservableCollection<GestureKeyChoice> KeyChoices { get; } = [.. CreateKeyChoices()];

        /// <summary>None, Shift and Ctrl (LLPreviewGesture::addModifiers), and the gesture's own when they are others.</summary>
        public ObservableCollection<GestureKeyChoice> ModifierChoices { get; } =
        [
            new("No modifier", 0),
            new("Shift", GestureKeyboard.MaskShift),
            new("Ctrl", GestureKeyboard.MaskControl),
        ];

        public GestureKeyChoice? SelectedKey
        {
            get => _selectedKey;
            set
            {
                if (value is not null)
                {
                    SetProperty(ref _selectedKey, value);
                }
            }
        }

        public GestureKeyChoice? SelectedModifier
        {
            get => _selectedModifier;
            set
            {
                if (value is not null)
                {
                    SetProperty(ref _selectedModifier, value);
                }
            }
        }

        public static IReadOnlyList<GestureAnimationChoice> BuiltInChoices { get; } =
            BuiltInAnimations.ForGestures.Select(static entry => new GestureAnimationChoice(entry.Label, entry.Id)).ToArray();

        /// <summary>The selected step's animation, when it is a built-in one.</summary>
        public GestureAnimationChoice? SelectedBuiltIn
        {
            get => SelectedStep is { IsAnimation: true } step
                ? BuiltInChoices.FirstOrDefault(choice => choice.Id == step.AssetId)
                : null;
            set
            {
                if (value is not null && value != SelectedBuiltIn)
                {
                    UseAsset(value.Label, value.Id);
                }
            }
        }

        /// <summary>Puts an animation or sound into the selected step.</summary>
        public void UseAsset(string name, Guid assetId)
        {
            if (SelectedStep is { } step && (step.IsAnimation || step.IsSound) && IsEditable)
            {
                step.Name = name;
                step.SetAsset(assetId, MayShow(assetId));
                OnPropertyChanged(nameof(SelectedBuiltIn));
            }
        }

        private static IEnumerable<GestureKeyChoice> CreateKeyChoices()
        {
            yield return new GestureKeyChoice("No key", GestureClient.NoKey);
            for (uint number = 2; number <= 12; number++)
            {
                yield return new GestureKeyChoice($"F{number}", 0xA0 + number);
            }
        }

        private void ShowKey(byte key, uint mask)
        {
            uint wanted = key == 0 ? GestureClient.NoKey : key;
            var keyChoice = KeyChoices.FirstOrDefault(choice => choice.Value == wanted);
            if (keyChoice is null)
            {
                keyChoice = new GestureKeyChoice(MainViewModel.DescribeGestureKey(key, 0), wanted);
                KeyChoices.Add(keyChoice);
            }

            var modifier = ModifierChoices.FirstOrDefault(choice => choice.Value == mask);
            if (modifier is null)
            {
                modifier = new GestureKeyChoice(DescribeModifiers(mask), mask);
                ModifierChoices.Add(modifier);
            }

            SelectedKey = keyChoice;
            SelectedModifier = modifier;
        }

        internal static string DescribeModifiers(uint mask)
        {
            var names = new List<string>(3);
            if ((mask & GestureKeyboard.MaskControl) != 0)
            {
                names.Add("Ctrl");
            }

            if ((mask & GestureKeyboard.MaskAlt) != 0)
            {
                names.Add("Alt");
            }

            if ((mask & GestureKeyboard.MaskShift) != 0)
            {
                names.Add("Shift");
            }

            return names.Count == 0 ? $"0x{mask:X}" : string.Join('+', names);
        }

        public string Trigger
        {
            get => _trigger;
            set => SetProperty(ref _trigger, value);
        }

        public string ReplaceText
        {
            get => _replaceText;
            set => SetProperty(ref _replaceText, value);
        }

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            private set
            {
                if (SetProperty(ref _errorMessage, value))
                {
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        public bool HasError => ErrorMessage.Length > 0;

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(CanSave));
                    SaveCommand.RaiseCanExecuteChanged();
                    PlayCommand.RaiseCanExecuteChanged();
                    RaisePreviewCommands();
                }
            }
        }

        public AsyncRelayCommand SaveCommand { get; }

        /// <summary>Plays the steps as they are in the window, saved or not (LLPreviewGesture::onClickPreview).</summary>
        public AsyncRelayCommand PlayCommand { get; }

        public RelayCommand StopCommand { get; }
        public RelayCommand AddAnimationCommand { get; }
        public RelayCommand AddSoundCommand { get; }
        public RelayCommand AddChatCommand { get; }
        public RelayCommand AddWaitCommand { get; }
        public RelayCommand RemoveStepCommand { get; }
        public RelayCommand MoveStepUpCommand { get; }
        public RelayCommand MoveStepDownCommand { get; }
        public AsyncRelayCommand PreviewSoundCommand { get; }
        public RelayCommand StopSoundPreviewCommand { get; }

        public async Task LoadAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                ErrorMessage = "Sign in to Second Life first.";
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Loading gesture…";
            try
            {
                var details = _inObject?.Details ?? await client.Inventory.FetchItemDetailsAsync(_itemId, _source, _owner.SessionToken).ConfigureAwait(true);
                Title = details.Item.Name;
                GestureFile gesture;
                if (_inObject is { CanSave: true } && details.AssetId.GetValueOrDefault() == Guid.Empty)
                {
                    // Made there and never saved
                    gesture = new GestureFile(0, 0, string.Empty, string.Empty, []);
                }
                else if (_inObject is { } holder)
                {
                    gesture = (await client.Objects.GetGestureAsync(holder.ObjectId, _itemId, _owner.SessionToken).ConfigureAwait(true)).Gesture;
                }
                else if (_source == InventorySource.Personal)
                {
                    var result = await client.Inventory.GetGestureAsync(_itemId, _owner.SessionToken).ConfigureAwait(true);
                    gesture = result.Gesture;
                }
                else
                {
                    if (details.AssetId is not { } assetId || assetId == Guid.Empty)
                    {
                        throw new InvalidOperationException("GestureAssetUnavailable");
                    }

                    var bytes = await client.Inventory.GetInventoryAssetAsync(
                        _itemId,
                        InventorySource.Library,
                        ViewerAssetType.Gesture,
                        _owner.SessionToken).ConfigureAwait(true);
                    gesture = GestureCodec.Decode(bytes);
                }

                ShowKey(gesture.Key, gesture.Mask);
                Trigger = gesture.Trigger;
                ReplaceText = gesture.ReplaceText;
                Steps.Clear();
                foreach (var step in gesture.Steps)
                {
                    Steps.Add(FromStep(step, MayShow));
                }

                SelectedStep = Steps.FirstOrDefault();
                _savedContent = DescribeContent();
                Status = IsLibrary
                    ? "Library gesture loaded read-only. Copy it to My Inventory to edit it."
                    : IsReadOnly ? "You are not allowed to change this gesture." : "Gesture loaded.";
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not load the gesture.";
            }
            finally
            {
                IsBusy = false;
            }
        }

        // Null until the gesture is loaded: there is nothing to lose before that
        private string? _savedContent;

        public bool HasUnsavedChanges => IsEditable && _savedContent is { } saved && DescribeContent() != saved;

        private string DescribeContent() => string.Join('\n', [
            $"{_selectedKey.Value}",
            $"{_selectedModifier.Value}",
            Trigger.Trim(),
            ReplaceText,
            .. Steps.Select(static step => step.Content)]);

        /// <summary>False when it could not be saved; the window says why.</summary>
        public async Task<bool> SaveAsync()
        {
            var client = _owner.Client;
            if (client is null || IsReadOnly)
            {
                ErrorMessage = client is not null ? "This gesture cannot be changed." : "Sign in to Second Life first.";
                return false;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Saving gesture…";
            try
            {
                var gesture = ToGesture();
                var content = DescribeContent();
                if (_inObject is { } holder)
                {
                    await client.Objects.SaveGestureAsync(holder.ObjectId, _itemId, gesture, _owner.SessionToken).ConfigureAwait(true);
                    holder.Saved?.Invoke();
                }
                else
                {
                    await client.Inventory.SaveGestureAsync(_itemId, gesture, _owner.SessionToken).ConfigureAwait(true);
                    await _owner.ReloadActiveGestureAsync(_itemId).ConfigureAwait(true);
                }

                _savedContent = content;
                Status = "Gesture saved.";
                DiagnosticsHub.Record("gesture", "Gesture saved.", new
                {
                    itemId = _itemId,
                    gesture.Trigger,
                    key = MainViewModel.DescribeGestureKey(gesture.Key, gesture.Mask),
                    steps = Steps.Select(static step => step.Summary).ToArray(),
                });
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                return true;
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not save the gesture.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
                return false;
            }
            finally
            {
                IsBusy = false;
            }
        }

        private GestureFile ToGesture()
        {
            return new GestureFile(
                (byte)_selectedKey.Value,
                _selectedModifier.Value,
                Trigger.Trim(),
                ReplaceText.ReplaceLineEndings(" "),
                Steps.Select(ToStep).ToArray());
        }

        /// <summary>A step that is not complete is selected and named by its number.</summary>
        private GestureStep ToStep(GestureStepViewModel step, int index)
        {
            try
            {
                return step.ToStep();
            }
            catch (InvalidOperationException exception)
            {
                SelectedStep = step;
                throw new InvalidOperationException($"Step {index + 1}: {exception.Message}", exception);
            }
        }

        private async Task PlayAsync()
        {
            if (_owner.Client is not { } client)
            {
                ErrorMessage = "Sign in to Second Life first.";
                return;
            }

            ErrorMessage = string.Empty;
            var gesture = ToGesture();
            client.Gestures.Stop(_itemId);
            Status = "Playing the gesture.";
            try
            {
                await client.Gestures.PlayAsync(
                    new ActiveGesture(_itemId, Guid.Empty, Title, gesture.Trigger, gesture.ReplaceText, gesture.Key, gesture.Mask, gesture.Steps),
                    cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                Status = "The gesture has ended.";
            }
            catch (OperationCanceledException)
            {
            }
        }

        private void StopPlaying() => _owner.Client?.Gestures.Stop(_itemId);

        /// <summary>
        /// Plays the selected sound step through the local audio device only. No in-world sound is
        /// triggered, so other residents never hear the preview.
        /// </summary>
        private async Task PreviewSoundAsync()
        {
            var step = SelectedStep;
            if (step is null || step.IsSound == false)
            {
                return;
            }

            var assetId = step.AssetId;
            if (assetId == Guid.Empty)
            {
                ErrorMessage = "Enter a valid sound asset UUID before previewing.";
                Status = "Sound preview unavailable.";
                return;
            }

            var client = _owner.Client;
            if (client is null)
            {
                ErrorMessage = "Sign in to Second Life first.";
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Downloading the sound for local preview…";
            try
            {
                byte[] bytes;
                if (_owner.InventoryCache.TryGetItemByAssetId(assetId, out var soundItem, out var source))
                {
                    // Use the inventory item path first so an owned sound can use the authorized
                    // UDP transfer when the region does not grant ViewerAsset.
                    try
                    {
                        bytes = await client.Inventory
                            .GetInventoryAssetAsync(soundItem.Id, source, ViewerAssetType.Sound, _owner.SessionToken)
                            .ConfigureAwait(true);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        bytes = await client.Inventory
                            .GetSoundAsync(assetId, _owner.SessionToken)
                            .ConfigureAwait(true);
                    }
                }
                else
                {
                    // Gesture sounds often reference shared assets that are not in the agent's
                    // inventory; the public sound CDN makes those previewable.
                    bytes = await client.Inventory
                        .GetSoundAsync(assetId, _owner.SessionToken)
                        .ConfigureAwait(true);
                }

                _preview.Play(bytes);
                IsPreviewingSound = true;
                Status = "Previewing the selected sound locally. Only you can hear it.";
            }
            catch (Exception exception)
            {
                ErrorMessage = $"Local preview is unavailable: {ErrorText.Describe(exception)}";
                Status = "Could not preview the sound.";
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void StopSoundPreview()
        {
            _preview.Stop();
            IsPreviewingSound = false;
            Status = "Local sound preview stopped.";
        }

        private void OnPreviewStopped(object? sender, EventArgs e)
        {
            IsPreviewingSound = false;
            Status = "Local sound preview finished.";
        }

        private void AddStep(GestureStepViewModel step)
        {
            Steps.Add(step);
            SelectedStep = step;
        }

        private void RemoveSelected()
        {
            if (SelectedStep is not { } step)
            {
                return;
            }

            var index = Steps.IndexOf(step);
            Steps.Remove(step);
            SelectedStep = Steps.Count == 0 ? null : Steps[Math.Min(index, Steps.Count - 1)];
        }

        private bool CanMove(int delta)
        {
            if (SelectedStep is not { } step)
            {
                return false;
            }

            var target = Steps.IndexOf(step) + delta;
            return target >= 0 && target < Steps.Count;
        }

        private void MoveSelected(int delta)
        {
            if (SelectedStep is not { } step)
            {
                return;
            }

            var index = Steps.IndexOf(step);
            var target = index + delta;
            if (target < 0 || target >= Steps.Count)
            {
                return;
            }

            Steps.Move(index, target);
            SelectedStep = step;
            MoveStepUpCommand.RaiseCanExecuteChanged();
            MoveStepDownCommand.RaiseCanExecuteChanged();
        }

        private void RaiseEditCommands()
        {
            RemoveStepCommand.RaiseCanExecuteChanged();
            MoveStepUpCommand.RaiseCanExecuteChanged();
            MoveStepDownCommand.RaiseCanExecuteChanged();
            RaisePreviewCommands();
        }

        private void RaisePreviewCommands()
        {
            PreviewSoundCommand.RaiseCanExecuteChanged();
            StopSoundPreviewCommand.RaiseCanExecuteChanged();
        }

        private bool MayShow(Guid assetId) => IsLibrary || BuiltInAnimations.NameOf(assetId) is not null || _owner.MayShowAssetId(assetId);

        internal static GestureStepViewModel FromStep(GestureStep step, Func<Guid, bool> mayShow)
        {
            GestureStepViewModel WithAsset(string name, Guid assetId)
            {
                var row = new GestureStepViewModel(step.Kind, step.Flags) { Name = name };
                row.SetAsset(assetId, mayShow(assetId));
                return row;
            }

            return step switch
            {
                GestureAnimationStep animation => WithAsset(animation.AnimationName, animation.AnimationAssetId),
                GestureSoundStep sound => WithAsset(sound.SoundName, sound.SoundAssetId),
                GestureChatStep chat => new GestureStepViewModel(step.Kind, step.Flags)
                {
                    ChatText = chat.ChatText,
                },
                GestureWaitStep wait => new GestureStepViewModel(step.Kind, step.Flags)
                {
                    WaitSecondsText = wait.WaitSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                },
                _ => new GestureStepViewModel(step.Kind, step.Flags),
            };
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
        }

        public void Dispose()
        {
            _preview.PlaybackStopped -= OnPreviewStopped;
            _preview.Dispose();
        }
    }
}
