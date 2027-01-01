using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Windows that others bring about, such as offers and the questions of scripts, must not take the keyboard from who is writing:
    /// the rest of the sentence would go into them, and a space would press the button that has the focus. Meanwhile they open
    /// beside the work, and Ctrl+F6 goes to them.
    /// </summary>
    public static class Interruption
    {
        /// <summary>Who has begun a text thinks about it for that long.</summary>
        internal static readonly TimeSpan WritingPause = TimeSpan.FromSeconds(30);

        /// <summary>A key that is held to walk repeats all the time.</summary>
        internal static readonly TimeSpan WalkingPause = TimeSpan.FromSeconds(2);

        private static readonly TimeSpan s_step = TimeSpan.FromMilliseconds(500);
        private static readonly AttachedProperty<bool> s_isWaitingProperty = AvaloniaProperty.RegisterAttached<Window, bool>("IsWaiting", typeof(Interruption));
        private static long? s_lastKey;
        private static bool s_isStarted;

        public static void Start()
        {
            if (s_isStarted == false)
            {
                s_isStarted = true;
                InputElement.KeyDownEvent.AddClassHandler<Window>(static (_, _) => s_lastKey = Environment.TickCount64, RoutingStrategies.Tunnel, handledEventsToo: true);
                // Who clicks has turned to something else
                InputElement.PointerPressedEvent.AddClassHandler<Window>(static (_, _) => s_lastKey = null, RoutingStrategies.Tunnel, handledEventsToo: true);
            }
        }

        /// <summary>Whether somebody is writing or walking right now.</summary>
        public static bool IsBusy => s_lastKey is { } last
            && (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.FirstOrDefault(static window => window.IsActive) is { } active
            && active.FocusManager?.GetFocusedElement() is { } focused
            && IsInterrupting(
                TimeSpan.FromMilliseconds(Environment.TickCount64 - last),
                focused is TextBox { IsReadOnly: false, Text.Length: > 0 },
                focused is WorldViewport);

        internal static bool IsInterrupting(TimeSpan sinceKey, bool isInText, bool isInWorld) =>
            (isInText && sinceKey < WritingPause) || (isInWorld && sinceKey < WalkingPause);

        /// <summary>Opens a window nobody here asked for.</summary>
        /// <param name="what">What a screen reader is told when the window does not become the active one.</param>
        public static void Show(Window window, Window owner, AnnouncementService? announcer, string what)
        {
            if (IsBusy)
            {
                window.ShowActivated = false;
                window.SetValue(s_isWaitingProperty, true);
                window.Activated += static (sender, _) => (sender as Window)?.ClearValue(s_isWaitingProperty);
                announcer?.Announce($"{what} is waiting. Ctrl+F6 goes there.");
                DiagnosticsHub.Record("window", "A window opened beside the work.", new { type = window.GetType().Name, window.Title });
            }

            window.Show(owner);
        }

        /// <summary>Whether it opened beside the work, and nobody has gone to it yet.</summary>
        public static bool IsWaiting(Window window) => window.GetValue(s_isWaitingProperty);

        /// <summary>A question that stops everything else cannot open beside the work. It waits for a pause, in any window.</summary>
        public static async Task UntilFreeAsync()
        {
            while (IsBusy || (s_lastKey is { } last && Environment.TickCount64 - last < WalkingPause.TotalMilliseconds))
            {
                await Task.Delay(s_step);
            }
        }

        /// <summary>
        /// The control a window begins at, once it is the active one. Before that it would take the keys from the window in use:
        /// Avalonia has one focus for all windows.
        /// </summary>
        public static void BeginAt(Window window, Control first)
        {
            void OnActivated(object? sender, EventArgs e)
            {
                window.Activated -= OnActivated;
                Dispatcher.UIThread.Post(() => first.Focus(), DispatcherPriority.Loaded);
            }

            window.Activated += OnActivated;
        }
    }
}
