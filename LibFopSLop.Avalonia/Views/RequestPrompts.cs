using Avalonia.Controls;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Shared optional-reason prompts for friend and teleport requests.</summary>
    public static class RequestPrompts
    {
        public static Task<string?> AskReasonAsync(Window owner, string title, string label, string initial)
        {
            return new TextPromptWindow(title, label, initial, allowEmpty: true).ShowDialog<string?>(owner);
        }

        public static async Task OfferFriendshipAsync(MainViewModel viewModel, Window owner, Guid agentId, string name)
        {
            var reason = await AskReasonAsync(owner, "Add friend", $"Message to {name} (optional)", "Would you like to be friends?");
            if (reason is not null)
            {
                await viewModel.OfferFriendshipAsync(agentId, name, reason);
            }
        }

        public static async Task OfferTeleportAsync(MainViewModel viewModel, Window owner, Guid agentId, string name)
        {
            var reason = await AskReasonAsync(owner, "Offer teleport", $"Message to {name} (optional)", "Would you like to teleport to me?");
            if (reason is not null)
            {
                await viewModel.OfferTeleportToAsync(agentId, name, reason);
            }
        }

        public static async Task RequestTeleportAsync(MainViewModel viewModel, Window owner, Guid agentId, string name)
        {
            var reason = await AskReasonAsync(owner, "Request teleport", $"Message to {name} (optional)", "Could you please offer me a teleport?");
            if (reason is not null)
            {
                await viewModel.RequestTeleportFromAsync(agentId, name, reason);
            }
        }
    }
}
