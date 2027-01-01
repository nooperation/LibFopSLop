using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Escape closes every window, as its close button does. One place for all of them: fifteen had forgotten it, and who cannot
    /// see the close button looks for it with the keyboard.
    /// </summary>
    public static class EscapeCloses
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

        /// <summary>A chat is where people type: a stray Escape would take away what they see. Ctrl+W closes its window.</summary>
        private static bool IsClosedBy(Window window) => window is not (MainWindow or ChatWindow);

        private static void OnKeyDown(Window window, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || IsClosedBy(window) == false)
            {
                return;
            }

            // The window's own handlers and its Cancel button come after this one, and go first
            Dispatcher.UIThread.Post(() =>
            {
                if (e.Handled == false && window.IsVisible)
                {
                    window.Close();
                }
            });
        }
    }
}
