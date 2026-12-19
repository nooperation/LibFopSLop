using Avalonia;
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
        private ValueSpan<TextRunProperties>[] _overrides = [];
        private object? _overrideKey;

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

        /// <summary>The span colours for the light or dark theme.</summary>
        public static IBrush BrushFor(SyntaxColor color, bool dark) => (dark ? s_darkBrushes : s_lightBrushes)[(int)color];

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            // The base presenter already rebuilds its layout for font changes; a theme change swaps the colour set.
            if (change.Property.Name == nameof(ActualThemeVariant))
            {
                _overrideKey = null;
                InvalidateTextLayout();
            }
        }

        protected override TextLayout CreateTextLayout()
        {
            var text = Text;
            var keywords = _keywords;
            if (keywords is null
                || string.IsNullOrEmpty(text)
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
                ScriptSyntaxHighlighter.Tokenize(text, keywords, _spans);
                _tokenizedText = text;
                _tokenizedKeywords = keywords;
                _overrideKey = null;
            }

            var key = (typeface, FontSize, dark, FontFeatures);
            if (Equals(_overrideKey, key) == false)
            {
                _overrides = BuildOverrides(typeface, dark);
                _overrideKey = key;
            }

            return new TextLayout(
                text,
                typeface,
                FontSize,
                Foreground,
                TextAlignment,
                TextWrapping,
                TextTrimming.None,
                null,
                FlowDirection,
                double.PositiveInfinity,
                double.PositiveInfinity,
                LineHeight,
                LetterSpacing,
                0,
                FontFeatures,
                _overrides);
        }

        private ValueSpan<TextRunProperties>[] BuildOverrides(Typeface typeface, bool dark)
        {
            var palette = dark ? s_darkBrushes : s_lightBrushes;
            var properties = new TextRunProperties?[palette.Length];
            var overrides = new ValueSpan<TextRunProperties>[_spans.Count];
            for (var index = 0; index < _spans.Count; index++)
            {
                var span = _spans[index];
                var colour = (int)span.Color;
                properties[colour] ??= new GenericTextRunProperties(typeface, FontSize, null, palette[colour], null, BaselineAlignment.Baseline, null, FontFeatures);
                overrides[index] = new ValueSpan<TextRunProperties>(span.Start, span.Length, properties[colour]!);
            }

            return overrides;
        }

        private static IBrush[] Brushes(params string[] colours)
        {
            return colours.Select(colour => (IBrush)new ImmutableSolidColorBrush(Color.Parse(colour))).ToArray();
        }
    }
}
