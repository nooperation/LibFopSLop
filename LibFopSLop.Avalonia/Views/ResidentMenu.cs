using Avalonia.Controls;
using Avalonia.Input.Platform;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Builds the standard resident context menu for profile links outside the main window.</summary>
    public static class ResidentMenu
    {
        public static ContextMenu Build(MainViewModel viewModel, Window owner, Guid agentId, string name)
        {
            var menu = new ContextMenu();
            menu.Items.Add(CreateMenuItem(
                "View profile",
                () => viewModel.RequestResidentProfile(agentId, name)));
            var message = CreateMenuItem("Send IM…", () => viewModel.OpenDirectMessage(agentId, name));
            message.IsEnabled = viewModel.RlvAllowsConversation(agentId);
            menu.Items.Add(message);
            menu.Items.Add(CreateMenuItem(
                "Add friend…",
                () => Run(viewModel, () => RequestPrompts.OfferFriendshipAsync(viewModel, owner, agentId, name))));
            menu.Items.Add(CreateMenuItem(
                "Teleport to…",
                () => Run(viewModel, () => viewModel.TeleportToAgentAsync(agentId, name))));
            menu.Items.Add(CreateMenuItem(
                "Offer teleport",
                () => Run(viewModel, () => RequestPrompts.OfferTeleportAsync(viewModel, owner, agentId, name))));
            menu.Items.Add(CreateMenuItem(
                "Request teleport",
                () => Run(viewModel, () => RequestPrompts.RequestTeleportAsync(viewModel, owner, agentId, name))));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem(
                "Report abuse…",
                () => _ = ShowAbuseReportAsync(viewModel, owner, agentId, name)));
            menu.Items.Add(CreateMenuItem(
                "Block",
                () => Run(viewModel, () => viewModel.BlockResidentAsync(agentId, name))));
            menu.Items.Add(CreateBlockForItem(viewModel, agentId, name));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem(
                "Copy name",
                () => _ = CopyAsync(viewModel, owner, viewModel.RlvContactName(agentId, name), "Name copied to the clipboard.")));
            menu.Items.Add(CreateMenuItem(
                "Copy URL",
                () => _ = CopyAsync(
                    viewModel,
                    owner,
                    $"secondlife:///app/agent/{agentId}/about",
                    "Profile URL copied to the clipboard.")));
            menu.Items.Add(CreateMenuItem(
                "Copy mention URI",
                () => _ = CopyAsync(
                    viewModel,
                    owner,
                    $"secondlife:///app/agent/{agentId}/mention",
                    "Mention URI copied to the clipboard.")));
            return menu;
        }

        /// <summary>The entry with the blocks that end by themselves.</summary>
        internal static MenuItem CreateBlockForItem(MainViewModel viewModel, Guid agentId, string name)
        {
            var item = new MenuItem { Header = "Block for a while" };
            foreach (var (text, time) in new[] { ("An hour", TimeSpan.FromHours(1)), ("A day", TimeSpan.FromDays(1)), ("A week", TimeSpan.FromDays(7)) })
            {
                item.Items.Add(CreateMenuItem(text, () => Run(viewModel, () => viewModel.BlockResidentForAsync(agentId, name, time))));
            }

            return item;
        }

        private static MenuItem CreateMenuItem(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            return item;
        }

        private static void Run(MainViewModel viewModel, Func<Task> action)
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

        private static async Task CopyAsync(
            MainViewModel viewModel,
            Window owner,
            string text,
            string successMessage)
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

        private static async Task ShowAbuseReportAsync(
            MainViewModel viewModel,
            Window owner,
            Guid agentId,
            string name)
        {
            var request = await new AbuseReportWindow(name).ShowDialog<AbuseReportRequest?>(owner);
            if (request is not null)
            {
                await viewModel.ReportAbuseAsync(agentId, name, request.Category, request.Summary, request.Details);
            }
        }
    }
}
