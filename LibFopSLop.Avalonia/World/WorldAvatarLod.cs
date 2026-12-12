using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>How a remote avatar is drawn for the current camera.</summary>
    public enum WorldAvatarLodTier
    {
        Full,
        Proxy,
    }

    /// <summary>
    /// One camera's avatar LOD split: the nearest peers drawn as full skinned overlays and the rest as
    /// low-poly proxy mannequins. The sets are disjoint and never contain the self avatar or peers beyond the
    /// draw-distance margin.
    /// </summary>
    public sealed record WorldAvatarLodSelection(
        IReadOnlySet<Guid> FullAvatars,
        IReadOnlySet<Guid> ProxyAvatars)
    {
        public bool IsFull(Guid avatarId) => FullAvatars.Contains(avatarId);

        public bool IsProxy(Guid avatarId) => ProxyAvatars.Contains(avatarId);
    }

    /// <summary>
    /// The single remote-avatar selection used by the overlay builder, the proxy builder and (as impostors land)
    /// the renderer. It mirrors RenderAvatarMaxNonImpostors: the nearest N remote avatars in range keep full
    /// bodies; everyone else in range gets a cheap stand-in. Keeping this in one tested place stops the three
    /// callers from drifting apart.
    /// </summary>
    public static class WorldAvatarLodSelector
    {
        /// <summary>Matches the builders' build range: draw distance plus a margin for cells near the edge.</summary>
        public const float DrawDistanceMargin = 32f;

        public static WorldAvatarLodSelection Select(
            WorldSceneSnapshot scene,
            Vector3 cameraPosition,
            float drawDistance,
            Guid selfAvatarId,
            int maximumFullRemoteAvatars,
            IReadOnlyDictionary<uint, WorldSceneObject>? objectsByLocalId = null,
            IReadOnlySet<Guid>? hiddenAvatars = null)
        {
            ArgumentNullException.ThrowIfNull(scene);
            var index = objectsByLocalId ?? WorldSnapshotIndex.ObjectsByLocalId(scene);
            var maximumDistance = drawDistance + DrawDistanceMargin;
            var maximumDistanceSquared = maximumDistance * maximumDistance;
            var remoteAvatars = new List<(Guid Id, float DistanceSquared)>();
            foreach (var avatar in scene.Objects)
            {
                if (avatar.Shape != WorldPrimitiveShape.Avatar || avatar.Id == selfAvatarId)
                {
                    continue;
                }

                if (hiddenAvatars is not null && hiddenAvatars.Contains(avatar.Id))
                {
                    continue;
                }

                var position = WorldAvatarRoot.FromObject(avatar, index).Position;
                var distanceSquared = HorizontalDistanceSquared(cameraPosition, position);
                if (distanceSquared > 0.0001f && distanceSquared <= maximumDistanceSquared)
                {
                    remoteAvatars.Add((avatar.Id, distanceSquared));
                }
            }

            remoteAvatars.Sort((left, right) => left.DistanceSquared.CompareTo(right.DistanceSquared));
            var fullCount = Math.Clamp(maximumFullRemoteAvatars, 0, remoteAvatars.Count);
            var full = new HashSet<Guid>(fullCount);
            var proxy = new HashSet<Guid>(Math.Max(0, remoteAvatars.Count - fullCount));
            for (var index2 = 0; index2 < remoteAvatars.Count; index2++)
            {
                if (index2 < fullCount)
                {
                    full.Add(remoteAvatars[index2].Id);
                }
                else
                {
                    proxy.Add(remoteAvatars[index2].Id);
                }
            }

            return new WorldAvatarLodSelection(full, proxy);
        }

        private static float HorizontalDistanceSquared(Vector3 left, Vector3 right)
        {
            var x = left.X - right.X;
            var y = left.Y - right.Y;
            return (x * x) + (y * y);
        }
    }
}
