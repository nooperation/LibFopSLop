using Avalonia.Input;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldKeyboardBindingsTests
    {
        [Theory]
        [InlineData(Key.W, false, MovementControls.Forward)]
        [InlineData(Key.S, false, MovementControls.Backward)]
        [InlineData(Key.A, false, MovementControls.TurnLeft)]
        [InlineData(Key.D, false, MovementControls.TurnRight)]
        [InlineData(Key.A, true, MovementControls.StrafeLeft)]
        [InlineData(Key.D, true, MovementControls.StrafeRight)]
        [InlineData(Key.Up, false, MovementControls.Forward)]
        [InlineData(Key.Down, false, MovementControls.Backward)]
        [InlineData(Key.Left, false, MovementControls.TurnLeft)]
        [InlineData(Key.Right, false, MovementControls.TurnRight)]
        [InlineData(Key.Left, true, MovementControls.StrafeLeft)]
        [InlineData(Key.Right, true, MovementControls.StrafeRight)]
        public void OfficialThirdPersonKeysMapToMovement(Key key, bool shift, MovementControls expected)
        {
            Assert.Equal(expected, WorldKeyboardBindings.MovementForKey(key, shift));
        }

        [Theory]
        [InlineData(Key.E)]
        [InlineData(Key.Q)]
        [InlineData(Key.Space)]
        [InlineData(Key.C)]
        [InlineData(Key.F)]
        [InlineData(Key.PageUp)]
        [InlineData(Key.PageDown)]
        public void ActionKeysDoNotMove(Key key)
        {
            Assert.Null(WorldKeyboardBindings.MovementForKey(key, shift: false));
        }

        [Theory]
        [InlineData(Key.A, KeyModifiers.Alt, WorldCameraInput.OrbitLeft)]
        [InlineData(Key.Left, KeyModifiers.Alt, WorldCameraInput.OrbitLeft)]
        [InlineData(Key.D, KeyModifiers.Alt, WorldCameraInput.OrbitRight)]
        [InlineData(Key.Right, KeyModifiers.Alt, WorldCameraInput.OrbitRight)]
        [InlineData(Key.W, KeyModifiers.Alt, WorldCameraInput.ZoomIn)]
        [InlineData(Key.Up, KeyModifiers.Alt, WorldCameraInput.ZoomIn)]
        [InlineData(Key.S, KeyModifiers.Alt, WorldCameraInput.ZoomOut)]
        [InlineData(Key.Down, KeyModifiers.Alt, WorldCameraInput.ZoomOut)]
        [InlineData(Key.E, KeyModifiers.Alt, WorldCameraInput.OrbitUp)]
        [InlineData(Key.PageUp, KeyModifiers.Alt, WorldCameraInput.OrbitUp)]
        [InlineData(Key.C, KeyModifiers.Alt, WorldCameraInput.OrbitDown)]
        [InlineData(Key.PageDown, KeyModifiers.Alt, WorldCameraInput.OrbitDown)]
        [InlineData(Key.W, KeyModifiers.Alt | KeyModifiers.Control, WorldCameraInput.OrbitUp)]
        [InlineData(Key.S, KeyModifiers.Alt | KeyModifiers.Control, WorldCameraInput.OrbitDown)]
        [InlineData(Key.A, KeyModifiers.Alt | KeyModifiers.Control | KeyModifiers.Shift, WorldCameraInput.PanLeft)]
        [InlineData(Key.Right, KeyModifiers.Alt | KeyModifiers.Control | KeyModifiers.Shift, WorldCameraInput.PanRight)]
        [InlineData(Key.W, KeyModifiers.Alt | KeyModifiers.Control | KeyModifiers.Shift, WorldCameraInput.PanUp)]
        [InlineData(Key.Down, KeyModifiers.Alt | KeyModifiers.Control | KeyModifiers.Shift, WorldCameraInput.PanDown)]
        [InlineData(Key.W, KeyModifiers.None, WorldCameraInput.None)]
        [InlineData(Key.W, KeyModifiers.Shift, WorldCameraInput.None)]
        [InlineData(Key.Q, KeyModifiers.Alt, WorldCameraInput.None)]
        public void OfficialCameraKeysMapToCameraInput(Key key, KeyModifiers modifiers, WorldCameraInput expected)
        {
            Assert.Equal(expected, WorldKeyboardBindings.CameraForKey(key, modifiers));
        }

        [Theory]
        [InlineData(Key.W, MovementControls.Forward)]
        [InlineData(Key.S, MovementControls.Backward)]
        [InlineData(Key.A, MovementControls.StrafeLeft)]
        [InlineData(Key.D, MovementControls.StrafeRight)]
        [InlineData(Key.Left, MovementControls.StrafeLeft)]
        [InlineData(Key.Right, MovementControls.StrafeRight)]
        public void MouselookUsesTheFirstPersonStrafeBindings(Key key, MovementControls expected)
        {
            Assert.Equal(expected, WorldKeyboardBindings.MovementForKey(key, shift: false, mouselook: true));
            Assert.Equal(expected, WorldKeyboardBindings.MovementForKey(key, shift: true, mouselook: true));
        }

        [Theory]
        [InlineData(Key.Q, KeyModifiers.Shift, WorldCameraInput.RollLeft)]
        [InlineData(Key.E, KeyModifiers.Shift, WorldCameraInput.RollRight)]
        [InlineData(Key.Q, KeyModifiers.None, WorldCameraInput.None)]
        [InlineData(Key.Q, KeyModifiers.Shift | KeyModifiers.Alt, WorldCameraInput.None)]
        [InlineData(Key.Q, KeyModifiers.Shift | KeyModifiers.Control, WorldCameraInput.None)]
        public void OfficialRollKeysMapToCameraRoll(Key key, KeyModifiers modifiers, WorldCameraInput expected)
        {
            Assert.Equal(expected, WorldKeyboardBindings.RollForKey(key, modifiers));
        }

        [Fact]
        public void ControlShiftQAndEResetTheRoll()
        {
            Assert.True(WorldKeyboardBindings.IsRollResetKey(Key.Q, KeyModifiers.Control | KeyModifiers.Shift));
            Assert.True(WorldKeyboardBindings.IsRollResetKey(Key.E, KeyModifiers.Control | KeyModifiers.Shift));
            Assert.False(WorldKeyboardBindings.IsRollResetKey(Key.Q, KeyModifiers.Shift));
            Assert.False(WorldKeyboardBindings.IsRollResetKey(Key.E, KeyModifiers.Control));
        }

        [Fact]
        public void ActionKeysMatchTheOfficialThirdPersonBindings()
        {
            Assert.True(WorldKeyboardBindings.IsJumpKey(Key.E));
            Assert.True(WorldKeyboardBindings.IsJumpKey(Key.PageUp));
            Assert.True(WorldKeyboardBindings.IsDownKey(Key.C));
            Assert.True(WorldKeyboardBindings.IsDownKey(Key.PageDown));
            Assert.True(WorldKeyboardBindings.IsFlyKey(Key.F));
            Assert.True(WorldKeyboardBindings.IsFlyKey(Key.Home));
            Assert.True(WorldKeyboardBindings.IsStopKey(Key.Space));
            Assert.False(WorldKeyboardBindings.IsJumpKey(Key.W));
            Assert.False(WorldKeyboardBindings.IsStopKey(Key.E));
        }

        [Fact]
        public void ShiftCTogglesTheCrouchAndIsNotAHoldKey()
        {
            Assert.True(WorldKeyboardBindings.IsCrouchToggleKey(Key.C, KeyModifiers.Shift));
            Assert.False(WorldKeyboardBindings.IsCrouchToggleKey(Key.C, KeyModifiers.None));
            Assert.False(WorldKeyboardBindings.IsCrouchToggleKey(Key.C, KeyModifiers.Shift | KeyModifiers.Control));
            // The plain C push-down binding is unchanged.
            Assert.Null(WorldKeyboardBindings.MovementForKey(Key.C, shift: true));
            Assert.True(WorldKeyboardBindings.IsDownKey(Key.C));
        }

        [Theory]
        [InlineData(Key.W, KeyModifiers.None, WorldFlycamInput.Forward)]
        [InlineData(Key.S, KeyModifiers.None, WorldFlycamInput.Backward)]
        [InlineData(Key.A, KeyModifiers.None, WorldFlycamInput.Left)]
        [InlineData(Key.D, KeyModifiers.None, WorldFlycamInput.Right)]
        [InlineData(Key.E, KeyModifiers.None, WorldFlycamInput.Up)]
        [InlineData(Key.C, KeyModifiers.None, WorldFlycamInput.Down)]
        [InlineData(Key.Left, KeyModifiers.None, WorldFlycamInput.YawLeft)]
        [InlineData(Key.Right, KeyModifiers.None, WorldFlycamInput.YawRight)]
        [InlineData(Key.Up, KeyModifiers.None, WorldFlycamInput.PitchUp)]
        [InlineData(Key.Down, KeyModifiers.None, WorldFlycamInput.PitchDown)]
        [InlineData(Key.A, KeyModifiers.Alt, WorldFlycamInput.YawLeft)]
        [InlineData(Key.D, KeyModifiers.Alt, WorldFlycamInput.YawRight)]
        [InlineData(Key.W, KeyModifiers.Alt, WorldFlycamInput.Forward)]
        [InlineData(Key.E, KeyModifiers.Alt, WorldFlycamInput.PitchUp)]
        [InlineData(Key.C, KeyModifiers.Alt, WorldFlycamInput.PitchDown)]
        [InlineData(Key.W, KeyModifiers.Control | KeyModifiers.Alt, WorldFlycamInput.PitchUp)]
        [InlineData(Key.S, KeyModifiers.Control | KeyModifiers.Alt, WorldFlycamInput.PitchDown)]
        [InlineData(Key.A, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift, WorldFlycamInput.Left)]
        [InlineData(Key.W, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift, WorldFlycamInput.Up)]
        [InlineData(Key.Left, KeyModifiers.Alt, WorldFlycamInput.None)]
        public void OfficialFlycamKeysMapToTheFreeCamera(Key key, KeyModifiers modifiers, WorldFlycamInput expected)
        {
            Assert.Equal(expected, WorldKeyboardBindings.FlycamForKey(key, modifiers));
        }

        [Theory]
        [InlineData(Key.A, KeyModifiers.None, WorldCameraInput.OrbitLeft)]
        [InlineData(Key.Right, KeyModifiers.None, WorldCameraInput.OrbitRight)]
        [InlineData(Key.W, KeyModifiers.None, WorldCameraInput.ZoomIn)]
        [InlineData(Key.S, KeyModifiers.None, WorldCameraInput.ZoomOut)]
        [InlineData(Key.E, KeyModifiers.None, WorldCameraInput.OrbitUp)]
        [InlineData(Key.PageDown, KeyModifiers.None, WorldCameraInput.OrbitDown)]
        // Shift keeps the vertical camera keys but A/D become slide_left/right for vehicles.
        [InlineData(Key.W, KeyModifiers.Shift, WorldCameraInput.ZoomIn)]
        [InlineData(Key.E, KeyModifiers.Shift, WorldCameraInput.OrbitUp)]
        [InlineData(Key.C, KeyModifiers.Shift, WorldCameraInput.OrbitDown)]
        [InlineData(Key.A, KeyModifiers.Shift, WorldCameraInput.None)]
        [InlineData(Key.D, KeyModifiers.Shift, WorldCameraInput.None)]
        // Alt and Ctrl keep the third-person camera bindings.
        [InlineData(Key.W, KeyModifiers.Alt, WorldCameraInput.None)]
        public void OfficialSittingCameraKeysMapToTheOrbitCamera(Key key, KeyModifiers modifiers, WorldCameraInput expected)
        {
            Assert.Equal(expected, WorldKeyboardBindings.SittingCameraForKey(key, modifiers));
        }
    }
}
