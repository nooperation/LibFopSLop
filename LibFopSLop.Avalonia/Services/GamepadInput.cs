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
    }

    /// <summary>Simulated mouse buttons (LLGameControl AVATAR_MOUSE_BUTTON_*), level-triggered.</summary>
    [Flags]
    public enum GamepadMouseButtons
    {
        None = 0,
        Left = 1 << 0,
        Right = 1 << 1,
    }

    /// <summary>LLGameControl::AgentControlMode; captive (seated) uses the avatar bindings.</summary>
    public enum GamepadMode
    {
        Avatar,
        Mouselook,
        Flycam,
        Cursor,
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
        WorldFlycamAxes Flycam);

    /// <summary>
    /// LLGameControl's default per-mode mappings (llgamecontrol.cpp:713-869) and conversion (:2257-2511, getFlycamInputs
    /// :2953-3050). Raw axes below the 2048 dead zone read zero (AxisOptions::computeModifiedValue).
    /// <list type="bullet">
    /// <item>Avatar/captive: left X strafe and left Y advance (inverted), right X turn (inverted), right Y look, triggers fly
    /// up/down; an axis past 1/8 deflection (AXIS_THRESHOLD) asserts its control and turn/look carry the deflection. South
    /// jump, East crouch, D-pad move; West sit, Start mouselook, right stick flycam, Select cursor (press edges). Running
    /// engages above 90 % stick deflection and releases below 70 %.</item>
    /// <item>Mouselook: avatar plus left/right shoulder as left/right mouse buttons.</item>
    /// <item>Cursor: the left stick moves the pointer instead of the avatar; otherwise mouselook's bindings.</item>
    /// <item>Flycam: left X truck, left Y dolly, right X pan (all inverted), right Y tilt, triggers boom; South zoom out,
    /// North zoom in; right stick flycam and Select cursor. Orbit (right shoulder) is not ported.</item>
    /// </list>
    /// </summary>
    public sealed class GamepadTranslator
    {
        public const int AxisThreshold = 32768 / 8;
        public const int DeadZone = 2048;
        private const float RunEngageFraction = 0.9f;
        private const float RunReleaseFraction = 0.7f;

        private GamepadButtons _previousButtons;
        private bool _running;

        public void Reset()
        {
            _previousButtons = GamepadButtons.None;
            _running = false;
        }

        public GamepadActions Translate(in GamepadSample sample) => Translate(sample, GamepadMode.Avatar);

        public GamepadActions Translate(in GamepadSample sample, GamepadMode mode)
        {
            var leftX = Dead(sample.LeftX);
            var leftY = Dead(sample.LeftY);
            var rightX = Dead(sample.RightX);
            var rightY = Dead(sample.RightY);
            var triggers = Dead(sample.RightTrigger) - Dead(sample.LeftTrigger);
            var buttons = sample.Buttons;
            var pressed = buttons & ~_previousButtons;
            _previousButtons = buttons;
            var commands = GamepadCommands.None;
            if ((pressed & GamepadButtons.RightStick) != 0)
            {
                commands |= GamepadCommands.ToggleFlycam;
            }

            if ((pressed & GamepadButtons.Select) != 0)
            {
                commands |= GamepadCommands.ToggleCursor;
            }

            if (mode == GamepadMode.Flycam)
            {
                _running = false;
                return new GamepadActions(MovementControls.None, false, 0, 0, commands, GamepadMouseButtons.None, 0, 0, FlycamAxes(sample, leftStick: true));
            }

            if ((pressed & GamepadButtons.West) != 0)
            {
                commands |= GamepadCommands.ToggleSit;
            }

            if ((pressed & GamepadButtons.Start) != 0)
            {
                commands |= GamepadCommands.ToggleMouselook;
            }

            var controls = MovementControls.None;
            var strafe = 0;
            var advance = 0;
            float cursorX = 0;
            float cursorY = 0;
            if (mode == GamepadMode.Cursor)
            {
                cursorX = leftX / 32767f;
                cursorY = leftY / 32767f;
            }
            else
            {
                strafe = -leftX;
                advance = -leftY;
                controls |= Axis(strafe, MovementControls.StrafeLeft, MovementControls.StrafeRight);
                controls |= Axis(advance, MovementControls.Forward, MovementControls.Backward);
            }

            var yaw = -rightX;
            var pitch = rightY;
            controls |= Axis(yaw, MovementControls.TurnLeft, MovementControls.TurnRight);
            controls |= Axis(pitch, MovementControls.LookUp, MovementControls.LookDown);
            controls |= Axis(triggers, MovementControls.Up, MovementControls.Down);

            var movement = Math.Max(Math.Abs(strafe), Math.Abs(advance)) / 32767f;
            if (movement > RunEngageFraction)
            {
                _running = true;
            }
            else if (movement < RunReleaseFraction)
            {
                _running = false;
            }

            controls |= Button(buttons, GamepadButtons.South, MovementControls.Up)
                | Button(buttons, GamepadButtons.East, MovementControls.Down)
                | Button(buttons, GamepadButtons.DpadUp, MovementControls.Forward)
                | Button(buttons, GamepadButtons.DpadDown, MovementControls.Backward)
                | Button(buttons, GamepadButtons.DpadLeft, MovementControls.StrafeLeft)
                | Button(buttons, GamepadButtons.DpadRight, MovementControls.StrafeRight);

            var mouse = GamepadMouseButtons.None;
            if (mode != GamepadMode.Avatar)
            {
                if ((buttons & GamepadButtons.LeftShoulder) != 0)
                {
                    mouse |= GamepadMouseButtons.Left;
                }

                if ((buttons & GamepadButtons.RightShoulder) != 0)
                {
                    mouse |= GamepadMouseButtons.Right;
                }
            }

            return new GamepadActions(
                controls,
                _running,
                Math.Clamp(yaw / 32767f, -1f, 1f),
                Math.Clamp(pitch / 32767f, -1f, 1f),
                commands,
                mouse,
                cursorX,
                cursorY,
                default);
        }

        /// <summary>
        /// Flycam channels from a sample. Cursor mode over an engaged flycam keeps the left stick for the pointer and lets
        /// flycam's other bindings drive the camera (LLAgent::updateGameControlMode), so <paramref name="leftStick"/> is false.
        /// </summary>
        public static WorldFlycamAxes FlycamAxes(in GamepadSample sample, bool leftStick)
        {
            var buttons = sample.Buttons;
            var zoom = ((buttons & GamepadButtons.North) != 0 ? 1f : 0f) - ((buttons & GamepadButtons.South) != 0 ? 1f : 0f);
            return new WorldFlycamAxes(
                Dolly: leftStick ? -Dead(sample.LeftY) / 32767f : 0f,
                Truck: leftStick ? -Dead(sample.LeftX) / 32767f : 0f,
                Boom: Math.Clamp((Dead(sample.RightTrigger) - Dead(sample.LeftTrigger)) / 32767f, -1f, 1f),
                Pan: Math.Clamp(-Dead(sample.RightX) / 32767f, -1f, 1f),
                Tilt: Dead(sample.RightY) / 32767f,
                Zoom: zoom);
        }

        private static int Dead(short value) => Math.Abs((int)value) < DeadZone ? 0 : value;

        private static MovementControls Axis(int value, MovementControls positive, MovementControls negative) =>
            value > AxisThreshold ? positive : value < -AxisThreshold ? negative : MovementControls.None;

        private static MovementControls Button(GamepadButtons buttons, GamepadButtons button, MovementControls control) =>
            (buttons & button) != 0 ? control : MovementControls.None;
    }

    /// <summary>Cursor-mode inputs for GameControlData: the pointer inside the window (DIPs, top-left origin) and real mouse buttons.</summary>
    public readonly record struct GameControlCursor(int X, int Y, int Width, int Height, bool LeftDown, bool RightDown);

    /// <summary>
    /// Builds the GameControlData state LLGameControl sends with its default mappings (llgamecontrol.cpp:713-869).
    /// <list type="bullet">
    /// <item>Canonical axes: the controller's dead-zoned axes plus the keyboard's AGENT_CONTROL bits as half (walk) or full
    /// (run) deflection on LEFTX/LEFTY/RIGHTX/RIGHTY/LEFT_TRIGGER, summed and clamped (setExternalInput :3054-3104,
    /// accumulateFinalState :1802-1835). Canonical buttons add the keyboard's presses of the buttons bound to Jump, Crouch and
    /// the D-pad moves.</item>
    /// <item>Semantic axes (computeSemanticState :2683-2951): the strongest controller input per slot, then the keyboard
    /// summed on top. Avatar/mouselook/captive slots are strafe, advance, turn, look, rise; cursor carries pointer motion
    /// and position; flycam carries truck, dolly, pan, tilt, boom, roll and zoom.</item>
    /// <item>Semantic buttons: each pressed button bound in the mode sets its default slot, which with default mappings is
    /// the button's own bit; cursor mode adds the real mouse buttons as the click slots.</item>
    /// </list>
    /// </summary>
    public static class GameControlStateBuilder
    {
        private const int Full = 32767;
        private const uint AvatarBound = (uint)(GamepadButtons.South | GamepadButtons.East | GamepadButtons.West | GamepadButtons.Select
            | GamepadButtons.Home | GamepadButtons.Start | GamepadButtons.RightStick
            | GamepadButtons.DpadUp | GamepadButtons.DpadDown | GamepadButtons.DpadLeft | GamepadButtons.DpadRight);
        private const uint MouselookBound = AvatarBound | (uint)(GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder);
        private const uint FlycamBound = (uint)(GamepadButtons.South | GamepadButtons.North | GamepadButtons.Select
            | GamepadButtons.RightStick | GamepadButtons.RightShoulder);

        /// <summary>LLAgent::updateGameControlMode (llagent.cpp:5046-5068): cursor, flycam, mouselook, sitting, avatar.</summary>
        public static GameControlMode Mode(bool cursor, bool flycam, bool mouselook, bool sitting) =>
            cursor ? GameControlMode.Cursor
            : flycam ? GameControlMode.Flycam
            : mouselook ? GameControlMode.Mouselook
            : sitting ? GameControlMode.Captive
            : GameControlMode.Avatar;

        public static void Build(
            in GamepadSample pad,
            GameControlMode mode,
            MovementControls keyboard,
            bool running,
            in GameControlCursor cursor,
            Span<short> axes,
            out uint buttons,
            Span<short> modeAxes,
            out uint modeButtons)
        {
            axes.Clear();
            modeAxes.Clear();
            int leftX = Dead(pad.LeftX), leftY = Dead(pad.LeftY), rightX = Dead(pad.RightX), rightY = Dead(pad.RightY);
            int leftTrigger = Dead(pad.LeftTrigger), rightTrigger = Dead(pad.RightTrigger);
            var magnitude = running ? Full : Full / 2;
            var keyStrafe = Key(keyboard, MovementControls.StrafeLeft, MovementControls.StrafeRight, magnitude);
            var keyAdvance = Key(keyboard, MovementControls.Forward, MovementControls.Backward, magnitude);
            var keyTurn = Key(keyboard, MovementControls.TurnLeft, MovementControls.TurnRight, magnitude);
            var keyLook = Key(keyboard, MovementControls.LookUp, MovementControls.LookDown, magnitude);
            var keyRise = Key(keyboard, MovementControls.Up, MovementControls.Down, magnitude);

            axes[0] = Clamp(leftX + keyStrafe);
            axes[1] = Clamp(leftY + keyAdvance);
            axes[2] = Clamp(rightX + keyTurn);
            axes[3] = Clamp(rightY + keyLook);
            axes[4] = Clamp(leftTrigger + keyRise);
            axes[5] = Clamp(rightTrigger);

            var padButtons = (uint)pad.Buttons;
            var keyButtons = 0u;
            if (mode != GameControlMode.Flycam)
            {
                keyButtons = KeyButton(keyboard, MovementControls.Up, GamepadButtons.South)
                    | KeyButton(keyboard, MovementControls.Down, GamepadButtons.East)
                    | KeyButton(keyboard, MovementControls.Forward, GamepadButtons.DpadUp)
                    | KeyButton(keyboard, MovementControls.Backward, GamepadButtons.DpadDown)
                    | KeyButton(keyboard, MovementControls.StrafeLeft, GamepadButtons.DpadLeft)
                    | KeyButton(keyboard, MovementControls.StrafeRight, GamepadButtons.DpadRight);
            }

            buttons = padButtons | keyButtons;
            var triggers = Strongest(-leftTrigger, rightTrigger);
            var pressed = pad.Buttons;
            switch (mode)
            {
                case GameControlMode.Flycam:
                    modeAxes[0] = Clamp(-leftX);
                    modeAxes[1] = Clamp(-leftY);
                    modeAxes[2] = Clamp(-rightX);
                    modeAxes[3] = Clamp(rightY);
                    modeAxes[4] = Clamp(triggers);
                    // Buttons are visited in bit order and only a stronger value replaces, so South wins a tie.
                    modeAxes[6] = Clamp(Strongest(
                        (pressed & GamepadButtons.South) != 0 ? -Full : 0,
                        (pressed & GamepadButtons.North) != 0 ? Full : 0));
                    modeButtons = buttons & FlycamBound;
                    break;
                case GameControlMode.Cursor:
                    modeAxes[0] = Clamp(leftX);
                    modeAxes[1] = Clamp(leftY);
                    var px = Math.Clamp(cursor.X, 0, Math.Max(0, cursor.Width));
                    var py = Math.Clamp(cursor.Y, 0, Math.Max(0, cursor.Height));
                    modeAxes[2] = Clamp(px);
                    modeAxes[3] = Clamp(py);
                    modeAxes[4] = cursor.Width > 0 ? Clamp(Math.Clamp((px * Full + cursor.Width / 2) / cursor.Width, 0, Full)) : (short)0;
                    modeAxes[5] = cursor.Height > 0 ? Clamp(Math.Clamp((py * Full + cursor.Height / 2) / cursor.Height, 0, Full)) : (short)0;
                    modeButtons = buttons & MouselookBound;
                    if (cursor.LeftDown)
                    {
                        modeButtons |= (uint)GamepadButtons.LeftShoulder;
                    }

                    if (cursor.RightDown)
                    {
                        modeButtons |= (uint)GamepadButtons.RightShoulder;
                    }

                    break;
                default:
                    // D-pad and Jump/Crouch give full deflection on their slot; the strongest controller input wins.
                    var strafe = Strongest(-leftX, Strongest(
                        (pressed & GamepadButtons.DpadLeft) != 0 ? Full : 0,
                        (pressed & GamepadButtons.DpadRight) != 0 ? -Full : 0));
                    var advance = Strongest(-leftY, Strongest(
                        (pressed & GamepadButtons.DpadUp) != 0 ? Full : 0,
                        (pressed & GamepadButtons.DpadDown) != 0 ? -Full : 0));
                    var rise = Strongest(triggers, Strongest(
                        (pressed & GamepadButtons.South) != 0 ? Full : 0,
                        (pressed & GamepadButtons.East) != 0 ? -Full : 0));
                    modeAxes[0] = Clamp(strafe + keyStrafe);
                    modeAxes[1] = Clamp(advance + keyAdvance);
                    modeAxes[2] = Clamp(-rightX + keyTurn);
                    modeAxes[3] = Clamp(rightY + keyLook);
                    modeAxes[4] = Clamp(rise + keyRise);
                    modeButtons = buttons & (mode == GameControlMode.Mouselook ? MouselookBound : AvatarBound);
                    break;
            }
        }

        private static int Dead(short value) => Math.Abs((int)value) < GamepadTranslator.DeadZone ? 0 : value;

        private static int Strongest(int a, int b) => Math.Abs(b) > Math.Abs(a) ? b : a;

        private static short Clamp(int value) => (short)Math.Clamp(value, short.MinValue, short.MaxValue);

        private static int Key(MovementControls held, MovementControls positive, MovementControls negative, int magnitude) =>
            ((held & positive) != 0 ? magnitude : 0) - ((held & negative) != 0 ? magnitude : 0);

        private static uint KeyButton(MovementControls held, MovementControls control, GamepadButtons button) =>
            (held & control) != 0 ? (uint)button : 0u;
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
