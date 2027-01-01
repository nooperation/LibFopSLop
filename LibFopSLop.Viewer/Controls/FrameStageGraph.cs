using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Performance window frame graph (AR1): one stacked column per recent frame, split into the renderer's CPU stages
    /// (<see cref="WorldFrameStageSample"/>), with the time the frame waited outside rendering on top in grey, guide lines
    /// at 60 and 30 FPS, and a legend of each stage's average. Fed by <see cref="Update"/>; it draws only on update.
    /// </summary>
    internal sealed class FrameStageGraph : Control
    {
        public const int FrameCount = 180;
        private static double LegendHeight => TextSizes.Painted(36);

        internal static readonly (string Name, IBrush Brush)[] Stages =
        [
            ("Avatars", Brush(0xE0, 0x5A, 0x4F)),
            ("Scene", Brush(0x4C, 0x8F, 0xD6)),
            ("Shadows", Brush(0x8E, 0x6C, 0xC8)),
            ("Uploads", Brush(0xE3, 0xA3, 0x3B)),
            ("Reflections", Brush(0x3B, 0xB2, 0xA5)),
            ("Overlays", Brush(0xC9, 0x6D, 0xB4)),
            ("Post/HUD", Brush(0x7F, 0xB0, 0x4F)),
            ("Other", Brush(0x9A, 0x9A, 0x9A)),
        ];

        private static readonly IBrush s_wait = new SolidColorBrush(Color.FromArgb(0x50, 0x90, 0x90, 0x90));
        private static readonly IPen s_guide = new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0xC0, 0xC0, 0xC0)), 1, new DashStyle([3, 3], 0));
        private static readonly Typeface s_typeface = new(FontFamily.Default);

        private readonly WorldFrameStageSample[] _samples = new WorldFrameStageSample[FrameCount];
        private readonly double[] _averages = new double[Stages.Length + 1];
        private int _count;

        public FrameStageGraph()
        {
            Height = 170;
            ClipToBounds = true;
        }

        private static IBrush Brush(byte r, byte g, byte b) => new SolidColorBrush(Color.FromRgb(r, g, b));

        /// <summary>Copies the latest frames from the viewport and redraws.</summary>
        public void Update(WorldViewport viewport)
        {
            _count = viewport.CopyFrameStages(_samples);
            Array.Clear(_averages);
            for (var index = 0; index < _count; index++)
            {
                for (var stage = 0; stage < Stages.Length; stage++)
                {
                    _averages[stage] += Stage(_samples[index], stage);
                }

                _averages[Stages.Length] += _samples[index].IntervalMilliseconds;
            }

            if (_count > 0)
            {
                for (var stage = 0; stage < _averages.Length; stage++)
                {
                    _averages[stage] /= _count;
                }
            }

            InvalidateVisual();
        }

        /// <summary>Average milliseconds per frame of stage <paramref name="stage"/> over the graphed frames.</summary>
        public double Average(int stage) => _averages[stage];

        internal static float Stage(in WorldFrameStageSample sample, int stage) => stage switch
        {
            0 => sample.AvatarsMilliseconds,
            1 => sample.SceneMilliseconds,
            2 => sample.ShadowsMilliseconds,
            3 => sample.UploadsMilliseconds,
            4 => sample.CapturesMilliseconds,
            5 => sample.OverlaysMilliseconds,
            6 => sample.PostMilliseconds,
            _ => sample.OtherMilliseconds,
        };

        public override void Render(DrawingContext context)
        {
            var (size, brush) = (TextSizes.Painted(12), TextElement.GetForeground(this) ?? Brushes.Gray);
            var width = Bounds.Width;
            var graphHeight = Math.Max(20, Bounds.Height - LegendHeight);
            if (width <= 0)
            {
                return;
            }

            // Scale to the slowest recent frame, at least 50 ms so a fast frame still shows its 60/30 FPS headroom.
            double maximum = 50;
            for (var index = 0; index < _count; index++)
            {
                maximum = Math.Max(maximum, _samples[index].IntervalMilliseconds);
            }

            maximum = Math.Min(maximum, 250);
            var scale = graphHeight / maximum;
            var column = width / FrameCount;
            var left = width - (_count * column);
            for (var index = 0; index < _count; index++)
            {
                ref readonly var sample = ref _samples[index];
                var x = left + (index * column);
                var y = graphHeight;
                for (var stage = 0; stage < Stages.Length; stage++)
                {
                    var height = Stage(sample, stage) * scale;
                    if (height <= 0)
                    {
                        continue;
                    }

                    y -= height;
                    context.FillRectangle(Stages[stage].Brush, new Rect(x, y, Math.Max(1, column - 0.5), height));
                }

                var wait = (sample.IntervalMilliseconds - sample.RenderMilliseconds) * scale;
                if (wait > 0)
                {
                    context.FillRectangle(s_wait, new Rect(x, Math.Max(0, y - wait), Math.Max(1, column - 0.5), Math.Min(wait, y)));
                }
            }

            foreach (var (milliseconds, label) in new[] { (1000.0 / 60, "60 FPS"), (1000.0 / 30, "30 FPS") })
            {
                var y = graphHeight - (milliseconds * scale);
                context.DrawLine(s_guide, new Point(0, y), new Point(width, y));
                Text(context, label, new Point(2, y - (size * 1.3)), brush, size);
            }

            // Legend: a swatch and the average for each stage, wrapped over two rows.
            var legendX = 0.0;
            var legendY = graphHeight + 4;
            for (var stage = 0; stage < Stages.Length; stage++)
            {
                var label = string.Create(CultureInfo.InvariantCulture, $"{Stages[stage].Name} {_averages[stage]:0.0}");
                var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_typeface, size, brush);
                var itemWidth = 14 + text.Width + 12;
                if (legendX + itemWidth > width && legendX > 0)
                {
                    legendX = 0;
                    legendY += Math.Round(size * 1.4);
                }

                context.FillRectangle(Stages[stage].Brush, new Rect(legendX, legendY + (size / 4), 10, 10));
                context.DrawText(text, new Point(legendX + 14, legendY));
                legendX += itemWidth;
            }
        }

        private static void Text(DrawingContext context, string value, Point origin, IBrush brush, double size)
        {
            context.DrawText(new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_typeface, size, brush), origin);
        }
    }
}
