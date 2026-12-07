using Avalonia.Input;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldKeyboardBindingsTests
    {
        [Theory]
        [InlineData(Key.W, MovementControls.Forward)]
        [InlineData(Key.S, MovementControls.Backward)]
        [InlineData(Key.A, MovementControls.StrafeLeft)]
        [InlineData(Key.D, MovementControls.StrafeRight)]
        public void WasdMapsToTheViewerMovementControls(Key key, MovementControls expected)
        {
            Assert.Equal(expected, WorldKeyboardBindings.MovementForKey(key));
        }

        [Theory]
        [InlineData(Key.E)]
        [InlineData(Key.Q)]
        [InlineData(Key.Space)]
        [InlineData(Key.Up)]
        public void OtherKeysDoNotMove(Key key)
        {
            Assert.Null(WorldKeyboardBindings.MovementForKey(key));
        }

        [Fact]
        public void EIsTheJumpKey()
        {
            Assert.True(WorldKeyboardBindings.IsJumpKey(Key.E));
            Assert.False(WorldKeyboardBindings.IsJumpKey(Key.W));
        }
    }
}
