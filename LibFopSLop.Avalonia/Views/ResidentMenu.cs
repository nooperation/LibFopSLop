using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The menu of a person, the same in every list and window (<see cref="ResidentMenuRules"/>).</summary>
    public static class ResidentMenu
    {
        public static ContextMenu Build(MainViewModel viewModel, Window owner, Guid agentId, string name)
        {
            var menu = new ContextMenu();
            AddTo(menu.Items, viewModel, owner, agentId, name);
            return menu;
        }

        /// <summary>Adds the entries to a menu that has others too.</summary>
        internal static void AddTo(ItemCollection items, MainViewModel viewModel, Window owner, Guid agentId, string name)
        {
            foreach (var entry in ResidentMenuRules.Plan(viewModel.DescribeForMenu(agentId)))
            {
                if (entry.Action == ResidentAction.Separator)
                {
                    items.Add(new Separator());
                    continue;
                }

                var item = entry.Action switch
                {
                    ResidentAction.InviteToGroup => CreateInviteItem(viewModel, agentId, name),
                    ResidentAction.BlockFor => CreateBlockForItem(viewModel, agentId, name),
                    _ => CreateMenuItem(ResidentMenuRules.Label(entry.Action), () => Run(viewModel, () => DoAsync(entry.Action, viewModel, owner, agentId, name))),
                };
                item.IsEnabled = entry.IsEnabled;
                items.Add(item);
            }
        }

        private static async Task DoAsync(ResidentAction action, MainViewModel viewModel, Window owner, Guid agentId, string name)
        {
            await LetMenuCloseAsync();
            switch (action)
            {
                case ResidentAction.Profile:
                    viewModel.RequestResidentProfile(agentId, name);
                    break;
                case ResidentAction.Message:
                    viewModel.OpenDirectMessage(agentId, name);
                    break;
                case ResidentAction.VoiceCall:
                    await viewModel.StartVoiceCallAsync(agentId, name);
                    break;
                case ResidentAction.History:
                    await viewModel.RequestSavedChatsOfAsync(agentId, name);
                    break;
                case ResidentAction.TeleportTo:
                    await viewModel.TeleportToAgentAsync(agentId, name);
                    break;
                case ResidentAction.OfferTeleport:
                    await RequestPrompts.OfferTeleportAsync(viewModel, owner, agentId, name);
                    break;
                case ResidentAction.RequestTeleport:
                    await RequestPrompts.RequestTeleportAsync(viewModel, owner, agentId, name);
                    break;
                case ResidentAction.ShowOnMap:
                    await viewModel.FindResidentOnMapAsync(agentId, name);
                    break;
                case ResidentAction.ZoomIn:
                    viewModel.ZoomToResident(agentId);
                    break;
                case ResidentAction.Give:
                    await GiveAsync(viewModel, owner, agentId, name);
                    break;
                case ResidentAction.Pay:
                    viewModel.RequestPayAsync(agentId, name);
                    break;
                case ResidentAction.AddFriend:
                    await RequestPrompts.OfferFriendshipAsync(viewModel, owner, agentId, name);
                    break;
                case ResidentAction.RemoveFriend:
                    await viewModel.RemoveFriendAsync(agentId, name);
                    break;
                case ResidentAction.Report:
                    await ShowAbuseReportAsync(viewModel, owner, agentId, name);
                    break;
                case ResidentAction.Block:
                    await viewModel.BlockResidentAsync(agentId, name);
                    break;
                case ResidentAction.Unblock:
                    await viewModel.UnblockResidentAsync(agentId, name);
                    break;
                case ResidentAction.Freeze:
                    await viewModel.FreezeAvatarAsync(agentId, name);
                    break;
                case ResidentAction.Eject:
                    await viewModel.EjectAvatarAsync(agentId, name);
                    break;
                case ResidentAction.CopyName:
                    await CopyAsync(viewModel, owner, viewModel.RlvContactName(agentId, name), "Name copied to the clipboard.");
                    break;
                case ResidentAction.CopyUrl:
                    await CopyAsync(viewModel, owner, $"secondlife:///app/agent/{agentId}/about", "Profile URL copied to the clipboard.");
                    break;
                case ResidentAction.CopyId:
                    await CopyAsync(viewModel, owner, agentId.ToString("D"), "UUID copied to the clipboard.");
                    break;
                case ResidentAction.CopyMention:
                    await CopyAsync(viewModel, owner, $"secondlife:///app/agent/{agentId}/mention", "Mention URI copied to the clipboard.");
                    break;
            }
        }

        /// <summary>The menu closes first, or it takes the focus back from the window that opens.</summary>
        internal static async Task LetMenuCloseAsync() => await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);

        /// <summary>The row a right-click menu was asked for: the one under the pointer, or the chosen one for the menu key.</summary>
        internal static T? RowOf<T>(ListBox list, ContextRequestedEventArgs e)
            where T : class
        {
            return (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as T ?? list.SelectedItem as T;
        }

        /// <summary>A name for a menu, in which an underscore would mark an access key.</summary>
        internal static string WithoutAccessKey(string name) => name.Replace("_", "__", StringComparison.Ordinal);

        internal static Task GiveAsync(MainViewModel viewModel, Window owner, Guid agentId, string name)
        {
            return viewModel.GivePickedItemsAsync(agentId, name, async canGive =>
            {
                IReadOnlyList<InventoryItem> picked = [];
                var picker = new InventoryItemPickerWindow(
                    viewModel,
                    InventoryPickKind.Any,
                    items => picked = items,
                    $"for {viewModel.RlvContactName(agentId, name)}",
                    allowsSeveral: true,
                    canGive);
                await picker.ShowDialog(owner);
                return picked;
            });
        }

        /// <summary>The groups the user may invite to; each asks before the invitation goes out.</summary>
        private static MenuItem CreateInviteItem(MainViewModel viewModel, Guid agentId, string name)
        {
            var item = new MenuItem { Header = ResidentMenuRules.Label(ResidentAction.InviteToGroup) };
            foreach (var group in viewModel.ResolveInviteGroups())
            {
                item.Items.Add(CreateMenuItem(
                    WithoutAccessKey(group.Name),
                    () => Run(viewModel, () => viewModel.InviteResidentToGroupAsync(group.Id, group.Name, agentId, name))));
            }

            return item;
        }

        /// <summary>The entry with the blocks that end by themselves.</summary>
        private static MenuItem CreateBlockForItem(MainViewModel viewModel, Guid agentId, string name)
        {
            var item = new MenuItem { Header = ResidentMenuRules.Label(ResidentAction.BlockFor) };
            foreach (var (text, time) in new[] { ("An hour", TimeSpan.FromHours(1)), ("A day", TimeSpan.FromDays(1)), ("A week", TimeSpan.FromDays(7)) })
            {
                item.Items.Add(CreateMenuItem(text, () => Run(viewModel, () => viewModel.BlockResidentForAsync(agentId, name, time))));
            }

            return item;
        }

        /// <summary>For diagnostics: the entries as shown, those of submenus after a slash, and the chosen one clicked.</summary>
        internal static IReadOnlyList<(string Label, bool IsEnabled)> Describe(ContextMenu menu, string invoke)
        {
            var found = new List<(string, bool)>();
            Visit(menu.Items, string.Empty);
            return found;

            void Visit(ItemCollection items, string before)
            {
                foreach (var item in items.OfType<MenuItem>())
                {
                    var label = $"{before}{item.Header}";
                    found.Add((label, item.IsEnabled));
                    if (item.IsEnabled && string.Equals(label, invoke, StringComparison.Ordinal))
                    {
                        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    }

                    Visit(item.Items, $"{label}/");
                }
            }
        }

        internal static MenuItem CreateMenuItem(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            return item;
        }

        internal static void Run(MainViewModel viewModel, Func<Task> action)
        {
            _ = RunAsync(viewModel, action);
        }

        private static async Task RunAsync(MainViewModel viewModel, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception exception)
            {
                viewModel.Announcer.Announce($"The action failed: {exception.Message}", AnnouncementPriority.Assertive);
            }
        }

        internal static async Task CopyAsync(MainViewModel viewModel, Window owner, string text, string successMessage)
        {
            var clipboard = TopLevel.GetTopLevel(owner)?.Clipboard;
            if (clipboard is null)
            {
                viewModel.Announcer.Announce("The clipboard is not available.", AnnouncementPriority.Assertive);
                return;
            }

            try
            {
                await clipboard.SetTextAsync(text);
                viewModel.Announcer.Announce(successMessage, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                viewModel.Announcer.Announce($"Could not copy the text: {exception.Message}", AnnouncementPriority.Assertive);
            }
        }

        private static async Task ShowAbuseReportAsync(MainViewModel viewModel, Window owner, Guid agentId, string name)
        {
            var request = await new AbuseReportWindow(name).ShowDialog<AbuseReportRequest?>(owner);
            if (request is not null)
            {
                await viewModel.ReportAbuseAsync(agentId, name, request.Category, request.Summary, request.Details);
            }
        }
    }
}
