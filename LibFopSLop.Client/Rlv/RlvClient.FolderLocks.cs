using LibFopSLop.Rlv;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Inventory folders locked by <c>@attachthis</c>/<c>@detachthis</c> (and the <c>all</c> forms): what is inside may
    /// not be moved, deleted or renamed out of the lock's reach, and a folder is worn without what a lock forbids.
    /// </summary>
    public sealed partial class RlvClient
    {
        private const int TrashFolderType = 14;

        /// <summary>
        /// Refuses to move items between folders under different locks (canMoveItem): into, out of, or from one locked
        /// folder to another.
        /// </summary>
        internal async Task DemandMoveItemsAsync(IReadOnlyCollection<(Guid ItemId, Guid DestinationId)> moves, CancellationToken cancellationToken)
        {
            if (await GetFolderLocksAsync(cancellationToken).ConfigureAwait(false) is not { } locks)
            {
                return;
            }

            foreach (var (itemId, destinationId) in moves)
            {
                // An item that is not known is outside #RLV, where no folder lock reaches
                var source = TryGetKnownItem(itemId, out var item) == true ? item.ParentId : Guid.Empty;
                if (locks.Of(source).SetEquals(locks.Of(destinationId)) == false)
                {
                    throw Blocked("detachthis", "Moving this item is blocked: an RLV restriction locks the folder.");
                }
            }
        }

        /// <summary>
        /// Refuses to move a folder a lock names, one that holds such a folder, or one whose place has other locks than
        /// the destination (canMoveFolder, canRemoveFolder).
        /// </summary>
        internal async Task DemandMoveFolderAsync(Guid folderId, Guid destinationId, CancellationToken cancellationToken)
        {
            if (await GetFolderLocksAsync(cancellationToken).ConfigureAwait(false) is not { } locks)
            {
                return;
            }

            var toTrash = _client.GetActiveSessionOrNull()?.GetInventorySkeleton(InventorySource.Personal)?.Folders
                .Any(folder => folder.Id == destinationId && folder.PreferredType == TrashFolderType) == true;
            if (locks.IsNamedInside(folderId) == true
                || locks.Of(folderId).SetEquals(locks.Of(destinationId)) == false
                || (toTrash == false && locks.RootLocks(folderId).SetEquals(locks.RootLocks(destinationId)) == false))
            {
                throw Blocked("detachthis", "Moving this folder is blocked by an RLV restriction.");
            }
        }

        /// <summary>Refuses to rename a folder a lock names or that holds one: the new name would undo the lock (canRenameFolder).</summary>
        internal async Task DemandRenameFolderAsync(Guid folderId, CancellationToken cancellationToken)
        {
            if (await GetFolderLocksAsync(cancellationToken).ConfigureAwait(false) is { } locks && locks.IsNamedInside(folderId) == true)
            {
                throw Blocked("detachthis", "Renaming this folder is blocked by an RLV restriction.");
            }
        }

        /// <summary>Refuses to take a link out of a locked folder (canRemoveItem).</summary>
        internal async Task DemandRemoveFromFolderAsync(Guid folderId, CancellationToken cancellationToken)
        {
            if (await GetFolderLocksAsync(cancellationToken).ConfigureAwait(false) is { } locks && locks.Of(folderId).Count != 0)
            {
                throw Blocked("detachthis", "Deleting this link is blocked: an RLV restriction locks the folder.");
            }
        }

        private async Task<FolderLocks?> GetFolderLocksAsync(CancellationToken cancellationToken)
        {
            if (IsEnforcing == false || HasOutfitRestrictions == false)
            {
                return null;
            }

            var map = await GetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            return map is null ? null : new FolderLocks(map, Restrictions);
        }

        /// <summary>
        /// The outfit edit of wearing a folder, held to the locks: what is locked on stays on, and what may not be worn is
        /// left out. Null when nothing restricts the outfit.
        /// </summary>
        internal async Task<Func<IReadOnlyList<OutfitEntry>, IReadOnlyList<OutfitEntry>, IReadOnlyList<OutfitEntry>>?> GetOutfitFilterAsync(CancellationToken cancellationToken)
        {
            if (IsEnforcing == false || HasOutfitRestrictions == false)
            {
                return null;
            }

            var map = await GetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            return map is null ? null : (current, desired) => FilterOutfit(map, current, desired);
        }

        internal IReadOnlyList<OutfitEntry> FilterOutfit(InventoryMap map, IReadOnlyList<OutfitEntry> current, IReadOnlyList<OutfitEntry> desired)
        {
            var worn = current.Where(entry => entry.IsFolder == false).Select(entry => entry.TargetId).ToHashSet();
            var wanted = desired.Where(entry => entry.IsFolder == false).Select(entry => entry.TargetId).ToHashSet();
            var held = current
                .Where(entry => entry.IsFolder == false && wanted.Contains(entry.TargetId) == false
                    && map.GetItemsById(entry.TargetId).Any(item => Permissions.CanDetach(item) == false))
                .ToList();
            var refused = desired
                .Where(entry => entry.IsFolder == false && worn.Contains(entry.TargetId) == false
                    && (CanWear(map, entry) == false
                        // A body part is worn one at a time, so a held one keeps the new one off
                        || (entry.AssetType == RlvInventoryMapBuilder.BodyPartAsset
                            && held.Any(other => other.AssetType == entry.AssetType && other.LayerType == entry.LayerType))))
                .Select(entry => entry.TargetId)
                .ToHashSet();
            if (held.Count == 0 && refused.Count == 0)
            {
                return desired;
            }

            var added = wanted.Count(id => worn.Contains(id) == false);
            if (refused.Count == added && worn.All(id => wanted.Contains(id) || held.Any(entry => entry.TargetId == id)))
            {
                throw Blocked("addoutfit", "Wearing this folder is blocked by an RLV restriction.");
            }

            // A body part whose replacement was refused goes back on
            var kept = current.Where(entry => entry.AssetType == RlvInventoryMapBuilder.BodyPartAsset
                && desired.Any(other => refused.Contains(other.TargetId) && other.AssetType == entry.AssetType && other.LayerType == entry.LayerType));
            Announce(Restricted("addoutfit", "Some items were left as they were because of an RLV restriction."));
            return OutfitComposition.Normalize(desired
                .Where(entry => entry.IsFolder == true || refused.Contains(entry.TargetId) == false)
                .Concat(kept)
                .Concat(held));
        }

        private bool CanWear(InventoryMap map, OutfitEntry entry)
        {
            var shared = map.GetItemsById(entry.TargetId).FirstOrDefault(item => item.Folder is not null);
            RlvWearableType? wearable = entry.LayerType is { } layer ? (RlvWearableType)layer : null;
            return entry.AssetType == InventoryAis.Object
                ? Permissions.CanAttachObject(shared?.FolderId, shared is not null, RlvOutfitLocks.PointNamedBy(entry.Name, shared?.Folder))
                : Permissions.CanAttach(shared?.FolderId, shared is not null, null, wearable);
        }

        /// <summary>The restrictions that lock each folder, read once for one operation.</summary>
        internal sealed class FolderLocks(InventoryMap map, RlvRestrictionManager restrictions)
        {
            private static readonly HashSet<RlvRestriction> s_none = [];

            private readonly IReadOnlyDictionary<Guid, LockedFolderPublic> _locked = restrictions.GetLockedFolders();

            public HashSet<RlvRestriction> Of(Guid folderId)
            {
                return _locked.TryGetValue(folderId, out var folder) == true
                    ? [.. folder.AttachRestrictions, .. folder.DetachRestrictions]
                    : s_none;
            }

            /// <summary>Whether a lock starts at this folder or at one inside it, rather than being inherited from above.</summary>
            public bool IsNamedInside(Guid folderId)
            {
                return map.Folders.TryGetValue(folderId, out var folder) == true && IsNamedInside(folder);
            }

            private bool IsNamedInside(RlvSharedFolder folder)
            {
                var inherited = folder.Parent is { } parent ? Of(parent.Id) : s_none;
                return Of(folder.Id).IsSubsetOf(inherited) == false || folder.Children.Any(IsNamedInside) == true;
            }

            /// <summary>The locks on the shared tree as a whole, or on everything outside it.</summary>
            public HashSet<RlvRestriction> RootLocks(Guid folderId)
            {
                var (wear, unwear) = map.Folders.ContainsKey(folderId) == true
                    ? (RlvRestrictionType.SharedWear, RlvRestrictionType.SharedUnwear)
                    : (RlvRestrictionType.UnsharedWear, RlvRestrictionType.UnsharedUnwear);
                return [.. restrictions.GetRestrictionsByType(wear), .. restrictions.GetRestrictionsByType(unwear)];
            }
        }
    }
}
