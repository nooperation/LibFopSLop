using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// The <c>window</c> action: reads and drives the controls of any open window by name, the way a person would (values
    /// go in through the control, buttons through their automation peer), so a window needs no action of its own to be
    /// checked. Runs on the UI thread.
    /// </summary>
    public sealed partial class DesktopDiagnosticsServer
    {
        private const int MaximumReportedControls = 400;

        // The context menu that opened last; it stands in a window of its own that no list knows
        private static ContextMenu? s_lastMenu;

        static DesktopDiagnosticsServer()
        {
            MenuBase.IsOpenProperty.Changed.AddClassHandler<ContextMenu>(static (menu, change) =>
            {
                if (change.NewValue is true)
                {
                    s_lastMenu = menu;
                }
            });
        }

        private async Task<object> DriveWindowAsync(JsonElement root)
        {
            var windows = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows ?? [];
            var type = ReadString(root, "type", string.Empty);
            var titleText = ReadString(root, "title", string.Empty);
            // The newest match: a second window of a kind opens after the first.
            var target = type.Length == 0 && titleText.Length == 0
                ? null
                : windows.LastOrDefault(window =>
                    (type.Length == 0 || string.Equals(window.GetType().Name, type, StringComparison.OrdinalIgnoreCase))
                    && (titleText.Length == 0 || (window.Title ?? string.Empty).Contains(titleText, StringComparison.OrdinalIgnoreCase)));
            if (ReadString(root, "clipboard", string.Empty) is { Length: > 0 } clipboardText
                && GetUiTopLevel()?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(clipboardText).ConfigureAwait(true);
            }

            var done = new List<string>();
            if (target is not null)
            {
                if (root.TryGetProperty("set", out var values) && values.ValueKind == JsonValueKind.Object)
                {
                    foreach (var pair in values.EnumerateObject())
                    {
                        done.Add($"{pair.Name}: {SetControlValue(RequireControl(target, pair.Name), pair.Value)}");
                    }
                }

                if (root.TryGetProperty("click", out var clicks))
                {
                    var names = clicks.ValueKind == JsonValueKind.Array
                        ? clicks.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray()
                        : [clicks.GetString() ?? string.Empty];
                    foreach (var name in names)
                    {
                        done.Add($"{name}: {ClickNamed(target, name)}");
                        await Task.Delay(50).ConfigureAwait(true);
                    }
                }

                // menu: the right-click menu of a control is opened, with menuRow that of a row of a list; pick then takes an entry
                if (ReadString(root, "menu", string.Empty) is { Length: > 0 } menuOf)
                {
                    var control = RequireControl(target, menuOf);
                    if (control is ItemsControl rows && TryReadNumber(root, "menuRow", out var menuRow))
                    {
                        // These lists build the menu for the row that is asked about
                        var row = rows.ContainerFromIndex((int)menuRow) ?? throw new HttpRequestException(404, $"'{menuOf}' shows no row {menuRow}.");
                        row.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent, Source = row });
                    }
                    else
                    {
                        var owner = control.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(static item => item.ContextMenu is not null)
                            ?? throw new HttpRequestException(404, $"'{menuOf}' has no right-click menu.");
                        owner.ContextMenu!.Open(owner);
                    }

                    await Task.Delay(100).ConfigureAwait(true);
                    done.Add($"{menuOf}: menu opened");
                }

                // pick: an entry ("Parent/Child") of the context menu that a click opened
                if (ReadString(root, "pick", string.Empty) is { Length: > 0 } entryPath)
                {
                    var entry = s_lastMenu is { IsOpen: true } open ? Views.InventoryWindow.FindMenuItem(open, entryPath) : null;
                    if (entry is null)
                    {
                        throw new HttpRequestException(404, $"No open menu has '{entryPath}'.");
                    }

                    done.Add($"{entryPath}: {(entry.IsEnabled ? "picked" : "disabled")}");
                    if (entry.IsEnabled)
                    {
                        // As with a real click, while the menu is open: a closed one has lost its bindings
                        Views.InventoryWindow.SwitchCheckMark(entry);
                    }

                    s_lastMenu?.Close();
                    if (entry.IsEnabled)
                    {
                        Views.InventoryWindow.InvokeMenuItem(entry, switchMark: false);
                    }
                }

                // key: a chord pressed in the control named by keyIn ("focused": where the focus is); leave: that control loses the focus
                if (ReadString(root, "keyIn", string.Empty) is { Length: > 0 } typedIn)
                {
                    // Without a focus the window gets the keys
                    var control = typedIn == "focused" ? target.FocusManager?.GetFocusedElement() as Control ?? target : RequireControl(target, typedIn);
                    if (typedIn != "focused")
                    {
                        control.Focus();
                    }

                    if (ReadString(root, "key", string.Empty) is { Length: > 0 } chord)
                    {
                        var gesture = KeyGesture.Parse(chord);
                        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = gesture.Key, KeyModifiers = gesture.KeyModifiers, Source = control });
                        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = gesture.Key, KeyModifiers = gesture.KeyModifiers, Source = control });
                        var now = target.FocusManager?.GetFocusedElement() as Control;
                        done.Add($"{typedIn}: pressed {chord}, now in {now?.Name ?? now?.GetType().Name}: {(now is null ? null : global::Avalonia.Automation.AutomationProperties.GetName(now) ?? (now as HeaderedContentControl)?.Header as string ?? (now as ContentControl)?.Content as string)}");
                    }

                    // letters: typed there one by one, as on a keyboard whose keys nothing else took
                    foreach (var letter in ReadString(root, "letters", string.Empty))
                    {
                        var at = target.FocusManager?.GetFocusedElement() as Control ?? control;
                        var press = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = letter == ' ' ? Key.Space : Key.None, Source = at };
                        at.RaiseEvent(press);
                        if (press.Handled == false)
                        {
                            at.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = letter.ToString(), Source = at });
                        }

                        await Task.Delay(60).ConfigureAwait(true);
                        var now = target.FocusManager?.GetFocusedElement() as Control;
                        done.Add($"typed {letter}, now in {now?.Name ?? now?.GetType().Name}: {(now is null ? null : global::Avalonia.Automation.AutomationProperties.GetName(now))}");
                    }

                    if (ReadFlag(root, "leave"))
                    {
                        target.FocusManager?.Focus(null);
                        done.Add($"{typedIn}: left");
                    }
                }

                // hold: a button that works while it is down, held with the space bar for holdMs
                if (ReadString(root, "hold", string.Empty) is { Length: > 0 } held)
                {
                    var button = RequireControl(target, held);
                    button.Focus();
                    button.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space, Source = button });
                    await Task.Delay(TimeSpan.FromMilliseconds(TryReadNumber(root, "holdMs", out var holdMs) ? Math.Clamp(holdMs, 0, 60_000) : 500)).ConfigureAwait(true);
                    button.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space, Source = button });
                    done.Add($"{held}: held");
                }

                if (ReadString(root, "scrollTo", string.Empty) is { Length: > 0 } wanted)
                {
                    RequireControl(target, wanted).BringIntoView();
                    done.Add($"{wanted}: scrolled to");
                }

                // place: [x, y, width, height], as if the user had moved it; state: Normal, Maximized or Minimized
                if (root.TryGetProperty("place", out var place) && place.GetArrayLength() == 4)
                {
                    target.Position = new PixelPoint(place[0].GetInt32(), place[1].GetInt32());
                    target.Width = place[2].GetInt32();
                    target.Height = place[3].GetInt32();
                    done.Add("placed");
                }

                if (Enum.TryParse<WindowState>(ReadString(root, "state", string.Empty), out var wantedState))
                {
                    target.WindowState = wantedState;
                    done.Add(wantedState.ToString());
                }

                if (TryReadNumber(root, "waitMs", out var wait))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(wait, 0, 60_000))).ConfigureAwait(true);
                }

                if (ReadString(root, "shot", string.Empty) is { Length: > 0 } shot)
                {
                    done.Add($"shot: {SaveWindowPicture(target, shot)}");
                }

                // menuShot: the open context menu, or the open menu of the menu bar, which stand in windows of their own
                if (ReadString(root, "menuShot", string.Empty) is { Length: > 0 } menuShot)
                {
                    done.Add(OpenMenuRoot(target) is { } menuRoot ? $"menu: {SaveWindowPicture(menuRoot, menuShot)}" : "menu: none is open");
                }

                if (ReadFlag(root, "close"))
                {
                    target.Close();
                    done.Add("closed");
                }
            }

            return new
            {
                ok = true,
                action = "window",
                windows = windows.Select(window => new { type = window.GetType().Name, window.Title, window.IsVisible, window.IsActive, place = new[] { window.Position.X, window.Position.Y, (int)window.Bounds.Width, (int)window.Bounds.Height }, state = window.WindowState.ToString() }).ToArray(),
                target = target?.GetType().Name,
                done,
                menu = s_lastMenu is { IsOpen: true } shown ? Views.InventoryWindow.MenuHeaders(shown) : null,
                controls = target is null ? [] : DescribeControls(target, ReadString(root, "filter", string.Empty)),
            };
        }

        /// <summary>
        /// Every named control below the window, in tabs that are not shown too (the logical tree has them); the 3D view and what lies
        /// over it stand outside their tab, so only the visual tree has those.
        /// </summary>
        private static IEnumerable<Control> NamedControls(Window window)
        {
            var worldParts = window is MainWindow
                ? window.GetVisualDescendants().OfType<Controls.WorldViewport>().FirstOrDefault()?.GetVisualParent()?.GetVisualDescendants().OfType<Control>().Where(static control => control.TemplatedParent is null) ?? []
                : [];
            return window.GetLogicalDescendants().OfType<Control>().Union(worldParts)
                .Where(control => string.IsNullOrEmpty(control.Name) == false
                    || string.IsNullOrEmpty(AutomationProperties.GetName(control)) == false
                    || string.IsNullOrEmpty(AutomationProperties.GetAutomationId(control)) == false
                    || AutomationProperties.GetLiveSetting(control) != AutomationLiveSetting.Off
                    || control is Button or MenuItem or ListBoxItem);
        }

        private static Control RequireControl(Window window, string name)
        {
            // One that is shown goes first: hidden strips have buttons with the same words, and so have the entries of closed menus
            var controls = NamedControls(window).OrderByDescending(static control => control.IsEffectivelyVisible)
                .ThenBy(static control => control is MenuItem).ToArray();
            return Array.Find(controls, control => string.Equals(control.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? Array.Find(controls, control => string.Equals(AutomationProperties.GetAutomationId(control), name, StringComparison.OrdinalIgnoreCase))
                ?? Array.Find(controls, control => string.Equals(AutomationProperties.GetName(control), name, StringComparison.OrdinalIgnoreCase))
                ?? Array.Find(controls, control => string.Equals(ContentText(control), name, StringComparison.OrdinalIgnoreCase))
                ?? throw new HttpRequestException(404, $"No control named '{name}' in {window.GetType().Name}.");
        }

        private static string SetControlValue(Control control, JsonElement value)
        {
            var text = value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.GetRawText();
            switch (control)
            {
                case TextBox { IsReadOnly: true }:
                    return "read-only";
                case TextBox box:
                    box.Text = text;
                    return box.Text ?? string.Empty;
                case ToggleButton toggle:
                    if (toggle.IsChecked != (value.ValueKind == JsonValueKind.True))
                    {
                        ClickControl(toggle);
                    }

                    return $"{toggle.IsChecked}";
                case NumericUpDown number:
                    number.Value = value.GetDecimal();
                    return $"{number.Value}";
                case RangeBase range:
                    range.Value = value.GetDouble();
                    return range.Value.ToString(CultureInfo.InvariantCulture);
                case ListBox { SelectedItems: { } chosen } several when value.ValueKind == JsonValueKind.Array:
                    // Several rows by number
                    chosen.Clear();
                    foreach (var row in value.EnumerateArray())
                    {
                        chosen.Add(several.Items[row.GetInt32()]);
                    }

                    return $"{chosen.Count} chosen";
                case SelectingItemsControl list:
                    var index = value.ValueKind == JsonValueKind.Number
                        ? value.GetInt32()
                        : Enumerable.Range(0, list.ItemCount).FirstOrDefault(
                            item => ItemText(list.Items[item]).Contains(text, StringComparison.OrdinalIgnoreCase), -1);
                    if (index < 0 || index >= list.ItemCount)
                    {
                        throw new HttpRequestException(404, $"'{text}' is not in {control.Name}.");
                    }

                    list.SelectedIndex = index;
                    return ItemText(list.SelectedItem);
                default:
                    throw new HttpRequestException(400, $"{control.GetType().Name} takes no value.");
            }
        }

        /// <summary>Clicks a control, or with "Button > Item" an entry of the menu that a button opens.</summary>
        private static string ClickNamed(Window window, string name)
        {
            var parts = name.Split(" > ", 2);
            if (parts.Length < 2)
            {
                return ClickControl(RequireControl(window, name));
            }

            if (RequireControl(window, parts[0]) is not Button { Flyout: MenuFlyout menu } button)
            {
                throw new HttpRequestException(400, $"'{parts[0]}' opens no menu.");
            }

            menu.ShowAt(button);
            var item = menu.Items.OfType<MenuItem>().FirstOrDefault(entry => entry.IsEffectivelyEnabled && MenuText(entry) == PlainText(parts[1]))
                ?? throw new HttpRequestException(404, $"No entry '{parts[1]}' in {string.Join(" | ", menu.Items.OfType<MenuItem>().Select(MenuText))}.");
            var result = ClickControl(item);
            menu.Hide();
            return result;
        }

        // A run without a person has nobody to answer the question
        private static void CloseWithoutAsking(Window? window)
        {
            if (window is not null)
            {
                Views.UnsavedChanges.CloseWithoutAsking(window);
            }
        }

        /// <summary>A closed menu keeps what its commands could do when it was last open, so the command itself is asked.</summary>
        private static bool CanUse(Control control)
        {
            return control is MenuItem { Command: { } command } item ? command.CanExecute(item.CommandParameter) : control.IsEffectivelyEnabled;
        }

        private static string MenuText(MenuItem item) => (item.Header as TextBlock)?.Text ?? PlainText(item.Header?.ToString() ?? string.Empty);

        /// <summary>A menu text without the mark of its access key.</summary>
        private static string PlainText(string header) => header.Replace("_", string.Empty, StringComparison.Ordinal);

        /// <summary>The selected row as a screen reader names it; the item behind it is often a view model without a text.</summary>
        private static string SelectedText(SelectingItemsControl list)
        {
            return list.SelectedIndex >= 0 && list.ContainerFromIndex(list.SelectedIndex) is { } row
                && ControlAutomationPeer.CreatePeerForElement(row).GetName() is { Length: > 0 } name
                    ? name
                    : ItemText(list.SelectedItem);
        }

        private static string ClickControl(Control control)
        {
            if (CanUse(control) == false)
            {
                return "disabled";
            }

            if (control is MenuItem { ItemCount: > 0 } submenu)
            {
                // A menu opens with the menus it is in, which fills those that are made on opening
                foreach (var parent in submenu.GetLogicalAncestors().OfType<MenuItem>().Reverse())
                {
                    parent.IsSubMenuOpen = true;
                }

                submenu.IsSubMenuOpen = submenu.IsSubMenuOpen == false;
                return submenu.IsSubMenuOpen ? "opened" : "closed";
            }

            if (control is MenuItem menuItem)
            {
                // A real click switches the check mark first (DefaultMenuInteractionHandler.Click); the event also runs the item's command
                Views.InventoryWindow.SwitchCheckMark(menuItem);
                menuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

                return "clicked";
            }

            if (control is Expander expander)
            {
                expander.IsExpanded = expander.IsExpanded == false;
                return expander.IsExpanded ? "expanded" : "collapsed";
            }

            var peer = ControlAutomationPeer.CreatePeerForElement(control);
            if (peer.GetProvider<IToggleProvider>() is { } toggle)
            {
                toggle.Toggle();
                return "toggled";
            }

            if (peer.GetProvider<IInvokeProvider>() is { } invoke)
            {
                invoke.Invoke();
                return control is Button { Flyout: MenuFlyout { IsOpen: true } menu }
                    ? $"opened: {string.Join(" | ", menu.Items.OfType<MenuItem>().Select(MenuText))}"
                    : "clicked";
            }

            if (peer.GetProvider<ISelectionItemProvider>() is { } selection)
            {
                selection.Select();
                return "selected";
            }

            throw new HttpRequestException(400, $"{control.GetType().Name} cannot be clicked.");
        }

        private static object[] DescribeControls(Window window, string filter)
        {
            return NamedControls(window)
                .Select(control => new
                {
                    type = control.GetType().Name,
                    name = control.Name,
                    label = AutomationProperties.GetName(control) ?? ContentText(control),
                    value = control switch
                    {
                        TextBox { PasswordChar: not '\0' } secret => string.IsNullOrEmpty(secret.Text) ? string.Empty : "(hidden)",
                        TextBox box => box.Text,
                        TextBlock block => block.Text,
                        ToggleButton toggle => $"{toggle.IsChecked}",
                        NumericUpDown number => $"{number.Value}",
                        RangeBase range => range.Value.ToString(CultureInfo.InvariantCulture),
                        SelectingItemsControl list => $"{list.SelectedIndex}/{list.ItemCount} {SelectedText(list)}",
                        _ => ContentText(control),
                    },
                    enabled = CanUse(control),
                    shown = control.IsEffectivelyVisible,
                    readOnly = (control as TextBox)?.IsReadOnly,
                    tip = ToolTip.GetTip(control) as string,
                    spoken = control is ListBoxItem ? ControlAutomationPeer.CreatePeerForElement(control).GetName() : null,
                })
                .Where(row => filter.Length == 0
                    || $"{row.name} {row.label} {row.value}".Contains(filter, StringComparison.OrdinalIgnoreCase))
                .Take(MaximumReportedControls)
                .ToArray<object>();
        }

        private static string? ContentText(Control control)
        {
            return control switch
            {
                // Not a HeaderedItemsControl
                HeaderedSelectingItemsControl menu => (menu.Header as string)?.Replace("_", string.Empty, StringComparison.Ordinal),
                HeaderedItemsControl headered => (headered.Header as string)?.Replace("_", string.Empty, StringComparison.Ordinal),
                HeaderedContentControl headered => headered.Header as string,
                ContentControl content => content.Content as string ?? (content.Content as TextBlock)?.Text,
                _ => null,
            };
        }

        private static string ItemText(object? item)
        {
            return item switch
            {
                null => string.Empty,
                Control control => ContentText(control) ?? control.Name ?? control.GetType().Name,
                _ => item.ToString() ?? string.Empty,
            };
        }

        private static TopLevel? OpenMenuRoot(Window window)
        {
            if (s_lastMenu is { IsOpen: true } menu)
            {
                return TopLevel.GetTopLevel(menu);
            }

            var opened = window.GetVisualDescendants().OfType<MenuItem>().FirstOrDefault(static item => item.IsSubMenuOpen);
            return opened?.GetRealizedContainers().FirstOrDefault() is { } entry ? TopLevel.GetTopLevel(entry) : null;
        }

        /// <summary>Draws the window's own content to a PNG; works behind other windows, but leaves native surfaces out.</summary>
        private static string SaveWindowPicture(TopLevel window, string path)
        {
            // At 96 dpi: with another scale, nested content is drawn at twice the scale.
            var size = window.ClientSize;
            using var picture = new RenderTargetBitmap(new PixelSize(Math.Max(1, (int)size.Width), Math.Max(1, (int)size.Height)));
            picture.Render(window);
            picture.Save(path);
            return path;
        }
    }
}
