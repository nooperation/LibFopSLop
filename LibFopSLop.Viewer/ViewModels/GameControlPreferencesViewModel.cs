using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Editable copy of the Game Control preferences (LLPanelPreferenceGameControl, llpanelpreferencegamecontrol.cpp): the
    /// server-data toggle, Allow Roll, per-mode enable/speed/action mappings with per-axis Invert, and per-axis device
    /// dead zone and inversion. Written back only when Preferences is saved.
    /// </summary>
    public sealed class GameControlPreferencesViewModel : ObservableObject
    {
        /// <summary>Display names in <see cref="GamepadMode"/> order.</summary>
        public static readonly IReadOnlyList<string> ModeDisplayNames = ["Avatar", "Mouselook", "Flycam", "Mouse cursor", "Sitting"];

        private readonly GameControlModeEditor[] _modes;
        private bool _sendToServer;
        private bool _allowFlycamRoll;
        private bool _flycamCrosshair;
        private bool _flycamHideCursor;
        private int _selectedModeIndex;

        public GameControlPreferencesViewModel(GameControlSettings? settings)
        {
            settings ??= new GameControlSettings();
            _sendToServer = settings.SendToServer;
            _allowFlycamRoll = settings.AllowFlycamRoll;
            _flycamCrosshair = settings.FlycamCrosshair;
            _flycamHideCursor = settings.FlycamHideCursor;
            _modes = new GameControlModeEditor[GamepadBindings.ModeNames.Length];
            for (var mode = 0; mode < _modes.Length; mode++)
            {
                var stored = settings.Modes is { } modes && modes.TryGetValue(GamepadBindings.ModeNames[mode], out var value) ? value : null;
                _modes[mode] = new GameControlModeEditor((GamepadMode)mode, stored ?? GamepadBindings.CreateDefaultMode((GamepadMode)mode), _allowFlycamRoll);
            }

            for (var axis = 0; axis < GamepadBindings.AxisCount; axis++)
            {
                var zone = settings.AxisDeadZones is { } zones && axis < zones.Length ? zones[axis] : GamepadBindings.DefaultDeadZone;
                var inverted = settings.AxisInverted is { } flags && axis < flags.Length && flags[axis];
                DeviceAxes.Add(new GameControlDeviceAxis(GameControlAxisRow.InputDisplayNames[axis + 1], Math.Clamp(zone, 0, 16384), inverted));
            }

            RestoreModeDefaultsCommand = new RelayCommand(RestoreModeDefaults);
            RestoreDeviceDefaultsCommand = new RelayCommand(RestoreDeviceDefaults);
        }

        /// <summary>game_control_to_server: send GameControlData to scripts with PERMISSION_USE_GAME_CONTROLS.</summary>
        public bool SendToServer { get => _sendToServer; set => SetProperty(ref _sendToServer, value); }

        /// <summary>flycam_allow_roll: enables the flycam Roll and Unroll rows (isFlycamRollDisallowed).</summary>
        public bool AllowFlycamRoll
        {
            get => _allowFlycamRoll;
            set
            {
                if (SetProperty(ref _allowFlycamRoll, value))
                {
                    _modes[(int)GamepadMode.Flycam].SetRollAllowed(value);
                }
            }
        }

        /// <summary>flycam_crosshair: a centred crosshair while flying (flycam page only, like the official panel).</summary>
        public bool FlycamCrosshair { get => _flycamCrosshair; set => SetProperty(ref _flycamCrosshair, value); }

        /// <summary>flycam_hide_cursor: hide the pointer while flying.</summary>
        public bool FlycamHideCursor { get => _flycamHideCursor; set => SetProperty(ref _flycamHideCursor, value); }

        public bool IsFlycamSelected => _selectedModeIndex == (int)GamepadMode.Flycam;

        public IReadOnlyList<string> ModeOptions => ModeDisplayNames;

        public int SelectedModeIndex
        {
            get => _selectedModeIndex;
            set
            {
                if (SetProperty(ref _selectedModeIndex, Math.Clamp(value, 0, _modes.Length - 1)))
                {
                    OnPropertyChanged(nameof(SelectedMode));
                    OnPropertyChanged(nameof(IsFlycamSelected));
                }
            }
        }

        public GameControlModeEditor SelectedMode => _modes[_selectedModeIndex];

        public GameControlModeEditor Mode(GamepadMode mode) => _modes[(int)mode];

        public ObservableCollection<GameControlDeviceAxis> DeviceAxes { get; } = [];

        /// <summary>
        /// The data_output tab (populateDataOutputRows/Values, llpanelpreferencegamecontrol.cpp:1730-1890): canonical axes,
        /// canonical buttons, then the mode's semantic axes and buttons of the last GameControlData sent.
        /// </summary>
        public ObservableCollection<GameControlDataRow> DataOutput { get; } = [];

        private GameControlMode? _dataOutputMode;

        private string _dataOutputStatus = "Not connected.";

        public string DataOutputStatus { get => _dataOutputStatus; private set => SetProperty(ref _dataOutputStatus, value); }

        /// <summary>Refreshes the values in place; rows are rebuilt only when the mode (and so the semantic block) changes.</summary>
        public void RefreshDataOutput(GameControlSnapshot? snapshot)
        {
            if (snapshot is not { } state)
            {
                DataOutputStatus = "Not connected.";
                return;
            }

            if (_dataOutputMode != state.Mode)
            {
                BuildDataOutputRows(state.Mode);
            }

            DataOutputStatus = $"Mode {GamepadBindings.ModeNames[(int)GameControlStateBuilder.BindingMode(state.Mode)]}; "
                + $"{(state.RegionEnabled ? "region accepts game control" : "region does not accept game control")}; "
                + $"{(state.SendEnabled ? "sending" : "sending off")}; {state.Sent} sent.";
            var row = 0;
            for (var axis = 0; axis < GamepadBindings.AxisCount; axis++, row++)
            {
                DataOutput[row].Value = axis < state.Axes.Length ? state.Axes[axis].ToString(System.Globalization.CultureInfo.InvariantCulture) : "0";
            }

            row++;
            for (var button = 0; button < GamepadBindings.ButtonCount; button++, row++)
            {
                DataOutput[row].Value = ((state.Buttons >> button) & 1u) != 0 ? "1" : "0";
            }

            row++;
            var semanticAxes = GamepadBindings.SemanticAxisNames(GameControlStateBuilder.BindingMode(state.Mode)).Count;
            for (var slot = 0; slot < semanticAxes; slot++, row++)
            {
                DataOutput[row].Value = slot < state.ModeAxes.Length ? state.ModeAxes[slot].ToString(System.Globalization.CultureInfo.InvariantCulture) : "0";
            }

            row++;
            for (var slot = 0; row < DataOutput.Count; slot++, row++)
            {
                DataOutput[row].Value = ((state.ModeButtons >> slot) & 1u) != 0 ? "1" : "0";
            }
        }

        private void BuildDataOutputRows(GameControlMode mode)
        {
            _dataOutputMode = mode;
            DataOutput.Clear();
            for (var axis = 0; axis < GamepadBindings.AxisCount; axis++)
            {
                DataOutput.Add(new GameControlDataRow(axis.ToString(System.Globalization.CultureInfo.InvariantCulture), GamepadBindings.AxisInputNames[axis]));
            }

            DataOutput.Add(GameControlDataRow.Separator());
            for (var button = 0; button < GamepadBindings.ButtonCount; button++)
            {
                DataOutput.Add(new GameControlDataRow(button.ToString(System.Globalization.CultureInfo.InvariantCulture), GamepadBindings.ButtonInputNames[button]));
            }

            DataOutput.Add(GameControlDataRow.Separator());
            var bindingMode = GameControlStateBuilder.BindingMode(mode);
            var axes = GamepadBindings.SemanticAxisNames(bindingMode);
            for (var slot = 0; slot < axes.Count; slot++)
            {
                DataOutput.Add(new GameControlDataRow(slot.ToString(System.Globalization.CultureInfo.InvariantCulture), axes[slot]));
            }

            DataOutput.Add(GameControlDataRow.Separator());
            var buttons = GamepadBindings.SemanticButtonNames(bindingMode);
            for (var slot = 0; slot < buttons.Length; slot++)
            {
                DataOutput.Add(new GameControlDataRow(slot.ToString(System.Globalization.CultureInfo.InvariantCulture), buttons[slot]));
            }
        }

        public RelayCommand RestoreModeDefaultsCommand { get; }

        public RelayCommand RestoreDeviceDefaultsCommand { get; }

        /// <summary>restore_actions_defaults: the selected mode's official default mappings, enable flag and speed.</summary>
        public void RestoreModeDefaults()
        {
            var mode = (GamepadMode)_selectedModeIndex;
            _modes[_selectedModeIndex] = new GameControlModeEditor(mode, GamepadBindings.CreateDefaultMode(mode), _allowFlycamRoll);
            OnPropertyChanged(nameof(SelectedMode));
        }

        /// <summary>restore_device_options_defaults: dead zone 2048, no inversion.</summary>
        public void RestoreDeviceDefaults()
        {
            foreach (var axis in DeviceAxes)
            {
                axis.DeadZone = GamepadBindings.DefaultDeadZone;
                axis.Inverted = false;
            }
        }

        public GameControlSettings ToSettings()
        {
            var modes = new Dictionary<string, GameControlModeSettings>(StringComparer.Ordinal);
            for (var mode = 0; mode < _modes.Length; mode++)
            {
                modes[GamepadBindings.ModeNames[mode]] = _modes[mode].ToSettings();
            }

            var zones = new int[GamepadBindings.AxisCount];
            var inverted = new bool[GamepadBindings.AxisCount];
            for (var axis = 0; axis < zones.Length; axis++)
            {
                zones[axis] = (int)Math.Round(DeviceAxes[axis].DeadZone);
                inverted[axis] = DeviceAxes[axis].Inverted;
            }

            return new GameControlSettings
            {
                SendToServer = SendToServer,
                AllowFlycamRoll = AllowFlycamRoll,
                FlycamCrosshair = FlycamCrosshair,
                FlycamHideCursor = FlycamHideCursor,
                Modes = modes,
                AxisDeadZones = zones,
                AxisInverted = inverted,
            };
        }
    }

    /// <summary>One mode's editable settings: enable, speed factor and the axis and button action rows.</summary>
    public sealed class GameControlModeEditor : ObservableObject
    {
        private bool _enabled;
        private double _speedFactor;

        public GameControlModeEditor(GamepadMode mode, GameControlModeSettings settings, bool allowRoll)
        {
            Mode = mode;
            _enabled = settings.Enabled;
            _speedFactor = float.IsFinite(settings.SpeedFactor)
                ? Math.Clamp(settings.SpeedFactor, GamepadBindings.MinimumSpeedFactor, GamepadBindings.MaximumSpeedFactor)
                : 1.0;
            foreach (var action in GamepadBindings.AxisActions(mode))
            {
                var label = GamepadBindings.Label(action);
                var input = settings.Axes is { } axes && axes.TryGetValue(label, out var name) ? GamepadBindings.ParseAxisInput(name) : GamepadAxisInput.None;
                var invert = settings.InvertedAxes?.Contains(label) == true;
                Axes.Add(new GameControlAxisRow(this, action, (int)input + 1, invert, allowRoll || GamepadBindings.IsRollAction(action) == false));
            }

            foreach (var action in GamepadBindings.ButtonActions(mode))
            {
                var label = GamepadBindings.Label(action);
                var input = settings.Buttons is { } buttons && buttons.TryGetValue(label, out var name) ? GamepadBindings.ParseButtonInput(name) : -1;
                Buttons.Add(new GameControlButtonRow(this, action, input + 1, allowRoll || GamepadBindings.IsRollAction(action) == false));
            }

            // Seated keeps the avatar's movement defaults even though its selector lists only the non-movement actions.
            if (mode == GamepadMode.Captive && settings.Buttons is { } captive)
            {
                foreach (var (label, name) in captive)
                {
                    if (GamepadBindings.TryParseButtonAction(label, out var action) && ContainsAction(action) == false)
                    {
                        HiddenButtons[label] = name;
                    }
                }
            }
        }

        public GamepadMode Mode { get; }

        /// <summary>action_mode_enabled: whether the controller acts in this mode at all.</summary>
        public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }

        /// <summary>speed_factor (0.5-2); the official slider applies to avatar turn, mouselook turn/look and flycam.</summary>
        public double SpeedFactor { get => _speedFactor; set => SetProperty(ref _speedFactor, value); }

        public bool ShowSpeedFactor => Mode is GamepadMode.Avatar or GamepadMode.Mouselook or GamepadMode.Flycam;

        public ObservableCollection<GameControlAxisRow> Axes { get; } = [];

        public ObservableCollection<GameControlButtonRow> Buttons { get; } = [];

        /// <summary>Stored bindings the selector does not list (seated movement defaults), carried through unchanged.</summary>
        internal Dictionary<string, string> HiddenButtons { get; } = new(StringComparer.Ordinal);

        internal void SetRollAllowed(bool allowed)
        {
            foreach (var row in Axes)
            {
                if (GamepadBindings.IsRollAction(row.Action))
                {
                    row.IsAvailable = allowed;
                }
            }

            foreach (var row in Buttons)
            {
                if (GamepadBindings.IsRollAction(row.Action))
                {
                    row.IsAvailable = allowed;
                }
            }
        }

        /// <summary>One input drives one action per mode: picking an input clears the rows that already use it (and the trigger pair's halves).</summary>
        internal void ReleaseAxisInput(GameControlAxisRow owner, int inputIndex)
        {
            if (inputIndex <= 0)
            {
                return;
            }

            var input = (GamepadAxisInput)(inputIndex - 1);
            foreach (var row in Axes)
            {
                if (ReferenceEquals(row, owner) || row.InputIndex <= 0)
                {
                    continue;
                }

                var other = (GamepadAxisInput)(row.InputIndex - 1);
                if (other == input || TriggerOverlap(input, other))
                {
                    row.ClearInput();
                }
            }
        }

        internal void ReleaseButtonInput(GameControlButtonRow owner, int inputIndex)
        {
            if (inputIndex <= 0)
            {
                return;
            }

            foreach (var row in Buttons)
            {
                if (ReferenceEquals(row, owner) == false && row.InputIndex == inputIndex)
                {
                    row.ClearInput();
                }
            }

            var name = GamepadBindings.ButtonInputName(inputIndex - 1);
            foreach (var label in HiddenButtons.Where(pair => pair.Value == name).Select(pair => pair.Key).ToList())
            {
                HiddenButtons[label] = "BUTTON_NONE";
            }
        }

        public GameControlModeSettings ToSettings()
        {
            var axes = new Dictionary<string, string>(StringComparer.Ordinal);
            var inverted = new List<string>();
            foreach (var row in Axes)
            {
                axes[row.Label] = GamepadBindings.AxisInputName((GamepadAxisInput)(row.InputIndex - 1));
                if (row.Invert)
                {
                    inverted.Add(row.Label);
                }
            }

            var buttons = new Dictionary<string, string>(HiddenButtons, StringComparer.Ordinal);
            foreach (var row in Buttons)
            {
                buttons[row.Label] = GamepadBindings.ButtonInputName(row.InputIndex - 1);
            }

            return new GameControlModeSettings
            {
                Enabled = Enabled,
                SpeedFactor = (float)Math.Clamp(SpeedFactor, GamepadBindings.MinimumSpeedFactor, GamepadBindings.MaximumSpeedFactor),
                Axes = axes,
                Buttons = buttons,
                InvertedAxes = inverted,
            };
        }

        private bool ContainsAction(GamepadButtonAction action)
        {
            foreach (var row in Buttons)
            {
                if (row.Action == action)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TriggerOverlap(GamepadAxisInput a, GamepadAxisInput b) =>
            (a == GamepadAxisInput.Triggers && b is GamepadAxisInput.LeftTrigger or GamepadAxisInput.RightTrigger)
            || (b == GamepadAxisInput.Triggers && a is GamepadAxisInput.LeftTrigger or GamepadAxisInput.RightTrigger);
    }

    /// <summary>One analog action row: the bound axis (index 0 is none) and the per-mode Invert flag.</summary>
    public sealed class GameControlAxisRow : ObservableObject
    {
        public static readonly IReadOnlyList<string> InputDisplayNames =
            ["None", "Left stick X", "Left stick Y", "Right stick X", "Right stick Y", "Left trigger", "Right trigger", "Triggers (left -, right +)"];

        private readonly GameControlModeEditor _owner;
        private int _inputIndex;
        private bool _invert;
        private bool _isAvailable;

        internal GameControlAxisRow(GameControlModeEditor owner, GamepadAxisAction action, int inputIndex, bool invert, bool isAvailable)
        {
            _owner = owner;
            Action = action;
            Label = GamepadBindings.Label(action);
            _inputIndex = Math.Clamp(inputIndex, 0, InputDisplayNames.Count - 1);
            _invert = invert;
            _isAvailable = isAvailable;
        }

        public GamepadAxisAction Action { get; }

        public string Label { get; }

        public IReadOnlyList<string> InputOptions => InputDisplayNames;

        public int InputIndex
        {
            get => _inputIndex;
            set
            {
                if (SetProperty(ref _inputIndex, Math.Clamp(value, 0, InputDisplayNames.Count - 1)))
                {
                    _owner.ReleaseAxisInput(this, _inputIndex);
                }
            }
        }

        public bool Invert { get => _invert; set => SetProperty(ref _invert, value); }

        public bool IsAvailable { get => _isAvailable; set => SetProperty(ref _isAvailable, value); }

        public string AccessibleName => Label + " axis";

        internal void ClearInput() => SetProperty(ref _inputIndex, 0, nameof(InputIndex));
    }

    /// <summary>One button action row: the bound button (index 0 is none).</summary>
    public sealed class GameControlButtonRow : ObservableObject
    {
        public static readonly IReadOnlyList<string> InputDisplayNames =
        [
            "None", "A / South", "B / East", "X / West", "Y / North", "Back / Select", "Guide / Home", "Start",
            "Left stick click", "Right stick click", "Left shoulder", "Right shoulder", "D-pad up", "D-pad down", "D-pad left", "D-pad right",
        ];

        private readonly GameControlModeEditor _owner;
        private int _inputIndex;
        private bool _isAvailable;

        internal GameControlButtonRow(GameControlModeEditor owner, GamepadButtonAction action, int inputIndex, bool isAvailable)
        {
            _owner = owner;
            Action = action;
            Label = GamepadBindings.Label(action);
            _inputIndex = Math.Clamp(inputIndex, 0, InputDisplayNames.Count - 1);
            _isAvailable = isAvailable;
        }

        public GamepadButtonAction Action { get; }

        public string Label { get; }

        public IReadOnlyList<string> InputOptions => InputDisplayNames;

        public int InputIndex
        {
            get => _inputIndex;
            set
            {
                if (SetProperty(ref _inputIndex, Math.Clamp(value, 0, InputDisplayNames.Count - 1)))
                {
                    _owner.ReleaseButtonInput(this, _inputIndex);
                }
            }
        }

        public bool IsAvailable { get => _isAvailable; set => SetProperty(ref _isAvailable, value); }

        public string AccessibleName => Label + " button";

        internal void ClearInput() => SetProperty(ref _inputIndex, 0, nameof(InputIndex));
    }

    /// <summary>One Data Output row: per-block index, output name and the last sent value.</summary>
    public sealed class GameControlDataRow : ObservableObject
    {
        private string _value = string.Empty;

        public GameControlDataRow(string index, string name)
        {
            Index = index;
            Name = name;
        }

        public string Index { get; }

        public string Name { get; }

        public string Value { get => _value; set => SetProperty(ref _value, value); }

        public static GameControlDataRow Separator() => new(string.Empty, string.Empty);
    }

    /// <summary>Device Options for one canonical axis: dead zone (raw units) and inversion.</summary>
    public sealed class GameControlDeviceAxis : ObservableObject
    {
        private double _deadZone;
        private bool _inverted;

        public GameControlDeviceAxis(string label, double deadZone, bool inverted)
        {
            Label = label;
            _deadZone = deadZone;
            _inverted = inverted;
        }

        public string Label { get; }

        public double DeadZone { get => _deadZone; set => SetProperty(ref _deadZone, Math.Clamp(value, 0, 16384)); }

        public bool Inverted { get => _inverted; set => SetProperty(ref _inverted, value); }

        public string AccessibleName => Label + " dead zone";
    }
}
