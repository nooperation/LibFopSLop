using System.Collections.Concurrent;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly ConcurrentDictionary<Guid, PendingInventoryOffer> _inventoryOffers = new();
        private readonly SemaphoreSlim _inventoryOfferResponses = new(1, 1);
        private readonly ConcurrentDictionary<Guid, FriendshipOfferEvent> _friendshipOffers = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _recentPeople = new();
        internal IReadOnlyList<Guid> RecentPeople => _recentPeople.Keys.ToArray();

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
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = stop.Token;
            await _inventoryOfferResponses.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_inventoryOffers.TryGetValue(transaction, out var offer) == false)
                {
                    throw new InvalidOperationException("The inventory offer is not pending.");
                }

                if (folder is { } destination)
                {
                    ArgumentOutOfRangeException.ThrowIfEqual(destination, Guid.Empty);
                    await ReadInventoryManagementFolderAsync(destination, ct).ConfigureAwait(false);
                }

                if (offer.Source == InventoryOfferSource.Resident)
                {
                    // Resident offers already contain a delivered copy; the viewer discards it locally rather than sending a task-offer reply.
                    var itemId = offer.ItemId ?? throw new InvalidOperationException("The resident offer has no delivered item.");
                    var details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, ct).ConfigureAwait(false);
                    if (details.OwnerId != AgentId)
                    {
                        throw new InvalidOperationException("The delivered inventory item is not owned by this resident.");
                    }

                    var item = await MoveInventoryItemAsync(itemId, folder, ct).ConfigureAwait(false);
                    _inventoryOffers.TryRemove(transaction, out _);
                    _events.TryWrite(new InventoryOfferHandledEvent(transaction, item.Id, folder.HasValue, item.ParentId));
                    return;
                }

                var dialog = (offer.Source, folder.HasValue) switch
                {
                    (InventoryOfferSource.Object, true) => InstantDialog.TaskInventoryAccepted,
                    (InventoryOfferSource.Object, false) => InstantDialog.TaskInventoryDeclined,
                    (InventoryOfferSource.GroupNotice, true) => InstantDialog.GroupNoticeInventoryAccepted,
                    _ => InstantDialog.GroupNoticeInventoryDeclined,
                };
                var bucket = folder?.ToByteArray(bigEndian: true) ?? [0];
                _inventoryOffers.TryRemove(transaction, out _);
                await QueueResidentInstantAsync(offer.Sender, transaction, dialog, string.Empty, bucket, ct).ConfigureAwait(false);
            }
            finally
            {
                _inventoryOfferResponses.Release();
            }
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
            if (_friendshipOffers.TryRemove(id, out var offer) == false)
            {
                throw new InvalidOperationException("The online friendship offer is not pending.");
            }

            var login = _login!;
            var kind = accept ? MessageId.AcceptFriendship : MessageId.DeclineFriendship;
            await QueuePacketToRegionAsync(offer.SourceRegionHandle, kind, SimMessages.FriendshipResponse(login.Agent, login.Session, id, folder), reliable: true, token: token)
                .ConfigureAwait(false);
            if (accept == true)
            {
                _recentPeople[offer.SenderId] = 0;
            }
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
            if (_inventoryOffers.TryAdd(message.Conversation, new PendingInventoryOffer(message.Sender, source, item)))
            {
                _events.TryWrite(new InventoryOfferEvent(message.Sender, message.SenderName, message.Conversation, source, assetType, item, text));
            }
        }

        private void PublishFriendshipOffer(SimInstantMessage message, ulong regionHandle)
        {
            if (message.IsOffline || message.Conversation == Guid.Empty || _friendshipOffers.Count >= 128)
            {
                return;
            }

            var offer = new FriendshipOfferEvent(message.Sender, message.SenderName, message.Conversation, message.Text) { SourceRegionHandle = regionHandle };
            if (_friendshipOffers.TryAdd(offer.TransactionId, offer))
            {
                _events.TryWrite(offer);
            }
        }

        private sealed record PendingInventoryOffer(Guid Sender, InventoryOfferSource Source, Guid? ItemId);
        /// <summary>
        /// Accepts a friendship offer that arrived offline, which is the only case the viewer answers through the
        /// AcceptFriendship capability instead of the UDP message.
        /// </summary>
        public async Task AcceptOfflineFriendshipAsync(Guid fromAgentId, string agentName, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var success = await _services.CapabilitiesHttp!.AcceptOfflineFriendshipAsync(context.Grants, fromAgentId, agentName, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            if (success == false)
            {
                throw new RegionException("FriendshipOfferAcceptRejected");
            }

            _recentPeople[fromAgentId] = 0;
        }

        /// <summary>Declines an offline friendship offer through the DeclineFriendship capability.</summary>
        public async Task DeclineOfflineFriendshipAsync(Guid fromAgentId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var success = await _services.CapabilitiesHttp!.DeclineOfflineFriendshipAsync(context.Grants, fromAgentId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            if (success == false)
            {
                throw new RegionException("FriendshipOfferDeclineRejected");
            }
        }
        public Task TerminateFriendshipAsync(Guid other, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(other, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(other, AgentId);
            var login = _login!;
            return QueueGroupPacketAsync(MessageId.TerminateFriendship, SimMessages.TerminateFriendship(login.Agent, login.Session, other), token);
        }

        /// <summary>
        /// Answers an offline group invitation through the AcceptGroupInvite or DeclineGroupInvite capability. Online
        /// invitations are answered through the group IM flow instead.
        /// </summary>
        public async Task RespondToOfflineGroupInviteAsync(Guid groupId, bool accept, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var success = await _services.CapabilitiesHttp!.RespondToOfflineGroupInviteAsync(context.Grants, groupId, accept, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            if (success == false)
            {
                throw new GroupException(accept ? "GroupInviteAcceptRejected" : "GroupInviteDeclineRejected");
            }
        }
        /// <summary>Handles the buddy-list messages the viewer routes through LLAvatarTracker::registerCallbacks.</summary>
        private void ObserveFriendshipPacket(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.OnlineNotification or MessageId.OfflineNotification:
                    if (SimMessages.TryReadPresenceNotification(packet.Body, out var ids) == false)
                    {
                        return;
                    }

                    if (ids.Count == 0)
                    {
                        return;
                    }

                    _events.TryWrite(packet.Message == MessageId.OnlineNotification ? new FriendOnlineEvent(ids) : new FriendOfflineEvent(ids));
                    return;
                case MessageId.TerminateFriendship:
                    if (SimMessages.TryReadTerminateFriendship(packet.Body, out var other) == false)
                    {
                        return;
                    }

                    _events.TryWrite(new FriendshipTerminatedEvent(other));
                    return;
                case MessageId.ChangeUserRights:
                    if (SimMessages.TryReadChangeUserRights(packet.Body, out var agent, out var rights) == false)
                    {
                        return;
                    }

                    _events.TryWrite(new FriendRightsChangedEvent(agent, rights));
                    return;
            }
        }
    }
}
