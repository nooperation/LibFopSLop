using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Emoji autocomplete for a chat text box (LLEmojiHelper + LLFloaterEmojiComplete/LLPanelEmojiComplete,
    /// llpanelemojicomplete.cpp; floater_emoji_complete.xml: vertical, max_visible 7). Typing ':' and at least two
    /// shortcode characters shows the matching emoji above the box; a complete ":code:" commits at once
    /// (LLEmojiHelper::showHelper). Up/Left and Down/Right move the selection (wrapping), Home/End/PageUp/PageDown jump,
    /// Enter or a click inserts, Escape hides. The row controls are created once and refilled, so a keystroke costs one
    /// dictionary scan into a reused list.
    /// </summary>
    public sealed class EmojiCompletionController
    {
        public const int MaxVisible = 7;

        private static readonly IBrush SelectedBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x40, 0x80, 0xFF));

        private readonly TextBox _box;
        private readonly Popup _popup;
        private readonly List<EmojiCompletion> _results = new(64);
        private readonly Border[] _rows = new Border[MaxVisible];
        private readonly TextBlock[] _rowEmoji = new TextBlock[MaxVisible];
        private readonly Run[] _rowBefore = new Run[MaxVisible];
        private readonly Run[] _rowMatch = new Run[MaxVisible];
        private readonly Run[] _rowAfter = new Run[MaxVisible];
        private readonly TextBlock _footer;
        private int _selected;
        private int _scroll;
        private int _codeStart;
        private bool _applying;

        public EmojiCompletionController(TextBox box, string name)
        {
            _box = box;
            Name = name;
            var stack = new StackPanel { Spacing = 0 };
            for (var row = 0; row < MaxVisible; row++)
            {
                var index = row;
                _rowEmoji[row] = new TextBlock { MinWidth = 30, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center }.InSize(18);
                _rowBefore[row] = new Run();
                _rowMatch[row] = new Run { FontWeight = FontWeight.Bold };
                _rowAfter[row] = new Run();
                var code = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                code.Inlines!.Add(_rowBefore[row]);
                code.Inlines.Add(_rowMatch[row]);
                code.Inlines.Add(_rowAfter[row]);
                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                content.Children.Add(_rowEmoji[row]);
                content.Children.Add(code);
                var border = new Border { Padding = new Thickness(4, 1), CornerRadius = new CornerRadius(3), Child = content, Cursor = new Cursor(StandardCursorType.Hand) };
                border.PointerEntered += (_, _) => Select(_scroll + index, scroll: false);
                border.PointerPressed += (_, e) =>
                {
                    e.Handled = true;
                    Select(_scroll + index, scroll: false);
                    CommitSelected();
                };
                _rows[row] = border;
                stack.Children.Add(border);
            }

            _footer = new TextBlock { Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(4, 2, 4, 0) }.InSize(12);
            stack.Children.Add(_footer);
            var frame = new Border
            {
                Padding = new Thickness(4),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                MinWidth = 220,
                MaxWidth = 320,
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
                if (e.Property == TextBox.TextProperty || e.Property == TextBox.CaretIndexProperty)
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

        public int Selected => _selected;

        /// <summary>Raised after an emoji replaced the typed shortcode, with the emoji and whether it was the full-code shortcut.</summary>
        public event Action<EmojiEntry, bool>? Committed;

        /// <summary>The first <paramref name="count"/> match shortcodes, for diagnostics.</summary>
        public string[] Peek(int count)
        {
            var result = new string[Math.Min(count, _results.Count)];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = _results[i].Emoji.Name;
            }

            return result;
        }

        /// <summary>Window tunnel handler: true when the key was consumed by the open popup (LLFloaterEmojiComplete::handleKey).</summary>
        public bool HandleKey(KeyEventArgs e)
        {
            if (IsOpen == false || _results.Count == 0 || e.KeyModifiers != KeyModifiers.None || ReferenceEquals(e.Source, _box) == false)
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
                case Key.Escape:
                    Hide();
                    return true;
                case Key.Home:
                    Select(0, scroll: true);
                    return true;
                case Key.End:
                    Select(_results.Count - 1, scroll: true);
                    return true;
                case Key.PageDown:
                    Select(Math.Min(_selected + MaxVisible, _results.Count - 1), scroll: true);
                    return true;
                case Key.PageUp:
                    Select(Math.Max(_selected - MaxVisible, 0), scroll: true);
                    return true;
                case Key.Left:
                case Key.Up:
                    Select(_selected > 0 ? _selected - 1 : _results.Count - 1, scroll: true);
                    return true;
                case Key.Right:
                case Key.Down:
                    Select(_selected < _results.Count - 1 ? _selected + 1 : 0, scroll: true);
                    return true;
                case Key.Enter:
                    CommitSelected();
                    return true;
                default:
                    return false;
            }
        }

        public void Hide()
        {
            _results.Clear();
            _selected = 0;
            if (_popup.IsOpen)
            {
                _popup.IsOpen = false;
            }
        }

        /// <summary>Re-evaluates the text before the caret (LLTextEditor::tryToShowEmojiHelper).</summary>
        public void Refresh()
        {
            if (_applying)
            {
                return;
            }

            var text = _box.Text ?? string.Empty;
            var caret = Math.Clamp(_box.CaretIndex, 0, text.Length);
            if (_box.IsFocused == false || EmojiDictionary.IsCursorInEmojiCode(text, caret, out var start) == false)
            {
                Hide();
                return;
            }

            var dictionary = EmojiDictionary.Instance;
            var part = text.Substring(start, caret - start);
            if (dictionary.TryGetByShortCode(part, out var exact))
            {
                Replace(start, caret, exact);
                Committed?.Invoke(exact, true);
                return;
            }

            var previous = _selected < _results.Count ? _results[_selected].Emoji : null;
            dictionary.FindByShortCode(part, _results);
            if (_results.Count == 0)
            {
                Hide();
                return;
            }

            _codeStart = start;
            // Keep the highlighted emoji when it still matches (LLPanelEmojiComplete::setEmojiHint).
            _selected = 0;
            if (previous is not null)
            {
                for (var i = 1; i < _results.Count; i++)
                {
                    if (ReferenceEquals(_results[i].Emoji, previous))
                    {
                        _selected = i;
                        break;
                    }
                }
            }

            _scroll = Math.Clamp(_selected - MaxVisible + 1, 0, Math.Max(0, _results.Count - MaxVisible));
            Render();
            SaySelected();
            if (_popup.IsOpen == false)
            {
                _popup.IsOpen = true;
            }
        }

        private void Select(int index, bool scroll)
        {
            if (_results.Count == 0)
            {
                return;
            }

            _selected = Math.Clamp(index, 0, _results.Count - 1);
            if (scroll)
            {
                if (_selected < _scroll)
                {
                    _scroll = _selected;
                }
                else if (_selected >= _scroll + MaxVisible)
                {
                    _scroll = _selected - MaxVisible + 1;
                }

                SaySelected();
            }

            Render();
        }

        /// <summary>The focus stays in the chat box.</summary>
        private void SaySelected() => SayAside.Say(_box, () =>
            IsOpen && _selected < _results.Count ? SayAside.Row(_results[_selected].Emoji.Name.Trim(':').Replace('_', ' '), _selected, _results.Count) : string.Empty);

        private void ScrollBy(int rows)
        {
            var limit = Math.Max(0, _results.Count - MaxVisible);
            var scroll = Math.Clamp(_scroll + rows, 0, limit);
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
                var code = match.Emoji.Name;
                var begin = Math.Clamp(match.Begin, 0, code.Length);
                var end = Math.Clamp(match.End, begin, code.Length);
                border.IsVisible = true;
                border.Background = index == _selected ? SelectedBrush : Brushes.Transparent;
                _rowEmoji[row].Text = match.Emoji.Character;
                _rowBefore[row].Text = code[..begin];
                _rowMatch[row].Text = code[begin..end];
                _rowAfter[row].Text = code[end..];
            }

            _footer.IsVisible = _results.Count > MaxVisible;
            if (_footer.IsVisible)
            {
                _footer.Text = $"{_selected + 1} / {_results.Count}";
            }
        }

        private void CommitSelected()
        {
            if (_selected >= _results.Count)
            {
                return;
            }

            var emoji = _results[_selected].Emoji;
            var text = _box.Text ?? string.Empty;
            var caret = Math.Clamp(_box.CaretIndex, 0, text.Length);
            // LLTextEditor::handleEmojiCommit re-reads the code span at commit time.
            var start = EmojiDictionary.IsCursorInEmojiCode(text, caret, out var current) ? current : _codeStart;
            if (start < 0 || start > caret)
            {
                Hide();
                return;
            }

            Replace(start, caret, emoji);
            _box.Focus();
            Committed?.Invoke(emoji, false);
        }

        private void Replace(int start, int caret, EmojiEntry emoji)
        {
            var text = _box.Text ?? string.Empty;
            _applying = true;
            try
            {
                _box.Text = string.Concat(text.AsSpan(0, start), emoji.Character, text.AsSpan(caret));
                _box.CaretIndex = start + emoji.Character.Length;
            }
            finally
            {
                _applying = false;
            }

            Hide();
        }
    }
}
