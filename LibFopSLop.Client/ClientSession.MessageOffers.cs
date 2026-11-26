using System.Collections.Concurrent;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly ConcurrentDictionary<Guid, PendingInventoryOffer> _inventoryOffers = new();
        private readonly ConcurrentDictionary<Guid, FriendshipOfferEvent> _friendshipOffers = new();

        public async Task<Guid> OfferInventoryItemAsync(Guid recipient, Guid itemId, CancellationToken token)
        {
            const uint copyAndTransfer = 0xA000;
            var details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, token).ConfigureAwait(false);
            if (recipient == AgentId || details.OwnerId != AgentId || details.OwnerMask is not { } mask || (mask & copyAndTransfer) != copyAndTransfer
                || details.Item.AssetType is not (>= 0 and <= 127 and not (24 or 25)))
            {
                throw new InvalidOperationException("Only owned, copyable, transferable base items can be offered to another resident.");
            }

            var transaction = Guid.NewGuid();
            var bucket = new byte[17];
            bucket[0] = (byte)details.Item.AssetType.Value;
            details.Item.Id.TryWriteBytes(bucket.AsSpan(1), bigEndian: true, out _);
            await QueueResidentInstantAsync(recipient, transaction, InstantDialog.InventoryOffered, details.Item.Name, bucket, token).ConfigureAwait(false);
            return transaction;
        }

        public async Task RespondToInventoryOfferAsync(Guid transaction, Guid? folder, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (folder is { } destination)
            {
                ArgumentOutOfRangeException.ThrowIfEqual(destination, Guid.Empty);
                await FetchInventoryFolderAsync(destination, InventorySource.Personal, token).ConfigureAwait(false);
            }

            if (_inventoryOffers.TryRemove(transaction, out var offer) == false)
            {
                throw new InvalidOperationException("The inventory offer is not pending.");
            }

            var dialog = (offer.Source, folder.HasValue) switch
            {
                (InventoryOfferSource.Resident, true) => InstantDialog.InventoryAccepted,
                (InventoryOfferSource.Resident, false) => InstantDialog.InventoryDeclined,
                (InventoryOfferSource.Object, true) => InstantDialog.TaskInventoryAccepted,
                (InventoryOfferSource.Object, false) => InstantDialog.TaskInventoryDeclined,
                (InventoryOfferSource.GroupNotice, true) => InstantDialog.GroupNoticeInventoryAccepted,
                _ => InstantDialog.GroupNoticeInventoryDeclined,
            };
            var bucket = folder?.ToByteArray(bigEndian: true) ?? [0];
            await QueueResidentInstantAsync(offer.Sender, transaction, dialog, string.Empty, bucket, token).ConfigureAwait(false);
        }

        public Task OfferFriendshipAsync(Guid recipient, string text, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(recipient, AgentId);
            return QueueGroupInstantAsync(recipient, CallingCardFolder(), InstantDialog.FriendshipOffered, _accountName, text, token);
        }

        public async Task RespondToFriendshipOfferAsync(Guid id, bool accept, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Guid? folder = accept ? CallingCardFolder() : null;
            if (_friendshipOffers.TryRemove(id, out _) == false)
            {
                throw new InvalidOperationException("The online friendship offer is not pending.");
            }

            var login = _login!;
            var kind = accept ? MessageId.AcceptFriendship : MessageId.DeclineFriendship;
            await QueueGroupPacketAsync(kind, SimMessages.FriendshipResponse(login.Agent, login.Session, id, folder), token).ConfigureAwait(false);
        }

        private Guid CallingCardFolder()
        {
            var inventory = GetInventorySkeleton(InventorySource.Personal);
            var folders = inventory?.Folders.Where(folder => folder.PreferredType == 2 && folder.ParentId == inventory.RootId).ToArray();
            if (folders is not { Length: 1 })
            {
                throw new InvalidOperationException("No unique calling-card folder was found.");
            }

            return folders[0].Id;
        }

        private Task QueueResidentInstantAsync(Guid target, Guid id, InstantDialog dialog, string text, byte[] bucket, CancellationToken token)
        {
            var login = _login!;
            var message = new SimInstantMessage(login.Agent, target, id, dialog, _accountName, text, false);
            return QueueGroupPacketAsync(MessageId.ImprovedInstantMessage, SimMessages.InstantMessage(login.Agent, login.Session, message, bucket), token);
        }

        private void PublishInventoryOffer(SimInstantMessage message, byte assetType, Guid? item, string text)
        {
            if (message.Conversation == Guid.Empty || item == Guid.Empty || _inventoryOffers.Count >= 128)
            {
                return;
            }

            var source = message.Dialog switch
            {
                InstantDialog.InventoryOffered => InventoryOfferSource.Resident,
                InstantDialog.TaskInventoryOffered => InventoryOfferSource.Object,
                _ => InventoryOfferSource.GroupNotice,
            };
            if (_inventoryOffers.TryAdd(message.Conversation, new PendingInventoryOffer(message.Sender, source)))
            {
                _events.TryWrite(new InventoryOfferEvent(message.Sender, message.SenderName, message.Conversation, source, assetType, item, text));
            }
        }

        private void PublishFriendshipOffer(SimInstantMessage message)
        {
            if (message.IsOffline || message.Conversation == Guid.Empty || _friendshipOffers.Count >= 128)
            {
                return;
            }

            var offer = new FriendshipOfferEvent(message.Sender, message.SenderName, message.Conversation, message.Text);
            if (_friendshipOffers.TryAdd(offer.TransactionId, offer))
            {
                _events.TryWrite(offer);
            }
        }

        private sealed record PendingInventoryOffer(Guid Sender, InventoryOfferSource Source);
    }
}
