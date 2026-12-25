using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>The lines that help to compose a picture.</summary>
    public enum PictureGuide
    {
        None,
        Thirds,
        GoldenRatio,
        Diagonals,
        Centre,
        Square,
        Portrait,
    }

    /// <summary>Lines over the 3D view for composing a picture. They are not in a snapshot, and clicks go through them.</summary>
    public sealed class PictureGuides : Control
    {
        public static readonly StyledProperty<int> GuideProperty = AvaloniaProperty.Register<PictureGuides, int>(nameof(Guide));

        private static readonly Pen s_dark = new(new SolidColorBrush(Color.FromArgb(110, 0, 0, 0)), 3);
        private static readonly Pen s_light = new(new SolidColorBrush(Color.FromArgb(190, 255, 255, 255)), 1);
        private static readonly IBrush s_outside = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0));

        static PictureGuides()
        {
            AffectsRender<PictureGuides>(GuideProperty);
        }

        public PictureGuides()
        {
            IsHitTestVisible = false;
        }

        /// <summary>A <see cref="PictureGuide"/> as a number, for the settings.</summary>
        public int Guide
        {
            get => GetValue(GuideProperty);
            set => SetValue(GuideProperty, value);
        }

        /// <summary>The lines of a guide in a view of this size.</summary>
        internal static IReadOnlyList<(Point From, Point To)> LinesOf(PictureGuide guide, Size size)
        {
            const double Golden = 0.38196601125;
            var (width, height) = (size.Width, size.Height);
            IReadOnlyList<(Point, Point)> Grid(params ReadOnlySpan<double> parts)
            {
                var lines = new List<(Point, Point)>();
                foreach (var part in parts)
                {
                    lines.Add((new Point(width * part, 0), new Point(width * part, height)));
                    lines.Add((new Point(0, height * part), new Point(width, height * part)));
                }

                return lines;
            }

            return guide switch
            {
                PictureGuide.Thirds => Grid(1.0 / 3, 2.0 / 3),
                PictureGuide.GoldenRatio => Grid(Golden, 1 - Golden),
                PictureGuide.Centre => Grid(0.5),
                PictureGuide.Diagonals => [(new Point(0, 0), new Point(width, height)), (new Point(width, 0), new Point(0, height))],
                _ => [],
            };
        }

        /// <summary>The part of the view that a square or an upright picture takes; null for the other guides.</summary>
        internal static Rect? FrameOf(PictureGuide guide, Size size)
        {
            if (guide is not (PictureGuide.Square or PictureGuide.Portrait) || size.Width <= 0 || size.Height <= 0)
            {
                return null;
            }

            var shape = guide == PictureGuide.Square ? 1.0 : 4.0 / 5.0;
            var width = Math.Min(size.Width, size.Height * shape);
            var height = width / shape;
            return new Rect((size.Width - width) / 2, (size.Height - height) / 2, width, height);
        }

        public override void Render(DrawingContext context)
        {
            var guide = (PictureGuide)Guide;
            foreach (var (from, to) in LinesOf(guide, Bounds.Size))
            {
                // Dark below light, so the lines show on snow and at night
                context.DrawLine(s_dark, from, to);
                context.DrawLine(s_light, from, to);
            }

            if (FrameOf(guide, Bounds.Size) is { } frame)
            {
                context.FillRectangle(s_outside, new Rect(0, 0, Bounds.Width, frame.Top));
                context.FillRectangle(s_outside, new Rect(0, frame.Bottom, Bounds.Width, Bounds.Height - frame.Bottom));
                context.FillRectangle(s_outside, new Rect(0, frame.Top, frame.Left, frame.Height));
                context.FillRectangle(s_outside, new Rect(frame.Right, frame.Top, Bounds.Width - frame.Right, frame.Height));
                context.DrawRectangle(s_light, frame);
            }
        }
    }
}
