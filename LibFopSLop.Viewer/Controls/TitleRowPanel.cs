using Avalonia;
using Avalonia.Controls;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// A title and its buttons (two children): the buttons stand at the right end of the row, or below the title when
    /// that leaves too little of the title, as with large text in a narrow window.
    /// </summary>
    public sealed class TitleRowPanel : Panel
    {
        private const double Spacing = 6;

        /// <summary>A longer title is shortened when it keeps this part of the row.</summary>
        private const double TitleShare = 0.6;

        private bool _isBelow;

        /// <summary>The width of the title in the same row as the buttons, or null when they belong below it.</summary>
        internal static double? TitleBeside(double title, double buttons, double available)
        {
            var left = buttons > 0 ? available - buttons - Spacing : available;
            return left >= Math.Min(title, available * TitleShare) ? left : null;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            if (Children is not [var title, var buttons])
            {
                return base.MeasureOverride(availableSize);
            }

            title.Measure(Size.Infinity);
            buttons.Measure(Size.Infinity);
            var (wanted, beside) = (title.DesiredSize.Width, buttons.DesiredSize.Width);
            var room = TitleBeside(wanted, beside, availableSize.Width);
            _isBelow = room is null;
            if (room is { } left)
            {
                title.Measure(new Size(left, double.PositiveInfinity));
                var width = title.DesiredSize.Width + (beside > 0 ? beside + Spacing : 0);
                return new Size(width, Math.Max(title.DesiredSize.Height, buttons.DesiredSize.Height));
            }

            var row = new Size(availableSize.Width, double.PositiveInfinity);
            title.Measure(row);
            buttons.Measure(row);
            return new Size(Math.Max(title.DesiredSize.Width, buttons.DesiredSize.Width),
                title.DesiredSize.Height + Spacing + buttons.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Children is not [var title, var buttons])
            {
                return base.ArrangeOverride(finalSize);
            }

            var size = buttons.DesiredSize;
            if (_isBelow == false)
            {
                var left = Math.Max(0, finalSize.Width - size.Width - (size.Width > 0 ? Spacing : 0));
                title.Arrange(new Rect(0, 0, left, finalSize.Height));
                buttons.Arrange(new Rect(finalSize.Width - size.Width, 0, size.Width, finalSize.Height));
                return finalSize;
            }

            title.Arrange(new Rect(0, 0, finalSize.Width, title.DesiredSize.Height));
            buttons.Arrange(new Rect(0, title.DesiredSize.Height + Spacing, finalSize.Width, size.Height));
            return finalSize;
        }
    }
}
