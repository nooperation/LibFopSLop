using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Typing the first letters goes to a row, in every list and tree. The text search of Avalonia's lists chooses the row but
    /// leaves the focus behind, so that a screen reader says nothing and the arrow keys go on from the old row.
    /// </summary>
    public static class TypeToFind
    {
        private static readonly ConditionalWeakTable<Control, TypeAhead> s_typed = [];
        private static bool s_isStarted;

        public static void Start()
        {
            if (s_isStarted)
            {
                return;
            }

            s_isStarted = true;
            InputElement.TextInputEvent.AddClassHandler<ListBox>(static (list, e) => e.Handled = e.Handled || (IsRow(list, e.Source) && Find(list, e.Text)));
            InputElement.TextInputEvent.AddClassHandler<TreeView>(static (tree, e) => e.Handled = e.Handled || (IsRow(tree, e.Source) && Find(tree, e.Text)));
            // A row takes the space bar to choose itself; within a word it is a letter like the others
            InputElement.KeyDownEvent.AddClassHandler<ListBox>(static (list, e) => OnKeyDown(list, e), RoutingStrategies.Tunnel);
            InputElement.KeyDownEvent.AddClassHandler<TreeView>(static (tree, e) => OnKeyDown(tree, e), RoutingStrategies.Tunnel);
        }

        /// <summary>The letters typed in a list so far.</summary>
        public static TypeAhead In(Control list) => s_typed.GetValue(list, static _ => new TypeAhead());

        /// <summary>A text box in a row keeps its letters.</summary>
        private static bool IsRow(Control list, object? source) => source is ListBoxItem or TreeViewItem || ReferenceEquals(source, list);

        private static void OnKeyDown(Control list, KeyEventArgs e)
        {
            if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && e.Handled == false && IsRow(list, e.Source) && In(list).IsGoingOn(DateTime.UtcNow))
            {
                e.Handled = list is ListBox box ? Find(box, " ") : Find((TreeView)list, " ");
            }
        }

        private static bool Find(ListBox list, string? letters)
        {
            var index = In(list).Find(letters ?? string.Empty, [.. list.Items.Select(TypeAhead.TextOf)], list.SelectedIndex, DateTime.UtcNow);
            if (index < 0)
            {
                return false;
            }

            list.SelectedIndex = index;
            list.ScrollIntoView(index);
            if (list.ContainerFromIndex(index) is { } row)
            {
                row.Focus(NavigationMethod.Directional);
            }
            else
            {
                // Once the row it scrolled to is there
                Dispatcher.UIThread.Post(() => list.ContainerFromIndex(index)?.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
            }

            return true;
        }

        private static bool Find(TreeView tree, string? letters)
        {
            var rows = new List<TreeViewItem>();
            Collect(tree, rows);
            var chosen = tree.SelectedItem is { } item ? rows.FindIndex(row => ReferenceEquals(tree.TreeItemFromContainer(row), item)) : -1;
            var index = In(tree).Find(letters ?? string.Empty, [.. rows.Select(row => TypeAhead.TextOf(tree.TreeItemFromContainer(row)))], chosen, DateTime.UtcNow);
            if (index < 0)
            {
                return false;
            }

            tree.SelectedItem = tree.TreeItemFromContainer(rows[index]);
            rows[index].BringIntoView();
            rows[index].Focus(NavigationMethod.Directional);
            return true;
        }

        /// <summary>The rows that can be seen by scrolling, from top to bottom: not those in closed folders.</summary>
        private static void Collect(ItemsControl parent, List<TreeViewItem> rows)
        {
            for (var index = 0; index < parent.ItemCount; index++)
            {
                if (parent.ContainerFromIndex(index) is TreeViewItem { IsVisible: true } row)
                {
                    rows.Add(row);
                    if (row.IsExpanded)
                    {
                        Collect(row, rows);
                    }
                }
            }
        }
    }
}
