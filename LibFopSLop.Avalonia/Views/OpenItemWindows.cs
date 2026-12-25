using Avalonia.Controls;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// One window for each item, as the official viewer keys its previews (LLFloaterReg::showTypedInstance): opening an item
    /// again brings its window forward. Two editors of one item would save over each other.
    /// </summary>
    internal static class OpenItemWindows
    {
        private static readonly Dictionary<(Type Kind, Guid Item, Guid Holder), Window> s_open = [];

        /// <param name="holderId">The object the item is in, or an empty id for the inventory.</param>
        public static T Show<T>(Window? owner, Guid itemId, Func<T> create, Guid holderId = default)
            where T : Window
        {
            var key = (typeof(T), itemId, holderId);
            if (s_open.TryGetValue(key, out var known))
            {
                if (known.WindowState == WindowState.Minimized)
                {
                    known.WindowState = WindowState.Normal;
                }

                known.Activate();
                return (T)known;
            }

            var window = create();
            s_open[key] = window;
            window.Closed += (_, _) => s_open.Remove(key);
            if (owner is null)
            {
                window.Show();
            }
            else
            {
                window.Show(owner);
            }

            return window;
        }
    }
}
