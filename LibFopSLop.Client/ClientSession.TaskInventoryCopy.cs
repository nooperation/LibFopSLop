using System.Threading.Channels;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record ObjectInventoryItemCopiedEvent(Guid ObjectId, Guid SourceItemId, InventoryItem Item, Guid? AssetId, bool AssetIdentityMatched) : ClientEvent
    {
        /// <summary>True when the source item was non-copyable and the server removed it from the task inventory.</summary>
        public bool Moved { get; init; }
    }

    internal sealed partial class ClientSession
    {
        public Task<InventoryItem> CopyObjectInventoryItemAsync(Guid objectId, Guid itemId, Guid folderId, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "CopyInventoryItem", ct => CopyObjectInventoryItemCoreAsync(objectId, itemId, folderId, allowMove: false, ct), token);
        }

        /// <summary>
        /// Sends the same MoveTaskInventory request the viewer uses when dragging task contents to inventory. A copyable
        /// item is copied and retained; a non-copyable item is moved and must disappear from the task inventory.
        /// </summary>
        public Task<InventoryItem> MoveObjectInventoryItemAsync(Guid objectId, Guid itemId, Guid folderId, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "MoveInventoryItem", ct => CopyObjectInventoryItemCoreAsync(objectId, itemId, folderId, allowMove: true, ct), token);
        }

        private async Task<InventoryItem> CopyObjectInventoryItemCoreAsync(Guid objectId, Guid itemId, Guid folderId, bool allowMove, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = regionStop.Token;
            await _inventoryLifecycleGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var folder = await ReadInventoryDestinationAsync(folderId, null, ct).ConfigureAwait(false);
                if (allowMove == true)
                {
                    await Objects.EnsureCanModifyAsync(objectId, ct).ConfigureAwait(false);
                }
                else
                {
                    await Objects.EnsureCanReadInventoryAsync(objectId, ct).ConfigureAwait(false);
                }
                var contents = await ReadObjectInventoryAsync(objectId, ct).ConfigureAwait(false);
                var original = contents.Items.SingleOrDefault(item => item.Details.Item.Id == itemId)
                    ?? throw new ObjectException("ObjectInventoryItemNotFound", objectId);
                var source = original.Details;
                var copyable = source.OwnerMask is { } ownerMask && (ownerMask & (uint)ObjectPermissionBits.Copy) != 0;
                if (allowMove == true)
                {
                    if (source.CreatorId is null || source.CreatorId == Guid.Empty)
                    {
                        throw new ObjectException("TaskInventoryMoveItemCreatorUnavailable", objectId);
                    }
                }
                else if (source.OwnerId != AgentId || source.IsGroupOwned == true || copyable == false
                    || source.CreatorId is null || source.CreatorId == Guid.Empty)
                {
                    throw new ObjectException("OwnedCopyableTaskInventoryItemRequired", objectId);
                }
                if (source.Item.AssetType is null or 24 or 25 || source.Item.InventoryType is null)
                {
                    throw new ObjectException("TaskInventoryCopyTypeUnsupported", objectId);
                }
                var state = await Objects.GetStateAsync(objectId, ct).ConfigureAwait(false);

                var operationId = Guid.NewGuid();
                var pending = new PendingObjectInventoryCopy(folderId, folder.Items.Select(item => item.Id).ToHashSet());
                if (_objectInventoryCopies.TryAdd(operationId, pending) == false)
                {
                    throw new ObjectException("ObjectInventoryTransactionInUse", objectId);
                }
                try
                {
                    var login = _login!;
                    await QueueObjectPacketToRegionAsync(
                        objectId,
                        MessageId.MoveTaskInventory,
                        SimMessages.CopyTaskInventoryItem(login.Agent, login.Session, folderId, state.LocalId, itemId),
                        ct).ConfigureAwait(false);
                    using var timeout = new CancellationTokenSource(s_inventoryWriteTimeout, _services.Time);
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
                    try
                    {
                        var observed = new Dictionary<Guid, InventoryCopyReply>();
                        var first = await pending.Replies.Reader.ReadAsync(stop.Token).ConfigureAwait(false);
                        AddObservation(first);
                        while (true)
                        {
                            pending.ThrowIfFailed();
                            while (pending.Replies.Reader.TryRead(out var reply) == true)
                            {
                                AddObservation(reply);
                            }
                            var after = await ReadInventoryManagementFolderAsync(folderId, stop.Token).ConfigureAwait(false);
                            var candidates = after.Items.Where(item => pending.Existing.Contains(item.Id) == false && item.Name == source.Item.Name
                                && item.AssetType == source.Item.AssetType && item.InventoryType == source.Item.InventoryType).ToArray();
                            var matches = new List<InventoryItemDetails>();
                            foreach (var candidate in candidates)
                            {
                                var (item, map) = await ReadInventoryManagementItemAsync(candidate.Id, stop.Token).ConfigureAwait(false);
                                var details = InventoryAis.ReadDetails(item, map);
                                if (details.OwnerId == login.Agent && details.CreatorId == source.CreatorId
                                    && item.ParentId == folderId && item.Name == source.Item.Name && item.Description == source.Item.Description
                                    && item.AssetType == source.Item.AssetType && item.InventoryType == source.Item.InventoryType)
                                {
                                    matches.Add(details);
                                }
                            }
                            if (matches.Count > 1)
                            {
                                throw new ObjectException("TaskInventoryCopyAmbiguousInspectDestination", objectId);
                            }
                            if (matches is [var match] && observed.TryGetValue(match.Item.Id, out var notification) == true)
                            {
                                var wireAsset = notification.AssetId;
                                Guid? assetId = wireAsset == Guid.Empty ? match.AssetId : wireAsset;
                                if (assetId == Guid.Empty)
                                {
                                    assetId = null;
                                }
                                if (wireAsset != Guid.Empty && match.AssetId is { } metadataAsset && metadataAsset != Guid.Empty && metadataAsset != wireAsset)
                                {
                                    throw new ObjectException("TaskInventoryCopyAssetConflict", objectId);
                                }
                                var assetMatched = source.AssetId is { } sourceAsset && sourceAsset != Guid.Empty
                                    && assetId is { } targetAsset && sourceAsset == targetAsset;
                                if (source.AssetId is { } knownSource && knownSource != Guid.Empty
                                    && assetId is { } knownTarget && knownSource != knownTarget)
                                {
                                    throw new ObjectException("TaskInventoryCopyAssetConflict", objectId);
                                }
                                var fresh = await ReadObjectInventoryAsync(objectId, stop.Token).ConfigureAwait(false);
                                var retained = fresh.Items.SingleOrDefault(item => item.Details.Item.Id == itemId);
                                var moved = allowMove == true && copyable == false;
                                if (moved == true)
                                {
                                    if (retained is not null)
                                    {
                                        throw new ObjectException("TaskInventoryMoveSourceRemovalUnconfirmed", objectId);
                                    }
                                }
                                else if (retained != original)
                                {
                                    throw new ObjectException("TaskInventoryCopySourcePreservationUnconfirmed", objectId);
                                }
                                await Objects.GetStateAsync(objectId, stop.Token).ConfigureAwait(false);
                                pending.ThrowIfFailed();
                                _events.TryWrite(new ObjectInventoryItemCopiedEvent(objectId, itemId, match.Item, assetId, assetMatched)
                                {
                                    Moved = moved,
                                });
                                return match.Item;
                            }
                            await Task.Delay(TimeSpan.FromMilliseconds(250), _services.Time, stop.Token).ConfigureAwait(false);
                        }

                        void AddObservation(ObjectInventoryCopyObservation reply)
                        {
                            foreach (var item in reply.Items)
                            {
                                if (observed.Count >= ObjectInventoryCopyObservedItemLimit && observed.ContainsKey(item.ItemId) == false)
                                {
                                    throw new ObjectException("ObjectInventoryCopyObservationLimit", objectId);
                                }
                                observed[item.ItemId] = item;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (timeout.IsCancellationRequested == true && ct.IsCancellationRequested == false)
                    {
                        throw new ObjectException("TaskInventoryCopyTimeoutInspectDestination", objectId);
                    }
                    catch (ChannelClosedException error) when (error.InnerException is ObjectException failure)
                    {
                        throw failure;
                    }
                }
                finally
                {
                    _objectInventoryCopies.TryRemove(operationId, out _);
                }
            }
            finally
            {
                _inventoryLifecycleGate.Release();
            }
        }
    }
}
