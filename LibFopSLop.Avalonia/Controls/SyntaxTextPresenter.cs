using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Utilities;
using LibFopSLop.Avalonia.Scripting;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// The TextBox presenter of the script editor: the TextBox's own text layout with coloured runs (our port of the
    /// LLTextEditor/LLKeywords syntax colouring). Caret, selection, scrolling, input and the accessibility peer stay the
    /// stock TextBox's, so nothing has to be kept in sync with an overlay. Tokens are recomputed only when the text
    /// instance changes; selection and caret changes reuse them.
    /// </summary>
    public sealed class SyntaxTextPresenter : TextPresenter
    {
        // The official colours (colors.xml SyntaxLsl*) are made for ScriptBackground white; dark themes get lighter ones.
        private static readonly IBrush[] s_lightBrushes = Brushes(
            "#000000", "#008000", "#FF2400", "#009999", "#6600CC", "#CC6600", "#E600A8", "#004D80", "#4D0080", "#B33359");
        private static readonly IBrush[] s_darkBrushes = Brushes(
            "#000000", "#73C67A", "#FF8A65", "#4FD6D6", "#C792EA", "#FFB86C", "#FF6AC1", "#6CB8F5", "#B9A3FF", "#F08DA6");

        private readonly List<SyntaxSpan> _spans = [];
        private ScriptKeywords? _keywords;
        private string? _tokenizedText;
        private ScriptKeywords? _tokenizedKeywords;

        // The shaped lines of the last layout. A layout is made anew for every move of the caret and several times for a typed character;
        // with these it takes from them each line that is as it was.
        private readonly TextRunCache _shapedLines = new();
        private readonly TextRunProperties?[] _properties = new TextRunProperties?[s_lightBrushes.Length];
        private GenericTextRunProperties? _plainProperties;
        private object? _shapedKey;

        /// <summary>The keyword set to colour with; null shows plain text (notecards).</summary>
        public ScriptKeywords? Keywords
        {
            get => _keywords;
            set
            {
                if (ReferenceEquals(_keywords, value) == false)
                {
                    _keywords = value;
                    InvalidateTextLayout();
                }
            }
        }

        /// <summary>The coloured spans of the current text (diagnostics and tests).</summary>
        public IReadOnlyList<SyntaxSpan> Spans => _spans;

        // ---- Editor decorations (current line, bracket pair, word occurrences, error squiggles) ------------------

        private static readonly IBrush s_lightLine = new ImmutableSolidColorBrush(Color.FromArgb(0x12, 0x00, 0x40, 0x80));
        private static readonly IBrush s_darkLine = new ImmutableSolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
        private static readonly IBrush s_lightOccurrence = new ImmutableSolidColorBrush(Color.FromArgb(0x38, 0x3C, 0x8C, 0xE6));
        private static readonly IBrush s_darkOccurrence = new ImmutableSolidColorBrush(Color.FromArgb(0x48, 0x5A, 0x9C, 0xF0));
        private static readonly IBrush s_bracketFill = new ImmutableSolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80));
        private static readonly IPen s_lightBracketPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0xB0, 0x40, 0x40, 0x40)), 1);
        private static readonly IPen s_darkBracketPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0xB0, 0xD0, 0xD0, 0xD0)), 1);
        private static readonly IPen s_squigglePen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xE5, 0x1A, 0x1A)), 1);
        private static readonly IPen s_warningPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xE8, 0x8A, 0x00)), 1);
        private static readonly IBrush s_lightSearch = new ImmutableSolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xC8, 0x00));
        private static readonly IBrush s_darkSearch = new ImmutableSolidColorBrush(Color.FromArgb(0x60, 0xC8, 0x96, 0x00));
        private (int Start, int Length)[] _warnings = [];
        private (int Start, int Length)[] _searchMatches = [];

        private bool _showCurrentLine;
        private int _bracketOpen = -1;
        private int _bracketClose = -1;
        private (int Start, int Length)[] _occurrences = [];
        private (int Start, int Length)[] _errors = [];

        /// <summary>Tints the caret's line (when nothing is selected).</summary>
        public bool ShowCurrentLine
        {
            get => _showCurrentLine;
            set
            {
                if (_showCurrentLine != value)
                {
                    _showCurrentLine = value;
                    InvalidateDecorations();
                }
            }
        }

        /// <summary>The matched bracket pair boxed around the caret, -1 for none.</summary>
        public (int Open, int Close) BracketPair => (_bracketOpen, _bracketClose);

        public IReadOnlyList<(int Start, int Length)> Occurrences => _occurrences;

        public IReadOnlyList<(int Start, int Length)> ErrorRanges => _errors;

        public void SetBracketPair(int open, int close)
        {
            if (_bracketOpen != open || _bracketClose != close)
            {
                _bracketOpen = open;
                _bracketClose = close;
                InvalidateDecorations();
            }
        }

        public void SetOccurrences((int Start, int Length)[] occurrences)
        {
            if (_occurrences.AsSpan().SequenceEqual(occurrences) == false)
            {
                _occurrences = occurrences;
                InvalidateDecorations();
            }
        }

        /// <summary>Orange squiggles from the live checks (bracket problems).</summary>
        public IReadOnlyList<(int Start, int Length)> WarningRanges => _warnings;

        /// <summary>Every match of the Search / Replace text, tinted while the bar is open.</summary>
        public IReadOnlyList<(int Start, int Length)> SearchMatches => _searchMatches;

        public void SetWarningRanges((int Start, int Length)[] warnings)
        {
            if (_warnings.AsSpan().SequenceEqual(warnings) == false)
            {
                _warnings = warnings;
                InvalidateDecorations();
            }
        }

        public void SetSearchMatches((int Start, int Length)[] matches)
        {
            if (_searchMatches.AsSpan().SequenceEqual(matches) == false)
            {
                _searchMatches = matches;
                InvalidateDecorations();
            }
        }

        public void SetErrorRanges((int Start, int Length)[] errors)
        {
            if (_errors.AsSpan().SequenceEqual(errors) == false)
            {
                _errors = errors;
                InvalidateDecorations();
            }
        }

        /// <summary>The layer behind the presenter that draws the decorations (TextPresenter.Render is sealed).</summary>
        public Control? DecorationLayer { get; set; }

        /// <summary>Redraws the decoration layer (caret moves, new layout).</summary>
        public void InvalidateDecorations() => DecorationLayer?.InvalidateVisual();

        /// <summary>
        /// Draws the decorations in this presenter's coordinates; <see cref="ScriptDecorationLayer"/> calls it from behind
        /// the text, so highlights sit under the glyphs and squiggles under the baseline.
        /// </summary>
        internal void RenderDecorations(DrawingContext context)
        {
            var text = Text ?? string.Empty;
            var dark = ActualThemeVariant == ThemeVariant.Dark;
            var layout = TextLayout;
            var noSelection = SelectionStart == SelectionEnd;
            if (_showCurrentLine && noSelection)
            {
                var caret = layout.HitTestTextPosition(Math.Clamp(CaretIndex, 0, text.Length));
                var height = caret.Height > 0 ? caret.Height : layout.TextLines.Count > 0 ? layout.TextLines[0].Height : FontSize;
                context.FillRectangle(dark ? s_darkLine : s_lightLine, new Rect(0, caret.Y, Math.Max(Bounds.Width, layout.WidthIncludingTrailingWhitespace), height));
            }

            if (noSelection)
            {
                var brush = dark ? s_darkOccurrence : s_lightOccurrence;
                foreach (var (start, length) in _occurrences)
                {
                    FillRange(context, layout, text, start, length, brush, null);
                }

                if (_bracketOpen >= 0 && _bracketClose >= 0)
                {
                    var pen = dark ? s_darkBracketPen : s_lightBracketPen;
                    FillRange(context, layout, text, _bracketOpen, 1, s_bracketFill, pen);
                    FillRange(context, layout, text, _bracketClose, 1, s_bracketFill, pen);
                }
            }

            var searchBrush = dark ? s_darkSearch : s_lightSearch;
            foreach (var (start, length) in _searchMatches)
            {
                FillRange(context, layout, text, start, length, searchBrush, null);
            }

            DrawSquiggles(context, layout, text, _warnings, s_warningPen);
            DrawSquiggles(context, layout, text, _errors, s_squigglePen);
        }

        private static void DrawSquiggles(DrawingContext context, TextLayout layout, string text, (int Start, int Length)[] ranges, IPen pen)
        {
            foreach (var (start, length) in ranges)
            {
                if (start < 0 || start >= text.Length)
                {
                    continue;
                }

                foreach (var rect in layout.HitTestTextRange(start, Math.Max(1, Math.Min(length, text.Length - start))))
                {
                    DrawSquiggle(context, rect.Left, Math.Max(rect.Right, rect.Left + 6), rect.Bottom - 1, pen);
                }
            }
        }

        private static void FillRange(DrawingContext context, TextLayout layout, string text, int start, int length, IBrush brush, IPen? pen)
        {
            if (start < 0 || start + length > text.Length || length <= 0)
            {
                return;
            }

            foreach (var rect in layout.HitTestTextRange(start, length))
            {
                context.DrawRectangle(brush, pen, rect.Deflate(new Thickness(0, 0.5)));
            }
        }

        private static void DrawSquiggle(DrawingContext context, double left, double right, double bottom, IPen pen)
        {
            var geometry = new StreamGeometry();
            using (var sink = geometry.Open())
            {
                const double step = 2;
                var up = true;
                sink.BeginFigure(new Point(left, bottom), false);
                for (var x = left + step; x <= right + 0.01; x += step)
                {
                    sink.LineTo(new Point(x, up ? bottom - step : bottom));
                    up = !up;
                }

                sink.EndFigure(false);
            }

            context.DrawGeometry(null, pen, geometry);
        }

        /// <summary>The span colours for the light or dark theme.</summary>
        public static IBrush BrushFor(SyntaxColor color, bool dark) => (dark ? s_darkBrushes : s_lightBrushes)[(int)color];

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            // The base presenter already rebuilds its layout for font changes; a theme change swaps the colour set.
            if (change.Property.Name == nameof(ActualThemeVariant))
            {
                _shapedKey = null;
                InvalidateTextLayout();
            }
        }

        protected override TextLayout CreateTextLayout()
        {
            var text = Text;
            var keywords = _keywords;
            if (string.IsNullOrEmpty(text)
                || string.IsNullOrEmpty(PreeditText) == false
                || TextWrapping != TextWrapping.NoWrap
                || PasswordChar != default)
            {
                return base.CreateTextLayout();
            }

            var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
            var dark = ActualThemeVariant == ThemeVariant.Dark;
            if (ReferenceEquals(text, _tokenizedText) == false || ReferenceEquals(keywords, _tokenizedKeywords) == false)
            {
                SyntaxSpan[] spansBefore = [.. _spans];
                _spans.Clear();
                if (keywords is not null)
                {
                    ScriptSyntaxHighlighter.Tokenize(text, keywords, _spans);
                }

                _shapedLines.InvalidateFrom(SyntaxTextSource.FirstChangedLine(_tokenizedText ?? string.Empty, spansBefore, text, _spans));
                _tokenizedText = text;
                _tokenizedKeywords = keywords;
            }

            var key = (typeface, FontSize, dark, FontFeatures, Foreground, LetterSpacing, FlowDirection);
            if (Equals(_shapedKey, key) == false || _plainProperties is null)
            {
                _shapedLines.Invalidate();
                Array.Clear(_properties);
                _plainProperties = new GenericTextRunProperties(typeface, FontSize, null, Foreground, fontFeatures: FontFeatures);
                _shapedKey = key;
            }

            var paragraph = new GenericTextParagraphProperties(
                FlowDirection, TextAlignment, true, false, _plainProperties, TextWrapping, LineHeight, 0, LetterSpacing);
            return new TextLayout(
                new SyntaxTextSource(text, _spans, _plainProperties, colour => PropertiesOf(colour, typeface, dark)),
                paragraph,
                TextTrimming.None,
                double.PositiveInfinity,
                double.PositiveInfinity,
                0,
                _shapedLines);
        }

        /// <summary>For diagnostics: where the layout differs from one the framework makes of the whole text, empty when it does not.</summary>
        internal IReadOnlyList<string> CompareWithFreshLayout()
        {
            var text = Text ?? string.Empty;
            var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
            var dark = ActualThemeVariant == ThemeVariant.Dark;
            var overrides = _spans.Select(span => new ValueSpan<TextRunProperties>(span.Start, span.Length, PropertiesOf(span.Color, typeface, dark))).ToArray();
            using var fresh = new TextLayout(
                text, typeface, FontSize, Foreground, TextAlignment, TextWrapping, TextTrimming.None, null, FlowDirection,
                double.PositiveInfinity, double.PositiveInfinity, LineHeight, LetterSpacing, 0, FontFeatures, overrides);
            var differences = new List<string>();
            var lines = TextLayout.TextLines;
            if (lines.Count != fresh.TextLines.Count)
            {
                differences.Add($"{lines.Count} lines instead of {fresh.TextLines.Count}");
            }

            for (var index = 0; index < Math.Min(lines.Count, fresh.TextLines.Count); index++)
            {
                var line = Describe(lines[index]);
                var expected = Describe(fresh.TextLines[index]);
                if (line != expected)
                {
                    differences.Add($"line {index + 1}: {line} instead of {expected}");
                }
            }

            return differences;

            static string Describe(TextLine line)
            {
                var runs = line.TextRuns.Select(run => $"{run.Text}|{run.Properties?.ForegroundBrush}");
                return $"{line.FirstTextSourceIndex}+{line.Length} {line.WidthIncludingTrailingWhitespace:0.###}x{line.Height:0.###} {string.Join('¦', runs)}";
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            _shapedLines.Invalidate();
        }

        private TextRunProperties PropertiesOf(SyntaxColor colour, Typeface typeface, bool dark)
        {
            return _properties[(int)colour] ??= new GenericTextRunProperties(typeface, FontSize, null, BrushFor(colour, dark), fontFeatures: FontFeatures);
        }

        private static IBrush[] Brushes(params string[] colours)
        {
            return colours.Select(colour => (IBrush)new ImmutableSolidColorBrush(Color.Parse(colour))).ToArray();
        }
    }

    /// <summary>Sits behind a <see cref="SyntaxTextPresenter"/> at the same origin and draws its editor decorations.</summary>
    public sealed class ScriptDecorationLayer : Control
    {
        private SyntaxTextPresenter? _presenter;

        public ScriptDecorationLayer()
        {
            IsHitTestVisible = false;
        }

        public SyntaxTextPresenter? Presenter
        {
            get => _presenter;
            set
            {
                if (_presenter is not null)
                {
                    _presenter.DecorationLayer = null;
                }

                _presenter = value;
                if (value is not null)
                {
                    value.DecorationLayer = this;
                }

                InvalidateVisual();
            }
        }

        public override void Render(DrawingContext context)
        {
            if (_presenter is { } presenter && presenter.TranslatePoint(default, this) is { } offset)
            {
                using (context.PushTransform(Matrix.CreateTranslation(offset.X, offset.Y)))
                {
                    presenter.RenderDecorations(context);
                }
            }
        }
    }
}
