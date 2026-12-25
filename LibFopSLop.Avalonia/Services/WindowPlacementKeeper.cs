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

        private static void Restore(Window window)
        {
            if (IsKept(window) == false || s_settings is not { } settings)
            {
                return;
            }

            window.Closing += static (sender, _) => Remember((Window)sender!);
            if (settings.WindowPlacements.TryGetValue(window.GetType().Name, out var saved) == false)
            {
                return;
            }

            var (width, height, place) = saved.Fit(ScreensOf(window));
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
            var now = new WindowPlacement(position.X, position.Y, Math.Round(window.Bounds.Width), Math.Round(window.Bounds.Height));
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
