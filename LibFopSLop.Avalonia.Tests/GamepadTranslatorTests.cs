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
    }
}
