using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The Object tab's effective move/modify rights, mirroring LLSelectMgr::selectGetEditMoveLinksetPermissions
    /// closely enough for field gating: the server's FLAGS_OBJECT_MOVE/MODIFY are authoritative, and a
    /// stale or fixture update without them falls back to the object's owner/group permission masks.
    /// Move/rotate need move rights; size and every other field need modify rights.
    /// </summary>
    public readonly record struct ObjectEditPermissions(bool CanMove, bool CanModify, bool OwnedByYou)
    {
        public bool CanLock => CanModify && OwnedByYou;

        public static ObjectEditPermissions For(
            WorldObjectSnapshot snapshot,
            ObjectProperties? properties,
            Guid selfId,
            Guid activeGroupId)
        {
            var canMove = snapshot.Flags.HasFlag(ObjectFlags.CanMove);
            var canModify = snapshot.Flags.HasFlag(ObjectFlags.CanModify);
            var ownedByYou = snapshot.Flags.HasFlag(ObjectFlags.OwnedByYou) || snapshot.OwnerId == selfId;

            if (properties is { } known && known.Id == snapshot.Id)
            {
                var personal = known.OwnerId == selfId;
                var group = known.GroupId != Guid.Empty && known.GroupId == activeGroupId;
                if (canMove == false)
                {
                    canMove = (personal && (known.OwnerMask & (uint)ObjectPermissionBits.Move) != 0)
                        || (group && (known.GroupMask & (uint)ObjectPermissionBits.Move) != 0);
                }

                if (canModify == false)
                {
                    canModify = (personal && (known.OwnerMask & (uint)ObjectPermissionBits.Modify) != 0)
                        || (group && (known.GroupMask & (uint)ObjectPermissionBits.Modify) != 0);
                }

                ownedByYou |= personal;
            }

            return new ObjectEditPermissions(canMove, canModify, ownedByYou);
        }

        /// <summary>Every selected root must grant a right before the corresponding field is editable.</summary>
        public static ObjectEditPermissions Combine(
            IEnumerable<WorldObjectSnapshot> roots,
            ObjectProperties? anchorProperties,
            Guid selfId,
            Guid activeGroupId)
        {
            var any = false;
            var canMove = true;
            var canModify = true;
            var ownedByYou = true;
            foreach (var root in roots)
            {
                any = true;
                var rootPermissions = For(root, anchorProperties, selfId, activeGroupId);
                canMove &= rootPermissions.CanMove;
                canModify &= rootPermissions.CanModify;
                ownedByYou &= rootPermissions.OwnedByYou;
            }

            return any
                ? new ObjectEditPermissions(canMove, canModify, ownedByYou)
                : default;
        }
    }
}
