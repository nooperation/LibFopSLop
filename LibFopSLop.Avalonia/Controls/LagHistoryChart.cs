using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Four small charts under each other, one for each <see cref="LagMeasure"/>, on the same time line: a line for the value, a dashed
    /// one for the lag meter's limit, and an upright one where another region began. The pointer or the arrow keys choose a moment in all four.
    /// </summary>
    public sealed class LagHistoryChart : Control
    {
        private const double TitleHeight = 20;
        private const double AxisHeight = 18;
        private const double RegionHeight = 16;
        private const double ScaleWidth = 40;

        public static readonly StyledProperty<IBrush?> LineProperty = AvaloniaProperty.Register<LagHistoryChart, IBrush?>(nameof(Line));
        public static readonly StyledProperty<IBrush?> TextProperty = AvaloniaProperty.Register<LagHistoryChart, IBrush?>(nameof(Text));
        public static readonly StyledProperty<IBrush?> MutedProperty = AvaloniaProperty.Register<LagHistoryChart, IBrush?>(nameof(Muted));
        public static readonly StyledProperty<IBrush?> GridLineProperty = AvaloniaProperty.Register<LagHistoryChart, IBrush?>(nameof(GridLine));
        public static readonly StyledProperty<IBrush?> SurfaceProperty = AvaloniaProperty.Register<LagHistoryChart, IBrush?>(nameof(Surface));

        private IReadOnlyList<LagSample> _samples = [];
        private DateTimeOffset _from;
        private DateTimeOffset _to;
        private bool _use24Hours;
        private int _chosen = -1;

        static LagHistoryChart()
        {
            AffectsRender<LagHistoryChart>(LineProperty, TextProperty, MutedProperty, GridLineProperty, SurfaceProperty);
            FocusableProperty.OverrideDefaultValue<LagHistoryChart>(true);
        }

        public IBrush? Line { get => GetValue(LineProperty); set => SetValue(LineProperty, value); }

        public IBrush? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

        public IBrush? Muted { get => GetValue(MutedProperty); set => SetValue(MutedProperty, value); }

        public IBrush? GridLine { get => GetValue(GridLineProperty); set => SetValue(GridLineProperty, value); }

        public IBrush? Surface { get => GetValue(SurfaceProperty); set => SetValue(SurfaceProperty, value); }

        /// <summary>The moment under the pointer, or null.</summary>
        public LagSample? Chosen => _chosen >= 0 && _chosen < _samples.Count ? _samples[_chosen] : null;

        public event EventHandler? ChosenChanged;

        public void Show(IReadOnlyList<LagSample> samples, DateTimeOffset from, DateTimeOffset to, bool use24Hours)
        {
            var time = Chosen?.Time;
            _samples = samples;
            _from = from;
            _to = to;
            _use24Hours = use24Hours;
            _chosen = -1;
            for (var index = 0; time is not null && index < samples.Count; index++)
            {
                if (samples[index].Time == time)
                {
                    _chosen = index;
                }
            }

            InvalidateVisual();
        }

        /// <summary>The round number at the top of a chart.</summary>
        internal static double Top(double largest, double least)
        {
            largest = Math.Max(largest, least);
            var power = Math.Pow(10, Math.Floor(Math.Log10(largest)));
            foreach (var step in new[] { 1, 1.5, 2, 3, 4, 5, 6, 8, 10 })
            {
                if (step * power >= largest - 1e-9)
                {
                    return step * power;
                }
            }

            return 10 * power;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var width = Bounds.Width - ScaleWidth;
            if (width <= 0 || _samples.Count == 0)
            {
                return;
            }

            var time = _from + ((_to - _from) * Math.Clamp((e.GetPosition(this).X - ScaleWidth) / width, 0, 1));
            var nearest = 0;
            for (var index = 1; index < _samples.Count; index++)
            {
                if ((_samples[index].Time - time).Duration() < (_samples[nearest].Time - time).Duration())
                {
                    nearest = index;
                }
            }

            Choose(nearest);
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            Choose(-1);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            var next = e.Key switch
            {
                Key.Left => _chosen < 0 ? _samples.Count - 1 : Math.Max(0, _chosen - 1),
                Key.Right => _chosen < 0 ? _samples.Count - 1 : Math.Min(_samples.Count - 1, _chosen + 1),
                Key.Home => 0,
                Key.End => _samples.Count - 1,
                _ => (int?)null,
            };
            if (next is { } index && _samples.Count > 0)
            {
                Choose(index);
                e.Handled = true;
            }
        }

        internal void Choose(int index)
        {
            if (_chosen != index)
            {
                _chosen = index;
                InvalidateVisual();
                ChosenChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public override void Render(DrawingContext context)
        {
            if (Bounds.Width <= ScaleWidth + 20 || Bounds.Height <= 0 || Line is not { } line || Text is not { } ink || Muted is not { } muted || GridLine is not { } grid || Surface is not { } surface)
            {
                return;
            }

            // Everything can be hovered, not just what is drawn
            context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            var plotWidth = Bounds.Width - ScaleWidth;
            var each = (Bounds.Height - AxisHeight - RegionHeight) / LagMeasure.All.Count;
            var hairline = new Pen(grid, 1);
            var bottom = Bounds.Height - AxisHeight;
            DrawRegions(context, hairline, muted, plotWidth, bottom);
            for (var measure = 0; measure < LagMeasure.All.Count; measure++)
            {
                DrawMeasure(context, measure, new Rect(ScaleWidth, RegionHeight + (measure * each) + TitleHeight, plotWidth, Math.Max(10, each - TitleHeight - 8)), line, ink, muted, hairline, surface);
            }

            DrawTimes(context, muted, plotWidth, bottom);
        }

        private double X(DateTimeOffset time, double plotWidth) => ScaleWidth + (plotWidth * ((time - _from) / (_to - _from)));

        private static FormattedText Words(string text, double size, IBrush brush) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, size, brush);

        private void DrawRegions(DrawingContext context, Pen hairline, IBrush muted, double plotWidth, double bottom)
        {
            for (var index = 0; index < _samples.Count; index++)
            {
                if (_samples[index].Region.Length == 0 || (index > 0 && _samples[index - 1].Region == _samples[index].Region))
                {
                    continue;
                }

                var x = Math.Floor(X(_samples[index].Time, plotWidth)) + 0.5;
                if (index > 0)
                {
                    context.DrawLine(hairline, new Point(x, 0), new Point(x, bottom));
                }

                // The name only where it fits between this line and the next, or it would seem to belong to the next region too
                var end = index + 1;
                while (end < _samples.Count && _samples[end].Region == _samples[index].Region)
                {
                    end++;
                }

                var right = end < _samples.Count ? X(_samples[end].Time, plotWidth) : Bounds.Width;
                var name = Words(_samples[index].Region, 11, muted);
                if (x + name.Width + 8 <= right)
                {
                    context.DrawText(name, new Point(x + 4, 0));
                }
            }
        }

        private void DrawMeasure(DrawingContext context, int measure, Rect plot, IBrush line, IBrush ink, IBrush muted, Pen hairline, IBrush surface)
        {
            var kind = LagMeasure.All[measure];
            var largest = 0f;
            foreach (var sample in _samples)
            {
                largest = Math.Max(largest, float.IsNaN(sample[measure]) ? 0 : sample[measure]);
            }

            var top = Top(largest, kind.LeastScale);
            double Y(double value) => plot.Bottom - (plot.Height * Math.Clamp(value / top, 0, 1));
            var shown = Chosen ?? (_samples.Count > 0 ? _samples[^1] : null);
            var title = Words(kind.Title, 12, ink);
            context.DrawText(title, new Point(ScaleWidth, plot.Top - TitleHeight));
            var limit = Words($"lag {(kind.IsBadAbove ? "above" : "below")} {kind.Limit:0}", 11, muted);
            context.DrawText(limit, new Point(ScaleWidth + title.Width + 10, plot.Top - TitleHeight + 1));
            if (shown is { } last)
            {
                var value = Words(kind.Text(last[measure]), 12, ink);
                context.DrawText(value, new Point(Bounds.Width - value.Width, plot.Top - TitleHeight));
            }

            foreach (var mark in new[] { 0, top / 2, top })
            {
                var y = Math.Floor(Y(mark)) + 0.5;
                context.DrawLine(hairline, new Point(plot.Left, y), new Point(plot.Right, y));
                if (mark != top / 2)
                {
                    var number = Words(mark.ToString("0.#", CultureInfo.CurrentCulture), 11, muted);
                    context.DrawText(number, new Point(ScaleWidth - number.Width - 6, y - (number.Height / 2)));
                }
            }

            if (kind.Limit <= top)
            {
                context.DrawLine(new Pen(muted, 1.5, new DashStyle([4, 2.7], 0)), new Point(plot.Left, Y(kind.Limit)), new Point(plot.Right, Y(kind.Limit)));
            }

            DrawLine(context, measure, plot.Width, Y, new Pen(line, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), line);
            if (Chosen is { } chosen)
            {
                var x = Math.Floor(X(chosen.Time, plot.Width)) + 0.5;
                context.DrawLine(new Pen(muted, 1), new Point(x, plot.Top), new Point(x, plot.Bottom));
                if (float.IsNaN(chosen[measure]) == false)
                {
                    context.DrawEllipse(line, new Pen(surface, 2), new Point(x, Y(chosen[measure])), 5, 5);
                }
            }
        }

        private void DrawLine(DrawingContext context, int measure, double plotWidth, Func<double, double> y, Pen pen, IBrush dot)
        {
            var geometry = new StreamGeometry();
            var isOpen = false;
            using (var figure = geometry.Open())
            {
                for (var index = 0; index < _samples.Count; index++)
                {
                    var value = _samples[index][measure];
                    if (float.IsNaN(value))
                    {
                        if (isOpen)
                        {
                            figure.EndFigure(false);
                            isOpen = false;
                        }

                        continue;
                    }

                    var point = new Point(X(_samples[index].Time, plotWidth), y(value));
                    if (isOpen && _samples[index].Time - _samples[index - 1].Time > 3 * LagHistory.Interval)
                    {
                        figure.EndFigure(false);
                        isOpen = false;
                    }

                    if (isOpen)
                    {
                        figure.LineTo(point);
                        continue;
                    }

                    figure.BeginFigure(point, false);
                    isOpen = true;
                    var isAlone = index + 1 >= _samples.Count || float.IsNaN(_samples[index + 1][measure]);
                    if (isAlone)
                    {
                        context.DrawEllipse(dot, null, point, 2, 2);
                    }
                }

                if (isOpen)
                {
                    figure.EndFigure(false);
                }
            }

            context.DrawGeometry(null, pen, geometry);
        }

        private void DrawTimes(DrawingContext context, IBrush muted, double plotWidth, double bottom)
        {
            // Whole minutes between them: 2, 5 or 30
            var steps = (_to - _from).TotalMinutes switch { <= 10 => 5, <= 30 => 6, _ => 4 };
            for (var step = 0; step <= steps; step++)
            {
                var time = _from + ((_to - _from) * step / steps);
                var text = Words(time.ToLocalTime().ToString(_use24Hours ? "HH:mm" : "h:mm tt", CultureInfo.CurrentCulture), 11, muted);
                var x = Math.Clamp(ScaleWidth + (plotWidth * step / steps) - (text.Width / 2), ScaleWidth, Math.Max(ScaleWidth, Bounds.Width - text.Width));
                context.DrawText(text, new Point(x, bottom + 2));
            }
        }
    }
}
