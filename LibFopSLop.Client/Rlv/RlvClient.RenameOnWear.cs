using LibFopSLop.Rlv;

namespace LibFopSLop.Client
{
    public sealed partial class RlvClient
    {
        /// <summary>DB_INV_ITEM_NAME_STR_LEN: the longest inventory item name.</summary>
        private const int MaximumItemNameLength = 63;

        /// <summary>LLViewerFolderType::lookupNewCategoryName(FT_NONE).</summary>
        private const string NewFolderName = "New Folder";

        private const uint PermissionModify = 0x00004000;

        /// <summary>
        /// Rename shared items on wear (the reference's RLVaSharedInvAutoRename, on by default): a worn object under
        /// <c>#RLV</c> whose name and folder name carry no attachment point gets one, so a later force wear puts it back
        /// in the same place. As in the reference it applies only while shared wear (<see cref="RlvSettings.SharedWear"/>)
        /// is off, since with shared wear a pointless object is worn at its default point anyway (rlvinventory.cpp:406).
        /// </summary>
        public bool RenameSharedItemsOnWear { get; set; } = true;

        private bool RenamesOnWear => Enabled == true && RenameSharedItemsOnWear == true && Service.Settings.SharedWear == false;

        internal enum RenameOnWearKind
        {
            RenameItem,
            RenameFolder,
            CreateFolder,
        }

        internal sealed record RenameOnWearPlan(RenameOnWearKind Kind, Guid TargetId, string Name);

        /// <summary>
        /// RlvRenameOnWearObserver::doneIdle (rlvinventory.cpp): a modifiable item gets <c> (point)</c> appended; a
        /// no-modify one is put in a <c>.(point)</c> folder instead: its parent is renamed when it is a "New Folder" below
        /// the first level holding only this object, otherwise a new folder is made inside the parent. Nothing happens for
        /// links, items with a point in their name or folder name, items straight under <c>#RLV</c> (no-modify), or
        /// <c>.(nostrip)</c> folders.
        /// </summary>
        internal static RenameOnWearPlan? PlanRenameOnWear(RlvInventoryItem item, RlvAttachmentPoint point, bool modifiable, RlvSharedFolder root)
        {
            if (item.IsLink == true || item.Folder is not { } folder || point == RlvAttachmentPoint.Default
                || RlvCommon.GetAttachmentPointName(point) is not { } pointName)
            {
                return null;
            }

            if (RlvCommon.TryGetAttachmentPointFromItemName(item.Name, out _) == true
                || RlvCommon.TryGetAttachmentPointFromItemName(folder.Name, out _) == true)
            {
                return null;
            }

            pointName = pointName.ToLowerInvariant();
            if (modifiable == true)
            {
                var keep = Math.Max(0, MaximumItemNameLength - pointName.Length - 3);
                var name = item.Name.Length > keep ? item.Name[..keep] : item.Name;
                return new RenameOnWearPlan(RenameOnWearKind.RenameItem, item.Id, $"{name} ({pointName})");
            }

            if (folder == root || folder.Id == root.Id || string.Equals(folder.Name, ".(nostrip)", StringComparison.OrdinalIgnoreCase) == true)
            {
                return null;
            }

            var folderName = $".({pointName})";
            var objects = folder.Items.Count(entry => entry.IsLink == false && entry.WornOn is null && entry.WearableType is null && entry.GestureState is null);
            if (folder.Name == NewFolderName && folder.Parent is { } parent && parent.Id != root.Id && objects == 1)
            {
                return new RenameOnWearPlan(RenameOnWearKind.RenameFolder, folder.Id, folderName);
            }

            return new RenameOnWearPlan(RenameOnWearKind.CreateFolder, folder.Id, folderName);
        }

        /// <summary>Attachments seen this long after login or a region change are what was already worn.</summary>
        private static readonly TimeSpan RenameSettleTime = TimeSpan.FromSeconds(10);

        private readonly HashSet<Guid> _renameWatchObjects = [];
        private ulong _renameWatchRegion;
        private DateTimeOffset _renameWatchSettledAt;

