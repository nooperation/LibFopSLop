using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Tells a screen reader what changes while the focus stays in a text box: the chosen row of a list below it, or how much a
    /// filter found. It is said from the window in use, in which an invisible status line is made.
    /// </summary>
    public static class SayAside
    {
        private static readonly TimeSpan s_settled = TimeSpan.FromMilliseconds(300);
        private static readonly TimeSpan s_sameAgain = TimeSpan.FromSeconds(3);

        /// <summary>The list that shows what the filter in this text box found.</summary>
        public static readonly AttachedProperty<ItemsControl?> FoundInProperty =
            AvaloniaProperty.RegisterAttached<TextBox, ItemsControl?>("FoundIn", typeof(SayAside));

        private static readonly AttachedProperty<Speaker?> s_speakerProperty =
            AvaloniaProperty.RegisterAttached<TopLevel, Speaker?>("Speaker", typeof(SayAside));

        static SayAside()
        {
            FoundInProperty.Changed.AddClassHandler<TextBox>(static (box, e) =>
            {
                box.TextChanged -= OnFilterChanged;
                if (e.NewValue is ItemsControl)
                {
                    box.TextChanged += OnFilterChanged;
                }
            });
        }

        public static ItemsControl? GetFoundIn(TextBox box) => box.GetValue(FoundInProperty);

        public static void SetFoundIn(TextBox box, ItemsControl? list) => box.SetValue(FoundInProperty, list);

        /// <summary>Says the text once nothing else came for a moment; of fast changes only the last is worth hearing.</summary>
        public static void Say(Visual near, string text) => Say(near, () => text);

        /// <param name="text">Asked when it is time to say it; empty says nothing.</param>
        public static void Say(Visual near, Func<string> text)
        {
            if (TopLevel.GetTopLevel(near) is not { } top)
            {
                return;
            }

            if (top.GetValue(s_speakerProperty) is not { } speaker)
            {
                if (OverlayLayer.GetOverlayLayer(near) is not { } layer)
                {
                    return;
                }

                speaker = new Speaker(layer);
                top.SetValue(s_speakerProperty, speaker);
            }

            speaker.Say(text);
        }

        /// <summary>A row and its place, as a list with the focus would have it said.</summary>
        public static string Row(string name, int index, int count) => $"{name}, {index + 1} of {count}";

        public static string Found(int count) => count == 0 ? "Nothing found" : $"{count:N0} found";

        private static void OnFilterChanged(object? sender, TextChangedEventArgs e)
        {
            // Not for the whole list again after the filter was emptied
            if (sender is TextBox box && GetFoundIn(box) is { } list)
            {
                Say(box, () => string.IsNullOrWhiteSpace(box.Text) ? string.Empty : Found(list.ItemCount));
            }
        }

        private sealed class Speaker
        {
            private readonly TextBlock _line = new() { Width = 1, Height = 1, Opacity = 0, IsHitTestVisible = false };
            private readonly DispatcherTimer _timer;
            private Func<string>? _next;
            private string _said = string.Empty;
            private long _saidAt;

            public Speaker(OverlayLayer layer)
            {
                AutomationProperties.SetLiveSetting(_line, AutomationLiveSetting.Polite);
                layer.Children.Add(_line);
                _timer = new DispatcherTimer { Interval = s_settled };
                _timer.Tick += (_, _) =>
                {
                    _timer.Stop();
                    var text = _next?.Invoke() ?? string.Empty;
                    _next = null;
                    // With every letter of a word the same row may be the first again
                    if (text.Length > 0 && (text != _said || Environment.TickCount64 - _saidAt > s_sameAgain.TotalMilliseconds))
                    {
                        _said = text;
                        _saidAt = Environment.TickCount64;
                        // The same words again would be no change
                        _line.Text = _line.Text == text ? text + '\u200b' : text;
                    }
                };
            }

            public void Say(Func<string> text)
            {
                _next = text;
                _timer.Stop();
                _timer.Start();
            }
        }
    }
}
