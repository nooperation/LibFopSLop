using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Published when the simulator stored a new asset id for an existing inventory item.</summary>
    public sealed record InventoryAssetSavedEvent(Guid ItemId, Guid NewAssetId) : ClientEvent;

    /// <summary>Published when folders were removed server-side (their contents go with them).</summary>
    public sealed record InventoryFoldersRemovedEvent(IReadOnlyList<Guid> FolderIds) : ClientEvent;

    /// <summary>Published when the dataserver removed items and/or folders.</summary>
    public sealed record InventoryObjectsRemovedEvent(IReadOnlyList<Guid> FolderIds, IReadOnlyList<Guid> ItemIds) : ClientEvent;

    /// <summary>
    /// Published when an object whose contents were taken into inventory reports it. <see cref="Delete"/> mirrors the
    /// simulator's flag; the viewer uses this to refresh the received-items folder.
    /// </summary>
    public sealed record ContainerDerezedEvent(Guid ObjectId, bool Delete) : ClientEvent;

    /// <summary>
    /// Published when the dataserver notifies this agent about an item it created or moved over the legacy UDP path
    /// (UpdateCreateInventoryItem) or in bulk (BulkUpdateInventory). The viewer applies the full item payload.
    /// </summary>
    public sealed record InventoryItemNotifiedEvent(Guid ItemId, Guid FolderId, Guid AssetId, uint Callback, Guid TransactionId, bool Bulk) : ClientEvent
    {
        public bool SimApproved { get; init; } = true;
        public Guid CreatorId { get; init; }
        public Guid OwnerId { get; init; }
        public Guid GroupId { get; init; }
        public uint BaseMask { get; init; }
        public uint OwnerMask { get; init; }
        public uint GroupMask { get; init; }
        public uint EveryoneMask { get; init; }
        public uint NextOwnerMask { get; init; }
        public bool GroupOwned { get; init; }
        public int AssetType { get; init; }
        public int InventoryType { get; init; }
        public uint Flags { get; init; }
        public int SaleType { get; init; }
        public int SalePrice { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public DateTimeOffset? CreationDate { get; init; }
        public uint Checksum { get; init; }
    }

    /// <summary>Published for each folder row carried by BulkUpdateInventory.</summary>
    public sealed record InventoryFolderNotifiedEvent(Guid FolderId, Guid ParentId, int PreferredType, string Name, Guid TransactionId, bool Bulk) : ClientEvent;

    /// <summary>
    /// Published when the personal folder list of <see cref="InventoryClient.GetSkeleton"/> changed: a folder appeared, went away or
    /// got another name, place, picture or favourite flag. One event covers every change until the list is read again.
    /// </summary>
    public sealed record InventoryFolderListChangedEvent : ClientEvent;

    /// <summary>One row of a server-pushed MoveInventoryItem; NewName is empty when the name is unchanged.</summary>
    public sealed record InventoryMovedItem(Guid ItemId, Guid FolderId, string NewName);

    /// <summary>Published when the dataserver pushes item moves or renames through MoveInventoryItem.</summary>
    public sealed record InventoryItemsMovedEvent(IReadOnlyList<InventoryMovedItem> Moves) : ClientEvent;

    /// <summary>
    /// <summary>
    /// Published after an UpdateCreateInventoryItem or BulkUpdateInventory notification triggers the viewer-equivalent
    /// AIS item fetch, which carries fields the legacy template omits (for example thumbnails and newer properties).
    /// </summary>
    public sealed record InventoryItemRefreshedEvent(InventoryItemDetails Item) : ClientEvent;

    /// <summary>
    /// Published after a BulkUpdateInventory folder row triggers the viewer's forced, non-recursive AIS folder fetch
    /// (LLInventoryModelBackgroundFetch::scheduleFolderFetch with depth 0).
    /// </summary>
    public sealed record InventoryFolderRefreshedEvent(InventoryContents Contents) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private void ObserveInventoryMoves(Packet packet, Guid agent)
        {
            if (SimMessages.TryReadMoveInventoryItems(packet.Body, agent, out var moves) == false || moves.Length == 0)
            {
                return;
            }

            var rows = moves.Where(move => move.ItemId != Guid.Empty)
                .Select(move => new InventoryMovedItem(move.ItemId, move.FolderId, move.NewName))
                .ToArray();
            if (rows.Length > 0)
            {
                foreach (var row in rows)
                {
                    _personalFolders?.ForgetVersion(row.FolderId);
                }

                _events.TryWrite(new InventoryItemsMovedEvent(Array.AsReadOnly(rows)));
            }
        }
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _inventoryItemRefreshes = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _inventoryFolderRefreshes = new();

        private void PublishInventoryNotifications(bool bulk, InventoryCopyBatch batch)
        {
            foreach (var folder in batch.Folders)
            {
                _personalFolders?.Notify(folder.FolderId, folder.ParentId, folder.PreferredType, folder.Name);
                _events.TryWrite(new InventoryFolderNotifiedEvent(folder.FolderId, folder.ParentId, folder.PreferredType, folder.Name, batch.TransactionId, bulk));
                if (folder.FolderId != Guid.Empty && _inventoryFolderRefreshes.Count < 256
                    && _inventoryFolderRefreshes.TryAdd(folder.FolderId, 0) == true)
                {
                    _ = RefreshNotifiedInventoryFolderAsync(folder.FolderId);
                }
            }

            foreach (var reply in batch.Items)
            {
                _personalFolders?.ForgetVersion(reply.FolderId);
                _events.TryWrite(new InventoryItemNotifiedEvent(reply.ItemId, reply.FolderId, reply.AssetId, reply.Callback, batch.TransactionId, bulk)
                {
                    SimApproved = batch.SimApproved,
                    CreatorId = reply.CreatorId,
                    OwnerId = reply.OwnerId,
                    GroupId = reply.GroupId,
                    BaseMask = reply.BaseMask,
                    OwnerMask = reply.OwnerMask,
                    GroupMask = reply.GroupMask,
                    EveryoneMask = reply.EveryoneMask,
                    NextOwnerMask = reply.NextOwnerMask,
                    GroupOwned = reply.GroupOwned,
                    AssetType = reply.AssetType,
                    InventoryType = reply.InventoryType,
                    Flags = reply.Flags,
                    SaleType = reply.SaleType,
                    SalePrice = reply.SalePrice,
                    Name = reply.Name,
                    Description = reply.Description,
                    CreationDate = reply.CreationDate == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(reply.CreationDate),
                    Checksum = reply.Checksum,
                });
                if (_inventoryItemRefreshes.Count < 256 && _inventoryItemRefreshes.TryAdd(reply.ItemId, 0) == true)
                {
                    _ = RefreshNotifiedInventoryItemAsync(reply.ItemId);
                }
            }

            ObserveWearNewClothing(bulk, batch);
        }

        /// <summary>Fetches the AIS item after a legacy create notification, as LLInventoryModelBackgroundFetch does.</summary>
        private async Task RefreshNotifiedInventoryItemAsync(Guid itemId)
        {
            var entered = false;
            try
            {
                // The viewer background fetch waits for local inventory operations; the gate keeps a refresh from
                // racing a caller's own readback for the same item.
                await _inventoryLifecycleGate.WaitAsync(_stopToken).ConfigureAwait(false);
                entered = true;
                var details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, _stopToken).ConfigureAwait(false);
                _events.TryWrite(new InventoryItemRefreshedEvent(details));
            }
            catch (Exception error) when (error is GridException or ObjectException or OperationCanceledException or InvalidOperationException)
            {
            }
            finally
            {
                if (entered == true)
                {
                    _inventoryLifecycleGate.Release();
                }
                _inventoryItemRefreshes.TryRemove(itemId, out _);
            }
        }
        /// <summary>
        /// Fetches the AIS folder after a BulkUpdateInventory folder row. The viewer forces a non-recursive child
        /// fetch with depth 0 so cached versions cannot mask a server-side change (llinventorymodelbackgroundfetch.cpp:1451-1485).
        /// </summary>
        private async Task RefreshNotifiedInventoryFolderAsync(Guid folderId)
        {
            var entered = false;
            try
            {
                await _inventoryLifecycleGate.WaitAsync(_stopToken).ConfigureAwait(false);
                entered = true;
                var contents = await FetchInventoryFolderAsync(folderId, InventorySource.Personal, 0, _stopToken)
                    .ConfigureAwait(false);
                _events.TryWrite(new InventoryFolderRefreshedEvent(contents));
            }
            catch (Exception error) when (error is GridException or ObjectException or OperationCanceledException or InvalidOperationException)
            {
            }
            finally
            {
                if (entered == true)
                {
                    _inventoryLifecycleGate.Release();
                }
                _inventoryFolderRefreshes.TryRemove(folderId, out _);
            }
        }

        private void ObserveInventoryNotifications(Packet packet, LoginData login)
        {
            switch (packet.Message)
            {
                case MessageId.SaveAssetIntoInventory:
                    if (SimMessages.TryReadSaveAssetIntoInventory(packet.Body, out var saved) == true && saved.AgentId == login.Agent)
                    {
                        _events.TryWrite(new InventoryAssetSavedEvent(saved.ItemId, saved.NewAssetId));
                    }

                    break;
                case MessageId.RemoveInventoryFolder:
                    if (SimMessages.TryReadRemoveInventoryFolder(packet.Body, out var folderAgent, out var folderIds) == true
                        && folderAgent == login.Agent)
                    {
                        _personalFolders?.Remove(folderIds);
                        _events.TryWrite(new InventoryFoldersRemovedEvent(folderIds));
                    }

                    break;
                case MessageId.RemoveInventoryObjects:
                    if (SimMessages.TryReadRemoveInventoryObjects(packet.Body, out var objectsAgent, out var removed) == true
                        && objectsAgent == login.Agent)
                    {
                        _personalFolders?.Remove(removed.FolderIds);
                        _events.TryWrite(new InventoryObjectsRemovedEvent(removed.FolderIds, removed.ItemIds));
                    }

                    break;
                case MessageId.DerezContainer:
                    if (SimMessages.TryReadDerezContainer(packet.Body, out var derezzed) == true)
                    {
                        _events.TryWrite(new ContainerDerezedEvent(derezzed.ObjectId, derezzed.Delete));
                    }

                    break;
            }
        }
        /// <summary>
        /// Sets inventory item flags with the viewer's unconditional UDP message; <c>LLTracker::setLandmarkVisited</c> uses it to
        /// mark a tracked landmark visited. Confirm with a readback instead of assuming the send landed.
        /// </summary>
        public async Task ChangeInventoryItemFlagsAsync(IReadOnlyList<(Guid ItemId, uint Flags)> items, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(items);
            if (items.Count == 0)
            {
                throw new ArgumentException("At least one item is required.", nameof(items));
            }

            foreach (var item in items)
            {
                ArgumentOutOfRangeException.ThrowIfEqual(item.ItemId, Guid.Empty, nameof(items));
            }

            var login = _login!;
            await SendRawAsync(MessageId.ChangeInventoryItemFlags, SimMessages.ChangeInventoryItemFlags(login.Agent, login.Session, items), true, false, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Reparents folders with the viewer's unconditional UDP message (the stamp flag asks the simulator to re-timestamp the
        /// children), matching <c>LLViewerInventoryCategory::updateParentOnServer</c>.
        /// </summary>
        public async Task MoveInventoryFoldersAsync(IReadOnlyList<(Guid FolderId, Guid ParentId)> folders, bool stamp, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(folders);
            if (folders.Count == 0)
            {
                throw new ArgumentException("At least one folder is required.", nameof(folders));
            }

            foreach (var folder in folders)
            {
                ArgumentOutOfRangeException.ThrowIfEqual(folder.FolderId, Guid.Empty, nameof(folders));
            }

            var login = _login!;
            await SendRawAsync(MessageId.MoveInventoryFolder, SimMessages.MoveInventoryFolder(login.Agent, login.Session, stamp, folders), true, true, token).ConfigureAwait(false);
            foreach (var (folderId, parentId) in folders)
            {
                _personalFolders?.Move(folderId, parentId);
            }
        }
    }
}
