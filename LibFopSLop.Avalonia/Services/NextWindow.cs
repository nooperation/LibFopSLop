using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Ctrl+F6 goes to the next window of the viewer, with Shift to the one before. Some open beside the work without taking the
    /// keyboard, and Alt+Tab goes through those of all programs.
    /// </summary>
    public static class NextWindow
    {
        private static bool s_isStarted;

        public static void Start()
        {
            if (s_isStarted == false)
            {
                s_isStarted = true;
                InputElement.KeyDownEvent.AddClassHandler<Window>(static (window, e) => OnKeyDown(window, e), RoutingStrategies.Bubble);
            }
        }

        private static void OnKeyDown(Window window, KeyEventArgs e)
        {
            if (e.Key != Key.F6 || (e.KeyModifiers & ~KeyModifiers.Shift) != KeyModifiers.Control)
            {
                return;
            }

            // In the order they were opened. Windows under a question cannot be used
            var windows = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows
                .Where(static other => other is { IsVisible: true, IsEnabled: true } && other.OwnedWindows.Any(static owned => owned.IsDialog) == false)
                .ToArray() ?? [];
            var index = Array.IndexOf(windows, window);
            if (index < 0 || windows.Length < 2)
            {
                return;
            }

            e.Handled = true;
            var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? windows.Length - 1 : 1;
            // What opened while somebody was writing comes first
            var next = Array.Find(windows, Interruption.IsWaiting) ?? windows[(index + step) % windows.Length];
            if (next.WindowState == WindowState.Minimized)
            {
                next.WindowState = WindowState.Normal;
            }

            next.Activate();
        }
    }
}
