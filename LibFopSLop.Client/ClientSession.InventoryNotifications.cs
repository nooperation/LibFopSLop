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
    /// (UpdateCreateInventoryItem) or in bulk (BulkUpdateInventory). The viewer uses these to add and highlight new items.
    /// </summary>
    public sealed record InventoryItemNotifiedEvent(Guid ItemId, Guid FolderId, Guid AssetId, uint Callback,
        Guid TransactionId, bool Bulk) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private void PublishInventoryNotifications(bool bulk, Guid transactionId, InventoryCopyReply[] replies)
        {
            foreach (var reply in replies)
            {
                _events.TryWrite(new InventoryItemNotifiedEvent(reply.ItemId, reply.FolderId, reply.AssetId, reply.Callback,
                    transactionId, bulk));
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
                        _events.TryWrite(new InventoryFoldersRemovedEvent(folderIds));
                    }

                    break;
                case MessageId.RemoveInventoryObjects:
                    if (SimMessages.TryReadRemoveInventoryObjects(packet.Body, out var objectsAgent, out var removed) == true
                        && objectsAgent == login.Agent)
                    {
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
            await SendRawAsync(MessageId.ChangeInventoryItemFlags,
                SimMessages.ChangeInventoryItemFlags(login.Agent, login.Session, items), true, false, token).ConfigureAwait(false);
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
            await SendRawAsync(MessageId.MoveInventoryFolder,
                SimMessages.MoveInventoryFolder(login.Agent, login.Session, stamp, folders), true, true, token).ConfigureAwait(false);
        }
    }
}