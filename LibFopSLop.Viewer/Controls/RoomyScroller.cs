using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Holds a <see cref="DockPanel"/> whose last child fills what is left. With large text or a low window too little would be
    /// left and the parts would lie over each other; here the last one keeps its room and the whole scrolls.
    /// </summary>
    public sealed class RoomyScroller : ScrollViewer
    {
        /// <summary>What the last child gets at least, at the usual text size.</summary>
        public const double FillHeight = 80;

        public RoomyScroller()
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        }

        protected override Type StyleKeyOverride => typeof(ScrollViewer);

        protected override Size MeasureOverride(Size availableSize)
        {
            if (Content is DockPanel dock && dock.Children.Count > 0 && double.IsFinite(availableSize.Height))
            {
                var room = new Size(Math.Max(0, availableSize.Width - dock.Margin.Left - dock.Margin.Right), double.PositiveInfinity);
                var docked = 0d;
                foreach (var child in dock.Children.Take(dock.Children.Count - 1))
                {
                    child.Measure(room);
                    docked += child.DesiredSize.Height;
                }

                dock.Height = Math.Max(availableSize.Height - dock.Margin.Top - dock.Margin.Bottom, docked + TextSizes.Painted(FillHeight));
            }

            return base.MeasureOverride(availableSize);
        }
    }
}
