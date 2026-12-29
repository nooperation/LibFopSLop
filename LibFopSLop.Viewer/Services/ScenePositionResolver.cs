using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Resolves scene entity positions that the simulator reports relative to a parent, most
    /// importantly seated avatars whose SceneEntity position is offset from the seat object.
    /// </summary>
    public static class ScenePositionResolver
    {
        public static Vector3? ResolveSeatedAvatarPosition(
            SceneEntity avatar,
            IEnumerable<WorldObjectSnapshot> observed)
        {
            return ResolveSeatedAvatarTransform(avatar, observed)?.Position;
        }

        public static (Vector3 Position, Quaternion Rotation)? ResolveSeatedAvatarTransform(
            SceneEntity avatar,
            IEnumerable<WorldObjectSnapshot> observed)
        {
            if (avatar.ParentLocalId == 0)
            {
                return avatar.Position is { } position
                    ? (position, avatar.Rotation ?? Quaternion.Identity)
                    : null;
            }

            var byLocal = observed
                .Where(snapshot => snapshot.LocalId != 0)
                .GroupBy(snapshot => snapshot.LocalId)
                .ToDictionary(group => group.Key, group => group.First());
            return ResolveSeatedAvatarTransform(avatar, localId => byLocal.GetValueOrDefault(localId));
        }

        /// <summary>
        /// Resolves a seated avatar through a keyed lookup instead of a full object list. The live viewer passes
        /// <see cref="ObjectsClient.TryGetObservedByLocalId"/> for the avatar's own region, so a 300 ms avatar
        /// flush no longer copies and groups every object, and neighbour-region local ids cannot collide.
        /// </summary>
        public static (Vector3 Position, Quaternion Rotation)? ResolveSeatedAvatarTransform(
            SceneEntity avatar,
            Func<uint, WorldObjectSnapshot?> lookup)
        {
            if (avatar.ParentLocalId == 0)
            {
                return avatar.Position is { } position
                    ? (position, avatar.Rotation ?? Quaternion.Identity)
                    : null;
            }

            if (lookup(avatar.ParentLocalId) is not { } seat)
            {
                return null;
            }

            var (seatPosition, seatRotation) = ResolveWorldTransform(seat, lookup);
            var localOffset = avatar.Position ?? Vector3.Zero;
            var localRotation = avatar.Rotation ?? Quaternion.Identity;
            return (
                seatPosition + Vector3.Transform(localOffset, seatRotation),
                Quaternion.Normalize(seatRotation * localRotation));
        }

        private static (Vector3 Position, Quaternion Rotation) ResolveWorldTransform(
            WorldObjectSnapshot snapshot,
            Func<uint, WorldObjectSnapshot?> lookup,
            int depth = 0)
        {
            var position = snapshot.Position ?? Vector3.Zero;
            var rotation = snapshot.Rotation ?? Quaternion.Identity;
            // Linksets are at most one level deep plus a seat/attachment parent; the bound stops malformed cycles.
            if (snapshot.ParentLocalId == 0
                || snapshot.ParentLocalId == snapshot.LocalId
                || depth >= MaximumLinkDepth
                || lookup(snapshot.ParentLocalId) is not { } parent)
            {
                return (position, rotation);
            }

            var (parentPosition, parentRotation) = ResolveWorldTransform(parent, lookup, depth + 1);
            return (parentPosition + Vector3.Transform(position, parentRotation), Quaternion.Normalize(parentRotation * rotation));
        }

        private const int MaximumLinkDepth = 32;
    }
}
