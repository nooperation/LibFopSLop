using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Nearby-chat gesture autocomplete (LLGestureAutocompleteHelper + LLFloaterGestureAutocompletePicker,
    /// llfloatergestureautocompletepicker.cpp; floater_gesture_autocomplete_picker.xml: trigger column 128 wide, then
    /// the gesture name). A line that starts with '/' and has one more character and no space lists the matching active
    /// gesture triggers above the box (llfloaterimnearbychat.cpp:566-591). Up/Down move the selection without wrapping,
    /// Tab fills in the trigger, Enter fills it in and lets the same keypress send the line, Escape hides, Left/Right are
    /// swallowed while the list is open. The row controls are created once and refilled.
    /// </summary>
    public sealed class GestureCompletionController
    {
        public const int MaxVisible = 6;

        private static readonly IBrush SelectedBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x40, 0x80, 0xFF));

        private readonly TextBox _box;
        private readonly Func<IReadOnlyList<ActiveGesture>?> _active;
        private readonly Func<bool> _enabled;
        private readonly Popup _popup;
        private readonly List<GestureAutocompleteRow> _results = new(GestureClient.MaxAutocompleteRows);
        private readonly Border[] _rows = new Border[MaxVisible];
        private readonly TextBlock[] _rowTrigger = new TextBlock[MaxVisible];
        private readonly TextBlock[] _rowName = new TextBlock[MaxVisible];
        private readonly TextBlock _footer;
        private int _total;
        private int _selected;
        private int _scroll;
        private bool _applying;

        public GestureCompletionController(TextBox box, string name, Func<IReadOnlyList<ActiveGesture>?> active, Func<bool> enabled)
        {
            _box = box;
            _active = active;
            _enabled = enabled;
            Name = name;
            var stack = new StackPanel { Spacing = 0 };
            for (var row = 0; row < MaxVisible; row++)
            {
                var index = row;
                _rowTrigger[row] = new TextBlock { Width = 128, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                _rowName[row] = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.85 };
                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                content.Children.Add(_rowTrigger[row]);
                content.Children.Add(_rowName[row]);
                var border = new Border { Padding = new Thickness(4, 1), CornerRadius = new CornerRadius(3), Child = content, Cursor = new Cursor(StandardCursorType.Hand) };
                border.PointerEntered += (_, _) => Select(_scroll + index);
                border.PointerPressed += (_, e) =>
                {
                    e.Handled = true;
                    Select(_scroll + index);
                    CommitSelected();
                };
                _rows[row] = border;
                stack.Children.Add(border);
            }

            _footer = new TextBlock { FontSize = 10, Opacity = 0.7, Margin = new Thickness(4, 2, 4, 0) };
            stack.Children.Add(_footer);
            var frame = new Border
            {
                Padding = new Thickness(3),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                MinWidth = 250,
                MaxWidth = 340,
                Child = stack,
            };
            frame.Bind(Border.BackgroundProperty, frame.GetResourceObservable("ViewerWindowBackground"));
            frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("ViewerPanelBorder"));
            frame.PointerWheelChanged += (_, e) =>
            {
                e.Handled = true;
                ScrollBy(e.Delta.Y > 0 ? -1 : 1);
            };
            _popup = new Popup
            {
                PlacementTarget = box,
                Placement = PlacementMode.TopEdgeAlignedLeft,
                IsLightDismissEnabled = false,
                Focusable = false,
                Child = frame,
            };
            if (box.Parent is Panel panel)
            {
                panel.Children.Add(_popup);
            }

            box.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty)
                {
                    Refresh();
                }
            };
            box.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (_box.IsFocused == false && _popup.IsPointerOver == false)
                {
                    Hide();
                }
            }, DispatcherPriority.Background);
        }

        /// <summary>"chat" or "world", for diagnostics.</summary>
        public string Name { get; }

        public bool IsOpen => _popup.IsOpen;

        public int Count => _results.Count;

        public int Total => _total;

        public int Selected => _selected;

        /// <summary>Raised after a trigger was filled in, with the trigger.</summary>
        public event Action<string>? Committed;

        /// <summary>The first <paramref name="count"/> listed triggers, for diagnostics.</summary>
        public string[] Peek(int count)
        {
            var result = new string[Math.Min(count, _results.Count)];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = _results[i].Trigger;
            }

            return result;
        }

        /// <summary>Window tunnel handler. Returns true when the open list consumed the key; Enter fills in the trigger and returns false so the line sends.</summary>
        public bool HandleKey(KeyEventArgs e)
        {
            if (IsOpen == false || e.KeyModifiers != KeyModifiers.None || ReferenceEquals(e.Source, _box) == false)
            {
                return false;
            }

            return HandleKey(e.Key);
        }

        public bool HandleKey(Key key)
        {
            if (IsOpen == false || _results.Count == 0)
            {
                return false;
            }

            switch (key)
            {
                case Key.Up:
                    Select(_selected - 1);
                    return true;
                case Key.Down:
                    Select(_selected + 1);
                    return true;
                case Key.Enter:
                    CommitSelected();
                    return false;
                case Key.Tab:
                    CommitSelected();
                    return true;
                case Key.Escape:
                    Hide();
                    return true;
                case Key.Left:
                case Key.Right:
                    return true;
                default:
                    return false;
            }
        }

        public void Hide()
        {
            _results.Clear();
            _total = 0;
            _selected = 0;
            if (_popup.IsOpen)
            {
                _popup.IsOpen = false;
            }
        }

        /// <summary>Re-evaluates the whole line (LLFloaterIMNearbyChat::onChatBoxKeystroke).</summary>
        public void Refresh()
        {
            if (_applying)
            {
                return;
            }

            var text = _box.Text;
            if (_box.IsFocused == false
                || string.IsNullOrEmpty(text)
                || text[0] != '/'
                || _enabled() == false
                || _active() is not { } active
                || GestureClient.BuildAutocompleteRows(active, text, _results, out _total) == false)
            {
                Hide();
                return;
            }

            // selectFirstItem on every rebuild.
            _selected = 0;
            _scroll = 0;
            Render();
            if (_popup.IsOpen == false)
            {
                _popup.IsOpen = true;
            }
        }

        private void Select(int index)
        {
            if (_results.Count == 0)
            {
                return;
            }

            _selected = Math.Clamp(index, 0, _results.Count - 1);
            if (_selected < _scroll)
            {
                _scroll = _selected;
            }
            else if (_selected >= _scroll + MaxVisible)
            {
                _scroll = _selected - MaxVisible + 1;
            }

            Render();
        }

        private void ScrollBy(int rows)
        {
            var scroll = Math.Clamp(_scroll + rows, 0, Math.Max(0, _results.Count - MaxVisible));
            if (scroll != _scroll)
            {
                _scroll = scroll;
                Render();
            }
        }

        private void Render()
        {
            for (var row = 0; row < MaxVisible; row++)
            {
                var index = _scroll + row;
                var border = _rows[row];
                if (index >= _results.Count)
                {
                    border.IsVisible = false;
                    continue;
                }

                var match = _results[index];
                border.IsVisible = true;
                border.Background = index == _selected ? SelectedBrush : Brushes.Transparent;
                _rowTrigger[row].Text = match.Trigger;
                _rowName[row].Text = match.Name;
            }

            // floater string showing_count, shown only when the 50-row cap cut the list.
            _footer.IsVisible = _total > _results.Count;
            if (_footer.IsVisible)
            {
                _footer.Text = $"Showing {_results.Count} of {_total}";
            }
        }

        private void CommitSelected()
        {
            if (_selected >= _results.Count)
            {
                return;
            }

            var trigger = _results[_selected].Trigger;
            var text = trigger + " ";
            _applying = true;
            try
            {
                _box.Text = text;
                _box.CaretIndex = text.Length;
            }
            finally
            {
                _applying = false;
            }

            Hide();
            _box.Focus();
            Committed?.Invoke(trigger);
        }
    }
}
