using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// One controller sample in SDL's canonical gamepad layout, the form LLGameControl works from (llgamecontrol.cpp):
    /// sticks in [-32768, 32767] with +Y down, triggers in [0, 32767].
    /// </summary>
    public readonly record struct GamepadSample(
        short LeftX,
        short LeftY,
        short RightX,
        short RightY,
        short LeftTrigger,
        short RightTrigger,
        GamepadButtons Buttons);

    [Flags]
    public enum GamepadButtons : uint
    {
        None = 0,
        South = 1 << 0,
        East = 1 << 1,
        West = 1 << 2,
        North = 1 << 3,
        Select = 1 << 4,
        Home = 1 << 5,
        Start = 1 << 6,
        LeftStick = 1 << 7,
        RightStick = 1 << 8,
        LeftShoulder = 1 << 9,
        RightShoulder = 1 << 10,
        DpadUp = 1 << 11,
        DpadDown = 1 << 12,
        DpadLeft = 1 << 13,
        DpadRight = 1 << 14,
    }

    /// <summary>One-shot commands (LLGameControl AVATAR_ACTION_* / FLYCAM_ACTION_* misc bits), fired on the press edge.</summary>
    [Flags]
    public enum GamepadCommands
    {
        None = 0,
        ToggleSit = 1 << 0,
        ToggleMouselook = 1 << 1,
        ToggleFlycam = 1 << 2,
        ToggleCursor = 1 << 3,
        ToggleSpeak = 1 << 4,
        Escape = 1 << 5,
        Unroll = 1 << 6,
    }

    /// <summary>Simulated mouse buttons (LLGameControl AVATAR_MOUSE_BUTTON_*), level-triggered.</summary>
    [Flags]
    public enum GamepadMouseButtons
    {
        None = 0,
        Left = 1 << 0,
        Right = 1 << 1,
    }

    /// <summary>LLGameControl::AgentControlMode; values index <see cref="GamepadBindings.ModeNames"/>.</summary>
    public enum GamepadMode
    {
        Avatar,
        Mouselook,
        Flycam,
        Cursor,
        Captive,
    }

    /// <summary>The translated actions for one frame (LLGameControl::AgentActions plus the flycam channels).</summary>
    public readonly record struct GamepadActions(
        MovementControls Controls,
        bool Running,
        float YawAmplitude,
        float PitchAmplitude,
        GamepadCommands Commands,
        GamepadMouseButtons MouseButtons,
        float CursorX,
        float CursorY,
        WorldFlycamAxes Flycam)
    {
        /// <summary>mZoomAmplitude ("Zoom +/-"): positive narrows the field of view.</summary>
        public float Zoom { get; init; }

        /// <summary>mScrollAmplitude ("Scroll +/-"): positive moves the camera toward the avatar.</summary>
        public float Scroll { get; init; }
    }

    /// <summary>
    /// LLGameControllerManager::computeAgentActions (llgamecontrol.cpp:2251-2516) and getFlycamInputs (:2953-3050) over the
    /// compiled <see cref="GamepadBindings"/> of the current mode. Each canonical axis reads its Device Options value (dead
    /// zone 2048, optional invert), takes its binding's half and per-mode Invert, then:
    /// <list type="bullet">
    /// <item>avatar actions past 1/8 deflection (AXIS_THRESHOLD) assert their control; Turn/Look carry the strongest
    /// deflection as the turn rate; Strafe/Advance drive the analog run hysteresis (engage above 90 %, release below 70 %);
    /// Zoom, Scroll and the cursor axes keep the strongest value.</item>
    /// <item>flycam actions add into their channel; buttons add full deflection; Orbit is level-triggered.</item>
    /// <item>movement and mouse buttons are level-triggered; toggles, ESC and Unroll fire on the press edge.</item>
    /// </list>
    /// A disabled mode produces nothing (willControlAvatar/willControlFlycam).
    /// </summary>
    public sealed class GamepadTranslator
    {
        public const int AxisThreshold = 32768 / 8;
        public const int DeadZone = GamepadBindings.DefaultDeadZone;
        private const int Full = 32767;
        private const float RunEngageFraction = 0.9f;
        private const float RunReleaseFraction = 0.7f;

        private GamepadButtons _previousButtons;
        private bool _running;

        public GamepadTranslator(GamepadBindings? bindings = null)
        {
            Bindings = bindings ?? GamepadBindings.Default;
        }

        public GamepadBindings Bindings { get; set; }

        public void Reset()
        {
            _previousButtons = GamepadButtons.None;
            _running = false;
        }

        public GamepadActions Translate(in GamepadSample sample) => Translate(sample, GamepadMode.Avatar);

        /// <summary>Translates one sample; <paramref name="flycamEngaged"/> in cursor mode merges the flycam mappings underneath.</summary>
        public GamepadActions Translate(in GamepadSample sample, GamepadMode mode, bool flycamEngaged = false)
        {
            var bindings = Bindings;
            var table = mode == GamepadMode.Cursor && flycamEngaged ? bindings.CursorOverFlycam : bindings.Table(mode);
            var buttons = sample.Buttons;
            var pressed = buttons & ~_previousButtons;
            _previousButtons = buttons;
            if (table.Enabled == false)
            {
                _running = false;
                return default;
            }

            Span<int> axes = stackalloc int[GamepadBindings.AxisCount];
            ReadAxes(bindings, sample, axes);
            var controls = MovementControls.None;
            var commands = GamepadCommands.None;
            var mouse = GamepadMouseButtons.None;
            int movement = 0, yaw = 0, pitch = 0, mouseX = 0, mouseY = 0, zoom = 0, scroll = 0;
            Span<float> flycam = stackalloc float[7];
            for (var axis = 0; axis < GamepadBindings.AxisCount; axis++)
            {
                var binding = table.Axes[axis];
                if (binding.Action == GamepadAxisAction.None)
                {
                    continue;
                }

                var value = binding.NegativeHalf ? -axes[axis] : axes[axis];
                if (binding.Invert)
                {
                    value = -value;
                }

                switch (binding.Action)
                {
                    case GamepadAxisAction.Strafe:
                        controls |= Axis(value, MovementControls.StrafeLeft, MovementControls.StrafeRight);
                        movement = Math.Max(movement, Math.Abs(value));
                        break;
                    case GamepadAxisAction.Advance:
                        controls |= Axis(value, MovementControls.Forward, MovementControls.Backward);
                        movement = Math.Max(movement, Math.Abs(value));
                        break;
                    case GamepadAxisAction.Turn:
                        controls |= Axis(value, MovementControls.TurnLeft, MovementControls.TurnRight);
                        yaw = Strongest(yaw, value);
                        break;
                    case GamepadAxisAction.Look:
                        controls |= Axis(value, MovementControls.LookUp, MovementControls.LookDown);
                        pitch = Strongest(pitch, value);
                        break;
                    case GamepadAxisAction.Fly:
                        controls |= Axis(value, MovementControls.Up, MovementControls.Down);
                        break;
                    case GamepadAxisAction.Zoom:
                        zoom = Strongest(zoom, value);
                        break;
                    case GamepadAxisAction.Scroll:
                        scroll = Strongest(scroll, value);
                        break;
                    case GamepadAxisAction.MouseX:
                        mouseX = Strongest(mouseX, value);
                        break;
                    case GamepadAxisAction.MouseY:
                        mouseY = Strongest(mouseY, value);
                        break;
                    default:
                        flycam[FlycamChannel(binding.Action)] += value / (float)Full;
                        break;
                }
            }

            var orbit = false;
            for (var button = 0; button < GamepadBindings.ButtonCount; button++)
            {
                var mask = (GamepadButtons)(1u << button);
                if ((buttons & mask) == 0)
                {
                    continue;
                }

                var edge = (pressed & mask) != 0;
                switch (table.Buttons[button])
                {
                    case GamepadButtonAction.None:
                        break;
                    case GamepadButtonAction.Jump:
                    case GamepadButtonAction.FlyUp:
                        controls |= MovementControls.Up;
                        break;
                    case GamepadButtonAction.Crouch:
                    case GamepadButtonAction.FlyDown:
                        controls |= MovementControls.Down;
                        break;
                    case GamepadButtonAction.AdvanceForward:
                        controls |= MovementControls.Forward;
                        break;
                    case GamepadButtonAction.AdvanceBack:
                        controls |= MovementControls.Backward;
                        break;
                    case GamepadButtonAction.StrafeLeft:
                        controls |= MovementControls.StrafeLeft;
                        break;
                    case GamepadButtonAction.StrafeRight:
                        controls |= MovementControls.StrafeRight;
                        break;
                    case GamepadButtonAction.TurnLeft:
                        controls |= MovementControls.TurnLeft;
                        yaw = Strongest(yaw, Full);
                        break;
                    case GamepadButtonAction.TurnRight:
                        controls |= MovementControls.TurnRight;
                        yaw = Strongest(yaw, -Full);
                        break;
                    case GamepadButtonAction.LookUp:
                        controls |= MovementControls.LookUp;
                        pitch = Strongest(pitch, Full);
                        break;
                    case GamepadButtonAction.LookDown:
                        controls |= MovementControls.LookDown;
                        pitch = Strongest(pitch, -Full);
                        break;
                    case GamepadButtonAction.ToggleSit when edge:
                        commands |= GamepadCommands.ToggleSit;
                        break;
                    case GamepadButtonAction.ToggleSpeak when edge:
                        commands |= GamepadCommands.ToggleSpeak;
                        break;
                    case GamepadButtonAction.ToggleFlycam when edge:
                        commands |= GamepadCommands.ToggleFlycam;
                        break;
                    case GamepadButtonAction.ToggleMouselook when edge:
                        commands |= GamepadCommands.ToggleMouselook;
                        break;
                    case GamepadButtonAction.ToggleCursor when edge:
                        commands |= GamepadCommands.ToggleCursor;
                        break;
                    case GamepadButtonAction.Escape when edge:
                        commands |= GamepadCommands.Escape;
                        break;
                    case GamepadButtonAction.Unroll when edge:
                        commands |= GamepadCommands.Unroll;
                        break;
                    case GamepadButtonAction.MouseLeft:
                        mouse |= GamepadMouseButtons.Left;
                        break;
                    case GamepadButtonAction.MouseRight:
                        mouse |= GamepadMouseButtons.Right;
                        break;
                    // Screen frame, +Y down. Upstream's "Cursor up" carries +1 (mouseCursorButtonBridge), which moves the
                    // pointer down once LLAgent subtracts it; these follow the labels instead.
                    case GamepadButtonAction.CursorUp:
                        mouseY = Strongest(mouseY, -Full);
                        break;
                    case GamepadButtonAction.CursorDown:
                        mouseY = Strongest(mouseY, Full);
                        break;
                    case GamepadButtonAction.CursorLeft:
                        mouseX = Strongest(mouseX, -Full);
                        break;
                    case GamepadButtonAction.CursorRight:
                        mouseX = Strongest(mouseX, Full);
                        break;
                    case GamepadButtonAction.ZoomIn:
                        zoom = Strongest(zoom, Full);
                        break;
                    case GamepadButtonAction.ZoomOut:
                        zoom = Strongest(zoom, -Full);
                        break;
                    case GamepadButtonAction.ScrollIn:
                        scroll = Strongest(scroll, Full);
                        break;
                    case GamepadButtonAction.ScrollOut:
                        scroll = Strongest(scroll, -Full);
                        break;
                    case GamepadButtonAction.Orbit:
                        orbit = true;
                        break;
                    case var action when FlycamButton(action, out var channel, out var polarity):
                        flycam[channel] += polarity;
                        break;
                }
            }

            var fraction = movement / (float)Full;
            if (fraction > RunEngageFraction)
            {
                _running = true;
            }
            else if (fraction < RunReleaseFraction)
            {
                _running = false;
            }

            return new GamepadActions(
                controls,
                _running,
                Math.Clamp(yaw / (float)Full, -1f, 1f),
                Math.Clamp(pitch / (float)Full, -1f, 1f),
                commands,
                mouse,
                Math.Clamp(mouseX / (float)Full, -1f, 1f),
                Math.Clamp(mouseY / (float)Full, -1f, 1f),
                new WorldFlycamAxes(
                    Dolly: Unit(flycam[1]),
                    Truck: Unit(flycam[0]),
                    Boom: Unit(flycam[4]),
                    Pan: Unit(flycam[2]),
                    Tilt: Unit(flycam[3]),
                    Zoom: Unit(flycam[6]))
                {
                    Orbit = orbit,
                    Roll = Unit(flycam[5]),
                })
            {
                Zoom = Math.Clamp(zoom / (float)Full, -1f, 1f),
                Scroll = Math.Clamp(scroll / (float)Full, -1f, 1f),
            };
        }

        /// <summary>Default-binding flycam channels: flycam mode, or (<paramref name="leftStick"/> false) cursor over flycam.</summary>
        public static WorldFlycamAxes FlycamAxes(in GamepadSample sample, bool leftStick) =>
            new GamepadTranslator().Translate(sample, leftStick ? GamepadMode.Flycam : GamepadMode.Cursor, flycamEngaged: true).Flycam;

        /// <summary>Each canonical axis after the Device Options (dead zone, invert).</summary>
        internal static void ReadAxes(GamepadBindings bindings, in GamepadSample sample, Span<int> axes)
        {
            axes[0] = bindings.Fix(0, sample.LeftX);
            axes[1] = bindings.Fix(1, sample.LeftY);
            axes[2] = bindings.Fix(2, sample.RightX);
            axes[3] = bindings.Fix(3, sample.RightY);
            axes[4] = bindings.Fix(4, sample.LeftTrigger);
            axes[5] = bindings.Fix(5, sample.RightTrigger);
        }

        /// <summary>LLGameControl::FlycamChannel order: truck, dolly, pan, tilt, boom, roll, zoom.</summary>
        internal static int FlycamChannel(GamepadAxisAction action) => action switch
        {
            GamepadAxisAction.Truck => 0,
            GamepadAxisAction.Dolly => 1,
            GamepadAxisAction.Pan => 2,
            GamepadAxisAction.Tilt => 3,
            GamepadAxisAction.Boom => 4,
            GamepadAxisAction.Roll => 5,
            _ => 6,
        };

        /// <summary>flycamButtonBridge (llgamecontrol.cpp:2556-2577).</summary>
        internal static bool FlycamButton(GamepadButtonAction action, out int channel, out float polarity)
        {
            (channel, polarity) = action switch
            {
                GamepadButtonAction.TruckLeft => (0, 1f),
                GamepadButtonAction.TruckRight => (0, -1f),
                GamepadButtonAction.DollyForward => (1, 1f),
                GamepadButtonAction.DollyBack => (1, -1f),
                GamepadButtonAction.PanLeft => (2, 1f),
                GamepadButtonAction.PanRight => (2, -1f),
                GamepadButtonAction.TiltUp => (3, 1f),
                GamepadButtonAction.TiltDown => (3, -1f),
                GamepadButtonAction.BoomUp => (4, 1f),
                GamepadButtonAction.BoomDown => (4, -1f),
                GamepadButtonAction.RollCcw => (5, -1f),
                GamepadButtonAction.RollCw => (5, 1f),
                GamepadButtonAction.FlycamZoomIn => (6, 1f),
                GamepadButtonAction.FlycamZoomOut => (6, -1f),
                _ => (-1, 0f),
            };
            return channel >= 0;
        }

        internal static int Strongest(int a, int b) => Math.Abs(b) > Math.Abs(a) ? b : a;

        private static float Unit(float value) => Math.Clamp(value, -1f, 1f);

        private static MovementControls Axis(int value, MovementControls positive, MovementControls negative) =>
            value > AxisThreshold ? positive : value < -AxisThreshold ? negative : MovementControls.None;
    }

    /// <summary>Cursor-mode inputs for GameControlData: the pointer inside the window (DIPs, top-left origin) and real mouse buttons.</summary>
    public readonly record struct GameControlCursor(int X, int Y, int Width, int Height, bool LeftDown, bool RightDown);

    /// <summary>
    /// Builds the GameControlData state LLGameControl sends (computeSemanticState, llgamecontrol.cpp:2683-2951) from the
    /// current mode's compiled bindings.
    /// <list type="bullet">
    /// <item>Canonical axes: the controller's Device-Options axes plus the keyboard's AGENT_CONTROL bits as half (walk) or
    /// full (run) deflection on LEFTX/LEFTY/RIGHTX/RIGHTY/LEFT_TRIGGER, summed and clamped (setExternalInput :3054-3104,
    /// accumulateFinalState :1802-1835). Canonical buttons add the keyboard's presses of the buttons bound to Jump, Crouch
    /// and the four move actions (none in flycam).</item>
    /// <item>Semantic axes: the strongest bound controller input per slot, then the keyboard summed on top.
    /// Avatar/mouselook/captive slots are strafe, advance, turn, look, rise; cursor carries pointer motion and position;
    /// flycam carries truck, dolly, pan, tilt, boom, roll and zoom.</item>
    /// <item>Semantic buttons: each pressed bound button reports its action's default button bit in the mode; cursor mode
    /// adds the real mouse buttons as the click slots.</item>
    /// </list>
    /// </summary>
    public static class GameControlStateBuilder
    {
        private const int Full = 32767;

        /// <summary>LLAgent::updateGameControlMode (llagent.cpp:5046-5068): cursor, flycam, mouselook, sitting, avatar.</summary>
        public static GameControlMode Mode(bool cursor, bool flycam, bool mouselook, bool sitting) =>
            cursor ? GameControlMode.Cursor
            : flycam ? GameControlMode.Flycam
            : mouselook ? GameControlMode.Mouselook
            : sitting ? GameControlMode.Captive
            : GameControlMode.Avatar;

        /// <summary>The binding table index for a wire mode.</summary>
        public static GamepadMode BindingMode(GameControlMode mode) => mode switch
        {
            GameControlMode.Mouselook => GamepadMode.Mouselook,
            GameControlMode.Flycam => GamepadMode.Flycam,
            GameControlMode.Captive => GamepadMode.Captive,
            GameControlMode.Cursor => GamepadMode.Cursor,
            _ => GamepadMode.Avatar,
        };

        public static void Build(
            in GamepadSample pad,
            GameControlMode mode,
            MovementControls keyboard,
            bool running,
            in GameControlCursor cursor,
            Span<short> axes,
            out uint buttons,
            Span<short> modeAxes,
            out uint modeButtons,
            GamepadBindings? bindings = null)
        {
            bindings ??= GamepadBindings.Default;
            var table = bindings.Table(BindingMode(mode));
            axes.Clear();
            modeAxes.Clear();
            Span<int> raw = stackalloc int[GamepadBindings.AxisCount];
            GamepadTranslator.ReadAxes(bindings, pad, raw);
            var magnitude = running ? Full : Full / 2;
            var keyStrafe = Key(keyboard, MovementControls.StrafeLeft, MovementControls.StrafeRight, magnitude);
            var keyAdvance = Key(keyboard, MovementControls.Forward, MovementControls.Backward, magnitude);
            var keyTurn = Key(keyboard, MovementControls.TurnLeft, MovementControls.TurnRight, magnitude);
            var keyLook = Key(keyboard, MovementControls.LookUp, MovementControls.LookDown, magnitude);
            var keyRise = Key(keyboard, MovementControls.Up, MovementControls.Down, magnitude);

            axes[0] = Clamp(raw[0] + keyStrafe);
            axes[1] = Clamp(raw[1] + keyAdvance);
            axes[2] = Clamp(raw[2] + keyTurn);
            axes[3] = Clamp(raw[3] + keyLook);
            axes[4] = Clamp(raw[4] + keyRise);
            axes[5] = Clamp(raw[5]);

            var keyButtons = 0u;
            if (mode != GameControlMode.Flycam)
            {
                keyButtons = KeyButton(keyboard, MovementControls.Up, table, GamepadButtonAction.Jump)
                    | KeyButton(keyboard, MovementControls.Down, table, GamepadButtonAction.Crouch)
                    | KeyButton(keyboard, MovementControls.Forward, table, GamepadButtonAction.AdvanceForward)
                    | KeyButton(keyboard, MovementControls.Backward, table, GamepadButtonAction.AdvanceBack)
                    | KeyButton(keyboard, MovementControls.StrafeLeft, table, GamepadButtonAction.StrafeLeft)
                    | KeyButton(keyboard, MovementControls.StrafeRight, table, GamepadButtonAction.StrafeRight);
            }

            buttons = (uint)pad.Buttons | keyButtons;
            Span<int> slots = stackalloc int[7];
            var flycam = mode == GameControlMode.Flycam;
            var cursorMode = mode == GameControlMode.Cursor;
            for (var axis = 0; axis < GamepadBindings.AxisCount; axis++)
            {
                var binding = table.Axes[axis];
                var slot = SemanticAxisSlot(binding.Action, flycam, cursorMode);
                if (slot < 0)
                {
                    continue;
                }

                var value = binding.NegativeHalf ? -raw[axis] : raw[axis];
                if (binding.Invert)
                {
                    value = -value;
                }

                slots[slot] = GamepadTranslator.Strongest(slots[slot], value);
            }

            // Buttons are visited in bit order and only a stronger value replaces, so the lower bit wins a tie.
            var pressed = (uint)pad.Buttons;
            if (cursorMode == false)
            {
                for (var button = 0; button < GamepadBindings.ButtonCount; button++)
                {
                    if ((pressed & (1u << button)) != 0 && SemanticButtonAxis(table.Buttons[button], flycam, out var slot, out var sign))
                    {
                        slots[slot] = GamepadTranslator.Strongest(slots[slot], sign * Full);
                    }
                }
            }

            if (cursorMode)
            {
                var px = Math.Clamp(cursor.X, 0, Math.Max(0, cursor.Width));
                var py = Math.Clamp(cursor.Y, 0, Math.Max(0, cursor.Height));
                slots[2] = px;
                slots[3] = py;
                slots[4] = cursor.Width > 0 ? Math.Clamp((px * Full + cursor.Width / 2) / cursor.Width, 0, Full) : 0;
                slots[5] = cursor.Height > 0 ? Math.Clamp((py * Full + cursor.Height / 2) / cursor.Height, 0, Full) : 0;
            }
            else if (flycam == false)
            {
                slots[0] += keyStrafe;
                slots[1] += keyAdvance;
                slots[2] += keyTurn;
                slots[3] += keyLook;
                slots[4] += keyRise;
            }

            for (var slot = 0; slot < slots.Length; slot++)
            {
                modeAxes[slot] = Clamp(slots[slot]);
            }

            modeButtons = 0u;
            for (var button = 0; button < GamepadBindings.ButtonCount; button++)
            {
                if ((buttons & (1u << button)) != 0)
                {
                    modeButtons |= table.SemanticBits[button];
                }
            }

            if (cursorMode)
            {
                if (cursor.LeftDown)
                {
                    modeButtons |= (uint)GamepadButtons.LeftShoulder;
                }

                if (cursor.RightDown)
                {
                    modeButtons |= (uint)GamepadButtons.RightShoulder;
                }
            }
        }

        /// <summary>avatarSemanticAxisSlots / cursorSemanticAxisSlots / flycamAxisBridge channels.</summary>
        private static int SemanticAxisSlot(GamepadAxisAction action, bool flycam, bool cursor)
        {
            if (flycam)
            {
                return action is >= GamepadAxisAction.Truck and <= GamepadAxisAction.FlycamZoom ? GamepadTranslator.FlycamChannel(action) : -1;
            }

            if (cursor)
            {
                return action switch
                {
                    GamepadAxisAction.MouseX => 0,
                    GamepadAxisAction.MouseY => 1,
                    _ => -1,
                };
            }

            return action switch
            {
                GamepadAxisAction.Strafe => 0,
                GamepadAxisAction.Advance => 1,
                GamepadAxisAction.Turn => 2,
                GamepadAxisAction.Look => 3,
                GamepadAxisAction.Fly => 4,
                _ => -1,
            };
        }

        /// <summary>avatarSemanticButtonAxisSlots (:2065-2086) or flycamButtonBridge.</summary>
        private static bool SemanticButtonAxis(GamepadButtonAction action, bool flycam, out int slot, out int sign)
        {
            if (flycam)
            {
                var found = GamepadTranslator.FlycamButton(action, out slot, out var polarity);
                sign = (int)polarity;
                return found;
            }

            (slot, sign) = action switch
            {
                GamepadButtonAction.StrafeLeft => (0, 1),
                GamepadButtonAction.StrafeRight => (0, -1),
                GamepadButtonAction.AdvanceForward => (1, 1),
                GamepadButtonAction.AdvanceBack => (1, -1),
                GamepadButtonAction.TurnLeft => (2, 1),
                GamepadButtonAction.TurnRight => (2, -1),
                GamepadButtonAction.LookUp => (3, 1),
                GamepadButtonAction.LookDown => (3, -1),
                GamepadButtonAction.Jump or GamepadButtonAction.FlyUp => (4, 1),
                GamepadButtonAction.Crouch or GamepadButtonAction.FlyDown => (4, -1),
                _ => (-1, 0),
            };
            return slot >= 0;
        }

        private static short Clamp(int value) => (short)Math.Clamp(value, short.MinValue, short.MaxValue);

        private static int Key(MovementControls held, MovementControls positive, MovementControls negative, int magnitude) =>
            ((held & positive) != 0 ? magnitude : 0) - ((held & negative) != 0 ? magnitude : 0);

        private static uint KeyButton(MovementControls held, MovementControls control, GamepadModeTable table, GamepadButtonAction action) =>
            (held & control) != 0 ? table.ActionButtons[(int)action] : 0u;
    }

    /// <summary>
    /// XInput reader (a Windows system DLL; no package). Connected slots are read every poll; empty slots are probed at
    /// most every <see cref="ScanInterval"/>, because XInputGetState on an empty slot is slow on some systems.
    /// </summary>
    public sealed class XInputGamepad
    {
        public static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(2);

        private const uint ErrorSuccess = 0;
        private int _slot = -1;
        private long _nextScan;
        private bool _unavailable;

        public bool Connected => _slot >= 0;

        public int Slot => _slot;

        /// <summary>Reads the first connected controller; false when none is connected (or XInput is missing).</summary>
        public bool TryRead(out GamepadSample sample)
        {
            sample = default;
            if (_unavailable)
            {
                return false;
            }

            try
            {
                if (_slot >= 0)
                {
                    if (XInputGetState((uint)_slot, out var state) == ErrorSuccess)
                    {
                        sample = Convert(state.Gamepad);
                        return true;
                    }

                    _slot = -1;
                }

                var now = Environment.TickCount64;
                if (now < _nextScan)
                {
                    return false;
                }

                _nextScan = now + (long)ScanInterval.TotalMilliseconds;
                for (uint slot = 0; slot < 4; slot++)
                {
                    if (XInputGetState(slot, out var state) == ErrorSuccess)
                    {
                        _slot = (int)slot;
                        sample = Convert(state.Gamepad);
                        return true;
                    }
                }
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
            {
                _unavailable = true;
            }

            return false;
        }

        /// <summary>XInput (+Y up, triggers 0-255) to the canonical layout (+Y down, triggers 0-32767).</summary>
        internal static GamepadSample Convert(in XInputState.Pad pad)
        {
            var buttons = GamepadButtons.None;
            var raw = pad.Buttons;
            void Map(ushort mask, GamepadButtons button)
            {
                if ((raw & mask) != 0)
                {
                    buttons |= button;
                }
            }

            Map(0x0001, GamepadButtons.DpadUp);
            Map(0x0002, GamepadButtons.DpadDown);
            Map(0x0004, GamepadButtons.DpadLeft);
            Map(0x0008, GamepadButtons.DpadRight);
            Map(0x0010, GamepadButtons.Start);
            Map(0x0020, GamepadButtons.Select);
            Map(0x0040, GamepadButtons.LeftStick);
            Map(0x0080, GamepadButtons.RightStick);
            Map(0x0100, GamepadButtons.LeftShoulder);
            Map(0x0200, GamepadButtons.RightShoulder);
            Map(0x1000, GamepadButtons.South);
            Map(0x2000, GamepadButtons.East);
            Map(0x4000, GamepadButtons.West);
            Map(0x8000, GamepadButtons.North);
            return new GamepadSample(
                pad.ThumbLX,
                FlipY(pad.ThumbLY),
                pad.ThumbRX,
                FlipY(pad.ThumbRY),
                (short)(pad.LeftTrigger * 32767 / 255),
                (short)(pad.RightTrigger * 32767 / 255),
                buttons);
        }

        private static short FlipY(short value) => value == short.MinValue ? short.MaxValue : (short)-value;

        [StructLayout(LayoutKind.Sequential)]
        internal struct XInputState
        {
            public uint PacketNumber;
            public Pad Gamepad;

            [StructLayout(LayoutKind.Sequential)]
            internal struct Pad
            {
                public ushort Buttons;
                public byte LeftTrigger;
                public byte RightTrigger;
                public short ThumbLX;
                public short ThumbLY;
                public short ThumbRX;
                public short ThumbRY;
            }
        }

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        private static extern uint XInputGetState(uint userIndex, out XInputState state);
    }
}