        /// <summary>
        /// Once a second: attachments that newly appear on the avatar are offered to <see cref="RenameOnWearAsync"/>
        /// (the reference renames from its attach handler). What is worn at login or arrives with a region change is
        /// taken as already worn.
        /// </summary>
        private async Task WatchForRenameAsync(ClientSession session, ulong regionHandle, CancellationToken token)
        {
            if (RenamesOnWear == false)
            {
                ForgetRenameWatch();
                return;
            }

            // The watch set is also cleared from the command pump at a relog (ForgetRenameWatch), so it is only
            // touched under the gate
            var now = DateTimeOffset.UtcNow;
            var worn = GetOwnAttachments(session);
            List<RlvWornAttachment>? added = null;
            lock (_gate)
            {
                if (regionHandle != _renameWatchRegion)
                {
                    _renameWatchRegion = regionHandle;
                    _renameWatchSettledAt = now + RenameSettleTime;
                    _renameWatchObjects.Clear();
                }

                foreach (var attachment in worn)
                {
                    if (_renameWatchObjects.Add(attachment.ObjectId) == true && now >= _renameWatchSettledAt)
                    {
                        (added ??= []).Add(attachment);
                    }
                }
            }

            if (added is null)
            {
                return;
            }

            // An item just moved into #RLV can be missing from a tree read moments ago
            InvalidateSharedTree();
            var map = await GetInventoryMapAsync(token).ConfigureAwait(false);
            foreach (var attachment in added)
            {
                await RenameOnWearAsync(map, attachment, token).ConfigureAwait(false);
            }
        }

        private void ForgetRenameWatch()
        {
            lock (_gate)
            {
                _renameWatchObjects.Clear();
                _renameWatchRegion = 0;
            }
        }

        /// <summary>Applies <see cref="PlanRenameOnWear"/> to an attachment that was just put on.</summary>
        private async Task RenameOnWearAsync(InventoryMap? map, RlvWornAttachment attachment, CancellationToken token)
        {
            if (RenamesOnWear == false || map is null || attachment.ItemId == Guid.Empty)
            {
                return;
            }

            var item = map.GetItemsById(attachment.ItemId).FirstOrDefault(entry => entry.IsLink == false && entry.Folder is not null);
            if (item is null)
            {
                return;
            }

            try
            {
                var details = await _client.Inventory.FetchItemDetailsAsync(item.Id, InventorySource.Personal, token).ConfigureAwait(false);
                if (details.Item.AssetType is not 6)
                {
                    return;
                }

                var modifiable = ((details.OwnerMask ?? 0) & PermissionModify) != 0;
                var plan = PlanRenameOnWear(item, RlvInventoryMapBuilder.ToRlvPoint(attachment.Point), modifiable, map.Root);
                switch (plan?.Kind)
                {
                    case RenameOnWearKind.RenameItem:
                        await _client.Inventory.UpdateItemMetadataAsync(item.Id, plan.Name, cancellationToken: token).ConfigureAwait(false);
                        break;
                    case RenameOnWearKind.RenameFolder:
                        await _client.Inventory.RenameFolderAsync(plan.TargetId, plan.Name, token).ConfigureAwait(false);
                        break;
                    case RenameOnWearKind.CreateFolder:
                        var created = await _client.Inventory.CreateFolderAsync(plan.TargetId, plan.Name, token).ConfigureAwait(false);
                        await _client.Inventory.MoveItemAsync(item.Id, created.Id, token).ConfigureAwait(false);
                        break;
                    default:
                        return;
                }

                InvalidateSharedTree();
                RenamedOnWear?.Invoke(item.Id, plan.Kind.ToString(), plan.Name);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ActionFailed?.Invoke("renameonwear", exception);
            }
        }

        /// <summary>Raised after a worn shared item was renamed or moved into a point folder (item id, kind, new name).</summary>
        public event Action<Guid, string, string>? RenamedOnWear;
    }
}
