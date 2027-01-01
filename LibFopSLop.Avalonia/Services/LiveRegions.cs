using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Has Windows told about every change of a status line. Avalonia tells only about controls a screen reader has looked at
    /// before, and it does not look at a line that never has the focus: most of them were silent.
    /// </summary>
    public static class LiveRegions
    {
        // There is no public way to have it made without a client asking for it
        private static readonly MethodInfo? s_getNode = Type.GetType("Avalonia.Win32.Automation.AutomationNode, Avalonia.Win32.Automation")?
            .GetMethod("GetOrCreate", BindingFlags.Public | BindingFlags.Static, [typeof(AutomationPeer)]);

        private const long JustNow = 200;
        private static readonly AttachedProperty<long> s_changedAtProperty = AvaloniaProperty.RegisterAttached<Control, long>("LiveChangedAt", typeof(LiveRegions));
        private static readonly AttachedProperty<long> s_toldAtProperty = AvaloniaProperty.RegisterAttached<Control, long>("LiveToldAt", typeof(LiveRegions));
        private const int MostAtOpening = 2;
        private static readonly TimeSpan s_afterTitle = TimeSpan.FromMilliseconds(700);
        private static readonly TimeSpan s_answerTime = TimeSpan.FromSeconds(1);
        private static long s_lastCommand;
        private static readonly TimeSpan s_together = TimeSpan.FromSeconds(1);
        private static readonly List<WeakReference<TextBlock>> s_changed = [];
        private static bool s_isStarted;

        /// <summary>Whether this version of Avalonia still has what this needs.</summary>
        internal static bool IsPossible => s_getNode is not null;

        public static void Start()
        {
            if (s_isStarted || OperatingSystem.IsWindows() == false || IsPossible == false)
            {
                return;
            }

            s_isStarted = true;
            Control.LoadedEvent.AddClassHandler<Control>(static (control, _) =>
            {
                if (IsLive(control) && control.IsEffectivelyVisible)
                {
                    Connect(control);
                }
            });
            InputElement.KeyDownEvent.AddClassHandler<Window>(static (_, e) => OnKey(e), RoutingStrategies.Tunnel, handledEventsToo: true);
            InputElement.PointerReleasedEvent.AddClassHandler<Window>(static (_, _) => s_lastCommand = Environment.TickCount64, RoutingStrategies.Tunnel, handledEventsToo: true);
            // A screen reader presses a button without a key. Here on the button itself, which comes before what the button does
            Button.ClickEvent.AddClassHandler<Button>(static (_, _) => s_lastCommand = Environment.TickCount64, RoutingStrategies.Bubble, handledEventsToo: true);
            MenuItem.ClickEvent.AddClassHandler<MenuItem>(static (_, _) => s_lastCommand = Environment.TickCount64, RoutingStrategies.Bubble, handledEventsToo: true);
            Window.WindowOpenedEvent.AddClassHandler<Window>(static (window, _) => OnOpened(window));
            TextBlock.TextProperty.Changed.AddClassHandler<TextBlock>(static (line, _) =>
            {
                if (IsLive(line) && line.IsLoaded)
                {
                    line.SetValue(s_changedAtProperty, Environment.TickCount64);
                    s_changed.RemoveAll(other => other.TryGetTarget(out var target) == false || ReferenceEquals(target, line) || IsOfNow(target) == false);
                    s_changed.Add(new WeakReference<TextBlock>(line));
                    // Of a connected line Avalonia tells the change itself
                    if (IsConnected(line) == false)
                    {
                        Dispatcher.UIThread.Post(() => Tell(line), DispatcherPriority.Background);
                    }
                }
            });
            // An error line is hidden until there is an error, and its text is set before it is shown
            Visual.IsVisibleProperty.Changed.AddClassHandler<Control>(static (control, e) =>
            {
                // The same error again is no change of the text
                if (e.NewValue is true && IsLive(control) && control.IsLoaded
                    && (IsConnected(control) == false || Environment.TickCount64 - control.GetValue(s_changedAtProperty) > JustNow))
                {
                    Dispatcher.UIThread.Post(() => Tell(control), DispatcherPriority.Background);
                }
            });
        }

        /// <summary>Writing and moving about ask for no answer; a pressed button and a key for an action do.</summary>
        private static void OnKey(KeyEventArgs e)
        {
            var isWriting = e.Source is TextBox;
            if (e.Key is Key.Enter
                || (e.Key is Key.Space or Key.Delete && isWriting == false)
                || e.Key is >= Key.F1 and <= Key.F12
                || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) is KeyModifiers.Control or KeyModifiers.Alt)
            {
                s_lastCommand = Environment.TickCount64;
            }
        }

        /// <summary>
        /// Puts a text in a status line. The same text again is no change, which nobody would hear: who presses a button a second
        /// time has to be told that it is still so. Not for what a clock writes there again and again.
        /// </summary>
        public static void Show(this TextBlock line, string? text)
        {
            if (string.Equals(line.Text, text, StringComparison.Ordinal) == false)
            {
                line.Text = text;
            }
            else if (s_isStarted && string.IsNullOrWhiteSpace(text) == false && IsLive(line) && Environment.TickCount64 - s_lastCommand < s_answerTime.TotalMilliseconds)
            {
                line.SetValue(s_changedAtProperty, Environment.TickCount64);
                Dispatcher.UIThread.Post(() => Tell(line), DispatcherPriority.Background);
            }
        }

        /// <summary>
        /// A line that had its text from the beginning never changes, and is never told: why a list is empty, for example. It is said
        /// once after the window and its first control.
        /// </summary>
        private static void OnOpened(Window window)
        {
            if (window is not MainWindow)
            {
                DispatcherTimer.RunOnce(
                    () =>
                    {
                        if (window is { IsVisible: true, IsActive: true })
                        {
                            SayAside.Say(window, () => Sentences(Untold(window)));
                        }
                    },
                    s_afterTitle);
            }
        }

        /// <summary>One after the other, with a pause between those that have no full stop.</summary>
        internal static string Sentences(IEnumerable<string> texts) =>
            string.Join(" ", texts.Select(static text => text[^1] is '.' or '!' or '?' or ':' or '…' ? text : text + "."));

        private static IEnumerable<string> Untold(Window window) => window.GetVisualDescendants().OfType<TextBlock>()
            .Where(static line => IsLive(line) && line.IsEffectivelyVisible && string.IsNullOrWhiteSpace(line.Text) == false
                && line.GetValue(s_changedAtProperty) == 0 && line.GetValue(s_toldAtProperty) == 0)
            .Select(static line => line.Text!.Trim())
            .Distinct()
            .Take(MostAtOpening);

        /// <summary>Whether a line of the window in use has just got this text, so that it is being said.</summary>
        public static bool IsSaying(string text) => s_changed.Exists(other => other.TryGetTarget(out var line) && IsOfNow(line)
            && line.IsEffectivelyVisible && TopLevel.GetTopLevel(line) is Window { IsActive: true }
            && string.Equals(line.Text?.Replace('\r', ' ').Replace('\n', ' ').Trim(), text, StringComparison.Ordinal));

        private static bool IsOfNow(TextBlock line) => Environment.TickCount64 - line.GetValue(s_changedAtProperty) < s_together.TotalMilliseconds;

        private static bool IsLive(Control control) => AutomationProperties.GetLiveSetting(control) != AutomationLiveSetting.Off;

        /// <summary>Whether its parents lead to the window. Those of a control that is or was hidden do not.</summary>
        private static bool IsConnected(Control control)
        {
            var peer = ControlAutomationPeer.FromElement(control);
            var root = peer?.GetVisualRoot();
            while (peer is not null && ReferenceEquals(peer, root) == false)
            {
                peer = peer.GetParent();
            }

            return peer is not null;
        }

        private static void Tell(Control control)
        {
            // The text and the visibility often change together, which is one thing to say
            if (control.IsLoaded == false || control.IsEffectivelyVisible == false || Environment.TickCount64 - control.GetValue(s_toldAtProperty) < JustNow)
            {
                return;
            }

            control.SetValue(s_toldAtProperty, Environment.TickCount64);
            Connect(control);
            var peer = ControlAutomationPeer.CreatePeerForElement(control);
            if (string.IsNullOrWhiteSpace(peer.GetName()) == false)
            {
                peer.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, null, peer.GetName());
            }
        }

        private static void Connect(Control control)
        {
            // A parent sets itself in the children it finds; one that was hidden keeps none until then
            foreach (var parent in control.GetVisualAncestors().OfType<Control>().Reverse())
            {
                ControlAutomationPeer.CreatePeerForElement(parent).GetChildren();
            }

            try
            {
                s_getNode?.Invoke(null, [ControlAutomationPeer.CreatePeerForElement(control)]);
            }
            catch (TargetInvocationException exception)
            {
                // Without it the line is silent, which is no reason to end the program
                DiagnosticsHub.Record("window", "A status line could not be made known to screen readers.", new { control.Name, error = exception.InnerException?.Message });
            }
        }
    }
}
