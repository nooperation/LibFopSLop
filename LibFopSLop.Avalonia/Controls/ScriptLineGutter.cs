using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// The script editor's line-number column, drawn from the text box's own text layout so the numbers sit exactly on
    /// its lines whatever the scroll offset or font size. The caret's line is drawn brighter and lines with a compiler
    /// message get a red marker. A click selects the line. Number labels are cached per font so scrolling allocates nothing.
    /// </summary>
    public sealed class ScriptLineGutter : Control
    {
        private static readonly IBrush s_errorBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xE5, 0x1A, 0x1A));
        private static readonly IBrush s_warningBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xE8, 0x8A, 0x00));
        private static readonly IBrush s_lightSeparator = new ImmutableSolidColorBrush(Color.FromArgb(0x30, 0, 0, 0));
        private static readonly IBrush s_darkSeparator = new ImmutableSolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));

        private readonly List<FormattedText> _labels = [];
        private object? _labelKey;
        private TextPresenter? _presenter;
        private TextBox? _owner;
        private HashSet<int> _errorLines = [];
        private HashSet<int> _warningLines = [];
        private int _lineCount = 1;
        private int _caretLine;
        private int _firstLineNumber = 1;

        /// <summary>Raised with the 0-based line a click (or drag) picked.</summary>
        public event EventHandler<int>? LineClicked;

        /// <summary>Follows <paramref name="presenter"/>'s layout inside <paramref name="owner"/>.</summary>
        public void Attach(TextBox owner, TextPresenter presenter)
        {
            _owner = owner;
            _presenter = presenter;
            InvalidateMeasure();
            InvalidateVisual();
        }

        public int LineCount
        {
            get => _lineCount;
            set
            {
                value = Math.Max(1, value);
                if (_lineCount == value)
                {
                    return;
                }

                var widthChanged = Digits(_lineCount) != Digits(value);
                _lineCount = value;
                if (widthChanged)
                {
                    InvalidateMeasure();
                }

                InvalidateVisual();
            }
        }

        /// <summary>The number drawn on the first line: 0 for LSL (its compiler and status bar count from 0), 1 for Luau.</summary>
        public int FirstLineNumber
        {
            get => _firstLineNumber;
            set
            {
                if (_firstLineNumber != value)
                {
                    _firstLineNumber = value;
                    _labels.Clear();
                    InvalidateVisual();
                }
            }
        }

        public int CaretLine
        {
            get => _caretLine;
            set
            {
                if (_caretLine != value)
                {
                    _caretLine = value;
                    InvalidateVisual();
                }
            }
        }

        public void SetErrorLines(HashSet<int> lines)
        {
            if (_errorLines.SetEquals(lines) == false)
            {
                _errorLines = lines;
                InvalidateVisual();
            }
        }

        /// <summary>Lines with a live-check warning (orange marker unless the line also has a compiler error).</summary>
        public void SetWarningLines(HashSet<int> lines)
        {
            if (_warningLines.SetEquals(lines) == false)
            {
                _warningLines = lines;
                InvalidateVisual();
            }
        }

        public IReadOnlyCollection<int> ErrorLines => _errorLines;

        public IReadOnlyCollection<int> WarningLines => _warningLines;

        private static int Digits(int value) => Math.Max(3, value.ToString(CultureInfo.InvariantCulture).Length);

        private double FontSizeValue => _presenter?.FontSize ?? 14;

        private Typeface TypefaceValue => _presenter is { } presenter ? new Typeface(presenter.FontFamily) : Typeface.Default;

        private FormattedText Label(int number)
        {
            var dark = ActualThemeVariant == ThemeVariant.Dark;
            var key = (FontSizeValue, TypefaceValue, dark);
            if (Equals(key, _labelKey) == false)
            {
                _labels.Clear();
                _labelKey = key;
            }

            while (_labels.Count <= number)
            {
                var text = (_labels.Count + _firstLineNumber).ToString(CultureInfo.InvariantCulture);
                _labels.Add(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, TypefaceValue, FontSizeValue, _presenter?.Foreground ?? Brushes.Gray));
            }

            return _labels[number];
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var sample = new FormattedText(new string('8', Digits(_lineCount)), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, TypefaceValue, FontSizeValue, Brushes.Gray);
            return new Size(Math.Ceiling(sample.Width) + 22, 0);
        }

        public override void Render(DrawingContext context)
        {
            var dark = ActualThemeVariant == ThemeVariant.Dark;
            context.FillRectangle(dark ? s_darkSeparator : s_lightSeparator, new Rect(Bounds.Width - 1, 0, 1, Bounds.Height));
            if (_presenter is not { } presenter || presenter.TranslatePoint(default, this) is not { } origin)
            {
                return;
            }

            var layout = presenter.TextLayout;
            var y = origin.Y;
            var lines = layout.TextLines;
            for (var line = 0; line < lines.Count; line++)
            {
                var height = lines[line].Height;
                if (y + height >= 0)
                {
                    if (y > Bounds.Height)
                    {
                        break;
                    }

                    var label = Label(line);
                    var x = Bounds.Width - 10 - label.Width;
                    var top = y + (height - label.Height) / 2;
                    using (context.PushOpacity(line == _caretLine ? 1.0 : 0.45))
                    {
                        context.DrawText(label, new Point(x, top));
                    }

                    var marker = _errorLines.Contains(line) ? s_errorBrush : _warningLines.Contains(line) ? s_warningBrush : null;
                    if (marker is not null)
                    {
                        var size = Math.Min(8, height - 4);
                        context.DrawEllipse(marker, null, new Point(5 + size / 2, y + height / 2), size / 2, size / 2);
                    }
                }

                y += height;
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (LineAt(e.GetPosition(this).Y) is { } line)
            {
                e.Handled = true;
                LineClicked?.Invoke(this, line);
                _owner?.Focus();
            }
        }

        /// <summary>The 0-based line drawn at <paramref name="y"/>, or null below the text.</summary>
        public int? LineAt(double y)
        {
            if (_presenter is not { } presenter || presenter.TranslatePoint(default, this) is not { } origin)
            {
                return null;
            }

            var top = origin.Y;
            var lines = presenter.TextLayout.TextLines;
            for (var line = 0; line < lines.Count; line++)
            {
                var height = lines[line].Height;
                if (y < top + height)
                {
                    return y >= top ? line : null;
                }

                top += height;
            }

            return null;
        }
    }
}
