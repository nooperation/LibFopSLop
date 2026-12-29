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

        /// <summary>
        /// The official LOD for a rigged volume worn by a regular avatar (LLVOVolume::calcLOD with the
        /// RIGGED branch, computeLODDetail and LLVolumeLODGroup::getDetailFromTan). Distance is the
        /// camera-to-avatar distance and <paramref name="avatarExtentDiagonal"/> the length of the avatar's
        /// animated extents diagonal (the official keeps the full diagonal, "2x off", as the radius), so every
        /// rigged part of one avatar resolves to the same detail. <paramref name="lodFactor"/> is
        /// RenderVolumeLODFactor; the default-FOV term is 1 because the default FOV is used.
        /// </summary>
        public static int SelectRiggedAttachmentLod(float distance, float avatarExtentDiagonal, float lodFactor)
        {
            if (distance <= 0f || avatarExtentDiagonal <= 0f || lodFactor <= 0f)
            {
                return 3;
            }

            // LLVOVolume::sDistanceFactor (llviewercontrol.cpp) and the close-range ramp.
            distance *= 1f - (lodFactor * 0.1f);
            var rampDistance = lodFactor * 2f;
            if (distance < rampDistance)
            {
                distance /= rampDistance;
                distance *= distance;
                distance *= rampDistance;
            }

            distance *= MathF.PI / 3f;
            distance = RoundTo(distance, 0.01f);
            var radius = RoundTo(avatarExtentDiagonal, 0.01f);
            if (distance <= 0f)
            {
                return 3;
            }

            var tanAngle = RoundTo(lodFactor * radius / distance, 0.01f);
            for (var detail = 0; detail < RiggedDetailThresholds.Length; detail++)
            {
                if (tanAngle <= RiggedDetailThresholds[detail])
                {
                    return detail;
                }
            }

            return 3;
        }

        /// <summary>Distance band (10%, like the world-mesh selector) a rigged LOD switch must clear.</summary>
        internal const float RiggedLodHysteresis = 0.1f;

        /// <summary>
        /// <see cref="SelectRiggedAttachmentLod(float, float, float)"/> with a 10% distance band around the
        /// avatar's current LOD. Upstream switches a rigged volume's LOD in memory (all LODs are resident), but
        /// here a switch fetches the other LOD and rebuilds and re-uploads the owner's whole overlay fragment, so
        /// an avatar idling on a threshold must not flip back and forth. A deliberate divergence.
        /// </summary>
        public static int SelectRiggedAttachmentLod(float distance, float avatarExtentDiagonal, float lodFactor, int currentLod)
        {
            var candidate = SelectRiggedAttachmentLod(distance, avatarExtentDiagonal, lodFactor);
            if (currentLod is < 0 or > 3 || candidate == currentLod)
            {
                return candidate;
            }

            // Falling detail (farther): still lower 10% closer. Rising (nearer): still higher 10% farther.
            var confirmed = candidate < currentLod
                ? SelectRiggedAttachmentLod(distance * (1f - RiggedLodHysteresis), avatarExtentDiagonal, lodFactor) < currentLod
                : SelectRiggedAttachmentLod(distance * (1f + RiggedLodHysteresis), avatarExtentDiagonal, lodFactor) > currentLod;
            return confirmed ? candidate : currentLod;
        }

        /// <summary>
        /// An avatar's animated-extents diagonal estimated from its height (the official grows the box from
        /// the posed joints and worn geometry): a standing body about 0.6 m deep and 0.9 m wide.
        /// </summary>
        public static float EstimateAvatarExtentDiagonal(float height)
        {
            var bodyHeight = height > 0.1f && float.IsFinite(height) ? height : DefaultAvatarHeight;
            return MathF.Sqrt((0.6f * 0.6f) + (0.9f * 0.9f) + (bodyHeight * bodyHeight));
        }

        /// <summary>The local avatar's worn meshes stay at the highest LOD while the camera is this close (metres).</summary>
        internal const float SelfFullDetailDistance = 24f;

        /// <summary>
        /// The one LOD every worn mesh of an avatar uses: the rigged selection with its band, and for the
        /// local avatar the highest LOD while the camera is within <see cref="SelfFullDetailDistance"/>.
        /// </summary>
        public static int SelectWornMeshLod(float distance, float avatarExtentDiagonal, float lodFactor, int currentLod, bool self)
        {
            return self == true && distance <= SelfFullDetailDistance
                ? 3
                : SelectRiggedAttachmentLod(distance, avatarExtentDiagonal, lodFactor, currentLod);
        }

        /// <summary>The default avatar's standing height in metres.</summary>
        public const float DefaultAvatarHeight = 1.9f;

        // LLVolumeLODGroup::mDetailThresholds: BASE_THRESHOLD 0.03 then 2x and 8x; the 100x level is the
        // "else" (getDetailFromTan returns NUM_LODS - 1 past the third threshold).
        private static readonly float[] RiggedDetailThresholds = [0.03f, 0.06f, 0.24f];

        /// <summary>ll_round(value, nearest): rounds to the nearest multiple.</summary>
        private static float RoundTo(float value, float nearest)
        {
            return MathF.Floor((value / nearest) + 0.5f) * nearest;
        }

        private static float HorizontalDistanceSquared(Vector3 left, Vector3 right)
        {
            var x = left.X - right.X;
            var y = left.Y - right.Y;
            return (x * x) + (y * y);
        }
    }
}
