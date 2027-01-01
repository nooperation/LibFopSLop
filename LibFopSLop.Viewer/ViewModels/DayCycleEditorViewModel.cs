using System.Globalization;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A track button (Water, Ground Level, Sky 2-4).</summary>
    public sealed record DayCycleTrackOption(int Index, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>
    /// The day cycle editor (EV3, <c>LLFloaterEditExtDayCycle</c>, llfloatereditextdaycycle.cpp). One water and four sky
    /// tracks, a time slider and keyframe timeline, Add / Delete keyframe, Clone track from / Clear track, play (a day in
    /// 60 s) and skip to the previous/next keyframe, the EV2 panels for the keyframe under the time slider (read-only
    /// between keyframes), Save / Save As / Apply Only To Myself. The preview is upstream's ENV_EDIT: the blend at the
    /// time slider of the selected sky track (the ground track while water is selected) plus the water track, installed
    /// as the local layer's fixed sky and water and restored when the editor closes; an applied day replaces the local
    /// layer after that. Not offered: parcel/region apply, Load track/frame from inventory, legacy import, the Density tab.
    /// </summary>
    public sealed class DayCycleEditorViewModel : ObservableObject
    {
        private const uint PermissionModify = 0x4000;
        private const uint PermissionCopy = 0x8000;
        private const double PlayDaySeconds = 60; // DAY_CYCLE_PLAY_TIME_SECONDS (:124)

        private readonly MainViewModel _owner;
        private WorldDayCycleDocument? _day;
        private InventoryItem? _item;
        private InventorySource _source;
        private ObjectItemTarget? _inObject;
        private string _name;
        private string _status = string.Empty;
        private int _track = WorldDayCycleDocument.GroundTrack;
        private float _time;
        private float? _selected;
        private bool _active;
        private bool _busy;
        private bool _dirty;
        private bool _applied;
        private global::Avalonia.Threading.DispatcherTimer? _playTimer;
        private DateTime _playStarted;
        private float _playStartTime;

        /// <summary>The session, for the pickers of the window.</summary>
        internal MainViewModel Session => _owner;

        public DayCycleEditorViewModel(MainViewModel owner, InventoryItem? item = null, InventorySource source = InventorySource.Personal, ObjectItemTarget? inObject = null)
        {
            _owner = owner;
            _item = item;
            _source = source;
            _inObject = inObject;
            _name = item?.Name ?? "New Day Cycle";
            SkyFields = new EnvironmentFieldSet(SettingsEditorKind.Sky, OnFieldChanged, OnTextureChanged, _owner.MayShowAssetId);
            WaterFields = new EnvironmentFieldSet(SettingsEditorKind.Water, OnFieldChanged, OnTextureChanged, _owner.MayShowAssetId);
            Tracks =
            [
                new(4, "Sky 4"),
                new(3, "Sky 3"),
                new(2, "Sky 2"),
                new(1, "Ground Level"),
                new(0, "Water"),
            ];
            AddFrameCommand = new RelayCommand(AddFrame, () => CanAddFrame);
            DeleteFrameCommand = new RelayCommand(DeleteFrame, () => CanDeleteFrame);
            ClearTrackCommand = new RelayCommand(ClearTrack, () => CanClearTrack);
            PlayCommand = new RelayCommand(TogglePlay, () => _active);
            SkipBackCommand = new RelayCommand(() => Skip(forward: false), () => _active);
            SkipForwardCommand = new RelayCommand(() => Skip(forward: true), () => _active);
            SaveCommand = new AsyncRelayCommand(() => SaveAsync(saveAs: false), () => CanSave);
            SaveAsCommand = new AsyncRelayCommand(() => SaveAsync(saveAs: true), () => CanSaveAs);
            ApplyLocalCommand = new RelayCommand(ApplyLocal, () => _active);
        }

        public event EventHandler? TimelineChanged;

        public IReadOnlyList<DayCycleTrackOption> Tracks { get; }
        public EnvironmentFieldSet SkyFields { get; }
        public EnvironmentFieldSet WaterFields { get; }
        public RelayCommand AddFrameCommand { get; }
        public RelayCommand DeleteFrameCommand { get; }
        public RelayCommand ClearTrackCommand { get; }
        public RelayCommand PlayCommand { get; }
        public RelayCommand SkipBackCommand { get; }
        public RelayCommand SkipForwardCommand { get; }
        public AsyncRelayCommand SaveCommand { get; }
        public AsyncRelayCommand SaveAsCommand { get; }
        public RelayCommand ApplyLocalCommand { get; }

        /// <summary>Asks for the Save As name; null cancels.</summary>
        public Func<string, Task<string?>>? PromptNameAsync { get; set; }

        public string Title => _item is null ? "Create a New Day Cycle" : "Edit Day Cycle";

        public bool IsActive => _active;
        public bool IsPlaying => _playTimer?.IsEnabled == true;
        public string PlayLabel => IsPlaying ? "Pause" : "Play";
        public bool IsWaterTrack => _track == WorldDayCycleDocument.WaterTrack;
        public bool IsSkyTrack => IsWaterTrack == false;
        public EnvironmentFieldSet CurrentFields => IsWaterTrack ? WaterFields : SkyFields;
        public string FrameWord => IsWaterTrack ? "Water" : "Sky";
        public string AddFrameLabel => "Add " + FrameWord;
        public string DeleteFrameLabel => "Delete " + FrameWord;
        public InventoryItem? Item => _item;
        public string Status { get => _status; private set => SetProperty(ref _status, value); }

        /// <summary>The selected track's keyframe positions, for the timeline.</summary>
        public IReadOnlyList<float> Keyframes => _day?.Track(_track).Select(keyframe => keyframe.Position).ToArray() ?? [];

        public float? SelectedKeyframe => _selected;

        public string Name
        {
            get => _name;
            set
            {
                if (SetProperty(ref _name, value ?? string.Empty))
                {
                    if (_day is not null)
                    {
                        _day.Name = _name;
                    }

                    _owner.RenameEditedEnvironment(_name);
                    MarkDirty();
                }
            }
        }

        public int SelectedTrack
        {
            get => _track;
            set => SelectTrack(value);
        }

        /// <summary>The time slider (0..1 of the day, 0.005 steps).</summary>
        public double Time
        {
            get => _time;
            set
            {
                StopPlay();
                SelectFrame((float)value);
            }
        }

        /// <summary>"[PRCNT]% ([HH]:[MM])" of the day length (updateTimeAndLabel, :1260-1282).</summary>
        public string TimeLabel
        {
            get
            {
                var total = TimeSpan.FromSeconds(_owner.EnvironmentDayLength * _time);
                return string.Create(CultureInfo.InvariantCulture, $"{_time * 100:0}% ({(int)total.TotalHours}:{total.Minutes:00})");
            }
        }

        public bool CanAddFrame => _active && IsPlaying == false && CanModify && _selected is null && _day?.CanAdd(_track, _time) == true;
        public bool CanDeleteFrame => _active && IsPlaying == false && CanModify && _selected is not null && _day?.CanRemove(_track) == true;
        public bool CanClearTrack => _active && IsPlaying == false && CanModify && _day is not null
            && (_track > WorldDayCycleDocument.GroundTrack ? _day.Track(_track).Count > 0 : _day.Track(_track).Count > 1);

        /// <summary>Clone sources: the other populated sky tracks (water never clones, updateButtons :1186-1199).</summary>
        public IReadOnlyList<DayCycleTrackOption> CloneSources => _active && IsSkyTrack && _day is { } day && CanModify
            ? Tracks.Where(option => option.Index != _track && option.Index != WorldDayCycleDocument.WaterTrack && day.Track(option.Index).Count > 0).ToArray()
            : [];

        public bool CanClone => CloneSources.Count > 0;

        public bool IsDirty => _dirty;

        public bool CanSave => _active && _busy == false && _item is not null && _source == InventorySource.Personal
            && ((_item.OwnerMask ?? PermissionModify) & PermissionModify) != 0 && _name.Trim().Length > 0;

        public bool CanSaveAs => _active && _busy == false && (_item is null || ((_item.OwnerMask ?? PermissionCopy) & PermissionCopy) != 0);

        private bool CanModify => _item is null || _source != InventorySource.Personal || ((_item.OwnerMask ?? PermissionModify) & PermissionModify) != 0;

        public async Task<bool> BeginAsync()
        {
            WorldDayCycleDocument? day;
            if (_item is { } item)
            {
                Status = $"Loading {item.Name}…";
                try
                {
                    var root = await _owner.LoadEnvironmentSettingsAsync(item, _source, _inObject).ConfigureAwait(true);
                    day = root is null
                        ? null
                        : EnvironmentSettings.ReadDayCycle(root, _owner.EnvironmentDayLength, EnvironmentSettings.DefaultDayOffset) is { } settings
                            ? WorldDayCycleDocument.FromEnvironment(settings, item.Name)
                            : null;
                }
                catch (Exception exception) when (exception is GridException or ObjectException or FormatException or InvalidOperationException or HttpRequestException or OperationCanceledException)
                {
                    Status = $"Could not load {item.Name}: {ErrorText.Describe(exception)}";
                    return false;
                }

                if (day is null)
                {
                    Status = $"{item.Name} is not a day cycle.";
                    return false;
                }
            }
            else
            {
                // New: start from the shared day (upstream starts from the default day asset).
                day = _owner.SharedEnvironmentSettings is { } shared ? WorldDayCycleDocument.FromEnvironment(shared, _name) : null;
                if (day is null)
                {
                    Status = "No environment has loaded yet; try again in a moment.";
                    return false;
                }
            }

            _day = day;
            _owner.BeginEnvironmentEdit(SettingsEditorKind.Water, day.Blend(WorldDayCycleDocument.WaterTrack, 0), _name);
            _owner.BeginEnvironmentEdit(SettingsEditorKind.Sky, day.Blend(WorldDayCycleDocument.GroundTrack, 0), _name);
            _active = true;
            SelectFrame(0);
            Status = _item is null ? "Editing a copy of the shared day cycle. Save As stores it in inventory." : $"Editing {_item.Name}.";
            DiagnosticsHub.Record("day-cycle-editor", Status, new { name = _name });
            return true;
        }

        public void SelectTrack(int track)
        {
            if (track < 0 || track >= WorldDayCycleDocument.TrackCount || track == _track)
            {
                return;
            }

            _track = track;
            OnPropertyChanged(nameof(SelectedTrack));
            OnPropertyChanged(nameof(IsWaterTrack));
            OnPropertyChanged(nameof(IsSkyTrack));
            OnPropertyChanged(nameof(CurrentFields));
            OnPropertyChanged(nameof(FrameWord));
            OnPropertyChanged(nameof(AddFrameLabel));
            OnPropertyChanged(nameof(DeleteFrameLabel));
            SelectFrame(_time);
        }

        /// <summary>selectFrame (:1074-1107): snaps the time to a keyframe within the slop, loads the panels and preview.</summary>
        public void SelectFrame(float time)
        {
            if (_day is null)
            {
                return;
            }

            time = WorldDayCycleDocument.Snap(Math.Clamp(time, 0f, 1f));
            var near = _day.Near(_track, time);
            _selected = near?.Position;
            _time = near?.Position ?? time;
            RefreshPanels();
            UpdatePreview();
            RaiseTimeline();
        }

        public void AddFrame()
        {
            if (CanAddFrame == false || _day is null || _day.Blend(_track, _time) is not { } current)
            {
                return;
            }

            // onAddFrame: the new keyframe takes the values showing now (the scratch sky/water).
            if (_day.Add(_track, _time, current))
            {
                MarkDirty();
                SelectFrame(_time);
            }
        }

        public void DeleteFrame()
        {
            if (CanDeleteFrame && _day is not null && _selected is { } position && _day.Remove(_track, position))
            {
                MarkDirty();
                SelectFrame(_time);
            }
        }

        public void ClearTrack()
        {
            if (CanClearTrack && _day is not null)
            {
                _day.ClearTrack(_track);
                MarkDirty();
                SelectFrame(_time);
            }
        }

        public bool CloneTrackFrom(int source)
        {
            if (_day is null || CloneSources.All(option => option.Index != source) || _day.CloneTrack(source, _track) == false)
            {
                return false;
            }

            MarkDirty();
            SelectFrame(_time);
            return true;
        }

        /// <summary>A timeline drag (onFrameSliderCallback): moves, or with Shift copies, the keyframe.</summary>
        public bool MoveKeyframe(float from, float to, bool copy)
        {
            if (_day is null || CanModify == false || IsPlaying || _day.Move(_track, from, to, copy) == false)
            {
                RaiseTimeline();
                return false;
            }

            MarkDirty();
            SelectFrame(to);
            return true;
        }

        public void TogglePlay()
        {
            if (IsPlaying)
            {
                StopPlay();
                return;
            }

            if (_active == false)
            {
                return;
            }

            _playTimer ??= CreatePlayTimer();
            _playStarted = TrueTime.UtcNow.UtcDateTime;
            _playStartTime = _time;
            _selected = null;
            CurrentFields.IsEditable = false;
            _playTimer.Start();
            RaiseTimeline();
        }

        public void StopPlay()
        {
            if (IsPlaying == false)
            {
                return;
            }

            _playTimer!.Stop();
            SelectFrame(_time);
        }

        /// <summary>Skip back / forward: the previous or next keyframe on the track (onPlayActionCallback).</summary>
        public void Skip(bool forward)
        {
            StopPlay();
            if (_day?.Track(_track) is not { Count: > 0 } keyframes)
            {
                return;
            }

            var target = forward
                ? keyframes.FirstOrDefault(keyframe => keyframe.Position > _time + 0.0001f, keyframes[0]).Position
                : keyframes.LastOrDefault(keyframe => keyframe.Position < _time - 0.0001f, keyframes[^1]).Position;
            SelectFrame(target);
        }

        public bool SetValue(string id, double value) => CurrentFields.SetValue(id, value);

        public bool SetTexture(string key, string text)
        {
            var ok = CurrentFields.SetTexture(key, text);
            if (ok == false && CurrentFields.LastError is { } error)
            {
                Status = error;
            }

            return ok;
        }

        public void ApplyLocal()
        {
            if (_active)
            {
                _applied = true;
                Status = "Applied to yourself; the day cycle runs after the editor closes.";
                DiagnosticsHub.Record("day-cycle-editor", Status, new { name = _name });
            }
        }

        /// <summary>Window closing: drops the edit preview; an applied day then becomes the local environment.</summary>
        public void Close()
        {
            _playTimer?.Stop();
            if (_active == false)
            {
                return;
            }

            _active = false;
            _owner.EndEnvironmentEdit(keep: false);
            if (_applied && _day is not null)
            {
                _owner.ApplyLocalSettings(_day.ToDocument(), _name.Trim().Length > 0 ? _name.Trim() : "Day cycle");
            }
        }

        public async Task<bool> SaveAsync(bool saveAs)
        {
            if ((saveAs ? CanSaveAs : CanSave) == false || _day is null)
            {
                return false;
            }

            var name = _name.Trim();
            if (saveAs)
            {
                var asked = PromptNameAsync is null ? name : await PromptNameAsync(name).ConfigureAwait(true);
                if (string.IsNullOrWhiteSpace(asked))
                {
                    return false;
                }

                name = asked.Trim();
            }

            _busy = true;
            RaiseCommands();
            Status = $"Saving {name}…";
            try
            {
                _day.Name = name;
                var item = await _owner.SaveSettingsDocumentAsync(2, _day.ToDocument(), name, saveAs ? null : _item, _inObject).ConfigureAwait(true);
                _item = item;
                _source = InventorySource.Personal;
                _inObject = saveAs ? null : _inObject;
                _name = item.Name;
                _owner.RenameEditedEnvironment(_name);
                OnPropertyChanged(nameof(Name));
                OnPropertyChanged(nameof(Item));
                OnPropertyChanged(nameof(Title));
                _dirty = false;
                Status = saveAs ? $"Saved as {item.Name} in your Settings folder." : $"Saved {item.Name}.";
                DiagnosticsHub.Record("day-cycle-editor", Status, new { item.Name, itemId = item.Id, item.AssetId });
                return true;
            }
            catch (Exception exception) when (exception is GridException or ObjectException or InvalidOperationException or HttpRequestException or TimeoutException or OperationCanceledException)
            {
                Status = $"Could not save {name}: {ErrorText.Describe(exception)}";
                return false;
            }
            finally
            {
                _busy = false;
                RaiseCommands();
            }
        }

        public object Snapshot() => new
        {
            Name,
            active = _active,
            dirty = _dirty,
            applied = _applied,
            playing = IsPlaying,
            track = _track,
            time = Math.Round(_time, 3),
            TimeLabel,
            selected = _selected,
            editable = CurrentFields.IsEditable,
            tracks = Enumerable.Range(0, WorldDayCycleDocument.TrackCount).Select(index => _day?.Track(index).Select(keyframe => keyframe.Position).ToArray() ?? []).ToArray(),
            item = _item is null ? null : new { _item.Id, _item.Name, _item.AssetId, flags = _item.Flags },
            CanAddFrame,
            CanDeleteFrame,
            CanClearTrack,
            cloneSources = CloneSources.Select(option => option.Index).ToArray(),
            CanSave,
            CanSaveAs,
            Status,
            values = CurrentFields.Values(),
            textures = CurrentFields.TextureValues(),
            localEnvironment = _owner.LocalEnvironmentName,
        };

        private global::Avalonia.Threading.DispatcherTimer CreatePlayTimer()
        {
            // onIdlePlay (:1581-1606) runs per frame; 20 Hz keeps the preview smooth while each tick re-resolves only
            // the lighting sample.
            var timer = new global::Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) =>
            {
                var played = (float)((TrueTime.UtcNow.UtcDateTime - _playStarted).TotalSeconds / PlayDaySeconds);
                _time = WorldDayCycleDocument.Snap((_playStartTime + played) % 1f);
                RefreshPanels();
                UpdatePreview();
                RaiseTimeline();
            };
            return timer;
        }

        private void RefreshPanels()
        {
            if (_day is null)
            {
                return;
            }

            var playing = IsPlaying;
            var frame = _selected is { } position && playing == false
                ? _day.Track(_track).First(keyframe => keyframe.Position == position).Frame
                : _day.Blend(_track, _time);
            if (frame is not null)
            {
                CurrentFields.Load(frame);
            }

            // updateTabs: panels edit only the keyframe under the slider.
            CurrentFields.IsEditable = _selected is not null && playing == false && CanModify;
        }

        private void UpdatePreview(bool texturesChanged = false)
        {
            if (_day is null || _active == false)
            {
                return;
            }

            var skyTrack = IsWaterTrack ? WorldDayCycleDocument.GroundTrack : _track;
            _owner.SetEditedEnvironmentFrames(_day.Blend(skyTrack, _time), _day.Blend(WorldDayCycleDocument.WaterTrack, _time), texturesChanged);
        }

        private void OnFieldChanged(string id, float value)
        {
            if (_day is null || _selected is not { } position)
            {
                return;
            }

            var kind = WorldDayCycleDocument.KindOf(_track);
            var keyframe = _day.Track(_track).First(candidate => candidate.Position == position);
            _day.Replace(_track, position, WorldSettingsEditorFields.Set(kind, keyframe.Frame, id, value));
            MarkDirty();
            UpdatePreview();
        }

        private void OnTextureChanged(string key, Guid id)
        {
            if (_day is null || _selected is not { } position)
            {
                return;
            }

            var keyframe = _day.Track(_track).First(candidate => candidate.Position == position);
            _day.Replace(_track, position, WorldSettingsEditorFields.SetTexture(keyframe.Frame, key, id));
            MarkDirty();
            UpdatePreview(texturesChanged: true);
        }

        private void MarkDirty()
        {
            _dirty = true;
            RaiseCommands();
        }

        private void RaiseTimeline()
        {
            OnPropertyChanged(nameof(Time));
            OnPropertyChanged(nameof(TimeLabel));
            OnPropertyChanged(nameof(Keyframes));
            OnPropertyChanged(nameof(SelectedKeyframe));
            OnPropertyChanged(nameof(IsPlaying));
            OnPropertyChanged(nameof(PlayLabel));
            RaiseCommands();
            TimelineChanged?.Invoke(this, EventArgs.Empty);
        }

        private void RaiseCommands()
        {
            OnPropertyChanged(nameof(IsActive));
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(CanSaveAs));
            OnPropertyChanged(nameof(CloneSources));
            OnPropertyChanged(nameof(CanClone));
            AddFrameCommand.RaiseCanExecuteChanged();
            DeleteFrameCommand.RaiseCanExecuteChanged();
            ClearTrackCommand.RaiseCanExecuteChanged();
            PlayCommand.RaiseCanExecuteChanged();
            SkipBackCommand.RaiseCanExecuteChanged();
            SkipForwardCommand.RaiseCanExecuteChanged();
            SaveCommand.RaiseCanExecuteChanged();
            SaveAsCommand.RaiseCanExecuteChanged();
            ApplyLocalCommand.RaiseCanExecuteChanged();
        }
    }
}
