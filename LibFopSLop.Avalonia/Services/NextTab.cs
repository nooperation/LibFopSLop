using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Ctrl+Page Down goes to the next tab from anywhere in it, Ctrl+Page Up to the one before; so does Ctrl+Tab, which goes through
    /// the chats in the main window. The focus goes to the head of the tab: a screen reader says its name, and Tab leads into it.
    /// </summary>
    public static class NextTab
    {
        private static bool s_isStarted;

        public static void Start()
        {
            if (s_isStarted == false)
            {
                s_isStarted = true;
                // Before the control with the focus: lists and scrolling panels take Page Down with any other key
                InputElement.KeyDownEvent.AddClassHandler<Window>(static (window, e) => OnKeyDown(window, e), RoutingStrategies.Tunnel);
            }
        }

        /// <summary>The number of the tab to go to; those that cannot be used are left out. -1 when there is no other.</summary>
        internal static int After(IReadOnlyList<bool> canBeUsed, int current, int step)
        {
            for (var tried = 1; tried < canBeUsed.Count; tried++)
            {
                var index = ((current + step * tried) % canBeUsed.Count + canBeUsed.Count) % canBeUsed.Count;
                if (canBeUsed[index])
                {
                    return index;
                }
            }

            return -1;
        }

        private static int StepOf(KeyEventArgs e, bool isMain) => (e.Key, e.KeyModifiers) switch
        {
            (Key.PageDown, KeyModifiers.Control) => 1,
            (Key.PageUp, KeyModifiers.Control) => -1,
            (Key.Tab, KeyModifiers.Control) when isMain == false => 1,
            (Key.Tab, KeyModifiers.Control | KeyModifiers.Shift) when isMain == false => -1,
            _ => 0,
        };

        private static void OnKeyDown(Window window, KeyEventArgs e)
        {
            var step = StepOf(e, window is MainWindow);
            // In the world view the keys move the camera and the avatar
            if (e.Handled || step == 0 || window.FocusManager?.GetFocusedElement() is WorldViewport)
            {
                return;
            }

            if (TabsFor(window) is not { } tabs)
            {
                return;
            }

            var heads = Enumerable.Range(0, tabs.ItemCount).Select(index => tabs.ContainerFromIndex(index) as TabItem).ToArray();
            var next = After(heads.Select(static head => head is { IsEffectivelyEnabled: true, IsVisible: true }).ToArray(), tabs.SelectedIndex, step);
            if (next >= 0 && heads[next] is { } chosen)
            {
                e.Handled = true;
                tabs.SelectedIndex = next;
                chosen.Focus(NavigationMethod.Tab);
            }
        }

        /// <summary>Those around the focus, the inner ones first; else the first of the window.</summary>
        private static TabControl? TabsFor(Window window)
        {
            var focused = window.FocusManager?.GetFocusedElement() as Visual;
            return focused?.GetSelfAndVisualAncestors().OfType<TabControl>().FirstOrDefault(CanBeUsed)
                ?? window.GetVisualDescendants().OfType<TabControl>().FirstOrDefault(CanBeUsed);
        }

        private static bool CanBeUsed(TabControl tabs) => tabs is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, ItemCount: > 1 };
    }
}
