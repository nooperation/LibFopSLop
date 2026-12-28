using System.Numerics;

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
        /// True when the object and all its parents are known and none is an avatar or worn: it stays where the region
        /// put it.
        /// </summary>
        public static bool IsPlacedInWorld(
            WorldSceneObject worldObject,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            ArgumentNullException.ThrowIfNull(objectsByLocalId);

            var current = worldObject;
            for (var depth = 0; depth < MaximumDepth; depth++)
            {
                if (current.Shape == WorldPrimitiveShape.Avatar || current.AttachmentPoint != 0)
                {
                    return false;
                }

                if (current.ParentLocalId == 0)
                {
                    return true;
                }

                if (objectsByLocalId.TryGetValue(current.ParentLocalId, out var parent) == false)
                {
                    return false;
                }

                current = parent;
            }

            return false;
        }

        /// <summary>
        /// Finds the linkset root whose attachment point places this object. Returns false for region objects and for
        /// objects whose attachment subtree has no root. HUDs group by this root before their screen transform is applied.
        /// </summary>
        public static bool TryFindAttachmentRoot(
            WorldSceneObject worldObject,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId,
            out WorldSceneObject root)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            ArgumentNullException.ThrowIfNull(objectsByLocalId);

            var current = worldObject;
            for (var depth = 0; depth < MaximumDepth; depth++)
            {
                if (current.AttachmentPoint != 0)
                {
                    root = current;
                    return true;
                }

                if (current.ParentLocalId == 0 || objectsByLocalId.TryGetValue(current.ParentLocalId, out var parent) == false)
                {
                    break;
                }

                current = parent;
            }

            root = null!;
            return false;
        }

        /// <summary>
        /// True when the object belongs to a linkset worn on a head point (skull, mouth, chin, ears, eyeballs, nose: the
        /// avatar_lad.xml attachment group 2 that RLV's RLV_ATTACHGROUP_HEAD names).
        /// </summary>
        public static bool IsHeadAttachment(
            WorldSceneObject worldObject,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId)
        {
            return TryFindAttachmentRoot(worldObject, objectsByLocalId, out var root)
                && WorldAvatarNameTagAnchorResolver.IsHeadAttachmentPoint(root.AttachmentPoint);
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

        /// <summary>
        /// True when the object's mesh has a complete skin palette and can animate through the overlay's
        /// GPU joint palette instead of being posed on the CPU.
        /// </summary>
        public static bool IsRiggedMesh(WorldSceneObject worldObject)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            var geometry = worldObject.Geometry;
            return geometry?.Skin is { } skin
                && geometry.SkinWeights is { } weights
                && weights.JointIndices.Length == geometry.Positions.Length * 4
                && weights.Weights.Length == geometry.Positions.Length
                && skin.JointNames.Length > 0;
        }

        /// <summary>
        /// True when a worn object animates on its own — a flexible volume prim, a glTF-animated mesh or a
        /// script-animated prim (<see cref="WorldSceneObject.VolatileAttachment"/>) that is not GPU-skinned —
        /// and therefore belongs in the dynamic prim mesh rather than the bind-pose
        /// avatar overlay. Rebuilding the overlay for these objects re-tessellated and re-uploaded every
        /// body and garment in the linkset at their animation cadence.
        /// </summary>
        public static bool IsDynamicAttachment(WorldSceneObject worldObject)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            return WorldVolumeMeshBuilder.IsFlexible(worldObject)
                || ((worldObject.Geometry?.GltfAnimation is not null || worldObject.VolatileAttachment == true)
                    && IsRiggedMesh(worldObject) == false);
        }

        /// <summary>
        /// The attachment's placement relative to its avatar root, matching LLViewerJointAttachment: the
        /// joint-following local transform when the animation tick produced one, otherwise the simulator
        /// transform rebased into the avatar's space.
        /// </summary>
        public static Matrix4x4 ResolveAvatarLocalTransform(
            WorldSceneSnapshot scene,
            WorldSceneObject attachment,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId,
            Matrix4x4 rootMatrix)
        {
            ArgumentNullException.ThrowIfNull(scene);
            ArgumentNullException.ThrowIfNull(attachment);
            ArgumentNullException.ThrowIfNull(objectsByLocalId);

            if (scene.AvatarAttachmentLocalTransforms.TryGetValue(attachment.Id, out var localTransform) == true)
            {
                return localTransform;
            }

            Matrix4x4.Invert(rootMatrix, out var inverseRoot);
            if (scene.AvatarAttachmentTransforms.TryGetValue(attachment.Id, out var posedTransform) == true)
            {
                return posedTransform * inverseRoot;
            }

            var resolved = SecondLifeCoordinates.ResolveObjectTransform(attachment, objectsByLocalId);
            var scale = attachment.Scale;
            var reciprocal = new Vector3(
                MathF.Abs(scale.X) > 0.000001f ? 1f / scale.X : 1f,
                MathF.Abs(scale.Y) > 0.000001f ? 1f / scale.Y : 1f,
                MathF.Abs(scale.Z) > 0.000001f ? 1f / scale.Z : 1f);
            return Matrix4x4.CreateScale(reciprocal) * resolved * inverseRoot;
        }
    }
}
