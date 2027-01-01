using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A menu asked for with the keyboard opens at the row it is for, not where the mouse pointer happens to be.</summary>
    public static class MenuAtRow
    {
        /// <summary>A bigger control than a row: its lower edge is far from what is looked at.</summary>
        private const double TallestRow = 120;

        /// <summary>Some menus ask the grid before they open.</summary>
        private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(2);

        private static WeakReference<Control>? s_row;
        private static DateTime s_asked;
        private static bool s_isStarted;

        public static void Start()
        {
            if (s_isStarted)
            {
                return;
            }

            s_isStarted = true;
            InputElement.ContextRequestedEvent.AddClassHandler<TopLevel>(static (window, e) => OnRequested(window, e), RoutingStrategies.Tunnel);
            MenuBase.IsOpenProperty.Changed.AddClassHandler<ContextMenu>(static (menu, change) =>
            {
                if (change.NewValue is true)
                {
                    OnOpened(menu);
                }
            });
        }

        private static void OnRequested(TopLevel window, ContextRequestedEventArgs e)
        {
            s_row = e.TryGetPosition(window, out _) == false && e.Source is Control control ? new WeakReference<Control>(control) : null;
            s_asked = DateTime.UtcNow;
        }

        private static void OnOpened(ContextMenu menu)
        {
            if (s_row is null || s_row.TryGetTarget(out var row) == false || DateTime.UtcNow - s_asked > s_patience || menu.Parent is not Popup popup)
            {
                return;
            }

            s_row = null;
            if (menu.Placement == PlacementMode.Pointer && TopLevel.GetTopLevel(row) is not null)
            {
                popup.PlacementTarget = row;
                popup.Placement = row.Bounds.Height <= TallestRow ? PlacementMode.BottomEdgeAlignedLeft : PlacementMode.Center;
            }
        }
    }
}
