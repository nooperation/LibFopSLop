namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Resolves which scene objects belong to a worn linkset. A worn linkset's root carries a nonzero
    /// attachment point, while its child prims keep attachment point zero and point at the root through
    /// their parent local id. The whole subtree is placed by the avatar attachment transforms rather
    /// than by region coordinates.
    /// </summary>
    internal static class WorldAttachmentHierarchy
    {
        private const int MaximumDepth = 64;

        public static bool TryFindAvatarAncestor(
            WorldSceneObject worldObject,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId,
            out WorldSceneObject avatar)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            ArgumentNullException.ThrowIfNull(objectsByLocalId);

            var current = worldObject;
            var hasAttachmentRoot = false;
            for (var depth = 0; depth < MaximumDepth; depth++)
            {
                if (current.AttachmentPoint != 0)
                {
                    hasAttachmentRoot = true;
                }

                if (current.ParentLocalId == 0
                    || objectsByLocalId.TryGetValue(current.ParentLocalId, out var parent) == false)
                {
                    break;
                }

                if (parent.Shape == WorldPrimitiveShape.Avatar)
                {
                    avatar = parent;
                    return hasAttachmentRoot;
                }

                current = parent;
            }

            avatar = null!;
            return false;
        }

        public static bool IsWorn(
            WorldSceneObject worldObject,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId)
        {
            return TryFindAvatarAncestor(worldObject, objectsByLocalId, out _);
        }

        /// <summary>
        /// True when the object belongs to a linkset worn on a HUD point (31–38). The simulator sends HUDs only to their
        /// owner, and the viewer draws them in the HUD pass (LLViewerJointAttachment::setupDrawable marks them HUD_RENDER),
        /// never at the avatar's bones in the world.
        /// </summary>
        public static bool IsHudAttachment(
            WorldSceneObject worldObject,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            ArgumentNullException.ThrowIfNull(objectsByLocalId);

            var current = worldObject;
            for (var depth = 0; depth < MaximumDepth; depth++)
            {
                if (current.AttachmentPoint != 0)
                {
                    return current.AttachmentPoint is >= 31 and <= 38;
                }

                if (current.ParentLocalId == 0 || objectsByLocalId.TryGetValue(current.ParentLocalId, out var parent) == false)
                {
                    return false;
                }

                current = parent;
            }

            return false;
        }
    }
}
