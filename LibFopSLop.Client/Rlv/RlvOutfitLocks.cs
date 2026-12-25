using LibFopSLop.Rlv;

namespace LibFopSLop.Client
{
    /// <summary>
    /// What the outfit and attachment locks forbid, answered at once from one reading of the inventory, for menus that
    /// grey out what would be refused. The restrictions are read live; only the match from item to layer, point and folder
    /// is as old as <see cref="ReadAt"/>. The client refuses a locked change whatever this says.
    /// </summary>
    public sealed class RlvOutfitLocks
    {
        private readonly RlvPermissionsService _permissions;
        private readonly InventoryMap _map;

        internal RlvOutfitLocks(RlvPermissionsService permissions, InventoryMap map)
        {
            _permissions = permissions;
            _map = map;
        }

        public DateTimeOffset ReadAt { get; } = DateTimeOffset.UtcNow;

        /// <summary>Whether a worn item may be taken off. An item RLV does not see as worn is held by nothing.</summary>
        public bool CanRemoveItem(Guid itemId)
        {
            return _map.GetItemsById(itemId).All(item => _permissions.CanDetach(item) == true);
        }

        /// <summary>Whether a worn attachment, named by its in-world object id, may be detached.</summary>
        public bool CanDetachObject(Guid objectId)
        {
            var items = _map.GetItemsByPrimId(objectId);
            return items.Count != 0
                ? items.All(item => _permissions.CanDetach(item) == true)
                // The attachment is not matched to an inventory item yet; the object-level locks still apply
                : _permissions.CanDetach(null, objectId, null, false, null, null) == true;
        }

        /// <summary>Whether an inventory item may be worn or attached, at its own point when none is given.</summary>
        public bool CanWear(InventoryItem item, AttachmentPoint? point = null)
        {
            ArgumentNullException.ThrowIfNull(item);
            return CanWear(item.Id, item, point);
        }

        /// <summary>
        /// Whether an item may be worn in place of what is there now: it may be worn, and nothing on its layer, or on the
        /// chosen point, is locked on (RlvWearableLocks::canWear, RlvAttachmentLocks::canAttach). Without a point an object
        /// may be worn; the client then leaves the locked attachments on.
        /// </summary>
        public bool CanReplace(InventoryItem item, AttachmentPoint? point = null)
        {
            ArgumentNullException.ThrowIfNull(item);
            return CanReplace(item.Id, item, point);
        }

        internal bool CanReplace(Guid itemId, InventoryItem? item, AttachmentPoint? point)
        {
            return CanWear(itemId, item, point)
                && (ToWearable(item) is not { } layer || HasLocked(_map.GetItemsByWearableType(layer), itemId) == false)
                && (ToPoint(point) is not { } chosen || HasLocked(_map.GetItemsByAttachmentPoint(chosen), itemId) == false);
        }

        private bool HasLocked(IEnumerable<RlvInventoryItem> worn, Guid exceptItemId)
        {
            return worn.Any(item => item.Id != exceptItemId && _permissions.CanDetach(item) == false);
        }

        private static RlvWearableType? ToWearable(InventoryItem? item)
        {
            return item?.AssetType is RlvInventoryMapBuilder.ClothingAsset or RlvInventoryMapBuilder.BodyPartAsset
                ? RlvInventoryMapBuilder.ToRlvWearable(item)
                : null;
        }

        /// <summary>Whether an object in the world may be attached to this point.</summary>
        public bool CanAttachTo(AttachmentPoint point)
        {
            return _permissions.CanAttach(null, false, ToPoint(point), null);
        }

        internal bool CanWear(Guid itemId, InventoryItem? item, AttachmentPoint? point)
        {
            var shared = _map.GetItemsById(itemId).FirstOrDefault(entry => entry.Folder is not null);
            var wearable = ToWearable(item);
            if (item?.AssetType != InventoryAis.Object)
            {
                // A body part can only take the place of the one worn
                if (item?.AssetType == RlvInventoryMapBuilder.BodyPartAsset && wearable is { } part && HasLocked(_map.GetItemsByWearableType(part), itemId) == true)
                {
                    return false;
                }

                return _permissions.CanAttach(shared?.FolderId, shared is not null, ToPoint(point), wearable);
            }

            return _permissions.CanAttachObject(shared?.FolderId, shared is not null, ToPoint(point) ?? PointNamedBy(item.Name, shared?.Folder));
        }

        /// <summary>
        /// The point an object's name asks for, as in "Hat (skull)", or else the name of its #RLV folder
        /// (RlvAttachPtLookup::getAttachPointIndex).
        /// </summary>
        internal static RlvAttachmentPoint? PointNamedBy(string name, RlvSharedFolder? folder = null)
        {
            return RlvCommon.TryGetAttachmentPointFromItemName(name, out var point)
                || (folder is not null && RlvCommon.TryGetAttachmentPointFromItemName(folder.Name, out point)) ? point : null;
        }

        private static RlvAttachmentPoint? ToPoint(AttachmentPoint? point)
        {
            return point is { } chosen && chosen != AttachmentPoint.Default ? RlvInventoryMapBuilder.ToRlvPoint(chosen) : null;
        }
    }
}
