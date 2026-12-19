namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A canonical controller axis an action can be bound to; <see cref="Triggers"/> is the official AXIS_TRIGGERS pair.</summary>
    public enum GamepadAxisInput : sbyte
    {
        None = -1,
        LeftX = 0,
        LeftY = 1,
        RightX = 2,
        RightY = 3,
        LeftTrigger = 4,
        RightTrigger = 5,
        Triggers = 6,
    }

    /// <summary>The analog actions of every mode (llgamecontrol.cpp avatarAxisBridge/flycamAxisBridge plus Zoom, Scroll and Mouse).</summary>
    public enum GamepadAxisAction : byte
    {
        None,
        Strafe,
        Advance,
        Turn,
        Look,
        Fly,
        Zoom,
        Scroll,
        MouseX,
        MouseY,
        Truck,
        Dolly,
        Pan,
        Tilt,
        Boom,
        Roll,
        FlycamZoom,
    }

    /// <summary>The button actions of every mode (avatar/mouse/misc/cursor/zoom/scroll and flycam bridges).</summary>
    public enum GamepadButtonAction : byte
    {
        None,
        Jump,
        Crouch,
        FlyUp,
        FlyDown,
        AdvanceForward,
        AdvanceBack,
        StrafeLeft,
        StrafeRight,
        TurnLeft,
        TurnRight,
        LookUp,
        LookDown,
        ToggleSit,
        ToggleSpeak,
        ToggleFlycam,
        ToggleMouselook,
        ToggleCursor,
        Escape,
        MouseLeft,
        MouseRight,
        CursorUp,
        CursorDown,
        CursorLeft,
        CursorRight,
        ZoomIn,
        ZoomOut,
        ScrollIn,
        ScrollOut,
        TruckLeft,
        TruckRight,
        DollyForward,
        DollyBack,
        PanLeft,
        PanRight,
        TiltUp,
        TiltDown,
        BoomUp,
        BoomDown,
        RollCcw,
        RollCw,
        FlycamZoomIn,
        FlycamZoomOut,
        Unroll,
        Orbit,
    }

    /// <summary>One canonical axis' binding: the action, whether it reads the negative trigger half, and the per-mode Invert flag.</summary>
    public readonly record struct GamepadAxisBinding(GamepadAxisAction Action, bool NegativeHalf, bool Invert);

    /// <summary>Persisted Game Control preferences (the official GameControl settings: SendToServer, ModeMappings, device options).</summary>
    public sealed class GameControlSettings
    {
        public bool SendToServer { get; set; } = true;

        /// <summary>FlycamAllowRoll: off by default, which disables every flycam roll action (isFlycamRollDisallowed).</summary>
        public bool AllowFlycamRoll { get; set; }

        /// <summary>flycam_crosshair (GC_SHOW_CROSSHAIR, default off): a centred crosshair while flying (llviewerwindow.cpp:2974-2983).</summary>
        public bool FlycamCrosshair { get; set; }

        /// <summary>flycam_hide_cursor (GC_HIDE_CURSOR, default on, llgamecontrol.cpp:3937-3944): hide the pointer while flying.</summary>
        public bool FlycamHideCursor { get; set; } = true;

        /// <summary>Per-mode settings keyed by the official mode names (Avatar, Mouselook, FlyCam, Captive, Cursor); missing modes use defaults.</summary>
        public Dictionary<string, GameControlModeSettings>? Modes { get; set; }

        /// <summary>Per canonical axis (LeftX..RightTrigger) dead zone in raw units; null uses DEFAULT_AXIS_DEAD_ZONE 2048.</summary>
        public int[]? AxisDeadZones { get; set; }

        /// <summary>Per canonical axis Device Options invert (AxisOptions multiplier -1).</summary>
        public bool[]? AxisInverted { get; set; }
    }

    /// <summary>One mode's mappings: official action labels to official input names (AXIS_LEFTX, BUTTON_SOUTH...).</summary>
    public sealed class GameControlModeSettings
    {
        public bool Enabled { get; set; } = true;

        public float SpeedFactor { get; set; } = 1f;

        public Dictionary<string, string>? Axes { get; set; }

        public Dictionary<string, string>? Buttons { get; set; }

        public List<string>? InvertedAxes { get; set; }
    }

    /// <summary>One mode's compiled lookup: canonical axis to binding and canonical button to action (rebuildActionLookup).</summary>
    public sealed class GamepadModeTable
    {
        internal readonly GamepadAxisBinding[] Axes = new GamepadAxisBinding[GamepadBindings.AxisCount];
        internal readonly GamepadButtonAction[] Buttons = new GamepadButtonAction[GamepadBindings.ButtonCount];

        /// <summary>Per canonical button: the ModeButtons bit its action reports (the action's default button in this mode).</summary>
        internal readonly uint[] SemanticBits = new uint[GamepadBindings.ButtonCount];

        /// <summary>Per button action: the first canonical button bound to it, for the keyboard's button presses.</summary>
        internal readonly uint[] ActionButtons = new uint[GamepadBindings.ButtonActionCount];

        public bool Enabled { get; internal set; } = true;

        /// <summary>The Slow..Fast slider, clamped to [0.5, 2] like LLFlycam::setSpeedFactor.</summary>
        public float SpeedFactor { get; internal set; } = 1f;

        public GamepadAxisBinding AxisBinding(int axis) => Axes[axis];

        public GamepadButtonAction ButtonAction(int button) => Buttons[button];
    }

    /// <summary>
    /// LLGameControl's mapping model (llgamecontrol.cpp:709-869 defaults, applyAxisMappings :2122-2169, rebuildActionLookup
    /// :2183-2249) compiled once per settings change into flat per-mode arrays the 60 Hz translator indexes directly.
    /// </summary>
    public sealed class GamepadBindings
    {
        public const int AxisCount = 6;
        public const int ButtonCount = 15;
        public const short DefaultDeadZone = 2048;
        public const float MinimumSpeedFactor = 0.5f;
        public const float MaximumSpeedFactor = 2f;
        internal const int ButtonActionCount = (int)GamepadButtonAction.Orbit + 1;

        /// <summary>Official mode names in <see cref="GamepadMode"/> order.</summary>
        public static readonly string[] ModeNames = ["Avatar", "Mouselook", "FlyCam", "Cursor", "Captive"];

        private static readonly (GamepadAxisAction Action, string Label)[] s_axisLabels =
        [
            (GamepadAxisAction.Strafe, "Strafe left/right"),
            (GamepadAxisAction.Advance, "Advance forward/back"),
            (GamepadAxisAction.Turn, "Turn left/right"),
            (GamepadAxisAction.Look, "Look up/down"),
            (GamepadAxisAction.Fly, "Fly up/down"),
            (GamepadAxisAction.Zoom, "Zoom +/-"),
            (GamepadAxisAction.Scroll, "Scroll +/-"),
            (GamepadAxisAction.MouseX, "Mouse left/right"),
            (GamepadAxisAction.MouseY, "Mouse up/down"),
            (GamepadAxisAction.Truck, "Truck left/right"),
            (GamepadAxisAction.Dolly, "Dolly forward/back"),
            (GamepadAxisAction.Pan, "Pan left/right"),
            (GamepadAxisAction.Tilt, "Tilt up/down"),
            (GamepadAxisAction.Boom, "Boom up/down"),
            (GamepadAxisAction.Roll, "Roll CCW/CW"),
            (GamepadAxisAction.FlycamZoom, "Zoom in/out"),
        ];

        private static readonly (GamepadButtonAction Action, string Label)[] s_buttonLabels =
        [
            (GamepadButtonAction.Jump, "Jump"),
            (GamepadButtonAction.Crouch, "Crouch"),
            (GamepadButtonAction.FlyUp, "Fly up"),
            (GamepadButtonAction.FlyDown, "Fly down"),
            (GamepadButtonAction.AdvanceForward, "Advance forward"),
            (GamepadButtonAction.AdvanceBack, "Advance back"),
            (GamepadButtonAction.StrafeLeft, "Strafe left"),
            (GamepadButtonAction.StrafeRight, "Strafe right"),
            (GamepadButtonAction.TurnLeft, "Turn left"),
            (GamepadButtonAction.TurnRight, "Turn right"),
            (GamepadButtonAction.LookUp, "Look up"),
            (GamepadButtonAction.LookDown, "Look down"),
            (GamepadButtonAction.ToggleSit, "Toggle sit"),
            (GamepadButtonAction.ToggleSpeak, "Toggle speak"),
            (GamepadButtonAction.ToggleFlycam, "Toggle flycam"),
            (GamepadButtonAction.ToggleMouselook, "Toggle mouselook"),
            (GamepadButtonAction.ToggleCursor, "Toggle mouse cursor"),
            (GamepadButtonAction.Escape, "ESC"),
            (GamepadButtonAction.MouseLeft, "Mouse click left"),
            (GamepadButtonAction.MouseRight, "Mouse click right"),
            (GamepadButtonAction.CursorUp, "Cursor up"),
            (GamepadButtonAction.CursorDown, "Cursor down"),
            (GamepadButtonAction.CursorLeft, "Cursor left"),
            (GamepadButtonAction.CursorRight, "Cursor right"),
            (GamepadButtonAction.ZoomIn, "Zoom +"),
            (GamepadButtonAction.ZoomOut, "Zoom -"),
            (GamepadButtonAction.ScrollIn, "Scroll +"),
            (GamepadButtonAction.ScrollOut, "Scroll -"),
            (GamepadButtonAction.TruckLeft, "Truck left"),
            (GamepadButtonAction.TruckRight, "Truck right"),
            (GamepadButtonAction.DollyForward, "Dolly forward"),
            (GamepadButtonAction.DollyBack, "Dolly back"),
            (GamepadButtonAction.PanLeft, "Pan left"),
            (GamepadButtonAction.PanRight, "Pan right"),
            (GamepadButtonAction.TiltUp, "Tilt up"),
            (GamepadButtonAction.TiltDown, "Tilt down"),
            (GamepadButtonAction.BoomUp, "Boom up"),
            (GamepadButtonAction.BoomDown, "Boom down"),
            (GamepadButtonAction.RollCcw, "Roll CCW"),
            (GamepadButtonAction.RollCw, "Roll CW"),
            (GamepadButtonAction.FlycamZoomIn, "Zoom in"),
            (GamepadButtonAction.FlycamZoomOut, "Zoom out"),
            (GamepadButtonAction.Unroll, "Unroll"),
            (GamepadButtonAction.Orbit, "Orbit"),
        ];

        /// <summary>Official input names: AXIS_* in <see cref="GamepadAxisInput"/> order, BUTTON_* in <see cref="GamepadButtons"/> bit order.</summary>
        public static readonly string[] AxisInputNames =
            ["AXIS_LEFTX", "AXIS_LEFTY", "AXIS_RIGHTX", "AXIS_RIGHTY", "AXIS_LEFT_TRIGGER", "AXIS_RIGHT_TRIGGER", "AXIS_TRIGGERS"];

        public static readonly string[] ButtonInputNames =
        [
            "BUTTON_SOUTH", "BUTTON_EAST", "BUTTON_WEST", "BUTTON_NORTH", "BUTTON_SELECT", "BUTTON_HOME", "BUTTON_START",
            "BUTTON_LEFT_STICK", "BUTTON_RIGHT_STICK", "BUTTON_LEFT_SHOULDER", "BUTTON_RIGHT_SHOULDER",
            "BUTTON_DPAD_UP", "BUTTON_DPAD_DOWN", "BUTTON_DPAD_LEFT", "BUTTON_DPAD_RIGHT",
        ];

        // The per-mode action lists of panel_preferences_game_control.xml (*_action_selector); Interact is unimplemented upstream.
        private static readonly GamepadAxisAction[] s_avatarAxisActions =
            [GamepadAxisAction.Strafe, GamepadAxisAction.Advance, GamepadAxisAction.Turn, GamepadAxisAction.Look, GamepadAxisAction.Fly, GamepadAxisAction.Zoom, GamepadAxisAction.Scroll];

        private static readonly GamepadAxisAction[] s_mouselookAxisActions =
            [GamepadAxisAction.Strafe, GamepadAxisAction.Advance, GamepadAxisAction.Turn, GamepadAxisAction.Look, GamepadAxisAction.Fly, GamepadAxisAction.Zoom];

        private static readonly GamepadAxisAction[] s_cursorAxisActions =
            [GamepadAxisAction.MouseX, GamepadAxisAction.MouseY, GamepadAxisAction.Turn, GamepadAxisAction.Look, GamepadAxisAction.Fly, GamepadAxisAction.Strafe, GamepadAxisAction.Advance];

        private static readonly GamepadAxisAction[] s_flycamAxisActions =
            [GamepadAxisAction.Truck, GamepadAxisAction.Dolly, GamepadAxisAction.Pan, GamepadAxisAction.Tilt, GamepadAxisAction.Boom, GamepadAxisAction.Roll, GamepadAxisAction.FlycamZoom];

        private static readonly GamepadButtonAction[] s_avatarButtonActions =
        [
            GamepadButtonAction.Jump, GamepadButtonAction.Crouch, GamepadButtonAction.ToggleSit, GamepadButtonAction.ToggleSpeak,
            GamepadButtonAction.ToggleMouselook, GamepadButtonAction.ToggleFlycam, GamepadButtonAction.ToggleCursor,
            GamepadButtonAction.AdvanceForward, GamepadButtonAction.AdvanceBack, GamepadButtonAction.StrafeLeft, GamepadButtonAction.StrafeRight,
            GamepadButtonAction.FlyUp, GamepadButtonAction.FlyDown, GamepadButtonAction.TurnLeft, GamepadButtonAction.TurnRight,
            GamepadButtonAction.ZoomIn, GamepadButtonAction.ZoomOut, GamepadButtonAction.ScrollIn, GamepadButtonAction.ScrollOut,
        ];

        private static readonly GamepadButtonAction[] s_mouselookButtonActions =
        [
            GamepadButtonAction.Jump, GamepadButtonAction.Crouch, GamepadButtonAction.ToggleSit, GamepadButtonAction.ToggleSpeak,
            GamepadButtonAction.ToggleMouselook, GamepadButtonAction.ToggleFlycam, GamepadButtonAction.ToggleCursor,
            GamepadButtonAction.MouseLeft, GamepadButtonAction.MouseRight,
            GamepadButtonAction.AdvanceForward, GamepadButtonAction.AdvanceBack, GamepadButtonAction.StrafeLeft, GamepadButtonAction.StrafeRight,
            GamepadButtonAction.FlyUp, GamepadButtonAction.FlyDown, GamepadButtonAction.TurnLeft, GamepadButtonAction.TurnRight,
            GamepadButtonAction.ZoomIn, GamepadButtonAction.ZoomOut, GamepadButtonAction.Escape,
        ];

        private static readonly GamepadButtonAction[] s_cursorButtonActions =
        [
            GamepadButtonAction.Jump, GamepadButtonAction.Crouch, GamepadButtonAction.ToggleSit, GamepadButtonAction.ToggleSpeak,
            GamepadButtonAction.ToggleMouselook, GamepadButtonAction.ToggleFlycam, GamepadButtonAction.ToggleCursor,
            GamepadButtonAction.MouseLeft, GamepadButtonAction.MouseRight,
            GamepadButtonAction.AdvanceForward, GamepadButtonAction.AdvanceBack, GamepadButtonAction.StrafeLeft, GamepadButtonAction.StrafeRight,
            GamepadButtonAction.FlyUp, GamepadButtonAction.FlyDown, GamepadButtonAction.TurnLeft, GamepadButtonAction.TurnRight,
            GamepadButtonAction.CursorUp, GamepadButtonAction.CursorDown, GamepadButtonAction.CursorLeft, GamepadButtonAction.CursorRight,
            GamepadButtonAction.Escape,
        ];

        private static readonly GamepadButtonAction[] s_flycamButtonActions =
        [
            GamepadButtonAction.FlycamZoomOut, GamepadButtonAction.PanRight, GamepadButtonAction.PanLeft, GamepadButtonAction.FlycamZoomIn,
            GamepadButtonAction.ToggleCursor, GamepadButtonAction.ToggleFlycam, GamepadButtonAction.Unroll,
            GamepadButtonAction.RollCcw, GamepadButtonAction.RollCw, GamepadButtonAction.Orbit,
            GamepadButtonAction.DollyForward, GamepadButtonAction.DollyBack, GamepadButtonAction.TruckLeft, GamepadButtonAction.TruckRight,
            GamepadButtonAction.BoomUp, GamepadButtonAction.BoomDown, GamepadButtonAction.Escape,
        ];

        // Seated (captive) defaults are the avatar set, but its selector offers only the non-movement actions.
        private static readonly GamepadButtonAction[] s_captiveButtonActions =
        [
            GamepadButtonAction.ToggleSit, GamepadButtonAction.ToggleSpeak, GamepadButtonAction.ToggleMouselook, GamepadButtonAction.ToggleFlycam,
            GamepadButtonAction.ToggleCursor, GamepadButtonAction.ZoomIn, GamepadButtonAction.ZoomOut,
        ];

        // Declared after the label and action tables: static fields initialize in textual order.
        public static readonly GamepadBindings Default = new(null);

        private readonly GamepadModeTable[] _tables = new GamepadModeTable[ModeNames.Length];
        private readonly short[] _deadZones = new short[AxisCount];
        private readonly bool[] _axisInverted = new bool[AxisCount];

        public GamepadBindings(GameControlSettings? settings)
        {
            SendToServer = settings?.SendToServer ?? true;
            AllowFlycamRoll = settings?.AllowFlycamRoll ?? false;
            FlycamCrosshair = settings?.FlycamCrosshair ?? false;
            FlycamHideCursor = settings?.FlycamHideCursor ?? true;
            for (var axis = 0; axis < AxisCount; axis++)
            {
                var zone = settings?.AxisDeadZones is { } zones && axis < zones.Length ? zones[axis] : DefaultDeadZone;
                _deadZones[axis] = (short)Math.Clamp(zone, 0, short.MaxValue);
                _axisInverted[axis] = settings?.AxisInverted is { } inverted && axis < inverted.Length && inverted[axis];
            }

            for (var mode = 0; mode < ModeNames.Length; mode++)
            {
                var modeSettings = settings?.Modes is { } modes && modes.TryGetValue(ModeNames[mode], out var stored) ? stored : null;
                _tables[mode] = Compile((GamepadMode)mode, modeSettings ?? CreateDefaultMode((GamepadMode)mode), AllowFlycamRoll);
            }

            CursorOverFlycam = CompileCursorOverFlycam(_tables[(int)GamepadMode.Flycam], _tables[(int)GamepadMode.Cursor]);
        }

        public bool SendToServer { get; }

        public bool AllowFlycamRoll { get; }

        public bool FlycamCrosshair { get; }

        public bool FlycamHideCursor { get; }

        /// <summary>Cursor mode over an engaged flycam: flycam's mappings with only cursor's mouse actions on top (:2202-2240).</summary>
        public GamepadModeTable CursorOverFlycam { get; }

        public GamepadModeTable Table(GamepadMode mode) => _tables[(int)mode];

        public short DeadZone(int axis) => _deadZones[axis];

        public bool AxisInverted(int axis) => _axisInverted[axis];

        /// <summary>AxisOptions::computeModifiedValue (llgamecontrol.cpp:1013-1021): invert, clamp, then the dead zone.</summary>
        public int Fix(int axis, short raw)
        {
            var value = _axisInverted[axis] ? Math.Clamp(-(int)raw, short.MinValue, short.MaxValue) : raw;
            return Math.Abs(value) < _deadZones[axis] ? 0 : value;
        }

        public static string Label(GamepadAxisAction action)
        {
            foreach (var (candidate, label) in s_axisLabels)
            {
                if (candidate == action)
                {
                    return label;
                }
            }

            return "None";
        }

        public static string Label(GamepadButtonAction action)
        {
            foreach (var (candidate, label) in s_buttonLabels)
            {
                if (candidate == action)
                {
                    return label;
                }
            }

            return "None";
        }

        public static bool TryParseAxisAction(string label, out GamepadAxisAction action)
        {
            foreach (var (candidate, name) in s_axisLabels)
            {
                if (string.Equals(name, label, StringComparison.Ordinal))
                {
                    action = candidate;
                    return true;
                }
            }

            action = GamepadAxisAction.None;
            return false;
        }

        public static bool TryParseButtonAction(string label, out GamepadButtonAction action)
        {
            foreach (var (candidate, name) in s_buttonLabels)
            {
                if (string.Equals(name, label, StringComparison.Ordinal))
                {
                    action = candidate;
                    return true;
                }
            }

            action = GamepadButtonAction.None;
            return false;
        }

        public static GamepadAxisInput ParseAxisInput(string? name)
        {
            var index = name is null ? -1 : Array.IndexOf(AxisInputNames, name);
            return index < 0 ? GamepadAxisInput.None : (GamepadAxisInput)index;
        }

        /// <summary>The canonical button index for an official BUTTON_* name, or -1 for BUTTON_NONE/unknown.</summary>
        public static int ParseButtonInput(string? name) => name is null ? -1 : Array.IndexOf(ButtonInputNames, name);

        public static string AxisInputName(GamepadAxisInput input) => input == GamepadAxisInput.None ? "AXIS_NONE" : AxisInputNames[(int)input];

        public static string ButtonInputName(int button) => button < 0 || button >= ButtonCount ? "BUTTON_NONE" : ButtonInputNames[button];

        /// <summary>The analog actions the preferences panel offers for <paramref name="mode"/>.</summary>
        public static IReadOnlyList<GamepadAxisAction> AxisActions(GamepadMode mode) => mode switch
        {
            GamepadMode.Mouselook => s_mouselookAxisActions,
            GamepadMode.Cursor => s_cursorAxisActions,
            GamepadMode.Flycam => s_flycamAxisActions,
            _ => s_avatarAxisActions,
        };

        /// <summary>The button actions the preferences panel offers for <paramref name="mode"/>.</summary>
        public static IReadOnlyList<GamepadButtonAction> ButtonActions(GamepadMode mode) => mode switch
        {
            GamepadMode.Mouselook => s_mouselookButtonActions,
            GamepadMode.Cursor => s_cursorButtonActions,
            GamepadMode.Flycam => s_flycamButtonActions,
            GamepadMode.Captive => s_captiveButtonActions,
            _ => s_avatarButtonActions,
        };

        /// <summary>isFlycamRollDisallowed (llpanelpreferencegamecontrol.cpp:1144-1148).</summary>
        public static bool IsRollAction(GamepadAxisAction action) => action == GamepadAxisAction.Roll;

        public static bool IsRollAction(GamepadButtonAction action) =>
            action is GamepadButtonAction.RollCcw or GamepadButtonAction.RollCw or GamepadButtonAction.Unroll;

        /// <summary>buildDefaultModeMappings (llgamecontrol.cpp:713-869) for one mode.</summary>
        public static GameControlModeSettings CreateDefaultMode(GamepadMode mode)
        {
            var axes = new Dictionary<string, string>(StringComparer.Ordinal);
            var buttons = new Dictionary<string, string>(StringComparer.Ordinal);
            var inverted = new List<string>();
            void Axis(GamepadAxisAction action, GamepadAxisInput input, bool invert = false)
            {
                axes[Label(action)] = AxisInputName(input);
                if (invert)
                {
                    inverted.Add(Label(action));
                }
            }

            void Button(GamepadButtonAction action, GamepadButtons button) =>
                buttons[Label(action)] = button == GamepadButtons.None ? "BUTTON_NONE" : ButtonInputName(System.Numerics.BitOperations.TrailingZeroCount((uint)button));

            if (mode == GamepadMode.Flycam)
            {
                Axis(GamepadAxisAction.Truck, GamepadAxisInput.LeftX, invert: true);
                Axis(GamepadAxisAction.Dolly, GamepadAxisInput.LeftY, invert: true);
                Axis(GamepadAxisAction.Pan, GamepadAxisInput.RightX, invert: true);
                Axis(GamepadAxisAction.Tilt, GamepadAxisInput.RightY);
                Axis(GamepadAxisAction.Boom, GamepadAxisInput.Triggers);
                Axis(GamepadAxisAction.Roll, GamepadAxisInput.None);
                Button(GamepadButtonAction.FlycamZoomOut, GamepadButtons.South);
                Button(GamepadButtonAction.FlycamZoomIn, GamepadButtons.North);
                Button(GamepadButtonAction.ToggleCursor, GamepadButtons.Select);
                Button(GamepadButtonAction.ToggleFlycam, GamepadButtons.RightStick);
                Button(GamepadButtonAction.Unroll, GamepadButtons.None);
                Button(GamepadButtonAction.RollCcw, GamepadButtons.None);
                Button(GamepadButtonAction.RollCw, GamepadButtons.None);
                Button(GamepadButtonAction.Orbit, GamepadButtons.RightShoulder);
                Button(GamepadButtonAction.Escape, GamepadButtons.None);
            }
            else
            {
                if (mode == GamepadMode.Cursor)
                {
                    Axis(GamepadAxisAction.MouseX, GamepadAxisInput.LeftX);
                    Axis(GamepadAxisAction.MouseY, GamepadAxisInput.LeftY);
                    // Kept for a user who re-binds Strafe/Advance onto an axis (llgamecontrol.cpp:813-819).
                    inverted.Add(Label(GamepadAxisAction.Strafe));
                    inverted.Add(Label(GamepadAxisAction.Advance));
                }
                else
                {
                    Axis(GamepadAxisAction.Strafe, GamepadAxisInput.LeftX, invert: true);
                    Axis(GamepadAxisAction.Advance, GamepadAxisInput.LeftY, invert: true);
                }

                Axis(GamepadAxisAction.Turn, GamepadAxisInput.RightX, invert: true);
                Axis(GamepadAxisAction.Look, GamepadAxisInput.RightY);
                Axis(GamepadAxisAction.Fly, GamepadAxisInput.Triggers);
                if (mode != GamepadMode.Cursor)
                {
                    Axis(GamepadAxisAction.Zoom, GamepadAxisInput.None);
                }

                if (mode is GamepadMode.Avatar or GamepadMode.Captive)
                {
                    Axis(GamepadAxisAction.Scroll, GamepadAxisInput.None);
                }

                Button(GamepadButtonAction.Jump, GamepadButtons.South);
                Button(GamepadButtonAction.Crouch, GamepadButtons.East);
                Button(GamepadButtonAction.ToggleSit, GamepadButtons.West);
                Button(GamepadButtonAction.ToggleCursor, GamepadButtons.Select);
                Button(GamepadButtonAction.ToggleSpeak, GamepadButtons.Home);
                Button(GamepadButtonAction.ToggleMouselook, GamepadButtons.Start);
                Button(GamepadButtonAction.ToggleFlycam, GamepadButtons.RightStick);
                Button(GamepadButtonAction.AdvanceForward, GamepadButtons.DpadUp);
                Button(GamepadButtonAction.AdvanceBack, GamepadButtons.DpadDown);
                Button(GamepadButtonAction.StrafeLeft, GamepadButtons.DpadLeft);
                Button(GamepadButtonAction.StrafeRight, GamepadButtons.DpadRight);
                if (mode is GamepadMode.Mouselook or GamepadMode.Cursor)
                {
                    Button(GamepadButtonAction.MouseLeft, GamepadButtons.LeftShoulder);
                    Button(GamepadButtonAction.MouseRight, GamepadButtons.RightShoulder);
                    Button(GamepadButtonAction.Escape, GamepadButtons.None);
                }
                else
                {
                    Button(GamepadButtonAction.ScrollIn, GamepadButtons.None);
                    Button(GamepadButtonAction.ScrollOut, GamepadButtons.None);
                }
            }

            return new GameControlModeSettings { Axes = axes, Buttons = buttons, InvertedAxes = inverted };
        }

        /// <summary>LLGameControl::semanticAxisName: the ModeAxes slot names of a mode.</summary>
        public static IReadOnlyList<string> SemanticAxisNames(GamepadMode mode) => mode switch
        {
            GamepadMode.Cursor => s_cursorSemanticAxes,
            GamepadMode.Flycam => s_flycamSemanticAxes,
            _ => s_avatarSemanticAxes,
        };

        /// <summary>
        /// LLGameControl::semanticButtonName/numSemanticButtonsForMode: one entry per ModeButtons slot up to the highest
        /// default-bound one, named by the action whose default button is that slot (MODE_BUTTON_n when none is).
        /// </summary>
        public static string[] SemanticButtonNames(GamepadMode mode)
        {
            var defaults = CreateDefaultMode(mode).Buttons!;
            var count = 0;
            foreach (var input in defaults.Values)
            {
                count = Math.Max(count, ParseButtonInput(input) + 1);
            }

            var names = new string[count];
            for (var slot = 0; slot < count; slot++)
            {
                names[slot] = $"MODE_BUTTON_{slot}";
            }

            foreach (var (label, input) in defaults)
            {
                if (ParseButtonInput(input) is var slot and >= 0)
                {
                    names[slot] = label;
                }
            }

            return names;
        }

        private static readonly string[] s_avatarSemanticAxes = ["AXIS_STRAFE", "AXIS_ADVANCE", "AXIS_TURN", "AXIS_LOOK", "AXIS_RISE"];
        private static readonly string[] s_cursorSemanticAxes = ["CURSOR_DX", "CURSOR_DY", "CURSOR_PX", "CURSOR_PY", "CURSOR_NX", "CURSOR_NY"];
        private static readonly string[] s_flycamSemanticAxes =
            ["FLYCAM_AXIS_TRUCK", "FLYCAM_AXIS_DOLLY", "FLYCAM_AXIS_PAN", "FLYCAM_AXIS_TILT", "FLYCAM_AXIS_BOOM", "FLYCAM_AXIS_ROLL", "FLYCAM_AXIS_ZOOM"];

        /// <summary>Default settings for every mode, for the preferences page and Restore defaults.</summary>
        public static GameControlSettings CreateDefaultSettings()
        {
            var modes = new Dictionary<string, GameControlModeSettings>(StringComparer.Ordinal);
            for (var mode = 0; mode < ModeNames.Length; mode++)
            {
                modes[ModeNames[mode]] = CreateDefaultMode((GamepadMode)mode);
            }

            return new GameControlSettings { Modes = modes };
        }

        private static GamepadModeTable Compile(GamepadMode mode, GameControlModeSettings settings, bool allowRoll)
        {
            var table = new GamepadModeTable
            {
                Enabled = settings.Enabled,
                SpeedFactor = float.IsFinite(settings.SpeedFactor) ? Math.Clamp(settings.SpeedFactor, MinimumSpeedFactor, MaximumSpeedFactor) : 1f,
            };
            var allowedAxes = AxisActions(mode);
            var allowedButtons = mode == GamepadMode.Captive ? s_avatarButtonActions : ButtonActions(mode);
            if (settings.Axes is { } axes)
            {
                foreach (var (label, inputName) in axes)
                {
                    // Unknown or foreign labels bind nothing (applyAxisMappings' stale-key sanitizing keeps defaults otherwise).
                    if (TryParseAxisAction(label, out var action) == false || Contains(allowedAxes, action) == false
                        || (allowRoll == false && IsRollAction(action)))
                    {
                        continue;
                    }

                    var invert = settings.InvertedAxes?.Contains(label) == true;
                    var input = ParseAxisInput(inputName);
                    if (input == GamepadAxisInput.Triggers)
                    {
                        // The trigger pair is one bidirectional axis: left the negative side, right the positive side.
                        table.Axes[(int)GamepadAxisInput.LeftTrigger] = new GamepadAxisBinding(action, NegativeHalf: true, invert);
                        table.Axes[(int)GamepadAxisInput.RightTrigger] = new GamepadAxisBinding(action, NegativeHalf: false, invert);
                    }
                    else if (input != GamepadAxisInput.None)
                    {
                        table.Axes[(int)input] = new GamepadAxisBinding(action, NegativeHalf: false, invert);
                    }
                }
            }

            if (settings.Buttons is { } buttons)
            {
                foreach (var (label, inputName) in buttons)
                {
                    var button = ParseButtonInput(inputName);
                    if (button < 0 || TryParseButtonAction(label, out var action) == false || Contains(allowedButtons, action) == false
                        || (allowRoll == false && IsRollAction(action)))
                    {
                        continue;
                    }

                    table.Buttons[button] = action;
                }
            }

            FillDerived(table, mode);
            return table;
        }

        private static GamepadModeTable CompileCursorOverFlycam(GamepadModeTable flycam, GamepadModeTable cursor)
        {
            var table = new GamepadModeTable { Enabled = cursor.Enabled, SpeedFactor = flycam.SpeedFactor };
            if (flycam.Enabled)
            {
                Array.Copy(flycam.Axes, table.Axes, AxisCount);
                Array.Copy(flycam.Buttons, table.Buttons, ButtonCount);
            }

            for (var axis = 0; axis < AxisCount; axis++)
            {
                if (cursor.Axes[axis].Action is GamepadAxisAction.MouseX or GamepadAxisAction.MouseY)
                {
                    table.Axes[axis] = cursor.Axes[axis];
                }
            }

            for (var button = 0; button < ButtonCount; button++)
            {
                if (cursor.Buttons[button] is GamepadButtonAction.MouseLeft or GamepadButtonAction.MouseRight
                    or GamepadButtonAction.CursorUp or GamepadButtonAction.CursorDown or GamepadButtonAction.CursorLeft or GamepadButtonAction.CursorRight)
                {
                    table.Buttons[button] = cursor.Buttons[button];
                }
            }

            FillDerived(table, GamepadMode.Cursor);
            return table;
        }

        /// <summary>
        /// The keyboard's button presses (the first button bound to each action) and the ModeButtons slots: each action
        /// reports the bit of its default button in this mode (getDefaultButtonSemanticSlots), so default mappings report
        /// the pressed button's own bit.
        /// </summary>
        private static void FillDerived(GamepadModeTable table, GamepadMode mode)
        {
            var defaults = CreateDefaultMode(mode).Buttons!;
            for (var button = ButtonCount - 1; button >= 0; button--)
            {
                var action = table.Buttons[button];
                if (action == GamepadButtonAction.None)
                {
                    continue;
                }

                table.ActionButtons[(int)action] = 1u << button;
                var slot = defaults.TryGetValue(Label(action), out var defaultInput) ? ParseButtonInput(defaultInput) : -1;
                table.SemanticBits[button] = slot < 0 ? 0u : 1u << slot;
            }
        }

        private static bool Contains<T>(IReadOnlyList<T> list, T value) where T : struct, Enum
        {
            for (var index = 0; index < list.Count; index++)
            {
                if (EqualityComparer<T>.Default.Equals(list[index], value))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
