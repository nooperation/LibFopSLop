using System.Collections.Concurrent;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly ConcurrentDictionary<Guid, PendingInventoryOffer> _inventoryOffers = new();
        private readonly SemaphoreSlim _inventoryOfferResponses = new(1, 1);
        private readonly ConcurrentDictionary<Guid, FriendshipOfferEvent> _friendshipOffers = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _recentPeople = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Buddy> _buddies = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> _pendingBuddyStatus = new();
        private Guid _trackedFriend;
        private TimeSpan _nextFriendFind;
        internal IReadOnlyList<Guid> RecentPeople => _recentPeople.Keys.ToArray();
        internal IReadOnlyList<Buddy> Buddies => _buddies.Values.ToArray();
        internal Guid TrackedFriend => _trackedFriend;

        /// <summary>Seeds the buddy roster from login buddy-list rows, applying any presence that arrived first.</summary>
        internal void SeedBuddies(LoginData login)
        {
            if (login.Buddies is not { } buddies)
            {
                return;
            }

            foreach (var buddy in buddies)
            {
                var online = _pendingBuddyStatus.TryRemove(buddy.AgentId, out var pending) && pending;
                _buddies[buddy.AgentId] = new Buddy(buddy.AgentId, online, buddy.RightsGiven, buddy.RightsHas);
            }
        }

        /// <param name="giveAway">Also offers an item that cannot be copied; it leaves this inventory (llgiveinventory.cpp:198-218).</param>
        public async Task<Guid> OfferInventoryItemAsync(Guid recipient, Guid itemId, bool giveAway, CancellationToken token)
        {
            const uint transfer = 0x2000;
            const uint copy = 0x8000;
            var details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, token).ConfigureAwait(false);
            if (recipient == AgentId || details.OwnerId != AgentId || details.OwnerMask is not { } mask || (mask & transfer) == 0
                || ((mask & copy) == 0 && giveAway == false)
                || details.Item.AssetType is not (>= 0 and <= 127 and not (24 or 25)))
            {
                throw new InvalidOperationException("Only owned, copyable, transferable base items can be offered to another resident.");
            }

            var transaction = Guid.NewGuid();
            var bucket = new byte[17];
            bucket[0] = (byte)details.Item.AssetType.Value;
            details.Item.Id.TryWriteBytes(bucket.AsSpan(1), bigEndian: true, out _);
            await QueueResidentInstantAsync(recipient, transaction, InstantDialog.InventoryOffered, details.Item.Name, bucket, token).ConfigureAwait(false);
            if ((mask & copy) == 0)
            {
                NoteGivenAway([(details.Item.Id, details.Item.ParentId)]);
            }

            await AutoRemoveMuteAsync(recipient, MuteAutoRemoval.Inventory).ConfigureAwait(false);
            return transaction;
        }

        /// <summary>The region takes an item that cannot be copied out of this inventory; the viewer drops it at once (llgiveinventory.cpp:356-359).</summary>
        private void NoteGivenAway(IEnumerable<(Guid ItemId, Guid FolderId)> items)
        {
            foreach (var (itemId, folderId) in items)
            {
                _personalFolders?.ForgetVersion(folderId);
                _events.TryWrite(new InventoryItemRemovedEvent(itemId));
            }
        }

        /// <summary>Most entries one folder offer carries (LLGiveInventory MAX_ITEMS, llgiveinventory.cpp:54).</summary>
        internal const int MaximumFolderOfferEntries = 42;

        /// <summary>
        /// Offers a personal folder and its giveable descendants (LLGiveInventory::commitGiveInventoryCategory,
        /// llgiveinventory.cpp:481-591). The bucket is the folder entry followed by every subfolder (both typed with the
        /// category asset type 8) and every item (its asset type), 17 bytes each. Items follow LLGiveable
        /// (llgiveinventory.cpp:68-91): transferable, and worn objects/clothing/body parts left out. No-copy items leave this
        /// inventory, so they need <paramref name="giveAway"/>; the official viewer asks first (llgiveinventory.cpp:279-292).
        /// </summary>
        public async Task<Guid> OfferInventoryFolderAsync(Guid recipient, Guid folderId, IReadOnlyCollection<Guid>? wornItemIds, bool giveAway, CancellationToken token)
        {
            const byte categoryType = 8;
            if (recipient == AgentId)
            {
                throw new InvalidOperationException("A folder cannot be offered to yourself.");
            }

            var contents = await FetchInventoryFolderAsync(folderId, InventorySource.Personal, MaximumInventoryDepth, token).ConfigureAwait(false);
            if (contents.Folder.PreferredType is InventoryAis.CurrentOutfit or 14 or 8)
            {
                throw new InvalidOperationException("The Current Outfit, Trash and root folders cannot be offered.");
            }

            var items = contents.Items.Where(item => InventoryGifts.CanGive(item, wornItemIds)).ToList();
            var lost = items.Where(InventoryGifts.LeavesInventory).ToArray();
            if (lost.Length > 0 && giveAway == false)
            {
                throw new InvalidOperationException($"{lost[0].Name} cannot be copied and would leave this inventory.");
            }

            var count = contents.Folders.Count + items.Count;
            if (count == 0)
            {
                throw new InvalidOperationException("The folder has nothing that can be given.");
            }

            if (count > MaximumFolderOfferEntries)
            {
                throw new InvalidOperationException($"A folder offer carries at most {MaximumFolderOfferEntries} items and subfolders.");
            }

            var bucket = new byte[17 * (count + 1)];
            var offset = 0;
            void Write(byte type, Guid id)
            {
                bucket[offset] = type;
                id.TryWriteBytes(bucket.AsSpan(offset + 1), bigEndian: true, out _);
                offset += 17;
            }

            Write(categoryType, contents.Folder.Id);
            foreach (var folder in contents.Folders)
            {
                Write(categoryType, folder.Id);
            }

            foreach (var item in items)
            {
                Write((byte)item.AssetType!.Value, item.Id);
            }

            var transaction = Guid.NewGuid();
            await QueueResidentInstantAsync(recipient, transaction, InstantDialog.InventoryOffered, contents.Folder.Name, bucket, token).ConfigureAwait(false);
            NoteGivenAway(lost.Select(static item => (item.Id, item.ParentId)));
            await AutoRemoveMuteAsync(recipient, MuteAutoRemoval.Inventory).ConfigureAwait(false);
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
                    await ReadInventoryDestinationAsync(destination, null, ct).ConfigureAwait(false);
                }

                if (offer.Source == InventoryOfferSource.Resident)
                {
                    // Resident offers already contain a delivered copy; the viewer discards it locally rather than sending a task-offer reply.
                    var itemId = offer.ItemId ?? throw new InvalidOperationException("The resident offer has no delivered item.");
                    if (offer.IsFolder == true)
                    {
                        var parentId = await PlaceDeliveredFolderAsync(itemId, folder, ct).ConfigureAwait(false);
                        _inventoryOffers.TryRemove(transaction, out _);
                        _events.TryWrite(new InventoryOfferHandledEvent(transaction, itemId, folder.HasValue, parentId));
                        return;
                    }

                    var details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, ct).ConfigureAwait(false);
                    if (details.OwnerId != AgentId)
                    {
                        throw new InvalidOperationException("The delivered inventory item is not owned by this resident.");
                    }

                    var item = await MoveInventoryItemAsync(itemId, folder, ct).ConfigureAwait(false);
                    _inventoryOffers.TryRemove(transaction, out _);
                    // The region tells nothing about an item another resident gave, so this is how an inventory window hears of it
                    _personalFolders?.ForgetVersion(details.Item.ParentId);
                    _personalFolders?.ForgetVersion(item.ParentId);
                    _events.TryWrite(new InventoryItemRefreshedEvent(details with { Item = item }));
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

        /// <summary>
        /// Moves a folder a resident gave, already delivered with its contents, to the chosen folder or to Trash, and
        /// waits until the grid lists it there.
        /// </summary>
        private async Task<Guid> PlaceDeliveredFolderAsync(Guid folderId, Guid? destination, CancellationToken token)
        {
            const int MaximumReads = 10;
            var target = destination ?? GetTrashId();
            var delivered = await ReadInventoryManagementFolderAsync(folderId, token).ConfigureAwait(false);
            if (delivered.Folder.PreferredType != InventoryAis.OrdinaryFolder)
            {
                throw new InvalidOperationException("The offered folder is not an ordinary folder.");
            }

            if (delivered.Folder.ParentId == target)
            {
                return target;
            }

            await MoveInventoryFoldersAsync([(folderId, target)], false, token).ConfigureAwait(false);
            for (var read = 0; read < MaximumReads; read++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), token).ConfigureAwait(false);
                var folder = (await FetchInventoryFolderAsync(folderId, InventorySource.Personal, token).ConfigureAwait(false)).Folder;
                if (folder.ParentId == target)
                {
                    return target;
                }
            }

            throw new TimeoutException("The offered folder was not moved.");
        }

        public Task OfferFriendshipAsync(Guid recipient, string text, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(recipient, AgentId);
            return QueueGroupInstantAsync(recipient, CallingCardFolder(), InstantDialog.FriendshipOffered, _accountName, text, token);
        }

        public async Task RespondToFriendshipOfferAsync(Guid id, bool accept, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (_friendshipOffers.TryGetValue(id, out var offer) == false)
            {
                throw new InvalidOperationException("The friendship offer is not pending.");
            }

            if (offer.IsOffline == true)
            {
                if (accept == true)
                {
                    await AcceptOfflineFriendshipAsync(offer.SenderId, _accountName, token).ConfigureAwait(false);
                }
                else
                {
                    await DeclineOfflineFriendshipAsync(offer.SenderId, token).ConfigureAwait(false);
                }

                _friendshipOffers.TryRemove(id, out _);
                return;
            }

            Guid? folder = accept ? CallingCardFolder() : null;
            _friendshipOffers.TryRemove(id, out _);
            var login = _login!;
            var kind = accept ? MessageId.AcceptFriendship : MessageId.DeclineFriendship;
            await QueuePacketToRegionAsync(offer.SourceRegionHandle, kind, SimMessages.FriendshipResponse(login.Agent, login.Session, id, folder), reliable: true, token: token)
                .ConfigureAwait(false);
            if (accept == true)
            {
                _recentPeople[offer.SenderId] = 0;
                FormFriendship(offer.SenderId);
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

        private InventoryOfferEvent? PublishInventoryOffer(
            SimInstantMessage message,
            byte assetType,
            Guid? item,
            string text,
            bool publishEvent = true)
        {
            if (message.Conversation == Guid.Empty || item == Guid.Empty || _inventoryOffers.Count >= 128)
            {
                return null;
            }

            var source = message.Dialog switch
            {
                InstantDialog.InventoryOffered => InventoryOfferSource.Resident,
                InstantDialog.TaskInventoryOffered => InventoryOfferSource.Object,
                _ => InventoryOfferSource.GroupNotice,
            };
            if (_inventoryOffers.TryAdd(message.Conversation, new PendingInventoryOffer(message.Sender, source, item, assetType == FolderAssetType)) == false)
            {
                // A requested notice can repeat the same transaction that arrived in the original
                // notice. The attachment is still pending, so expose it without publishing a second
                // generic offer or taking the slot twice.
                if (source == InventoryOfferSource.GroupNotice
                    && _inventoryOffers.TryGetValue(message.Conversation, out var existing)
                    && existing.Source == InventoryOfferSource.GroupNotice
                    && existing.Sender == message.Sender)
                {
                    return new InventoryOfferEvent(message.Sender, message.SenderName, message.Conversation, source, assetType, item, text);
                }

                return null;
            }

            var offer = new InventoryOfferEvent(message.Sender, message.SenderName, message.Conversation, source, assetType, item, text);
            if (publishEvent == true)
            {
                _events.TryWrite(offer);
            }

            return offer;
        }

        /// <summary>
        /// A muted sender's friendship offer is force-declined, matching the viewer's OfferFriendship forceResponse:
        /// offline offers use the DeclineFriendship capability and online offers use the UDP message.
        /// </summary>
        private void DeclineMutedFriendshipOffer(SimInstantMessage message, ulong regionHandle)
        {
            if (_login is not { } login || message.Sender == Guid.Empty)
            {
                return;
            }

            if (message.IsOffline == true || message.Conversation == Guid.Empty)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await DeclineOfflineFriendshipAsync(message.Sender, _stopToken).ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is RegionException or GridException or OperationCanceledException
                        or InvalidOperationException)
                    {
                    }
                });
                return;
            }

            try
            {
                SendPacketFromActor(regionHandle, MessageId.DeclineFriendship, SimMessages.FriendshipResponse(login.Agent, login.Session, message.Conversation, null));
            }
            catch (ObjectException)
            {
            }
        }

        private void PublishFriendshipOffer(SimInstantMessage message, ulong regionHandle)
        {
            if (message.Conversation == Guid.Empty || _friendshipOffers.Count >= 128)
            {
                return;
            }

            var offer = new FriendshipOfferEvent(message.Sender, message.SenderName, message.Conversation, message.Text)
            {
                SourceRegionHandle = regionHandle,
                IsOffline = message.IsOffline,
            };
            if (_friendshipOffers.TryAdd(offer.TransactionId, offer))
            {
                _events.TryWrite(offer);
            }
        }

        private sealed record PendingInventoryOffer(Guid Sender, InventoryOfferSource Source, Guid? ItemId, bool IsFolder);

        /// <summary>AT_CATEGORY: the offer is a folder with its contents.</summary>
        private const int FolderAssetType = 8;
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
            FormFriendship(fromAgentId);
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
        public Task GrantFriendRightsAsync(Guid other, int rights, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(other, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(other, AgentId);
            if (rights is < 0 or > 7)
            {
                throw new ArgumentOutOfRangeException(nameof(rights));
            }

            var login = _login!;
            return QueueGroupPacketAsync(MessageId.GrantUserRights, SimMessages.GrantUserRights(login.Agent, login.Session, other, rights), token);
        }

        /// <summary>
        /// The viewer re-sends FindAgent every 29.7 seconds while tracking a friend (llcallingcard.cpp:79,873-875).
        /// </summary>
        private void TickFriendTracking(TimeSpan now)
        {
            if (_trackedFriend == Guid.Empty || now < _nextFriendFind || _login is not { } login)
            {
                return;
            }

            _ = _circuit.Send(MessageId.FindAgent, SimMessages.FindAgent(login.Agent, _trackedFriend), true, false, now);
            _nextFriendFind = now + TimeSpan.FromSeconds(29.7);
        }

        public async Task TrackFriendAsync(Guid avatar, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(avatar, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(avatar, AgentId);
            var login = _login!;
            _trackedFriend = avatar;
            await QueueGroupPacketAsync(MessageId.FindAgent, SimMessages.FindAgent(login.Agent, avatar), token).ConfigureAwait(false);
            _nextFriendFind = Now + TimeSpan.FromSeconds(29.7);
            await QueueGroupPacketAsync(MessageId.TrackAgent, SimMessages.TrackAgent(login.Agent, login.Session, avatar), token).ConfigureAwait(false);
        }

        public async Task UntrackFriendAsync(CancellationToken token)
        {
            var login = _login!;
            _trackedFriend = Guid.Empty;
            _nextFriendFind = TimeSpan.Zero;
            await QueueGroupPacketAsync(MessageId.TrackAgent, SimMessages.TrackAgent(login.Agent, login.Session, Guid.Empty), token)
                .ConfigureAwait(false);
        }

        public Task TerminateFriendshipAsync(Guid other, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(other, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(other, AgentId);
            if (_buddies.TryRemove(other, out _) == false)
            {
                // LLAvatarTracker::terminateBuddy returns without sending when the resident is not a tracked buddy.
                return Task.CompletedTask;
            }

            _events.TryWrite(new FriendshipTerminatedEvent(other));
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

                    var online = packet.Message == MessageId.OnlineNotification;
                    foreach (var id in ids)
                    {
                        // The viewer drops tracking data when the tracked friend changes presence.
                        if (_trackedFriend != Guid.Empty && id == _trackedFriend)
                        {
                            _trackedFriend = Guid.Empty;
                            _nextFriendFind = TimeSpan.Zero;
                            _events.TryWrite(new FriendTrackingEndedEvent(id, online));
                        }

                        if (_buddies.TryGetValue(id, out var buddy) == true)
                        {
                            _buddies[id] = buddy with { Online = online };
                        }
                        else if (_pendingBuddyStatus.Count < 256)
                        {
                            _pendingBuddyStatus[id] = online;
                        }
                    }

                    _events.TryWrite(online ? new FriendOnlineEvent(ids) : new FriendOfflineEvent(ids));
                    return;
                case MessageId.TerminateFriendship:
                    if (SimMessages.TryReadTerminateFriendship(packet.Body, out var other) == false)
                    {
                        return;
                    }

                    _buddies.TryRemove(other, out _);
                    _events.TryWrite(new FriendshipTerminatedEvent(other));
                    return;
                case MessageId.FindAgent:
                    if (SimMessages.TryReadAgentLocation(packet.Body, out var location)
                        && location.Hunter == AgentId && location.Prey != Guid.Empty)
                    {
                        _events.TryWrite(new FriendLocationEvent(location.Prey, location.GlobalX, location.GlobalY));
                    }

                    return;
                case MessageId.ChangeUserRights:
                    if (SimMessages.TryReadChangeUserRights(packet.Body, out var agent, out var rights) == false)
                    {
                        return;
                    }

                    // LLRelationship::GRANT_MODIFY_OBJECTS (lluserrelations.h:102).
                    const uint GrantModifyObjects = 0x4;
                    var granted = false;
                    var revoked = false;
                    uint? previousRights = null;
                    uint? newRights = null;
                    foreach (var right in rights)
                    {
                        if (agent == AgentId)
                        {
                            // LLAvatarTracker::processChange only updates buddies it already tracks; a rights row
                            // for an unknown resident does not create one.
                            if (_buddies.TryGetValue(right.RelatedId, out var buddy) == true)
                            {
                                _buddies[right.RelatedId] = buddy with { RightsTo = right.Rights };
                            }
                        }
                        else if (_buddies.TryGetValue(agent, out var buddy) == true)
                        {
                            if (((buddy.RightsFrom ^ right.Rights) & GrantModifyObjects) != 0)
                            {
                                if ((right.Rights & GrantModifyObjects) != 0)
                                {
                                    granted = true;
                                }
                                else
                                {
                                    revoked = true;
                                }
                            }

                            previousRights ??= buddy.RightsFrom;
                            newRights = right.Rights;
                            _buddies[agent] = buddy with { RightsFrom = right.Rights };
                        }
                    }

                    if (granted || revoked)
                    {
                        _ = Objects.RefreshObjectsOfAsync(agent);
                    }

                    _events.TryWrite(new FriendRightsChangedEvent(agent, rights)
                    {
                        ModifyObjectsGranted = granted,
                        ModifyObjectsRevoked = revoked,
                        PreviousRightsFrom = previousRights,
                        NewRightsFrom = newRights,
                    });
                    return;
            }
        }

        private void FormFriendship(Guid agent)
        {
            if (agent == Guid.Empty)
            {
                return;
            }

            var online = _pendingBuddyStatus.TryRemove(agent, out var pending) && pending;
            _buddies.TryAdd(agent, new Buddy(agent, online, 0x1, 0x1));
        }
    }
}
