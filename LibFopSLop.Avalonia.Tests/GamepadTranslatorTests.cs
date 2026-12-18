using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class GamepadTranslatorTests
    {
        private static GamepadSample Sample(short lx = 0, short ly = 0, short rx = 0, short ry = 0, short lt = 0, short rt = 0, GamepadButtons buttons = GamepadButtons.None) =>
            new(lx, ly, rx, ry, lt, rt, buttons);

        [Fact]
        public void SticksFollowTheOfficialAvatarMappingAndThreshold()
        {
            var translator = new GamepadTranslator();
            // Left stick pushed up (canonical -Y) and right: forward + strafe right.
            Assert.Equal(MovementControls.Forward | MovementControls.StrafeRight, translator.Translate(Sample(lx: 20000, ly: -20000)).Controls);
            // Right stick right turns right; right stick down looks up (Look up/down is not inverted).
            Assert.Equal(MovementControls.TurnRight | MovementControls.LookUp, translator.Translate(Sample(rx: 20000, ry: 20000)).Controls);
            // Right trigger rises, left trigger drops.
            Assert.Equal(MovementControls.Up, translator.Translate(Sample(rt: 30000)).Controls);
            Assert.Equal(MovementControls.Down, translator.Translate(Sample(lt: 30000)).Controls);
            // Inside 1/8 deflection nothing is asserted.
            Assert.Equal(MovementControls.None, translator.Translate(Sample(lx: GamepadTranslator.AxisThreshold, ly: -GamepadTranslator.AxisThreshold)).Controls);
        }

        [Fact]
        public void YawAndPitchAmplitudesCarryTheDeflection()
        {
            var actions = new GamepadTranslator().Translate(Sample(rx: -16384, ry: 32767));
            Assert.Equal(0.5f, actions.YawAmplitude, 2);
            Assert.Equal(1f, actions.PitchAmplitude, 3);
        }

        [Fact]
        public void RunningHasHysteresis()
        {
            var translator = new GamepadTranslator();
            Assert.False(translator.Translate(Sample(ly: -28000)).Running);
            Assert.True(translator.Translate(Sample(ly: -31000)).Running);
            Assert.True(translator.Translate(Sample(ly: -24000)).Running);
            Assert.False(translator.Translate(Sample(ly: -22000)).Running);
        }

        [Fact]
        public void ButtonsAreLevelAndCommandsFireOncePerPress()
        {
            var translator = new GamepadTranslator();
            var first = translator.Translate(Sample(buttons: GamepadButtons.South | GamepadButtons.DpadLeft | GamepadButtons.West));
            Assert.Equal(MovementControls.Up | MovementControls.StrafeLeft, first.Controls);
            Assert.Equal(GamepadCommands.ToggleSit, first.Commands);
            var held = translator.Translate(Sample(buttons: GamepadButtons.South | GamepadButtons.DpadLeft | GamepadButtons.West));
            Assert.Equal(first.Controls, held.Controls);
            Assert.Equal(GamepadCommands.None, held.Commands);
            translator.Translate(Sample());
            Assert.Equal(GamepadCommands.ToggleMouselook | GamepadCommands.ToggleFlycam,
                translator.Translate(Sample(buttons: GamepadButtons.Start | GamepadButtons.RightStick)).Commands);
            Assert.Equal(MovementControls.Down, translator.Translate(Sample(buttons: GamepadButtons.East)).Controls);
        }

        [Fact]
        public void RawAxesInsideTheDeadZoneReadZero()
        {
            var actions = new GamepadTranslator().Translate(Sample(rx: GamepadTranslator.DeadZone - 1, ry: -(GamepadTranslator.DeadZone - 1)));
            Assert.Equal(0f, actions.YawAmplitude);
            Assert.Equal(0f, actions.PitchAmplitude);
            var flycam = GamepadTranslator.FlycamAxes(Sample(lx: 1000, ly: -2047), leftStick: true);
            Assert.True(flycam.IsZero);
        }

        [Fact]
        public void FlycamModeDrivesCameraChannelsInsteadOfTheAvatar()
        {
            var translator = new GamepadTranslator();
            var actions = translator.Translate(Sample(lx: 32767, ly: -32767, rx: 16384, ry: 32767, rt: 32767, buttons: GamepadButtons.North | GamepadButtons.West), GamepadMode.Flycam);
            Assert.Equal(MovementControls.None, actions.Controls);
            Assert.Equal(GamepadCommands.None, actions.Commands);
            Assert.Equal(1f, actions.Flycam.Dolly, 3);
            Assert.Equal(-1f, actions.Flycam.Truck, 3);
            Assert.Equal(-0.5f, actions.Flycam.Pan, 2);
            Assert.Equal(1f, actions.Flycam.Tilt, 3);
            Assert.Equal(1f, actions.Flycam.Boom, 3);
            Assert.Equal(1f, actions.Flycam.Zoom);
            Assert.Equal(-1f, translator.Translate(Sample(buttons: GamepadButtons.South), GamepadMode.Flycam).Flycam.Zoom);
            Assert.Equal(GamepadCommands.ToggleFlycam | GamepadCommands.ToggleCursor,
                translator.Translate(Sample(buttons: GamepadButtons.South | GamepadButtons.RightStick | GamepadButtons.Select), GamepadMode.Flycam).Commands);
        }

        [Fact]
        public void ShouldersClickOutsideAvatarModeAndCursorModeMovesThePointer()
        {
            var translator = new GamepadTranslator();
            Assert.Equal(GamepadMouseButtons.None, translator.Translate(Sample(buttons: GamepadButtons.LeftShoulder)).MouseButtons);
            Assert.Equal(GamepadMouseButtons.Left | GamepadMouseButtons.Right,
                translator.Translate(Sample(buttons: GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder), GamepadMode.Mouselook).MouseButtons);

            var cursor = translator.Translate(Sample(lx: 32767, ly: -16384, rx: -20000), GamepadMode.Cursor);
            Assert.Equal(1f, cursor.CursorX, 3);
            Assert.Equal(-0.5f, cursor.CursorY, 2);
            Assert.Equal(MovementControls.TurnLeft, cursor.Controls);
            Assert.False(cursor.Running);
        }

        [Fact]
        public void XInputConversionFlipsYAndScalesTriggers()
        {
            var pad = new XInputGamepad.XInputState.Pad
            {
                Buttons = 0x1000 | 0x0080 | 0x0001,
                LeftTrigger = 255,
                RightTrigger = 0,
                ThumbLX = 100,
                ThumbLY = short.MinValue,
                ThumbRX = -5,
                ThumbRY = 32767,
            };
            var sample = XInputGamepad.Convert(pad);
            Assert.Equal(GamepadButtons.South | GamepadButtons.RightStick | GamepadButtons.DpadUp, sample.Buttons);
            Assert.Equal((short)32767, sample.LeftY);
            Assert.Equal((short)-32767, sample.RightY);
            Assert.Equal((short)32767, sample.LeftTrigger);
            Assert.Equal((short)0, sample.RightTrigger);
            Assert.Equal((short)100, sample.LeftX);
        }

        private static (short[] Axes, uint Buttons, short[] ModeAxes, uint ModeButtons) Build(
            GamepadSample pad, GameControlMode mode, MovementControls keyboard = MovementControls.None, bool running = false, GameControlCursor cursor = default)
        {
            var axes = new short[6];
            var modeAxes = new short[7];
            GameControlStateBuilder.Build(pad, mode, keyboard, running, cursor, axes, out var buttons, modeAxes, out var modeButtons);
            return (axes, buttons, modeAxes, modeButtons);
        }

        [Fact]
        public void GameControlAvatarStateFollowsTheDefaultSemanticMapping()
        {
            // Stick up-right: canonical keeps the raw SDL values; strafe/advance/turn are inverted, look is not.
            var state = Build(Sample(lx: 20000, ly: -20000, rx: 10000, ry: 12000, lt: 8000, rt: 3000), GameControlMode.Avatar);
            Assert.Equal(new short[] { 20000, -20000, 10000, 12000, 8000, 3000 }, state.Axes);
            Assert.Equal(new short[] { -20000, 20000, -10000, 12000, -8000, 0, 0 }, state.ModeAxes);

            // Dead zone; D-pad and Jump give full deflection and set their own mode bits; the North button is unbound.
            state = Build(Sample(lx: 1500, buttons: GamepadButtons.DpadLeft | GamepadButtons.South | GamepadButtons.North), GameControlMode.Avatar);
            Assert.Equal(0, state.Axes[0]);
            Assert.Equal(32767, state.ModeAxes[0]);
            Assert.Equal(32767, state.ModeAxes[4]);
            Assert.Equal((uint)(GamepadButtons.DpadLeft | GamepadButtons.South | GamepadButtons.North), state.Buttons);
            Assert.Equal((uint)(GamepadButtons.DpadLeft | GamepadButtons.South), state.ModeButtons);

            // Shoulders only mean something in mouselook.
            Assert.Equal(0u, Build(Sample(buttons: GamepadButtons.LeftShoulder), GameControlMode.Captive).ModeButtons);
            Assert.Equal((uint)GamepadButtons.LeftShoulder, Build(Sample(buttons: GamepadButtons.LeftShoulder), GameControlMode.Mouselook).ModeButtons);
        }

        [Fact]
        public void GameControlKeyboardFoldsInAsHalfOrFullDeflection()
        {
            var walk = Build(Sample(), GameControlMode.Avatar, MovementControls.Forward | MovementControls.TurnLeft | MovementControls.Up);
            Assert.Equal(new short[] { 0, 16383, 16383, 0, 16383, 0 }, walk.Axes);
            Assert.Equal(new short[] { 0, 16383, 16383, 0, 16383, 0, 0 }, walk.ModeAxes);
            // The keyboard presses the buttons bound to its actions (Jump on South, Advance forward on D-pad up).
            Assert.Equal((uint)(GamepadButtons.South | GamepadButtons.DpadUp), walk.Buttons);
            Assert.Equal((uint)(GamepadButtons.South | GamepadButtons.DpadUp), walk.ModeButtons);

            var run = Build(Sample(ly: -20000), GameControlMode.Avatar, MovementControls.Backward, running: true);
            Assert.Equal(-32768, run.Axes[1]);
            // Controller advance +20000 plus keyboard back -32767.
            Assert.Equal(-12767, run.ModeAxes[1]);
        }

        [Fact]
        public void GameControlFlycamAndCursorUseTheirOwnSlots()
        {
            var flycam = Build(Sample(lx: 10000, ly: -10000, rx: 5000, ry: -5000, rt: 20000, buttons: GamepadButtons.North | GamepadButtons.South | GamepadButtons.RightShoulder), GameControlMode.Flycam, MovementControls.Up);
            Assert.Equal(new short[] { -10000, 10000, -5000, -5000, 20000, 0, -32767 }, flycam.ModeAxes);
            // No keyboard-pressed buttons in flycam, but its canonical axes still carry the keyboard.
            Assert.Equal((uint)(GamepadButtons.North | GamepadButtons.South | GamepadButtons.RightShoulder), flycam.Buttons);
            Assert.Equal(flycam.Buttons, flycam.ModeButtons);
            Assert.Equal(16383, flycam.Axes[4]);

            var cursor = Build(Sample(lx: 9000, ly: -4000), GameControlMode.Cursor, cursor: new GameControlCursor(400, 900, 800, 600, true, false));
            Assert.Equal(new short[] { 9000, -4000, 400, 600, 16384, 32767, 0 }, cursor.ModeAxes);
            Assert.Equal((uint)GamepadButtons.LeftShoulder, cursor.ModeButtons);

            Assert.Equal(GameControlMode.Captive, GameControlStateBuilder.Mode(false, false, false, true));
            Assert.Equal(GameControlMode.Mouselook, GameControlStateBuilder.Mode(false, false, true, true));
            Assert.Equal(GameControlMode.Cursor, GameControlStateBuilder.Mode(true, true, true, true));
        }
    }
}
