using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What the menu of a person needs to know and do (<see cref="ResidentMenuRules"/>).</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Asks for the saved chats of a person; the name is that of the account.</summary>
        public event EventHandler<string>? SavedChatsOfRequested;

        internal ResidentMenuState DescribeForMenu(Guid agentId)
        {
            return new ResidentMenuState(
                IsSelf: agentId == _selfId,
                IsFriend: IsFriend(agentId),
                IsOnline: IsFriendOnline(agentId),
                SharesMap: FriendSharesMap(agentId),
                IsBlocked: _session.Client is { } client && client.Chat.IsMuted(agentId),
                IsInView: RenderScene.TryGetObject(agentId, out var avatar) && avatar is not null,
                CanMessage: RlvAllowsConversation(agentId),
                CanCall: CanStartVoiceCall && RlvAllowsConversation(agentId),
                CanGive: RlvAllowsGiving && RlvAllowsInventory && ActiveRlv?.CanShare(agentId) != false,
                CanPay: RlvAllowsPayingResidents,
                HasInviteGroups: ResolveInviteGroups().Count > 0,
                CanModerate: CanModerateAvatar(agentId),
                CanReadHistory: RlvHidesName(agentId) == false);
        }

        /// <summary>Turns the camera to somebody's avatar while it is in the scene.</summary>
        public void ZoomToResident(Guid agentId)
        {
            if (RenderScene.TryGetObject(agentId, out var avatar) && avatar is not null)
            {
                ZoomToObject(agentId, avatar.Position);
            }
        }

        public async Task RequestSavedChatsOfAsync(Guid agentId, string name)
        {
            if (_session.Client is { } client)
            {
                SavedChatsOfRequested?.Invoke(this, await AccountNameAsync(client, agentId, name).ConfigureAwait(true));
            }
        }

        public async Task UnblockResidentAsync(Guid agentId, string name)
        {
            await UnblockByLinkAsync(agentId, RlvContactName(agentId, name)).ConfigureAwait(true);
            if (_session.Client is { } client && client.Chat.IsMuted(agentId) == false)
            {
                ForgetTimedBlock(agentId);
            }
        }

        /// <summary>
        /// Gives picked items to one person, with the same questions as "Give to…" in the inventory, whose window need not be open.
        /// </summary>
        public async Task GivePickedItemsAsync(Guid agentId, string name, Func<Func<InventoryItem, bool>, Task<IReadOnlyList<InventoryItem>>> pickAsync)
        {
            ArgumentNullException.ThrowIfNull(pickAsync);
            using var inventory = new InventoryViewModel(this);
            // What is worn cannot be given
            await inventory.RefreshOutfitAsync().ConfigureAwait(true);
            var items = await pickAsync(inventory.CanGiveItem).ConfigureAwait(true);
            if (items.Count > InventoryViewModel.MostGiftsAtOnce)
            {
                Announcer.Announce($"At most {InventoryViewModel.MostGiftsAtOnce} items can be given at once. Nothing was sent.", AnnouncementPriority.Assertive);
                return;
            }

            if (items.Count > 0)
            {
                await inventory.GiveItemsAsync(items, agentId, RlvContactName(agentId, name)).ConfigureAwait(true);
            }
        }
    }
}
