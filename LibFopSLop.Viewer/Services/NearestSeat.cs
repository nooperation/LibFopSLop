using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Finds something to sit on (find_nearby_seat, llviewermenu.cpp): an object that is sat on with a click, or whose menu has
    /// its own word for it. A seat somebody is on comes last, the user's own too, so that asking again moves on to the next one.
    /// </summary>
    public static class NearestSeat
    {
        /// <summary>The official viewer looks two heights of the avatar far; furniture in a room is often further away.</summary>
        public const float Range = 10;

        private const byte VolumeCode = 9;

        public sealed record Seat(Guid Id, string Name, float Distance, bool IsTaken);

        /// <param name="taken">The roots of the objects somebody sits on.</param>
        public static Seat? Find(IReadOnlyList<WorldObjectSnapshot> observed, IReadOnlySet<Guid> taken, ulong region, Vector3 self)
        {
            var objects = new Dictionary<uint, WorldObjectSnapshot>();
            foreach (var snapshot in observed)
            {
                if (snapshot.RegionHandle == region)
                {
                    objects[snapshot.LocalId] = snapshot;
                }
            }

            Seat? best = null;
            foreach (var snapshot in objects.Values)
            {
                if (snapshot.Pcode != VolumeCode
                    || (snapshot.ClickAction != ObjectClickAction.Sit && string.IsNullOrWhiteSpace(snapshot.Properties?.SitName))
                    || FindRoot(objects, snapshot) is not { ParentLocalId: 0, Position: { } position } root)
                {
                    continue;
                }

                // A part has its place relative to the root, turned with it
                if (root != snapshot && snapshot.ParentLocalId == root.LocalId && snapshot.Position is { } offset)
                {
                    position += Vector3.Transform(offset, root.Rotation ?? Quaternion.Identity);
                }

                var distance = Vector3.Distance(self, position);
                var isTaken = taken.Contains(root.Id);
                if (distance <= Range && (best is null || (isTaken, distance).CompareTo((best.IsTaken, best.Distance)) < 0))
                {
                    var name = snapshot.Properties?.Name ?? root.Properties?.Name;
                    best = new Seat(snapshot.Id, string.IsNullOrWhiteSpace(name) ? "the nearest seat" : name, distance, isTaken);
                }
            }

            return best;
        }

        /// <summary>The root of a linkset; for worn things that is a part whose parent, the wearer, is not among the objects.</summary>
        private static WorldObjectSnapshot FindRoot(Dictionary<uint, WorldObjectSnapshot> objects, WorldObjectSnapshot part)
        {
            var root = part;
            for (var depth = 0; depth < 4 && root.ParentLocalId != 0 && objects.TryGetValue(root.ParentLocalId, out var parent); depth++)
            {
                root = parent;
            }

            return root;
        }
    }
}
