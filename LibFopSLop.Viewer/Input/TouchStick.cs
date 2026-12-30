using Avalonia;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Input
{
    /// <summary>The walking stick on the screen: which way it is pushed.</summary>
    internal static class TouchStick
    {
        /// <summary>Nearer to the middle than this part of the radius it does nothing.</summary>
        private const double Rest = 0.3;

        // The sine of 22.5 degrees: eight directions of the same width
        private const double Sector = 0.3827;

        /// <summary>
        /// Up walks, down walks backwards and sideways turns, as the arrow keys do: one thumb is enough to go anywhere.
        /// </summary>
        /// <param name="push">From the middle, as a part of the radius; down is positive.</param>
        public static MovementControls ControlsFor(Vector push)
        {
            if (push.Length < Rest)
            {
                return MovementControls.None;
            }

            var direction = push / push.Length;
            var controls = MovementControls.None;
            if (Math.Abs(direction.Y) > Sector)
            {
                controls |= direction.Y < 0 ? MovementControls.Forward : MovementControls.Backward;
            }

            if (Math.Abs(direction.X) > Sector)
            {
                controls |= direction.X < 0 ? MovementControls.TurnLeft : MovementControls.TurnRight;
            }

            return controls;
        }
    }
}
