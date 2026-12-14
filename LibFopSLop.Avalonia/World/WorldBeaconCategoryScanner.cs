using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Builds the official Beacons floater categories as debug beacons. The viewer walks visible
    /// drawables each frame (pipeline.cpp:renderScriptedBeacons/renderPhysicalBeacons/
    /// renderMOAPBeacons/renderParticleBeacons and the audio-source beacon loop); this scanner does
    /// the equivalent over the observed object set, once per world tick.
    /// </summary>
    public static class WorldBeaconCategoryScanner
    {
        public const int MaximumBeacons = 1024;

        public static IReadOnlyList<WorldDebugBeacon> Scan(
            IReadOnlyList<WorldObjectSnapshot> observed,
            WorldBeaconOptions options)
        {
            if (options.Enabled == false || options.AnyCategory == false)
            {
                return [];
            }

            var byLocalId = new Dictionary<uint, WorldObjectSnapshot>(observed.Count);
            foreach (var snapshot in observed)
            {
                byLocalId[snapshot.LocalId] = snapshot;
            }

            var beacons = new List<WorldDebugBeacon>();
            var width = options.WidthPixels;
            var scriptedTouch = options.ScriptedTouch;
            var scripted = options.Scripted;
            foreach (var snapshot in observed)
            {
                if (beacons.Count >= MaximumBeacons)
                {
                    break;
                }

                if (snapshot.Pcode == 47 || snapshot.AttachmentState is > 0)
                {
                    continue;
                }

                if (ResolveRegionPosition(snapshot, byLocalId) is not { } position)
                {
                    continue;
                }

                var flags = snapshot.Flags;
                var root = snapshot.ParentLocalId == 0;
                if (options.Physical && flags.HasFlag(ObjectFlags.Physics))
                {
                    Add(beacons, snapshot.Id, position, new Vector4(0f, 1f, 0f, 0.5f), width);
                }

                if (scriptedTouch)
                {
                    if (root && flags.HasFlag(ObjectFlags.Scripted) && flags.HasFlag(ObjectFlags.HandlesTouch))
                    {
                        Add(beacons, snapshot.Id, position, new Vector4(1f, 0f, 0f, 0.5f), width);
                    }
                }
                else if (scripted
                    && root
                    && flags.HasFlag(ObjectFlags.Scripted))
                {
                    Add(beacons, snapshot.Id, position, new Vector4(1f, 0f, 0f, 0.5f), width);
                }

                if (options.Media && string.IsNullOrEmpty(snapshot.MediaUrl) == false)
                {
                    Add(beacons, snapshot.Id, position, new Vector4(1f, 1f, 1f, 0.5f), width);
                }

                if (options.Particles && snapshot.ParticleSystem is not null)
                {
                    Add(beacons, snapshot.Id, position, new Vector4(0.5f, 0.5f, 1f, 0.5f), width);
                }

                if (options.Sound && snapshot.AttachedSoundId != Guid.Empty)
                {
                    Add(beacons, snapshot.Id, position, new Vector4(1f, 1f, 0f, 0.5f), width);
                }
            }

            return beacons;
        }

        /// <summary>
        /// Resolves a region-local position. Linkset children compose their parents' positions and
        /// rotations (linksets do not inherit scale); worn attachments and avatar children return
        /// null because their update positions are avatar-local.
        /// </summary>
        public static Vector3? ResolveRegionPosition(
            WorldObjectSnapshot snapshot,
            IReadOnlyDictionary<uint, WorldObjectSnapshot> byLocalId)
        {
            if (snapshot.Position is not { } localPosition)
            {
                return null;
            }

            if (snapshot.ParentLocalId == 0)
            {
                return localPosition;
            }

            var chain = new List<WorldObjectSnapshot>();
            var current = snapshot;
            for (var depth = 0; depth < 16; depth++)
            {
                if (byLocalId.TryGetValue(current.ParentLocalId, out var parent) == false
                    || parent.Pcode == 47
                    || parent.AttachmentState is > 0)
                {
                    return null;
                }

                chain.Add(current);
                if (parent.ParentLocalId == 0)
                {
                    if (parent.Position is not { } rootPosition)
                    {
                        return null;
                    }

                    var position = rootPosition;
                    var rotation = parent.Rotation ?? Quaternion.Identity;
                    for (var index = chain.Count - 1; index >= 0; index--)
                    {
                        var child = chain[index];
                        if (child.Position is not { } childPosition)
                        {
                            return null;
                        }

                        position += Vector3.Transform(childPosition, rotation);
                        if (child.Rotation is { } childRotation)
                        {
                            rotation = Quaternion.Normalize(Quaternion.Multiply(rotation, childRotation));
                        }
                    }

                    return position;
                }

                current = parent;
            }

            return null;
        }

        private static void Add(
            List<WorldDebugBeacon> beacons,
            Guid objectId,
            Vector3 position,
            Vector4 color,
            float widthPixels)
        {
            beacons.Add(new WorldDebugBeacon
            {
                ObjectId = objectId,
                Position = position,
                Color = color,
                TextColor = new Vector4(1f, 1f, 1f, 0.5f),
                WidthPixels = widthPixels,
            });
        }
    }
}
