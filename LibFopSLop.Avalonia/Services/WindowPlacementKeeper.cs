using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Opens every window where and as large as its kind was last (the official floaters' save_rect). One place for all of
    /// them: windows need no code of their own. A window that sizes itself or has a fixed size is left alone, and a modal one
    /// stays over its owner. The main window has its own code, because it also remembers being maximised.
    /// </summary>
    public static class WindowPlacementKeeper
    {
        private const double TitleBar = 40;

        private static ViewerSettings? s_settings;

        public static void Start(ViewerSettings settings)
        {
            var isFirst = s_settings is null;
            s_settings = settings;
            if (isFirst)
            {
                // Raised before the window is laid out and shown, so it does not jump
                Window.WindowOpenedEvent.AddClassHandler<Window>(static (window, _) => Restore(window));
            }
        }

        private static bool IsKept(Window window)
        {
            return window is not MainWindow && window.CanResize && window.SizeToContent == SizeToContent.Manual;
        }

        /// <summary>Large text needs more room: a window grows with it, as far as the screen goes, and scrolls after that.</summary>
        private static void GrowWithText(Window window)
        {
            var scale = TextSizes.Applied;
            if (window is MainWindow || scale <= 1 || ScreensOf(window) is not [var (area, screenScale), ..])
            {
                return;
            }

            FollowText(window, scale);
            if (window.SizeToContent == SizeToContent.Manual)
            {
                // Over its owner a tall one would begin above the screen
                window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            else
            {
                window.MaxHeight = (area.Height / screenScale) - TitleBar;
                if (window.Content is Control content and not ScrollViewer)
                {
                    window.Content = null;
                    window.Content = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
                }
            }
        }

        /// <param name="change">The new text size divided by the one the window has its size for.</param>
        public static void FollowText(Window window, double change)
        {
            if (window is MainWindow || window.WindowState != WindowState.Normal || ScreensOf(window) is not [var (area, screenScale), ..])
            {
                return;
            }

            if (window.SizeToContent is SizeToContent.Manual or SizeToContent.Height)
            {
                window.Width = Math.Max(window.MinWidth, Math.Min(window.Width * change, area.Width / screenScale));
            }

            if (window.SizeToContent is SizeToContent.Manual or SizeToContent.Width)
            {
                window.Height = Math.Max(window.MinHeight, Math.Min(window.Height * change, (area.Height / screenScale) - TitleBar));
            }
        }

        private static void Restore(Window window)
        {
            RoomForText.FitUnshown(window);
            GrowWithText(window);
            if (IsKept(window) == false || s_settings is not { } settings)
            {
                return;
            }

            window.Closing += static (sender, _) => Remember((Window)sender!);
            if (settings.WindowPlacements.TryGetValue(window.GetType().Name, out var saved) == false)
            {
                return;
            }

            var (width, height, place) = saved.ForText(TextSizes.Applied).Fit(ScreensOf(window));
            window.Width = Math.Max(window.MinWidth, width);
            window.Height = Math.Max(window.MinHeight, height);
            if (place is { } position && window.IsDialog == false && HasTwin(window) == false)
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Position = position;
            }
        }

        private static void Remember(Window window)
        {
            if (s_settings is not { } settings || window.WindowState != WindowState.Normal || window.IsVisible == false)
            {
                return;
            }

            var kind = window.GetType().Name;
            var position = window.Position;
            // Not the bounds: those of a window that closes with a new text size are still the old ones
            var width = double.IsNaN(window.Width) ? window.Bounds.Width : window.Width;
            var height = double.IsNaN(window.Height) ? window.Bounds.Height : window.Height;
            var now = new WindowPlacement(position.X, position.Y, Math.Round(width), Math.Round(height)) { Text = TextSizes.Applied };
            if (settings.WindowPlacements.TryGetValue(kind, out var before) == false || before != now)
            {
                settings.WindowPlacements[kind] = now;
                settings.Save();
            }
        }

        /// <summary>Another window of the kind is open, such as a second profile: on top of it this one would hide it.</summary>
        private static bool HasTwin(Window window)
        {
            // Not only the owner's windows: a chat window has no owner
            return global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                && desktop.Windows.Any(other => ReferenceEquals(other, window) == false && other.IsVisible && other.GetType() == window.GetType());
        }

        public static IReadOnlyList<(global::Avalonia.PixelRect Area, double Scale)> ScreensOf(Window window)
        {
            return window.Screens.All
                .OrderByDescending(static screen => screen.IsPrimary)
                .Select(static screen => (screen.WorkingArea, screen.Scaling))
                .ToArray();
        }
    }
}
