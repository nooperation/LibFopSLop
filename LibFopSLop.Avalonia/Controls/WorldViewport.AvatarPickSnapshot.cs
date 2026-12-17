using System.Diagnostics;
using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Lock-free avatar collision-volume picking for hover. The render thread advances the skin palettes under
    /// <c>AvatarSkinFrameLock</c> for ~3 ms a frame, and a UI-thread hover pick that takes the same lock waits for it
    /// (the hover "volumes" stage was mostly lock wait). While picks are happening, the render thread also copies each
    /// presented avatar's root and collision-volume matrices into a fixed buffer guarded by a sequence counter
    /// (odd while writing); the UI thread tests against that copy and retries or falls back to the locked path only if
    /// a frame overwrote it mid-test.
    /// </summary>
    public sealed partial class WorldViewport
    {
        // Picks within this window keep the snapshot refreshed every frame; otherwise the copy is skipped.
        private static readonly long AvatarPickSnapshotWindowTicks = Stopwatch.Frequency * 2;

        private Guid[] _avatarPickIds = new Guid[32];
        private Matrix4x4[] _avatarPickRoots = new Matrix4x4[32];
        private Matrix4x4[] _avatarPickVolumes = new Matrix4x4[32 * 32];
        private int _avatarPickCount;
        private int _avatarPickVolumesPerAvatar;
        private int _avatarPickSequence;
        private long _avatarPickWantedTimestamp;
        private long _avatarPickWindowStart;
        private long _avatarPickPublishedTimestamp;
        private long _avatarPickSnapshotHits;
        private long _avatarPickSnapshotFallbacks;

        /// <summary>
        /// Render thread, inside <c>AvatarSkinFrameLock</c> after the palettes advanced: copies what the volume picker
        /// needs when a pick asked for it recently.
        /// </summary>
        private void PublishAvatarPickSnapshot(WorldAvatarSkinFrame frame)
        {
            var wanted = Volatile.Read(ref _avatarPickWantedTimestamp);
            if (wanted == 0 || Stopwatch.GetTimestamp() - wanted > AvatarPickSnapshotWindowTicks)
            {
                return;
            }

            var volumeStart = LibFopSLop.Avalonia.Character.SecondLifeAvatarGeometryBuilder.Skeleton.CollisionVolumeStart;
            var poses = frame.Poses;
            Interlocked.Increment(ref _avatarPickSequence);
            var count = 0;
            var perAvatar = 0;
            Append(_selfSkin.State);
            Append(_remoteSkin.State);
            _avatarPickCount = count;
            _avatarPickVolumesPerAvatar = perAvatar;
            _avatarPickPublishedTimestamp = Stopwatch.GetTimestamp();
            Interlocked.Increment(ref _avatarPickSequence);

            void Append(WorldSkinPaletteState state)
            {
                if (state.Layout is not { } layout)
                {
                    return;
                }

                for (var index = 0; index < layout.Roots.Count; index++)
                {
                    var id = layout.Roots[index];
                    if (id == Guid.Empty
                        || poses.TryGetValue(id, out var pose) == false
                        || pose.WorldMatrices.Length <= volumeStart)
                    {
                        continue;
                    }

                    var volumes = pose.WorldMatrices.Length - volumeStart;
                    if (perAvatar == 0)
                    {
                        perAvatar = volumes;
                    }
                    else if (volumes != perAvatar)
                    {
                        // Every avatar shares the skeleton definition; a mismatch means a pose mid-rebuild.
                        continue;
                    }

                    if (count == _avatarPickIds.Length)
                    {
                        Array.Resize(ref _avatarPickIds, count * 2);
                        Array.Resize(ref _avatarPickRoots, count * 2);
                    }

                    if ((count + 1) * perAvatar > _avatarPickVolumes.Length)
                    {
                        Array.Resize(ref _avatarPickVolumes, Math.Max(_avatarPickVolumes.Length * 2, (count + 1) * perAvatar));
                    }

                    _avatarPickIds[count] = id;
                    _avatarPickRoots[count] = state.GetRootMatrix(index);
                    pose.WorldMatrices.AsSpan(volumeStart, volumes).CopyTo(_avatarPickVolumes.AsSpan(count * perAvatar, volumes));
                    count++;
                }
            }
        }

        /// <summary>
        /// UI thread: tests the published snapshot. Returns null when no consistent snapshot was available, in which
        /// case the caller uses the locked path (and the request keeps the next frames publishing).
        /// </summary>
        private bool? TryPickAvatarVolumesFromSnapshot(WorldRay ray, float maxDistance, Guid excludedId, out Guid avatarId, out float distance)
        {
            avatarId = Guid.Empty;
            distance = float.PositiveInfinity;
            var now = Stopwatch.GetTimestamp();
            var previousRequest = Interlocked.Exchange(ref _avatarPickWantedTimestamp, now);
            if (previousRequest == 0 || now - previousRequest > AvatarPickSnapshotWindowTicks)
            {
                // The snapshot was not being refreshed; it may be stale. Only snapshots published from now on count.
                Volatile.Write(ref _avatarPickWindowStart, now);
                Interlocked.Increment(ref _avatarPickSnapshotFallbacks);
                return null;
            }

            var windowStart = Volatile.Read(ref _avatarPickWindowStart);

            for (var attempt = 0; attempt < 3; attempt++)
            {
                var before = Volatile.Read(ref _avatarPickSequence);
                if ((before & 1) != 0)
                {
                    Thread.SpinWait(32);
                    continue;
                }

                var ids = _avatarPickIds;
                var roots = _avatarPickRoots;
                var volumes = _avatarPickVolumes;
                var count = Math.Min(_avatarPickCount, Math.Min(ids.Length, roots.Length));
                var perAvatar = _avatarPickVolumesPerAvatar;
                if (_avatarPickPublishedTimestamp < windowStart)
                {
                    // No frame has published since picking resumed (an idle viewport): use the locked path.
                    break;
                }

                var limit = maxDistance;
                var hitId = Guid.Empty;
                for (var index = 0; index < count; index++)
                {
                    if (ids[index] == excludedId || (index + 1) * perAvatar > volumes.Length)
                    {
                        continue;
                    }

                    if (WorldAvatarVolumePicker.TryIntersect(
                        volumes.AsSpan(index * perAvatar, perAvatar),
                        0,
                        roots[index],
                        ray,
                        limit,
                        out var hitDistance))
                    {
                        limit = hitDistance;
                        hitId = ids[index];
                    }
                }

                Interlocked.MemoryBarrier();
                if (Volatile.Read(ref _avatarPickSequence) != before)
                {
                    continue;
                }

                Interlocked.Increment(ref _avatarPickSnapshotHits);
                avatarId = hitId;
                distance = limit;
                return hitId != Guid.Empty;
            }

            Interlocked.Increment(ref _avatarPickSnapshotFallbacks);
            return null;
        }
    }
}
