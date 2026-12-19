using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// A horizontal statistic bar with an optional history strip (<c>LLStatBar</c>): the fill shows the current value
    /// against a fixed or auto-scaled maximum, the strip the last <see cref="HistoryLength"/> samples. One
    /// <see cref="Render"/> pass of a few rectangles; it invalidates only when a pushed sample changes the picture.
    /// </summary>
    internal sealed class StatBar : Control
    {
        public const int HistoryLength = 60;
        private static readonly IBrush s_track = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80));
        private static readonly IBrush s_fill = new SolidColorBrush(Color.FromRgb(0x4C, 0x8F, 0xD6));
        private static readonly IBrush s_history = new SolidColorBrush(Color.FromArgb(0xB0, 0x4C, 0x8F, 0xD6));

        private readonly float[] _history = new float[HistoryLength];
        private int _historyNext;
        private int _historyCount;
        private double _value;
        private double _scale = 1;

        public StatBar()
        {
            Height = 8;
            Margin = new Thickness(0, 1, 0, 3);
        }

        /// <summary>A fixed maximum (the official <c>bar_max</c>), or 0 to auto-scale to the history's peak.</summary>
        public double FixedMaximum { get; init; }

        public bool ShowHistory { get; init; }

        public void Push(double value)
        {
            if (double.IsFinite(value) == false)
            {
                return;
            }

            _history[_historyNext] = (float)value;
            _historyNext = (_historyNext + 1) % HistoryLength;
            _historyCount = Math.Min(_historyCount + 1, HistoryLength);
            var scale = FixedMaximum > 0 ? FixedMaximum : NiceMaximum();
            if (value == _value && scale == _scale && ShowHistory == false)
            {
                return;
            }

            _value = value;
            _scale = scale;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var bounds = Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return;
            }

            var barHeight = ShowHistory ? Math.Max(2, bounds.Height * 0.4) : bounds.Height;
            context.FillRectangle(s_track, new Rect(0, 0, bounds.Width, bounds.Height));
            var fraction = Math.Clamp(_value / _scale, 0, 1);
            context.FillRectangle(s_fill, new Rect(0, 0, bounds.Width * fraction, barHeight));
            if (ShowHistory == false || _historyCount == 0)
            {
                return;
            }

            // Oldest sample on the left, one column per sample slot.
            var column = bounds.Width / HistoryLength;
            var stripTop = barHeight + 1;
            var stripHeight = bounds.Height - stripTop;
            if (stripHeight <= 0)
            {
                return;
            }

            var start = (_historyNext - _historyCount + HistoryLength) % HistoryLength;
            for (var index = 0; index < _historyCount; index++)
            {
                var sample = _history[(start + index) % HistoryLength];
                var height = stripHeight * Math.Clamp(sample / _scale, 0, 1);
                if (height <= 0)
                {
                    continue;
                }

                var x = (HistoryLength - _historyCount + index) * column;
                context.FillRectangle(s_history, new Rect(x, stripTop + stripHeight - height, Math.Max(1, column - 0.5), height));
            }
        }

        /// <summary>LLStatBar's auto-scale: the peak rounded up to 1, 2 or 5 times a power of ten.</summary>
        private double NiceMaximum()
        {
            double peak = 0;
            for (var index = 0; index < _historyCount; index++)
            {
                peak = Math.Max(peak, _history[index]);
            }

            if (peak <= 0)
            {
                return 1;
            }

            var magnitude = Math.Pow(10, Math.Floor(Math.Log10(peak)));
            foreach (var step in (ReadOnlySpan<double>)[1, 2, 5, 10])
            {
                if (peak <= step * magnitude)
                {
                    return step * magnitude;
                }
            }

            return 10 * magnitude;
        }
    }
}
