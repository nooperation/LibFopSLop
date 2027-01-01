using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// For a list whose rows do something at a double-click: Enter on a row does the same. A KeyDown handler on the list does
    /// not get Enter or Space: the row takes them to choose itself, and arrow keys go to the list before it.
    /// </summary>
    public static class EnterOpensRow
    {
        public static readonly AttachedProperty<bool> OnProperty = AvaloniaProperty.RegisterAttached<ListBox, bool>("On", typeof(EnterOpensRow));

        static EnterOpensRow()
        {
            // On the way down: the row itself takes Enter to choose it, and a default button would take it after that
            InputElement.KeyDownEvent.AddClassHandler<ListBox>(static (list, e) => OnKeyDown(list, e), RoutingStrategies.Tunnel);
        }

        public static bool GetOn(ListBox list) => list.GetValue(OnProperty);

        public static void SetOn(ListBox list, bool value) => list.SetValue(OnProperty, value);

        /// <summary>What the row shows that was double-clicked. Two quick clicks on a button or a box in it are not meant for the row.</summary>
        internal static T? RowOf<T>(TappedEventArgs e)
            where T : class
        {
            return e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
                ? source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as T
                : null;
        }

        private static void OnKeyDown(ListBox list, KeyEventArgs e)
        {
            // A button in a row has its own Enter
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || GetOn(list) == false || e.Source is not ListBoxItem row)
            {
                return;
            }

            if (row.IsSelected == false)
            {
                list.SelectedItem = list.ItemFromContainer(row);
            }

            e.Handled = true;
            // The handlers look at the row or at what is chosen, never at the place of the pointer: there is none
            row.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));
        }
    }
}
