using System.Numerics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Resolves world (region-space) poses for observed prims. Root snapshots store region-space
    /// transforms while linked children store parent-relative ones, so editing a child part through
    /// SetPartTransformAsync needs this composition. Rotations follow the viewer's row-vector
    /// convention: a child's world rotation applies its local rotation first, then its parent's.
    /// Worn attachment roots store offsets from their attachment point; the caller supplies each
    /// point's posed world frame, and the root's parent pose is that frame instead of the avatar.
    /// </summary>
    internal sealed class ObjectWorldPoseResolver
    {
        private static readonly IReadOnlyDictionary<Guid, WorldRigidPose> s_noFrames = new Dictionary<Guid, WorldRigidPose>();
        private readonly IReadOnlyDictionary<Guid, WorldObjectSnapshot> _byId;
        private readonly Dictionary<(ulong RegionHandle, uint LocalId), WorldObjectSnapshot> _byLocalId;
        private readonly IReadOnlyDictionary<Guid, WorldRigidPose> _attachmentFrames;

        public ObjectWorldPoseResolver(
            IEnumerable<WorldObjectSnapshot> observed,
            IReadOnlyDictionary<Guid, WorldRigidPose>? attachmentFrames = null)
        {
            ArgumentNullException.ThrowIfNull(observed);
            _attachmentFrames = attachmentFrames ?? s_noFrames;
            var byId = new Dictionary<Guid, WorldObjectSnapshot>();
            var byLocalId = new Dictionary<(ulong, uint), WorldObjectSnapshot>();
            foreach (var snapshot in observed)
            {
                byId[snapshot.Id] = snapshot;
                if (snapshot.LocalId != 0)
                {
                    byLocalId[(snapshot.RegionHandle, snapshot.LocalId)] = snapshot;
                }
            }

            _byId = byId;
            _byLocalId = byLocalId;
        }

        public bool TryGetSnapshot(Guid id, out WorldObjectSnapshot snapshot)
        {
            return _byId.TryGetValue(id, out snapshot!);
        }

        /// <summary>True when the caller supplied an attachment-point frame for this worn root.</summary>
        public bool IsFramedAttachmentRoot(Guid id) => _attachmentFrames.ContainsKey(id);

        /// <summary>True when the prim is parented directly to an avatar (a worn attachment root).</summary>
        public bool IsParentedToAvatar(Guid id)
        {
            return _byId.TryGetValue(id, out var snapshot)
                && snapshot.ParentLocalId != 0
                && _byLocalId.TryGetValue((snapshot.RegionHandle, snapshot.ParentLocalId), out var parent)
                && parent.Pcode == 47;
        }

        /// <summary>Composes the prim's world position and rotation from its snapshot and parent chain.</summary>
        public bool TryGetWorldPose(Guid id, out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = Quaternion.Identity;
            if (_byId.TryGetValue(id, out var snapshot) == false
                || snapshot.Position is not { } localPosition
                || snapshot.Rotation is not { } localRotation)
            {
                return false;
            }

            var chain = new List<WorldObjectSnapshot>();
            var visited = new HashSet<uint>();
            var current = snapshot;
            while (true)
            {
                chain.Add(current);
                if (current.ParentLocalId == 0 || _attachmentFrames.ContainsKey(current.Id))
                {
                    break;
                }

                if (_byLocalId.TryGetValue((current.RegionHandle, current.ParentLocalId), out var parent) == false
                    || parent.LocalId == 0
                    || visited.Add(parent.LocalId) == false)
                {
                    return false;
                }

                current = parent;
            }

            var root = chain[^1];
            if (root.Position is not { } rootPosition || root.Rotation is not { } rootRotation)
            {
                return false;
            }

            position = rootPosition;
            rotation = Normalize(rootRotation);
            if (_attachmentFrames.TryGetValue(root.Id, out var frame))
            {
                position = frame.Position + Vector3.Transform(rootPosition, frame.Rotation);
                rotation = Normalize(Quaternion.Multiply(frame.Rotation, rotation));
            }

            for (var index = chain.Count - 2; index >= 0; index--)
            {
                if (chain[index].Position is not { } childPosition || chain[index].Rotation is not { } childRotation)
                {
                    return false;
                }

                position += Vector3.Transform(childPosition, rotation);
                // Multiply(parentWorld, childLocal) applies the child first, then the parent.
                rotation = Normalize(Quaternion.Multiply(rotation, childRotation));
            }

            return true;
        }

        /// <summary>World pose of the prim's parent, or false for an unparented root.</summary>
        public bool TryGetParentPose(Guid id, out Vector3 parentPosition, out Quaternion parentRotation)
        {
            parentPosition = default;
            parentRotation = Quaternion.Identity;
            if (_attachmentFrames.TryGetValue(id, out var frame))
            {
                parentPosition = frame.Position;
                parentRotation = Normalize(frame.Rotation);
                return true;
            }

            if (_byId.TryGetValue(id, out var snapshot) == false || snapshot.ParentLocalId == 0)
            {
                return false;
            }

            if (_byLocalId.TryGetValue((snapshot.RegionHandle, snapshot.ParentLocalId), out var parent) == false)
            {
                return false;
            }

            return TryGetWorldPose(parent.Id, out parentPosition, out parentRotation);
        }

        /// <summary>Converts a world position/rotation of a child into its linkset-local frame.</summary>
        public bool TryToParentLocal(
            Guid id,
            Vector3 worldPosition,
            Quaternion? worldRotation,
            out Vector3 localPosition,
            out Quaternion localRotation)
        {
            localPosition = default;
            localRotation = Quaternion.Identity;
            if (TryGetParentPose(id, out var parentPosition, out var parentRotation) == false)
            {
                return false;
            }

            var inverseParent = Quaternion.Inverse(parentRotation);
            localPosition = Vector3.Transform(worldPosition - parentPosition, inverseParent);
            if (worldRotation is { } rotation)
            {
                // world = local then parent; local = world then inverse(parent).
                localRotation = Normalize(Quaternion.Multiply(inverseParent, rotation));
            }

            return true;
        }

        /// <summary>Converts a local position/rotation of a child into the world frame.</summary>
        public bool TryToWorld(
            Guid id,
            Vector3 localPosition,
            Quaternion localRotation,
            out Vector3 worldPosition,
            out Quaternion worldRotation)
        {
            worldPosition = default;
            worldRotation = Quaternion.Identity;
            if (TryGetParentPose(id, out var parentPosition, out var parentRotation) == false)
            {
                return false;
            }

            worldPosition = parentPosition + Vector3.Transform(localPosition, parentRotation);
            worldRotation = Normalize(Quaternion.Multiply(parentRotation, localRotation));
            return true;
        }

        private static Quaternion Normalize(Quaternion rotation)
        {
            var lengthSquared = rotation.LengthSquared();
            return float.IsFinite(lengthSquared) && lengthSquared > 0.000001f
                ? Quaternion.Normalize(rotation)
                : Quaternion.Identity;
        }
    }
}
