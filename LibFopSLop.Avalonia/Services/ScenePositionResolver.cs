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
            if (byLocal.TryGetValue(avatar.ParentLocalId, out var seat) == false)
            {
                return null;
            }

            var (seatPosition, seatRotation) = ResolveWorldTransform(seat, byLocal, []);
            var localOffset = avatar.Position ?? Vector3.Zero;
            var localRotation = avatar.Rotation ?? Quaternion.Identity;
            return (
                seatPosition + Vector3.Transform(localOffset, seatRotation),
                Quaternion.Normalize(seatRotation * localRotation));
        }

        private static (Vector3 Position, Quaternion Rotation) ResolveWorldTransform(
            WorldObjectSnapshot snapshot,
            IReadOnlyDictionary<uint, WorldObjectSnapshot> byLocal,
            HashSet<uint> visited)
        {
            var position = snapshot.Position ?? Vector3.Zero;
            var rotation = snapshot.Rotation ?? Quaternion.Identity;
            if (snapshot.ParentLocalId == 0
                || visited.Add(snapshot.LocalId) == false
                || byLocal.TryGetValue(snapshot.ParentLocalId, out var parent) == false)
            {
                return (position, rotation);
            }

            var (parentPosition, parentRotation) = ResolveWorldTransform(parent, byLocal, visited);
            return (parentPosition + Vector3.Transform(position, parentRotation), Quaternion.Normalize(parentRotation * rotation));
        }
    }
}
