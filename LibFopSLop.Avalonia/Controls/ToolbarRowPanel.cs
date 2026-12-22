using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// A single-row toolbar that never wraps (MB1). When the row does not fit, the <see cref="StretchProperty"/> child
    /// shrinks to its MinWidth first, then children with a <see cref="DropPriorityProperty"/> above zero are hidden,
    /// highest priority first, until the rest fits. Children from the first <see cref="AlignRightProperty"/> one on are
    /// packed against the right edge.
    /// </summary>
    public sealed class ToolbarRowPanel : Panel
    {
        public static readonly StyledProperty<double> SpacingProperty =
            AvaloniaProperty.Register<ToolbarRowPanel, double>(nameof(Spacing), 8);

        public static readonly AttachedProperty<int> DropPriorityProperty =
            AvaloniaProperty.RegisterAttached<ToolbarRowPanel, Control, int>("DropPriority");

        public static readonly AttachedProperty<bool> StretchProperty =
            AvaloniaProperty.RegisterAttached<ToolbarRowPanel, Control, bool>("Stretch");

        public static readonly AttachedProperty<bool> AlignRightProperty =
            AvaloniaProperty.RegisterAttached<ToolbarRowPanel, Control, bool>("AlignRight");

        private bool[] _shown = [];
        private double[] _widths = [];

        static ToolbarRowPanel()
        {
            // Dropped children are parked past the right edge; the clip keeps them from drawing or taking clicks.
            ClipToBoundsProperty.OverrideDefaultValue<ToolbarRowPanel>(true);
            AffectsMeasure<ToolbarRowPanel>(SpacingProperty);
            AffectsParentMeasure<ToolbarRowPanel>(DropPriorityProperty, StretchProperty, AlignRightProperty);
        }

        public double Spacing
        {
            get => GetValue(SpacingProperty);
            set => SetValue(SpacingProperty, value);
        }

        public static int GetDropPriority(Control control) => control.GetValue(DropPriorityProperty);

        public static void SetDropPriority(Control control, int value) => control.SetValue(DropPriorityProperty, value);

        public static bool GetStretch(Control control) => control.GetValue(StretchProperty);

        public static void SetStretch(Control control, bool value) => control.SetValue(StretchProperty, value);

        public static bool GetAlignRight(Control control) => control.GetValue(AlignRightProperty);

        public static void SetAlignRight(Control control, bool value) => control.SetValue(AlignRightProperty, value);

        /// <summary>
        /// Decides which children are shown and how wide each is. <paramref name="desired"/> is 0 for collapsed
        /// children (they take no spacing). The stretch child gets what is left, at least its minimum.
        /// </summary>
        internal static void Fit(ReadOnlySpan<double> desired, ReadOnlySpan<int> dropPriority, int stretchIndex,
            double stretchMinimum, double spacing, double available, Span<bool> shown, Span<double> widths)
        {
            for (var i = 0; i < desired.Length; i++)
            {
                shown[i] = desired[i] > 0;
                widths[i] = desired[i];
            }

            while (true)
            {
                var total = 0.0;
                var count = 0;
                for (var i = 0; i < desired.Length; i++)
                {
                    if (shown[i])
                    {
                        total += i == stretchIndex ? Math.Min(desired[i], stretchMinimum) : desired[i];
                        count++;
                    }
                }

                total += Math.Max(0, count - 1) * spacing;
                if (total <= available || double.IsInfinity(available))
                {
                    if (stretchIndex >= 0 && shown[stretchIndex])
                    {
                        var others = total - Math.Min(desired[stretchIndex], stretchMinimum);
                        widths[stretchIndex] = Math.Clamp(available - others, Math.Min(desired[stretchIndex], stretchMinimum),
                            desired[stretchIndex]);
                    }

                    return;
                }

                var drop = -1;
                for (var i = 0; i < desired.Length; i++)
                {
                    if (shown[i] && dropPriority[i] > 0 && (drop < 0 || dropPriority[i] > dropPriority[drop]))
                    {
                        drop = i;
                    }
                }

                if (drop < 0)
                {
                    // Nothing left to drop: the stretch child stays at its minimum and the row clips.
                    if (stretchIndex >= 0 && shown[stretchIndex])
                    {
                        widths[stretchIndex] = Math.Min(desired[stretchIndex], stretchMinimum);
                    }

                    return;
                }

                shown[drop] = false;
                widths[drop] = 0;
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var children = Children;
            if (_shown.Length != children.Count)
            {
                _shown = new bool[children.Count];
                _widths = new double[children.Count];
            }

            Span<double> desired = children.Count <= 32 ? stackalloc double[children.Count] : new double[children.Count];
            Span<int> priorities = children.Count <= 32 ? stackalloc int[children.Count] : new int[children.Count];
            var stretchIndex = -1;
            var stretchMinimum = 0.0;
            var height = 0.0;
            var unbounded = new Size(double.PositiveInfinity, availableSize.Height);
            for (var i = 0; i < children.Count; i++)
            {
                var child = children[i];
                child.Measure(unbounded);
                desired[i] = child.IsVisible ? child.DesiredSize.Width : 0;
                priorities[i] = GetDropPriority(child);
                if (stretchIndex < 0 && GetStretch(child))
                {
                    stretchIndex = i;
                    stretchMinimum = child.MinWidth + child.Margin.Left + child.Margin.Right;
                }

                height = Math.Max(height, child.DesiredSize.Height);
            }

            Fit(desired, priorities, stretchIndex, stretchMinimum, Spacing, availableSize.Width, _shown, _widths);
            var width = 0.0;
            var shownCount = 0;
            for (var i = 0; i < children.Count; i++)
            {
                if (_shown[i])
                {
                    width += _widths[i];
                    shownCount++;
                }
            }

            if (stretchIndex >= 0 && _shown[stretchIndex] && _widths[stretchIndex] < desired[stretchIndex])
            {
                children[stretchIndex].Measure(new Size(_widths[stretchIndex], availableSize.Height));
            }

            width += Math.Max(0, shownCount - 1) * Spacing;
            return new Size(double.IsInfinity(availableSize.Width) ? width : Math.Min(width, availableSize.Width), height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var children = Children;
            var rightStart = children.Count;
            for (var i = 0; i < children.Count; i++)
            {
                if (GetAlignRight(children[i]))
                {
                    rightStart = i;
                    break;
                }
            }

            var rightWidth = 0.0;
            var rightCount = 0;
            for (var i = rightStart; i < children.Count; i++)
            {
                if (i < _shown.Length && _shown[i])
                {
                    rightWidth += _widths[i];
                    rightCount++;
                }
            }

            rightWidth += Math.Max(0, rightCount - 1) * Spacing;
            var x = 0.0;
            for (var i = 0; i < children.Count; i++)
            {
                var child = children[i];
                if (i == rightStart)
                {
                    x = Math.Max(x, finalSize.Width - rightWidth);
                }

                if (i >= _shown.Length || !_shown[i])
                {
                    child.Arrange(new Rect(finalSize.Width + 100, 0, child.DesiredSize.Width, child.DesiredSize.Height));
                    continue;
                }

                var childHeight = child.VerticalAlignment == VerticalAlignment.Stretch ? finalSize.Height : child.DesiredSize.Height;
                var y = child.VerticalAlignment switch
                {
                    VerticalAlignment.Top => 0,
                    VerticalAlignment.Bottom => finalSize.Height - childHeight,
                    VerticalAlignment.Center => (finalSize.Height - childHeight) / 2,
                    _ => 0,
                };
                child.Arrange(new Rect(x, y, _widths[i], childHeight));
                x += _widths[i] + Spacing;
            }

            return finalSize;
        }
    }
}
