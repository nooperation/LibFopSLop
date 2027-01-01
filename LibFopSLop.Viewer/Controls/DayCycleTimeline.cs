using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// The day cycle editor's keyframe strip (<c>WLDayCycleFrames</c>, an LLMultiSliderCtrl with triangle thumbs over
    /// 0..1 of the day) plus the time marker of <c>WLTimeSlider</c>. One <see cref="Render"/> pass of a few
    /// rectangles and triangles; it redraws only when <see cref="SetState"/> changes something. Clicking empty space
    /// moves the time (onFrameSliderMouseUp), double-clicking adds a keyframe there, dragging a thumb moves the keyframe
    /// and Shift-dragging copies it (onFrameSliderCallback).
    /// </summary>
    internal sealed class DayCycleTimeline : Control
    {
        private const double ThumbHalfWidth = 6;
        private static double BarTop => TextSizes.Painted(22);
        private const double BarHeight = 8;
        private static readonly IBrush s_bar = new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80));
        private static readonly IBrush s_thumb = new SolidColorBrush(Color.FromRgb(0x4C, 0x8F, 0xD6));
        private static readonly IBrush s_selected = new SolidColorBrush(Color.FromRgb(0xF2, 0xA9, 0x00));
        private static readonly IBrush s_time = new SolidColorBrush(Color.FromRgb(0xD6, 0x4C, 0x4C));
        private static readonly IPen s_tick = new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0x80, 0x80, 0x80)), 1);
        private static readonly IPen s_timePen = new Pen(new SolidColorBrush(Color.FromRgb(0xD6, 0x4C, 0x4C)), 2);
        private static readonly Typeface s_typeface = new(FontFamily.Default);

        private FormattedText[]? _labels;
        private double _labelSize;
        private IBrush? _labelBrush;
        private float[] _keyframes = [];
        private float? _selected;
        private float _time;
        private float? _dragFrom;
        private float _dragTo;
        private bool _dragCopy;

        public DayCycleTimeline()
        {
            Height = 40;
            MinWidth = 200;
            Focusable = true;
            Cursor = new Cursor(StandardCursorType.Hand);
        }

        /// <summary>Empty space was clicked: the time moves there.</summary>
        public event EventHandler<float>? TimeRequested;

        /// <summary>Empty space was double-clicked: add a keyframe there.</summary>
        public event EventHandler<float>? AddRequested;

        /// <summary>A thumb was dragged: (from, to, copy).</summary>
        public event EventHandler<(float From, float To, bool Copy)>? MoveRequested;

        public void SetState(IReadOnlyList<float> keyframes, float? selected, float time)
        {
            var changed = selected != _selected || time != _time || keyframes.Count != _keyframes.Length;
            for (var index = 0; changed == false && index < keyframes.Count; index++)
            {
                changed = keyframes[index] != _keyframes[index];
            }

            if (changed == false)
            {
                return;
            }

            _keyframes = keyframes.ToArray();
            _selected = selected;
            _time = time;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var width = Bounds.Width - (2 * ThumbHalfWidth);
            if (width <= 0)
            {
                return;
            }

            // Hour ticks every 12.5% with percentage labels, like the floater's scale.
            var (size, brush) = (TextSizes.Painted(12), TextElement.GetForeground(this) ?? Brushes.Gray);
            if (_labelSize != size || ReferenceEquals(_labelBrush, brush) == false)
            {
                (_labels, _labelSize, _labelBrush) = (null, size, brush);
            }

            _labels ??= Enumerable.Range(0, 9)
                .Select(step => new FormattedText((step * 12.5).ToString("0.#", CultureInfo.InvariantCulture) + "%", CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, s_typeface, size, brush))
                .ToArray();
            for (var step = 0; step <= 8; step++)
            {
                var x = X(step / 8f, width);
                context.DrawLine(s_tick, new Point(x, BarTop - 4), new Point(x, BarTop + BarHeight + 4));
                var label = _labels[step];
                context.DrawText(label, new Point(Math.Clamp(x - (label.Width / 2), 0, Bounds.Width - label.Width), 2));
            }

            context.FillRectangle(s_bar, new Rect(ThumbHalfWidth, BarTop, width, BarHeight));
            foreach (var keyframe in _keyframes)
            {
                var position = _dragFrom == keyframe && _dragCopy == false ? _dragTo : keyframe;
                DrawThumb(context, X(position, width), keyframe == _selected ? s_selected : s_thumb);
            }

            if (_dragFrom is not null && _dragCopy)
            {
                DrawThumb(context, X(_dragTo, width), s_selected);
            }

            var timeX = X(_time, width);
            context.DrawLine(s_timePen, new Point(timeX, BarTop - 6), new Point(timeX, BarTop + BarHeight + 6));
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var position = PositionAt(e.GetPosition(this).X);
            if (e.ClickCount >= 2 && HitThumb(e.GetPosition(this).X) is null)
            {
                AddRequested?.Invoke(this, position);
                e.Handled = true;
                return;
            }

            if (HitThumb(e.GetPosition(this).X) is { } thumb)
            {
                _dragFrom = thumb;
                _dragTo = thumb;
                _dragCopy = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                e.Pointer.Capture(this);
                TimeRequested?.Invoke(this, thumb);
            }
            else
            {
                TimeRequested?.Invoke(this, position);
            }

            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (_dragFrom is null)
            {
                return;
            }

            _dragTo = PositionAt(e.GetPosition(this).X);
            InvalidateVisual();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (_dragFrom is not { } from)
            {
                return;
            }

            _dragFrom = null;
            e.Pointer.Capture(null);
            if (Math.Abs(_dragTo - from) >= 0.005f)
            {
                MoveRequested?.Invoke(this, (from, _dragTo, _dragCopy));
            }

            InvalidateVisual();
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            _dragFrom = null;
            InvalidateVisual();
        }

        private static double X(float position, double width) => ThumbHalfWidth + (position * width);

        private float PositionAt(double x)
        {
            var width = Bounds.Width - (2 * ThumbHalfWidth);
            return width <= 0 ? 0 : (float)Math.Clamp((x - ThumbHalfWidth) / width, 0, 0.995);
        }

        private float? HitThumb(double x)
        {
            var width = Bounds.Width - (2 * ThumbHalfWidth);
            float? best = null;
            var bestDistance = ThumbHalfWidth + 2;
            foreach (var keyframe in _keyframes)
            {
                var distance = Math.Abs(X(keyframe, width) - x);
                if (distance <= bestDistance)
                {
                    best = keyframe;
                    bestDistance = distance;
                }
            }

            return best;
        }

        private static void DrawThumb(DrawingContext context, double x, IBrush brush)
        {
            var geometry = new StreamGeometry();
            using (var sink = geometry.Open())
            {
                sink.BeginFigure(new Point(x, BarTop + BarHeight - 2), true);
                sink.LineTo(new Point(x + ThumbHalfWidth, BarTop + BarHeight + 10));
                sink.LineTo(new Point(x - ThumbHalfWidth, BarTop + BarHeight + 10));
                sink.EndFigure(true);
            }

            context.DrawGeometry(brush, null, geometry);
        }
    }
}
