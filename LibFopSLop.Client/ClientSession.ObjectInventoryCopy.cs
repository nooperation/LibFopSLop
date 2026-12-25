using System.Collections.Concurrent;
using System.Threading.Channels;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int ObjectInventoryCopyReplyLimit = 16;
        private const int ObjectInventoryCopyObservedItemLimit = 256;
        private readonly ConcurrentDictionary<Guid, PendingObjectInventoryCopy> _objectInventoryCopies = new();

        public Task<InventoryItem> TakeObjectCopyAsync(Guid objectId, Guid folderId, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "TakeCopy", ct => TakeObjectCopyCoreAsync(objectId, folderId, ct), token);
        }

        private async Task<InventoryItem> TakeObjectCopyCoreAsync(Guid objectId, Guid folderId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = stop.Token;
            await _inventoryLifecycleGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var before = await ReadInventoryDestinationAsync(folderId, InventoryAis.Object, ct).ConfigureAwait(false);
                // LLPermissions::allowTransferTo plus the object effective permCopy gate, which also admits a
                // transferable and copyable object owned by another resident.
                var properties = await Objects.GetPropertiesAsync(objectId, ct).ConfigureAwait(false);
                var state = await Objects.GetStateAsync(objectId, ct).ConfigureAwait(false);
                if (state.ParentLocalId != 0
                    || (state.Flags & ObjectFlags.CanCopy) == 0
                    || (properties.OwnerId != AgentId && (properties.OwnerMask & (uint)ObjectPermissionBits.Transfer) == 0))
                {
                    throw new ObjectException("OwnedCopyableWorldRootRequired", objectId);
                }

                var transactionId = Guid.NewGuid();
                var pending = new PendingObjectInventoryCopy(folderId, before.Items.Select(item => item.Id).ToHashSet());
                if (_objectInventoryCopies.TryAdd(transactionId, pending) == false)
                {
                    throw new ObjectException("ObjectInventoryTransactionInUse", objectId);
                }
                try
                {
                    var login = _login!;
                    var body = SimMessages.TakeObjectCopy(login.Agent, login.Session, Guid.Empty, state.LocalId, folderId, transactionId);
                    await QueueObjectPacketToRegionAsync(objectId, MessageId.DeRezObject, body, ct).ConfigureAwait(false);
                    using var timeout = new CancellationTokenSource(s_inventoryWriteTimeout, _services.Time);
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
                    try
                    {
                        var observed = new Dictionary<Guid, InventoryCopyReply>();
                        var transactionMatched = false;
                        var first = await pending.Replies.Reader.ReadAsync(deadline.Token).ConfigureAwait(false);
                        AddObservation(first);
                        while (true)
                        {
                            pending.ThrowIfFailed();
                            while (pending.Replies.Reader.TryRead(out var observation) == true)
                            {
                                AddObservation(observation);
                            }
                            var after = await ReadInventoryManagementFolderAsync(folderId, deadline.Token).ConfigureAwait(false);
                            var candidates = after.Items.Where(item => pending.Existing.Contains(item.Id) == false && item.Name == properties.Name && item.AssetType == 6).ToArray();
                            var matches = new List<(InventoryItemDetails Details, Guid? AssetId)>();
                            foreach (var candidate in candidates)
                            {
                                var (item, map) = await ReadInventoryManagementItemAsync(candidate.Id, deadline.Token).ConfigureAwait(false);
                                var details = InventoryAis.ReadDetails(item, map);
                                var wireAsset = observed.TryGetValue(candidate.Id, out var reply) == true ? reply.AssetId : Guid.Empty;
                                Guid? assetId = wireAsset == Guid.Empty ? details.AssetId : wireAsset;
                                if (assetId == Guid.Empty)
                                {
                                    assetId = null;
                                }
                                if (wireAsset != Guid.Empty && details.AssetId is { } metadataAsset && metadataAsset != Guid.Empty && metadataAsset != wireAsset)
                                {
                                    throw new ObjectException("ObjectInventoryCopyAssetConflict", objectId);
                                }
                                _events.TryWrite(new ObjectInventoryCopyItemObservedEvent(details.OwnerId == login.Agent, details.CreatorId == properties.CreatorId,
                                    details.Item.ParentId == folderId, details.Item.Name == properties.Name, details.Item.AssetType == 6, details.AssetId is { } assigned && assigned != Guid.Empty,
                                    wireAsset != Guid.Empty, InventoryAis.Field(map, "asset_id") is not null, InventoryAis.Field(map, "shadow_id") is not null));
                                if (details.OwnerId == login.Agent
                                    && details.CreatorId == properties.CreatorId
                                    && details.Item.ParentId == folderId
                                    && details.Item.Name == properties.Name
                                    && details.Item.AssetType == 6)
                                {
                                    matches.Add((details, assetId));
                                }
                            }
                            if (matches.Count > 1)
                            {
                                throw new ObjectException("ObjectInventoryCopyAmbiguousInspectDestination", objectId);
                            }
                            _events.TryWrite(new ObjectInventoryCopyReadbackObservedEvent(candidates.Length, matches.Count, matches.Any(match => observed.ContainsKey(match.Details.Item.Id))));
                            if (matches is not [var match] || observed.ContainsKey(match.Details.Item.Id) == false)
                            {
                                await Task.Delay(TimeSpan.FromMilliseconds(250), _services.Time, deadline.Token).ConfigureAwait(false);
                                continue;
                            }

                            var itemId = match.Details.Item.Id;
                            await Objects.GetStateAsync(objectId, deadline.Token).ConfigureAwait(false);
                            pending.ThrowIfFailed();
                            _events.TryWrite(new ObjectInventoryCopyCreatedEvent(objectId, transactionId, itemId, folderId, match.AssetId, transactionMatched));
                            return match.Details.Item;
                        }

                        void AddObservation(ObjectInventoryCopyObservation observation)
                        {
                            transactionMatched |= observation.TransactionId == transactionId;
                            foreach (var reply in observation.Items)
                            {
                                if (observed.Count >= ObjectInventoryCopyObservedItemLimit && observed.ContainsKey(reply.ItemId) == false)
                                {
                                    throw new ObjectException("ObjectInventoryCopyObservationLimit", objectId);
                                }
                                observed[reply.ItemId] = reply;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (timeout.IsCancellationRequested == true && ct.IsCancellationRequested == false)
                    {
                        throw new ObjectException("ObjectInventoryCopyTimeoutInspectDestination", objectId);
                    }
                    catch (ChannelClosedException error) when (error.InnerException is ObjectException failure)
                    {
                        throw failure;
                    }
                }
                finally
                {
                    _objectInventoryCopies.TryRemove(transactionId, out _);
                }
            }
            finally
            {
                _inventoryLifecycleGate.Release();
            }
        }

        private void ObserveObjectInventoryCopy(Guid transactionId, InventoryCopyReply[] replies)
        {
            foreach (var pending in _objectInventoryCopies.Values)
            {
                var candidates = replies.Where(reply => reply.Callback == 0 && reply.FolderId == pending.FolderId && reply.ItemId != Guid.Empty
                    && pending.Existing.Contains(reply.ItemId) == false).ToArray();
                if (candidates.Length > 0 && pending.Replies.Writer.TryWrite(new ObjectInventoryCopyObservation(transactionId, candidates)) == false)
                {
                    pending.Fail(new ObjectException("ObjectInventoryCopyReplyQueueFull"));
                }
            }
        }

        private void ObserveObjectDerezAck(Packet packet)
        {
            if (SimMessages.TryReadObjectDerezAck(packet.Body, out var transactionId, out var success) == false)
            {
                return;
            }

            _events.TryWrite(new ObjectDeRezAcknowledgedEvent(transactionId, success));
            if (success == false && _objectInventoryCopies.TryGetValue(transactionId, out var pending) == true)
            {
                pending.Fail(new ObjectException("ObjectInventoryCopyRejected"));
            }
        }

        private sealed record ObjectInventoryCopyObservation(Guid TransactionId, InventoryCopyReply[] Items);

        private sealed class PendingObjectInventoryCopy(Guid folderId, HashSet<Guid> existing)
        {
            private ObjectException? _failure;
            public Guid FolderId { get; } = folderId;
            public HashSet<Guid> Existing { get; } = existing;
            public Channel<ObjectInventoryCopyObservation> Replies { get; } = Channel.CreateBounded<ObjectInventoryCopyObservation>(new BoundedChannelOptions(ObjectInventoryCopyReplyLimit)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
                AllowSynchronousContinuations = false,
            });

            public void Fail(ObjectException error)
            {
                Interlocked.CompareExchange(ref _failure, error, null);
                Replies.Writer.TryComplete(error);
            }

            public void ThrowIfFailed()
            {
                if (Volatile.Read(ref _failure) is { } error)
                {
                    throw error;
                }
            }
        }
    }
}
