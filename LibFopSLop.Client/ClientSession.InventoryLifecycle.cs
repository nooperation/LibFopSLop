using System.Collections.Concurrent;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private static readonly TimeSpan s_inventoryWriteTimeout = TimeSpan.FromSeconds(20);
        private readonly ConcurrentDictionary<uint, TaskCompletionSource<InventoryCopyReply>> _inventoryCopies = new();
        private readonly SemaphoreSlim _inventoryLifecycleGate = new(1);
        private int _inventoryCopySequence;

        public async Task<InventoryItemDetails> FetchInventoryItemDetailsAsync(Guid itemId, InventorySource source, CancellationToken token)
        {
            var (item, map) = await ReadInventoryManagementItemAsync(itemId, token, source).ConfigureAwait(false);
            return InventoryAis.ReadDetails(item, map);
        }

        public async Task<InventoryItem> CopyInventoryItemAsync(Guid itemId, Guid destinationFolderId, InventorySource source, CancellationToken token)
        {
            var details = await FetchInventoryItemDetailsAsync(itemId, source, token).ConfigureAwait(false);
            return await CopyInventoryItemAsync(details, destinationFolderId, token).ConfigureAwait(false);
        }

        public async Task<(InventoryItem Item, OutfitChangeResult Outfit)> WearLibraryItemAsync(Guid itemId, Guid destinationFolderId, CancellationToken token)
        {
            var source = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Library, token).ConfigureAwait(false);
            _ = OutfitEntry.FromItem(source.Item, source.Item.Name, source.Item.Description);
            var copy = await CopyInventoryItemAsync(source, destinationFolderId, token).ConfigureAwait(false);
            return (copy, await AddOutfitItemAsync(copy.Id, false, token).ConfigureAwait(false));
        }

        private async Task<InventoryItem> CopyInventoryItemAsync(InventoryItemDetails source, Guid destinationFolderId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = stop.Token;
            await _inventoryLifecycleGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await ReadInventoryManagementFolderAsync(destinationFolderId, ct).ConfigureAwait(false);
                if (source.OwnerId is not { } owner || owner == Guid.Empty)
                {
                    throw InventoryAis.Invalid();
                }

                var login = _login!;
                var (callbackId, reply) = RegisterInventoryItemCallback();

                try
                {
                    var body = SimMessages.CopyInventoryItem(login.Agent, login.Session, callbackId, owner, source.Item.Id, destinationFolderId);
                    await QueueOutfitPacketAsync(new OutfitPacket(MessageId.CopyInventoryItem, body), ct).ConfigureAwait(false);
                    InventoryCopyReply created;
                    try
                    {
                        created = await reply.Task.WaitAsync(s_inventoryWriteTimeout, _services.Time, ct).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        throw new TimeoutException("The simulator did not confirm the inventory copy. Check the destination before retrying.");
                    }

                    if (created.ItemId == source.Item.Id || created.FolderId != destinationFolderId)
                    {
                        throw InventoryAis.Invalid();
                    }

                    return await ReadBackInventoryParentAsync(created.ItemId, destinationFolderId, ct).ConfigureAwait(false);
                }
                finally
                {
                    _inventoryCopies.TryRemove(callbackId, out _);
                }
            }
            finally
            {
                _inventoryLifecycleGate.Release();
            }
        }

        private (uint Id, TaskCompletionSource<InventoryCopyReply> Reply) RegisterInventoryItemCallback()
        {
            var callbackId = unchecked((uint)Interlocked.Increment(ref _inventoryCopySequence));
            if (callbackId == 0)
            {
                callbackId = unchecked((uint)Interlocked.Increment(ref _inventoryCopySequence));
            }
            var reply = new TaskCompletionSource<InventoryCopyReply>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_inventoryCopies.TryAdd(callbackId, reply) == false)
            {
                throw new InvalidOperationException("The inventory item callback is already in use.");
            }
            return (callbackId, reply);
        }

        private void ObserveInventoryCopies(Packet packet, Guid agent)
        {
            var decoded = SimMessages.TryReadInventoryCopyReplies(packet.Body, agent, packet.Message == MessageId.BulkUpdateInventory, out var replies, out var transactionId);
            if (_objectInventoryCopies.IsEmpty == false)
            {
                var pending = _objectInventoryCopies.Values.FirstOrDefault();
                _events.TryWrite(new ObjectInventoryCopyReplyObservedEvent(decoded, _objectInventoryCopies.ContainsKey(transactionId), replies.Length,
                    replies.Count(reply => reply.FolderId == pending?.FolderId), replies.Count(reply => reply.Callback == 0)));
            }
            if (decoded == false)
            {
                return;
            }

            PublishInventoryNotifications(packet.Message == MessageId.BulkUpdateInventory, transactionId, replies);
            foreach (var reply in replies)
            {
                CompleteInventoryCopy(reply);
            }
            ObserveObjectInventoryCopy(transactionId, replies);
        }

        private void ObserveInventoryCopyEvent(SimulatorQueueMessage message)
        {
            if ((_inventoryCopies.IsEmpty == true && _objectInventoryCopies.IsEmpty == true)
                || message.Name is not ("BulkUpdateInventory" or "UpdateCreateInventoryItem")
                || message.Body is not LlsdXml.Map body)
            {
                return;
            }

            if (InventoryAis.Field(body, "AgentData") is not LlsdXml.Array { Items: [LlsdXml.Map agent] }
                || ConversationId(agent, "AgentID") != AgentId
                || (message.Name == "UpdateCreateInventoryItem" && InventoryAis.Field(agent, "SimApproved") is not LlsdXml.Scalar<bool> { Data: true }))
            {
                return;
            }

            var itemBlock = message.Name == "BulkUpdateInventory" ? "ItemData" : "InventoryData";
            if (InventoryAis.Field(body, itemBlock) is not LlsdXml.Array items)
            {
                return;
            }

            var replies = new List<InventoryCopyReply>();
            foreach (var entry in items.Items)
            {
                if (entry is LlsdXml.Map item && InventoryAis.Bits(item, "CallbackID") is { } callback)
                {
                    var reply = new InventoryCopyReply(callback, ConversationId(item, "ItemID"), ConversationId(item, "FolderID"), ConversationId(item, "AssetID"));
                    CompleteInventoryCopy(reply);
                    replies.Add(reply);
                }
            }
            ObserveObjectInventoryCopy(ConversationId(agent, "TransactionID"), replies.ToArray());
        }

        private void CompleteInventoryCopy(InventoryCopyReply reply)
        {
            if (reply.ItemId != Guid.Empty && _inventoryCopies.TryGetValue(reply.Callback, out var pending) == true)
            {
                pending.TrySetResult(reply);
            }
        }

        public async Task<InventoryItem> MoveInventoryItemAsync(Guid itemId, Guid? destinationFolderId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = stop.Token;
            await _inventoryLifecycleGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var trash = GetTrashId();
                var destination = destinationFolderId ?? trash;
                var (item, _) = await ReadInventoryManagementItemAsync(itemId, ct).ConfigureAwait(false);
                await ReadInventoryManagementFolderAsync(item.ParentId, ct, trash).ConfigureAwait(false);
                if (item.ParentId == destination)
                {
                    return item;
                }

                await ReadInventoryManagementFolderAsync(destination, ct, trash).ConfigureAwait(false);
                if (destination == trash)
                {
                    var cof = await FetchCurrentOutfitAsync(ct).ConfigureAwait(false);
                    if (cof.Links.Any(link => link.TargetId == itemId) == true)
                    {
                        throw new InvalidOperationException("Remove the item from the current outfit before moving it to Trash.");
                    }
                }

                var login = _login!;
                var body = SimMessages.MoveInventoryItem(login.Agent, login.Session, itemId, destination, destination == trash);
                await QueueOutfitPacketAsync(new OutfitPacket(MessageId.MoveInventoryItem, body), ct).ConfigureAwait(false);
                return await ReadBackInventoryParentAsync(itemId, destination, ct).ConfigureAwait(false);
            }
            finally
            {
                _inventoryLifecycleGate.Release();
            }
        }

        public async Task PurgeInventoryTrashAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = stop.Token;
            await _inventoryLifecycleGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var trash = GetTrashId();
                await ReadInventoryManagementFolderAsync(trash, ct, trash).ConfigureAwait(false);
                await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Delete, ct, null, null, $"category/{trash:D}/children").ConfigureAwait(false);

                var remaining = await FetchInventoryFolderAsync(trash, InventorySource.Personal, ct).ConfigureAwait(false);
                if (remaining.Folders.Count != 0 || remaining.Items.Count != 0 || remaining.Links.Count != 0)
                {
                    throw InventoryAis.Invalid();
                }
            }
            finally
            {
                _inventoryLifecycleGate.Release();
            }
        }

        private Guid GetTrashId()
        {
            var inventory = _login?.Inventory;
            var candidates = inventory?.Folders.Where(folder => folder.PreferredType == TrashFolder && folder.ParentId == inventory.RootId).Take(2).ToArray();
            return candidates is [{ Id: var id }] && id != Guid.Empty
                ? id
                : throw new InvalidOperationException("The personal inventory does not identify a unique Trash folder.");
        }

        private async Task<InventoryItem> ReadBackInventoryParentAsync(Guid itemId, Guid expectedParent, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(s_inventoryWriteTimeout, _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    try
                    {
                        var (item, _) = await ReadInventoryManagementItemAsync(itemId, stop.Token).ConfigureAwait(false);
                        if (item.ParentId == expectedParent)
                        {
                            return item;
                        }
                    }
                    catch (GridException error) when (error.HttpStatus == 404)
                    {
                        // The simulator update can precede visibility through AIS.
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(250), _services.Time, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new TimeoutException("Inventory change was not confirmed by AIS. Re-fetch before retrying.");
            }
        }
    }
}
