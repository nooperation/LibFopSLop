using Avalonia.Input;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Input
{
    /// <summary>The keyboard controls available while the World tab is selected.</summary>
    public static class WorldKeyboardBindings
    {
        public const Key JumpKey = Key.E;

        /// <summary>Maps WASD to the avatar's held movement controls; other keys return null.</summary>
        public static MovementControls? MovementForKey(Key key)
        {
            return key switch
            {
                Key.W => MovementControls.Forward,
                Key.S => MovementControls.Backward,
                Key.A => MovementControls.StrafeLeft,
                Key.D => MovementControls.StrafeRight,
                _ => null,
            };
        }

        public static bool IsJumpKey(Key key)
        {
            return key == JumpKey;
        }
    }
}
