using System.Runtime.InteropServices;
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

    /// <summary>One-shot avatar commands (LLGameControl AVATAR_ACTION_* misc bits), fired on the button's press edge.</summary>
    [Flags]
    public enum GamepadCommands
    {
        None = 0,
        ToggleSit = 1 << 0,
        ToggleMouselook = 1 << 1,
        ToggleFlycam = 1 << 2,
    }

    /// <summary>The translated actions for one frame (LLGameControl::AgentActions).</summary>
    public readonly record struct GamepadActions(MovementControls Controls, bool Running, float YawAmplitude, float PitchAmplitude, GamepadCommands Commands);

    /// <summary>
    /// Avatar/captive-mode translation from LLGameControl (llgamecontrol.cpp:713-880 default mappings, :2257-2511 axis and
    /// button conversion). Axes: left X strafe and left Y advance (both inverted), right X turn (inverted), right Y look,
    /// triggers fly up (right) / down (left); an axis past 1/8 deflection (AXIS_THRESHOLD) asserts its control. Buttons:
    /// South jump, East crouch, D-pad move (level-triggered); West toggle sit, Start toggle mouselook, right stick toggle
    /// flycam (press edge). Analog running engages above 90 % stick deflection and releases below 70 %.
    /// </summary>
    public sealed class GamepadTranslator
    {
        public const int AxisThreshold = 32768 / 8;
        private const float RunEngageFraction = 0.9f;
        private const float RunReleaseFraction = 0.7f;

        private GamepadButtons _previousButtons;
        private bool _running;

        public void Reset()
        {
            _previousButtons = GamepadButtons.None;
            _running = false;
        }

        public GamepadActions Translate(in GamepadSample sample)
        {
            var controls = MovementControls.None;
            var strafe = -(int)sample.LeftX;
            var advance = -(int)sample.LeftY;
            var yaw = -(int)sample.RightX;
            var pitch = (int)sample.RightY;
            var fly = sample.RightTrigger - sample.LeftTrigger;
            controls |= Axis(strafe, MovementControls.StrafeLeft, MovementControls.StrafeRight);
            controls |= Axis(advance, MovementControls.Forward, MovementControls.Backward);
            controls |= Axis(yaw, MovementControls.TurnLeft, MovementControls.TurnRight);
            controls |= Axis(pitch, MovementControls.LookUp, MovementControls.LookDown);
            controls |= Axis(fly, MovementControls.Up, MovementControls.Down);

            var movement = Math.Max(Math.Abs(strafe), Math.Abs(advance)) / 32767f;
            if (movement > RunEngageFraction)
            {
                _running = true;
            }
            else if (movement < RunReleaseFraction)
            {
                _running = false;
            }

            var buttons = sample.Buttons;
            controls |= Button(buttons, GamepadButtons.South, MovementControls.Up)
                | Button(buttons, GamepadButtons.East, MovementControls.Down)
                | Button(buttons, GamepadButtons.DpadUp, MovementControls.Forward)
                | Button(buttons, GamepadButtons.DpadDown, MovementControls.Backward)
                | Button(buttons, GamepadButtons.DpadLeft, MovementControls.StrafeLeft)
                | Button(buttons, GamepadButtons.DpadRight, MovementControls.StrafeRight);

            var pressed = buttons & ~_previousButtons;
            _previousButtons = buttons;
            var commands = GamepadCommands.None;
            if ((pressed & GamepadButtons.West) != 0)
            {
                commands |= GamepadCommands.ToggleSit;
            }

            if ((pressed & GamepadButtons.Start) != 0)
            {
                commands |= GamepadCommands.ToggleMouselook;
            }

            if ((pressed & GamepadButtons.RightStick) != 0)
            {
                commands |= GamepadCommands.ToggleFlycam;
            }

            return new GamepadActions(
                controls,
                _running,
                Math.Clamp(yaw / 32767f, -1f, 1f),
                Math.Clamp(pitch / 32767f, -1f, 1f),
                commands);
        }

        private static MovementControls Axis(int value, MovementControls positive, MovementControls negative) =>
            value > AxisThreshold ? positive : value < -AxisThreshold ? negative : MovementControls.None;

        private static MovementControls Button(GamepadButtons buttons, GamepadButtons button, MovementControls control) =>
            (buttons & button) != 0 ? control : MovementControls.None;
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
