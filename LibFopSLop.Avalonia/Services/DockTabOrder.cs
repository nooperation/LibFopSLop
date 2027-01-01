using Avalonia.Controls;
using Avalonia.Input;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Tab goes through a <see cref="DockPanel"/> as it is read, from the top to the bottom and from the left to the right. The
    /// file has what is docked at the bottom or the right before the contents, and Tab would go there first: "Close" before all.
    /// </summary>
    public static class DockTabOrder
    {
        private static bool s_isStarted;

        public static void Start()
        {
            if (s_isStarted == false)
            {
                s_isStarted = true;
                Control.LoadedEvent.AddClassHandler<DockPanel>(static (panel, _) => Apply(panel));
            }
        }

        /// <summary>The children by their number, as they are read.</summary>
        public static IReadOnlyList<int> Order(IReadOnlyList<Dock> docks)
        {
            // Each child takes its edge of what the ones before it left over: the rest comes after the left and the top edge, and before the others
            var first = new List<int>();
            var last = new Stack<int>();
            for (var index = 0; index < docks.Count; index++)
            {
                if (index < docks.Count - 1 && docks[index] is (Dock.Bottom or Dock.Right))
                {
                    last.Push(index);
                }
                else
                {
                    first.Add(index);
                }
            }

            return [.. first, .. last];
        }

        private static void Apply(DockPanel panel)
        {
            if (panel.TemplatedParent is not null || panel.Children.Count < 2)
            {
                return;
            }

            var order = Order([.. panel.Children.Select(DockPanel.GetDock)]);
            if (order.SequenceEqual(Enumerable.Range(0, order.Count)))
            {
                return;
            }

            // Groups of their own, or the numbers would count among those of the whole window
            Group(panel);
            for (var place = 0; place < order.Count; place++)
            {
                var child = panel.Children[order[place]];
                child.TabIndex = place;
                if (child.Focusable == false)
                {
                    Group(child);
                }
            }
        }

        private static void Group(Control control)
        {
            if (KeyboardNavigation.GetTabNavigation(control) == KeyboardNavigationMode.Continue)
            {
                KeyboardNavigation.SetTabNavigation(control, KeyboardNavigationMode.Local);
            }
        }
    }
}
