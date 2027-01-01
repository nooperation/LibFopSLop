using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Keeps the place of who works with the keyboard. Avalonia drops the focus when a row is removed or a button is disabled, even
    /// for a moment: a screen reader falls silent then, and Tab begins at the top of the window again. Here the focus goes to the
    /// row that took the place, or back to the control once it can be used again. It never goes to another control by itself: a
    /// second press of the same key would do something there that nobody asked for. Tab goes on from where the control was.
    /// </summary>
    public static class KeepPlace
    {
        /// <summary>How long a list may be empty, or a button disabled, until what was asked for is done.</summary>
        private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan s_justNow = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan s_step = TimeSpan.FromMilliseconds(200);

        private static readonly ConditionalWeakTable<Window, Place> s_places = [];
        private static bool s_isStarted;
        private static bool s_isWithKeys;
        private static DateTime s_lastPress;

        public static void Start()
        {
            if (s_isStarted)
            {
                return;
            }

            s_isStarted = true;
            InputElement.GotFocusEvent.AddClassHandler<Window>(static (window, e) => OnGotFocus(window, e), handledEventsToo: true);
            // At the control itself: one that was taken out of the window does not reach it any more
            InputElement.LostFocusEvent.AddClassHandler<Control>(static (control, e) => OnLostFocus(control, e), handledEventsToo: true);
            InputElement.KeyDownEvent.AddClassHandler<Window>(static (window, e) => OnKeyDown(window, e), RoutingStrategies.Tunnel);
            InputElement.PointerPressedEvent.AddClassHandler<Window>(static (_, _) => s_isWithKeys = false, RoutingStrategies.Tunnel, handledEventsToo: true);
            Window.WindowOpenedEvent.AddClassHandler<Window>(static (window, _) => OnOpened(window));
        }

        /// <summary>
        /// A window begins at its first control unless it chose one itself: without any, a screen reader says only the title, and
        /// the first key does nothing. One that opens beside the work, without becoming the active window, is left alone.
        /// </summary>
        private static void OnOpened(Window window)
        {
            // After what the window does when it opens
            Dispatcher.UIThread.Post(
                () =>
                {
                    // It leaves the keyboard to the world view. Who opened it with the keyboard wants to go there; those that open by themselves wait
                    if (window is { ShowActivated: false, IsActive: false, IsVisible: true } and not (MessagePopupWindow or RegionRestartWindow or ScriptDebugWindow)
                        && Interruption.IsWaiting(window) == false && s_isWithKeys && DateTime.UtcNow - s_lastPress < s_justNow)
                    {
                        window.Activate();
                    }

                    if (window is { IsActive: true, IsVisible: true } and not MainWindow && window.FocusManager is { } manager && HasFocus(window, manager) == false)
                    {
                        FirstStop(manager, window, NavigationDirection.Next)?.Focus(s_isWithKeys ? NavigationMethod.Tab : NavigationMethod.Unspecified);
                    }
                },
                DispatcherPriority.Background);
        }

        /// <summary>The focused control may also be one of the window that was in use before.</summary>
        private static bool HasFocus(Window window, IFocusManager manager) =>
            manager.GetFocusedElement() is Visual focused && ReferenceEquals(TopLevel.GetTopLevel(focused), window);

        /// <summary>The next stop of Tab. A row has parts that can have the focus, but are no stops of their own.</summary>
        private static IInputElement? FirstStop(IFocusManager manager, IInputElement from, NavigationDirection direction)
        {
            IInputElement? next = from;
            for (var step = 0; step < 20; step++)
            {
                next = manager.FindNextElement(direction, new FindNextElementOptions { FocusedElement = next });
                if (next is not Control { TemplatedParent: ListBoxItem or TreeViewItem })
                {
                    break;
                }
            }

            return next;
        }

        private static void OnGotFocus(Window window, FocusChangedEventArgs e)
        {
            if (e.Source is not Control control || ReferenceEquals(control, window))
            {
                return;
            }

            if (s_places.TryGetValue(window, out var place) == false)
            {
                place = new Place(window);
                s_places.Add(window, place);
                // What had the focus may be gone when a question over the window has been answered
                window.Activated += (_, _) => Dispatcher.UIThread.Post(place.Look, DispatcherPriority.Loaded);
            }

            place.Remember(control, e.NavigationMethod);
        }

        private static void OnLostFocus(Control control, RoutedEventArgs e)
        {
            if (ReferenceEquals(control, e.Source) == false)
            {
                return;
            }

            foreach (var (_, place) in s_places)
            {
                if (ReferenceEquals(place.Control, control))
                {
                    Dispatcher.UIThread.Post(place.Look, DispatcherPriority.Loaded);
                }
            }
        }

        private static void OnKeyDown(Window window, KeyEventArgs e)
        {
            s_isWithKeys = true;
            if (e.Key is Key.Enter or Key.Space)
            {
                s_lastPress = DateTime.UtcNow;
            }

            if (e.Key != Key.Tab || (e.KeyModifiers & ~KeyModifiers.Shift) != KeyModifiers.None || e.Handled
                || window.FocusManager?.GetFocusedElement() is not null || s_places.TryGetValue(window, out var place) == false)
            {
                return;
            }

            e.Handled = place.GoOn(e.KeyModifiers == KeyModifiers.Shift ? NavigationDirection.Previous : NavigationDirection.Next);
        }

        /// <summary>A row of a list or a tree, by its item and its number in the list.</summary>
        private sealed record Row(ItemsControl List, Control Container, object? Item, string Text, int Index);

        private sealed class Place(Window window)
        {
            private readonly List<Row> _rows = [];
            private readonly List<Control> _around = [];
            private NavigationMethod _method;
            private DispatcherTimer? _timer;
            private DateTime _until;

            public Control? Control { get; private set; }

            public void Remember(Control control, NavigationMethod method)
            {
                _timer?.Stop();
                Control = control;
                _method = method;
                _rows.Clear();
                _around.Clear();
                foreach (var ancestor in control.GetSelfAndVisualAncestors().OfType<Control>())
                {
                    _around.Add(ancestor);
                    if (ancestor is ListBoxItem or TreeViewItem && ItemsControl.ItemsControlFromItemContainer(ancestor) is { } list)
                    {
                        var item = list.ItemFromContainer(ancestor);
                        _rows.Add(new Row(list, ancestor, item, TypeAhead.TextOf(item), list.IndexFromContainer(ancestor)));
                    }
                }
            }

            /// <summary>Looks whether the focus was lost because its control cannot have it any more, and sets it again.</summary>
            public void Look()
            {
                if (IsLost() == false)
                {
                    return;
                }

                _until = DateTime.UtcNow + s_patience;
                if (Restore() == false)
                {
                    _timer ??= new DispatcherTimer(s_step, DispatcherPriority.Background, OnTick);
                    _timer.Start();
                }
            }

            /// <summary>Tab from a control that is disabled, hidden or gone.</summary>
            public bool GoOn(NavigationDirection direction)
            {
                if (Restore())
                {
                    // Tab goes on from there by itself
                    return false;
                }

                var from = _around.FirstOrDefault(control => ReferenceEquals(TopLevel.GetTopLevel(control), window));
                if (from is null || ReferenceEquals(from, window) || window.FocusManager is not { } manager)
                {
                    return false;
                }

                return FirstStop(manager, from, direction) is { } next && next.Focus(NavigationMethod.Tab);
            }

            private static bool CanHaveFocus(Control control) => control is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true, Focusable: true };

            private void OnTick(object? sender, EventArgs e)
            {
                if (IsLost() == false || DateTime.UtcNow > _until || Restore())
                {
                    _timer?.Stop();
                }
            }

            private bool IsLost() => window is { IsVisible: true, IsActive: true } && Control is not null && window.FocusManager?.GetFocusedElement() is null;

            private bool Restore()
            {
                // A list uses the control of a removed row for another one: it is the same place only with the same item
                if (Control is { } control && ReferenceEquals(TopLevel.GetTopLevel(control), window)
                    && _rows.All(static row => Equals(row.List.ItemFromContainer(row.Container), row.Item)))
                {
                    // Still there: disabled or hidden, and perhaps only for a moment
                    return CanHaveFocus(control) && control.Focus(_method);
                }

                foreach (var row in _rows)
                {
                    if (ReferenceEquals(TopLevel.GetTopLevel(row.List), window) == false || row.List.IsEffectivelyVisible == false)
                    {
                        continue;
                    }

                    if (row.List.ItemCount == 0)
                    {
                        // The last one of a folder: the folder is next. A list may be filled again
                        if (row.List is TreeViewItem)
                        {
                            return row.List.Focus(_method);
                        }

                        return false;
                    }

                    var index = IndexNow(row);
                    row.List.ScrollIntoView(index);
                    return row.List.ContainerFromIndex(index) is { } container && CanHaveFocus(container) && container.Focus(HowToGoTo(container));
                }

                return false;
            }

            /// <summary>A tree chooses the row that the arrow keys go to: with nothing chosen, the next key has something to work on.</summary>
            private NavigationMethod HowToGoTo(Control row) =>
                row.FindAncestorOfType<TreeView>() is { SelectedItem: null } ? NavigationMethod.Directional : _method;

            /// <summary>The same row when the list was only filled anew, else the chosen one, else the one that took its place.</summary>
            private static int IndexNow(Row row)
            {
                var items = row.List.Items;
                var same = items.IndexOf(row.Item);
                if (same < 0 && row.Text.Length > 0)
                {
                    same = items.Select(TypeAhead.TextOf).ToList().IndexOf(row.Text);
                }

                return same >= 0 ? same
                    : row.List is ListBox { SelectedIndex: >= 0 } list ? list.SelectedIndex
                    : Math.Clamp(row.Index, 0, items.Count - 1);
            }
        }
    }
}
