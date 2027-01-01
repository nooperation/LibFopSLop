using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// A list of two columns above a chat box that fills in what is being typed. Up and Down move without wrapping, Tab and Enter
    /// fill in, Escape hides, Left and Right are swallowed while it is open. The row controls are created once and refilled.
    /// </summary>
    public abstract class CompletionListController
    {
        public const int MaxVisible = 6;

        private static readonly IBrush SelectedBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x40, 0x80, 0xFF));

        private readonly Popup _popup;
        private readonly Border[] _rows = new Border[MaxVisible];
        private readonly TextBlock[] _first = new TextBlock[MaxVisible];
        private readonly TextBlock[] _second = new TextBlock[MaxVisible];
        private readonly TextBlock _footer;
        private int _scroll;
        private bool _applying;

        protected CompletionListController(TextBox box, string name, bool followsCaret)
        {
            Box = box;
            Name = name;
            var stack = new StackPanel { Spacing = 0 };
            for (var row = 0; row < MaxVisible; row++)
            {
                var index = row;
                _first[row] = new TextBlock { MinWidth = 128, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                _second[row] = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.85 };
                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                content.Children.Add(_first[row]);
                content.Children.Add(_second[row]);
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

            _footer = new TextBlock { Opacity = 0.7, Margin = new Thickness(4, 2, 4, 0) }.InSize(12);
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
                if (e.Property == TextBox.TextProperty || (followsCaret && e.Property == TextBox.CaretIndexProperty))
                {
                    Refresh();
                }
            };
            box.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (Box.IsFocused == false && _popup.IsPointerOver == false)
                {
                    Hide();
                }
            }, DispatcherPriority.Background);
        }

        protected TextBox Box { get; }

        /// <summary>"chat" or "world", for diagnostics.</summary>
        public string Name { get; }

        public bool IsOpen => _popup.IsOpen;

        public abstract int Count { get; }

        /// <summary>How many there are with those the list has no room for.</summary>
        public abstract int Total { get; }

        public int Selected { get; private set; }

        /// <summary>The first <paramref name="count"/> rows, for diagnostics.</summary>
        public string[] Peek(int count)
        {
            var result = new string[Math.Min(count, Count)];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = RowAt(i).First;
            }

            return result;
        }

        /// <summary>Window tunnel handler. Returns true when the open list consumed the key.</summary>
        public bool HandleKey(KeyEventArgs e)
        {
            if (IsOpen == false || e.KeyModifiers != KeyModifiers.None || ReferenceEquals(e.Source, Box) == false)
            {
                return false;
            }

            return HandleKey(e.Key);
        }

        public bool HandleKey(Key key)
        {
            if (IsOpen == false || Count == 0)
            {
                return false;
            }

            switch (key)
            {
                case Key.Up:
                    Select(Selected - 1);
                    return true;
                case Key.Down:
                    Select(Selected + 1);
                    return true;
                case Key.Enter:
                    CommitSelected();
                    return ConsumesEnter;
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
            Clear();
            Selected = 0;
            if (_popup.IsOpen)
            {
                _popup.IsOpen = false;
            }
        }

        /// <summary>Looks at the box again.</summary>
        public void Refresh()
        {
            if (_applying)
            {
                return;
            }

            if (Box.IsFocused == false || Box.Text is not { Length: > 0 } text || Fill(text) == false)
            {
                Hide();
                return;
            }

            // selectFirstItem on every rebuild.
            Selected = 0;
            _scroll = 0;
            Render();
            SaySelected();
            if (_popup.IsOpen == false)
            {
                _popup.IsOpen = true;
            }
        }

        /// <summary>False lets the Enter that filled in the text send the line too.</summary>
        protected abstract bool ConsumesEnter { get; }

        /// <summary>Lists what fits the text; false when there is nothing to show.</summary>
        protected abstract bool Fill(string text);

        protected abstract void Clear();

        protected abstract (string First, string Second) RowAt(int index);

        /// <summary>Puts a row's text into the box with <see cref="Apply"/>.</summary>
        protected abstract void Commit(int index);

        protected void Apply(string text, int caret)
        {
            _applying = true;
            try
            {
                Box.Text = text;
                Box.CaretIndex = caret;
            }
            finally
            {
                _applying = false;
            }

            Hide();
            Box.Focus();
        }

        private void CommitSelected()
        {
            if (Selected < Count)
            {
                Commit(Selected);
            }
        }

        private void Select(int index)
        {
            if (Count == 0)
            {
                return;
            }

            var before = Selected;
            Selected = Math.Clamp(index, 0, Count - 1);
            if (Selected < _scroll)
            {
                _scroll = Selected;
            }
            else if (Selected >= _scroll + MaxVisible)
            {
                _scroll = Selected - MaxVisible + 1;
            }

            Render();
            if (Selected != before)
            {
                SaySelected();
            }
        }

        /// <summary>The focus stays in the chat box.</summary>
        private void SaySelected() => SayAside.Say(Box, () =>
        {
            if (IsOpen == false || Selected >= Count)
            {
                return string.Empty;
            }

            var (first, second) = RowAt(Selected);
            return SayAside.Row(second.Length == 0 ? first : $"{first}, {second}", Selected, Count);
        });

        private void ScrollBy(int rows)
        {
            var scroll = Math.Clamp(_scroll + rows, 0, Math.Max(0, Count - MaxVisible));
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
                if (index >= Count)
                {
                    border.IsVisible = false;
                    continue;
                }

                var (first, second) = RowAt(index);
                border.IsVisible = true;
                border.Background = index == Selected ? SelectedBrush : Brushes.Transparent;
                _first[row].Text = first;
                _second[row].Text = second;
            }

            // floater string showing_count.
            _footer.IsVisible = Total > Count;
            if (_footer.IsVisible)
            {
                _footer.Text = $"Showing {Count} of {Total}";
            }
        }
    }
}
