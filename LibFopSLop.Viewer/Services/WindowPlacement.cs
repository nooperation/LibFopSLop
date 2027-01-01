using Avalonia;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Where a window was and how large: the place in screen pixels, the size in units that follow the screen's scale.</summary>
    public sealed record WindowPlacement(int X, int Y, double Width, double Height)
    {
        public bool IsMaximized { get; init; }

        /// <summary>The text size the window had this size for.</summary>
        public double Text { get; init; } = 1;

        /// <summary>As large as it has to be for another text size, to show as much as before.</summary>
        public WindowPlacement ForText(double text) => text == Text || Text <= 0
            ? this
            : this with { Width = Math.Round(Width * text / Text), Height = Math.Round(Height * text / Text), Text = text };

        // Enough of the title bar to take hold of
        private const int Grip = 80;
        private const int GripHeight = 30;

        /// <summary>
        /// The placement as it fits the screens there are now: no larger than the screen, and only with a place when its title
        /// bar can be reached there (a screen may be gone since). A null place leaves that to the caller.
        /// </summary>
        public (double Width, double Height, PixelPoint? Place) Fit(IReadOnlyList<(PixelRect Area, double Scale)> screens)
        {
            foreach (var (area, scale) in screens)
            {
                var pixels = (int)Math.Min(Width * scale, area.Width);
                var isReachable = Y >= area.Y && Y + GripHeight <= area.Bottom && X + pixels >= area.X + Grip && X + Grip <= area.Right;
                if (isReachable)
                {
                    return (Math.Min(Width, area.Width / scale), Math.Min(Height, area.Height / scale), new PixelPoint(X, Y));
                }
            }

            if (screens.Count == 0)
            {
                return (Width, Height, null);
            }

            var (first, firstScale) = screens[0];
            return (Math.Min(Width, first.Width / firstScale), Math.Min(Height, first.Height / firstScale), null);
        }
    }
}
