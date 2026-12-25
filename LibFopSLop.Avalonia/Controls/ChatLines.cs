using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>A place in the text of <see cref="ChatLines"/>.</summary>
    public readonly record struct ChatPlace(int Line, int Offset) : IComparable<ChatPlace>
    {
        public int CompareTo(ChatPlace other) => Line != other.Line ? Line.CompareTo(other.Line) : Offset.CompareTo(other.Offset);
    }

    /// <summary>
    /// The text of a chat, one layout per entry. A single text block lays out everything again for each new entry, a fifth of a second for
    /// some hundred of them; here a new entry costs its own layout, and only what is in view (and a screen more each way) is drawn. Text can
    /// be selected across entries. For use in a <see cref="ScrollViewer"/> that does not scroll sideways.
    /// </summary>
    public sealed class ChatLines : Control
    {
        private const int SpokenLines = 200;

        public static readonly StyledProperty<FontFamily> FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner<ChatLines>();
        public static readonly StyledProperty<double> FontSizeProperty = TextElement.FontSizeProperty.AddOwner<ChatLines>();
        public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<ChatLines>();
        public static readonly StyledProperty<Thickness> PaddingProperty = Decorator.PaddingProperty.AddOwner<ChatLines>();
        public static readonly StyledProperty<IBrush?> SelectionBrushProperty = AvaloniaProperty.Register<ChatLines, IBrush?>(nameof(SelectionBrush));

        private readonly List<ChatLine> _lines = [];
        // Where each line begins, without the padding; one more for the end. Right up to _placed lines
        private double[] _tops = new double[64];
        private int _placed;
        private Rect _viewport;
        private double _drawnTop;
        private double _drawnBottom;
        private ChatPlace _anchor;
        private ChatPlace _caret;
        private bool _isSelecting;

        static ChatLines()
        {
            FocusableProperty.OverrideDefaultValue<ChatLines>(true);
            AffectsRender<ChatLines>(SelectionBrushProperty);
        }

        public ChatLines()
        {
            EffectiveViewportChanged += OnEffectiveViewportChanged;
        }

        public FontFamily FontFamily
        {
            get => GetValue(FontFamilyProperty);
            set => SetValue(FontFamilyProperty, value);
        }

        public double FontSize
        {
            get => GetValue(FontSizeProperty);
            set => SetValue(FontSizeProperty, value);
        }

        public IBrush? Foreground
        {
            get => GetValue(ForegroundProperty);
            set => SetValue(ForegroundProperty, value);
        }

        public Thickness Padding
        {
            get => GetValue(PaddingProperty);
            set => SetValue(PaddingProperty, value);
        }

        public IBrush? SelectionBrush
        {
            get => GetValue(SelectionBrushProperty);
            set => SetValue(SelectionBrushProperty, value);
        }

        public IReadOnlyList<ChatLine> Lines => _lines;

        /// <summary>How many lines were laid out since the start, for diagnostics.</summary>
        public long LayoutCount { get; private set; }

        public bool HasSelection => _anchor != _caret;

        public ChatPlace SelectionStart => _anchor.CompareTo(_caret) <= 0 ? _anchor : _caret;

        public ChatPlace SelectionEnd => _anchor.CompareTo(_caret) <= 0 ? _caret : _anchor;

        public string SelectedText
        {
            get
            {
                if (HasSelection == false)
                {
                    return string.Empty;
                }

                var (start, end) = (SelectionStart, SelectionEnd);
                var text = new System.Text.StringBuilder();
                for (var index = start.Line; index <= end.Line; index++)
                {
                    var line = _lines[index].Text;
                    var from = index == start.Line ? start.Offset : 0;
                    var to = index == end.Line ? end.Offset : line.Length;
                    text.Append(index > start.Line ? "\n" : string.Empty).Append(line, from, to - from);
                }

                return text.ToString();
            }
        }

        public void Add(ChatLine line)
        {
            _lines.Add(line);
            Changed(_lines.Count - 1);
        }

        /// <summary>Takes away the oldest line and returns its height.</summary>
        public double RemoveFirst()
        {
            var height = _lines[0].Height;
            _lines[0].DropLayout();
            _lines.RemoveAt(0);
            _anchor = Before(_anchor);
            _caret = Before(_caret);
            Changed(0);
            return height;

            static ChatPlace Before(ChatPlace place) => place.Line == 0 ? default : place with { Line = place.Line - 1 };
        }

        public void Replace(int index, ChatLine line)
        {
            _lines[index].DropLayout();
            _lines[index] = line;
            KeepSelectionInside();
            Changed(index);
        }

        public void SetLines(IEnumerable<ChatLine> lines, bool keepSelection)
        {
            foreach (var line in _lines)
            {
                line.DropLayout();
            }

            _lines.Clear();
            _lines.AddRange(lines);
            if (keepSelection)
            {
                KeepSelectionInside();
            }
            else
            {
                ClearSelection();
            }

            Changed(0);
        }

        public void SetUnderlined(ChatLine line, IEnumerable<ChatLinePart> parts, bool underlined)
        {
            foreach (var part in parts)
            {
                part.IsUnderlined = underlined;
            }

            line.DropLayout();
            InvalidateVisual();
        }

        public void SelectAll() => Select(default, End);

        public void ClearSelection() => Select(default, default);

        public void Select(ChatPlace anchor, ChatPlace caret)
        {
            if (_anchor != anchor || _caret != caret)
            {
                _anchor = anchor;
                _caret = caret;
                InvalidateVisual();
            }
        }

        public void Copy()
        {
            // The marks of links are not part of what was said
            if (HasSelection && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                _ = clipboard.SetTextAsync(Views.LinkMarks.Remove(SelectedText));
            }
        }

        /// <summary>Where a line begins, from the top of the control.</summary>
        public double TopOf(int index)
        {
            PlaceLines();
            return _tops[index] + Padding.Top;
        }

        /// <param name="point">In the coordinates of the control.</param>
        /// <param name="place">The nearest character.</param>
        /// <param name="onText">Whether the point is on that character, so that blank space does not act as the link next to it.</param>
        public bool TryGetPlace(Point point, out ChatPlace place, out bool onText) => TryGetPlace(point, isBetween: false, out place, out onText);

        /// <summary>The middle of the left edge of a character.</summary>
        public Point PointOf(ChatPlace place)
        {
            var area = LayoutOf(_lines[place.Line]).HitTestTextPosition(place.Offset);
            return new Point(area.X + Padding.Left + 1, TopOf(place.Line) + area.Center.Y);
        }

        private bool TryGetPlace(Point point, bool isBetween, out ChatPlace place, out bool onText)
        {
            place = default;
            onText = false;
            if (_lines.Count == 0 || double.IsNaN(_lines[^1].MeasuredWidth))
            {
                return false;
            }

            var x = point.X - Padding.Left;
            var y = point.Y - Padding.Top;
            var index = LineAt(y);
            y -= _tops[index];
            var bottom = 0.0;
            var rows = LayoutOf(_lines[index]).TextLines;
            var row = rows[^1];
            foreach (var candidate in rows)
            {
                bottom += candidate.Height;
                if (y < bottom)
                {
                    row = candidate;
                    break;
                }
            }

            var hit = row.GetCharacterHitFromDistance(x);
            place = new ChatPlace(index, Math.Min(_lines[index].Length, hit.FirstCharacterIndex + (isBetween ? hit.TrailingLength : 0)));
            onText = y >= 0 && y < bottom && x >= row.Start && x < row.Start + row.Width;
            return true;
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == FontFamilyProperty || change.Property == FontSizeProperty || change.Property == ForegroundProperty || change.Property == PaddingProperty)
            {
                foreach (var line in _lines)
                {
                    line.DropLayout();
                    line.MeasuredWidth = double.NaN;
                    line.IsOneRow = false;
                }

                Changed(0);
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = double.IsInfinity(availableSize.Width) ? 2000 : availableSize.Width;
            var inner = Math.Max(1, width - Padding.Left - Padding.Right);
            for (var index = 0; index < _lines.Count; index++)
            {
                var line = _lines[index];
                if (line.MeasuredWidth == inner)
                {
                    continue;
                }

                // One that fits in a row needs no other layout for another width
                if (line.IsOneRow == false || line.NaturalWidth > inner)
                {
                    line.DropLayout();
                    line.MeasuredWidth = inner;
                    line.Height = LayoutOf(line).Height;
                    line.NaturalWidth = line.Layout!.WidthIncludingTrailingWhitespace;
                    line.IsOneRow = line.Layout.TextLines.Count == 1;
                    _placed = Math.Min(_placed, index);
                }

                line.MeasuredWidth = inner;
            }

            PlaceLines();
            return new Size(width, _tops[_lines.Count] + Padding.Top + Padding.Bottom);
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            // Something everywhere, so that the pointer finds the control beside the text too
            context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            _drawnTop = _viewport.Top - _viewport.Height;
            _drawnBottom = _viewport.Bottom + _viewport.Height;
            if (_lines.Count == 0 || double.IsNaN(_lines[^1].MeasuredWidth) || _viewport.Height <= 0)
            {
                return;
            }

            var first = LineAt(_drawnTop - Padding.Top);
            var last = LineAt(_drawnBottom - Padding.Top);
            for (var index = 0; index < _lines.Count; index++)
            {
                if (index < first || index > last)
                {
                    _lines[index].DropLayout();
                    continue;
                }

                var origin = new Point(Padding.Left, Padding.Top + _tops[index]);
                foreach (var part in _lines[index].Parts)
                {
                    if (part.Background is { } background)
                    {
                        Fill(context, index, origin, background, part.Start, part.Length);
                    }
                }

                DrawSelection(context, index, origin);
                LayoutOf(_lines[index]).Draw(context, origin);
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed == false || TryGetPlace(e.GetPosition(this), isBetween: true, out var place, out _) == false)
            {
                return;
            }

            Focus(NavigationMethod.Pointer);
            var text = _lines[place.Line].Text;
            switch (e.ClickCount)
            {
                case 1:
                    Select(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? _anchor : place, place);
                    _isSelecting = true;
                    e.Pointer.Capture(this);
                    break;
                case 2:
                    var (from, to) = WordAt(text, place.Offset);
                    Select(place with { Offset = from }, place with { Offset = to });
                    break;
                default:
                    // Without the lines that stand above a message
                    var begin = place.Offset == 0 ? 0 : text.LastIndexOf('\n', place.Offset - 1) + 1;
                    var finish = text.IndexOf('\n', place.Offset);
                    Select(place with { Offset = begin }, place with { Offset = finish < 0 ? text.Length : finish });
                    break;
            }

            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var point = e.GetPosition(this);
            if (_isSelecting && TryGetPlace(point, isBetween: true, out var place, out _))
            {
                Select(_anchor, place);
                if (point.Y < _viewport.Top || point.Y > _viewport.Bottom)
                {
                    this.BringIntoView(new Rect(0, point.Y, 1, 1));
                }
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (_isSelecting)
            {
                _isSelecting = false;
                e.Pointer.Capture(null);
            }
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            _isSelecting = false;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || Application.Current?.PlatformSettings?.HotkeyConfiguration is not { } keys)
            {
                return;
            }

            if (HasSelection && keys.Copy.Any(gesture => gesture.Matches(e)))
            {
                Copy();
                e.Handled = true;
            }
            else if (keys.SelectAll.Any(gesture => gesture.Matches(e)))
            {
                SelectAll();
                e.Handled = true;
            }
        }

        /// <summary>The word, blank or sign at a place, as a double click selects it.</summary>
        internal static (int Start, int End) WordAt(string text, int offset)
        {
            if (text.Length == 0)
            {
                return (0, 0);
            }

            var at = Math.Min(offset, text.Length - 1);
            var kind = Kind(text[at]);
            var (start, end) = (at, at + 1);
            while (start > 0 && kind != 0 && Kind(text[start - 1]) == kind)
            {
                start--;
            }

            while (end < text.Length && kind != 0 && Kind(text[end]) == kind)
            {
                end++;
            }

            return (start, end);

            static int Kind(char character) => char.IsLetterOrDigit(character) || character == '_' || char.IsSurrogate(character) || char.GetUnicodeCategory(character) == System.Globalization.UnicodeCategory.NonSpacingMark
                ? 1
                : char.IsWhiteSpace(character) ? 2 : 0;
        }

        private ChatPlace End => _lines.Count == 0 ? default : new ChatPlace(_lines.Count - 1, _lines[^1].Length);

        private void KeepSelectionInside()
        {
            Select(Inside(_anchor), Inside(_caret));

            ChatPlace Inside(ChatPlace place) => place.Line >= _lines.Count ? End : place with { Offset = Math.Min(place.Offset, _lines[place.Line].Length) };
        }

        private void Changed(int from)
        {
            _placed = Math.Min(_placed, from);
            InvalidateMeasure();
            InvalidateVisual();
        }

        private void PlaceLines()
        {
            if (_tops.Length <= _lines.Count)
            {
                Array.Resize(ref _tops, Math.Max(_lines.Count + 1, _tops.Length * 2));
            }

            for (; _placed < _lines.Count; _placed++)
            {
                _tops[_placed + 1] = _tops[_placed] + _lines[_placed].Height;
            }
        }

        /// <summary>The line at a height without the padding: the first above all, the last below all.</summary>
        private int LineAt(double y)
        {
            PlaceLines();
            var found = Array.BinarySearch(_tops, 0, _lines.Count, y);
            return Math.Clamp(found >= 0 ? found : ~found - 1, 0, _lines.Count - 1);
        }

        private TextLayout LayoutOf(ChatLine line)
        {
            if (line.Layout is { } known)
            {
                return known;
            }

            LayoutCount++;
            var styles = new ValueSpan<TextRunProperties>[line.Parts.Count];
            for (var index = 0; index < styles.Length; index++)
            {
                var part = line.Parts[index];
                styles[index] = new ValueSpan<TextRunProperties>(part.Start, part.Length, new GenericTextRunProperties(
                    new Typeface(FontFamily, part.Style, part.Weight),
                    FontSize,
                    part.IsUnderlined ? TextDecorations.Underline : null,
                    part.Foreground));
            }

            return line.Layout = new TextLayout(
                line.Text,
                new Typeface(FontFamily),
                FontSize,
                Foreground,
                textWrapping: TextWrapping.Wrap,
                maxWidth: line.MeasuredWidth,
                textStyleOverrides: styles);
        }

        private void DrawSelection(DrawingContext context, int index, Point origin)
        {
            var (start, end) = (SelectionStart, SelectionEnd);
            if (HasSelection == false || index < start.Line || index > end.Line || SelectionBrush is not { } brush)
            {
                return;
            }

            var from = index == start.Line ? start.Offset : 0;
            var to = index == end.Line ? end.Offset : _lines[index].Length;
            Fill(context, index, origin, brush, from, to - from);
        }

        // Backgrounds are not left to the layout, which would paint them over the selection
        private void Fill(DrawingContext context, int index, Point origin, IBrush brush, int start, int length)
        {
            if (length <= 0)
            {
                return;
            }

            foreach (var area in LayoutOf(_lines[index]).HitTestTextRange(start, length))
            {
                context.FillRectangle(brush, area.Translate(origin));
            }
        }

        private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
        {
            _viewport = e.EffectiveViewport;
            if (_viewport.Height > 0 && (Math.Max(0, _viewport.Top) < _drawnTop || Math.Min(Bounds.Height, _viewport.Bottom) > _drawnBottom))
            {
                InvalidateVisual();
            }
        }

        /// <summary>Its name is the text, like that of a text block.</summary>
        private sealed class Peer(ChatLines owner) : ControlAutomationPeer(owner)
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;

            protected override string GetClassNameCore() => nameof(ChatLines);

            protected override string? GetNameCore()
            {
                var lines = ((ChatLines)Owner)._lines;
                return string.Join('\n', lines.Skip(lines.Count - SpokenLines).Select(static line => Views.LinkMarks.Remove(line.Text)));
            }
        }
    }
}
