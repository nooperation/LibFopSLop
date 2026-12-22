using System.Diagnostics;
using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    public sealed partial class WorldViewport
    {
        // Diagnostics used by GET /avatars. All of these run on the UI thread: the overlay, impostor
        // cards and GPU/vertex buffers are owned by the render thread.

        internal readonly record struct RemoteAvatarBatchInfo(Guid AvatarId, int Batches, int Indices);

        /// <summary>Per-avatar batch and index counts in the current remote overlay.</summary>
        internal IReadOnlyList<RemoteAvatarBatchInfo> DescribeRemoteAvatarBatches()
        {
            var mesh = _activeRemoteAvatarMesh;
            var layout = _remoteSkin.State.Layout;
            if (mesh is null || layout is null || layout.Roots.Count == 0)
            {
                return Array.Empty<RemoteAvatarBatchInfo>();
            }

            var counts = new Dictionary<Guid, (int Batches, int Indices)>();
            foreach (var id in layout.Roots)
            {
                if (id != Guid.Empty)
                {
                    counts[id] = (0, 0);
                }
            }

            foreach (var batch in mesh.Batches)
            {
                if (batch.SkinRoot < 0 || batch.SkinRoot >= layout.Roots.Count)
                {
                    continue;
                }

                var id = layout.Roots[batch.SkinRoot];
                if (id == Guid.Empty)
                {
                    continue;
                }

                var count = counts.TryGetValue(id, out var existing) ? existing : (Batches: 0, Indices: 0);
                counts[id] = (count.Batches + 1, count.Indices + batch.IndexCount);
            }

            var result = new RemoteAvatarBatchInfo[counts.Count];
            var index = 0;
            foreach (var (id, count) in counts)
            {
                result[index++] = new RemoteAvatarBatchInfo(id, count.Batches, count.Indices);
            }

            return result;
        }

        /// <summary>One avatar's root as published by the latest animation tick (before dead reckoning).</summary>
        internal readonly record struct AvatarFrameRootInfo(Guid AvatarId, Vector3 RenderPosition, bool Parented);

        /// <summary>The most recent published skin-frame root for every avatar, in render space.</summary>
        internal IReadOnlyList<AvatarFrameRootInfo> DescribeAvatarFrameRoots()
        {
            if (Scene?.CaptureAvatarSkinFrame() is not { Roots.Count: > 0 } frame)
            {
                return Array.Empty<AvatarFrameRootInfo>();
            }

            var result = new List<AvatarFrameRootInfo>(frame.Roots.Count);
            foreach (var (id, root) in frame.Roots)
            {
                if (id != Guid.Empty)
                {
                    result.Add(new AvatarFrameRootInfo(
                        id,
                        SecondLifeCoordinates.ToRenderPosition(root.Position),
                        root.Parented));
                }
            }

            return result;
        }

        /// <summary>One avatar's presented render-space root (includes hover, root motion and the self pose).</summary>
        internal readonly record struct AvatarRenderRootInfo(Guid AvatarId, Vector3 RenderPosition);

        /// <summary>
        /// The presented root position of every avatar in the remote and self skin layouts. Comparing
        /// this with the row's simulator position shows what the hover offset, dead reckoning, the
        /// seated hover suppression and the self presentation actually moved.
        /// </summary>
        internal IReadOnlyList<AvatarRenderRootInfo> DescribeAvatarRenderRoots()
        {
            var result = new List<AvatarRenderRootInfo>();
            var seen = new HashSet<Guid>();
            if (_remoteSkin.State.Layout is { Roots.Count: > 0 } layout)
            {
                for (var index = 0; index < layout.Roots.Count; index++)
                {
                    var id = layout.Roots[index];
                    if (id != Guid.Empty && seen.Add(id) == true)
                    {
                        result.Add(new AvatarRenderRootInfo(id, _remoteSkin.State.GetRootRenderPosition(index)));
                    }
                }
            }

            if (_selfSkin.State.Layout is { Roots.Count: > 0 } selfLayout)
            {
                for (var index = 0; index < selfLayout.Roots.Count; index++)
                {
                    var id = selfLayout.Roots[index];
                    if (id != Guid.Empty && seen.Add(id) == true)
                    {
                        result.Add(new AvatarRenderRootInfo(id, _selfSkin.State.GetRootRenderPosition(index)));
                    }
                }
            }

            return result;
        }

        /// <summary>Bake age and count for every cached impostor card.</summary>
        internal readonly record struct ImpostorCardInfo(Guid AvatarId, int Bakes, double AgeMilliseconds);

        /// <summary>
        /// Diagnostics: one card's baked window (centre above the root and half-size, in metres), the horizontal
        /// body offset it stands at, its depth planes (null when the card is flat) and the posed skeleton's
        /// vertical range with its margins; null without a card.
        /// </summary>
        internal object? DescribeImpostorCardWindow(Guid avatarId)
        {
            if (_impostorCards.TryGetValue(avatarId, out var card) == false)
            {
                return null;
            }

            return new
            {
                centerOffset = MathF.Round(card.CenterOffset, 3),
                halfExtent = MathF.Round(card.HalfExtent, 3),
                bodyOffset = new[] { MathF.Round(card.BodyOffset.X, 3), MathF.Round(card.BodyOffset.Y, 3), MathF.Round(card.BodyOffset.Z, 3) },
                depth = card.DepthFar > 0f ? new[] { MathF.Round(card.DepthNear, 3), MathF.Round(card.DepthFar, 3) } : null,
                forced = _impostorForced.Contains(avatarId),
                joints = _impostorBodyOffsets.TryGetValue(avatarId, out var body) ? new[] { MathF.Round(body.Low, 3), MathF.Round(body.High, 3) } : null,
            };
        }

        internal IReadOnlyList<ImpostorCardInfo> DescribeImpostorCards()
        {
            if (_impostorCards.Count == 0)
            {
                return Array.Empty<ImpostorCardInfo>();
            }

            var now = Stopwatch.GetTimestamp();
            var result = new ImpostorCardInfo[_impostorCards.Count];
            var index = 0;
            foreach (var (id, card) in _impostorCards)
            {
                result[index++] = new ImpostorCardInfo(
                    id,
                    card.BakeCount,
                    card.LastBakeTimestamp == 0
                        ? double.NaN
                        : Stopwatch.GetElapsedTime(card.LastBakeTimestamp, now).TotalMilliseconds);
            }

            return result;
        }

        /// <summary>The avatar id in the self overlay, or <see cref="Guid.Empty"/> when it is not built yet.</summary>
        internal Guid SelfOverlayAvatarId
        {
            get
            {
                if (_selfSkin.State.Layout is { } layout)
                {
                    foreach (var id in layout.Roots)
                    {
                        if (id != Guid.Empty)
                        {
                            return id;
                        }
                    }
                }

                return Guid.Empty;
            }
        }

        /// <summary>Vertices the dynamic prim mesh contributes for one avatars' proxy mannequin.</summary>
        internal int CountAvatarProxyVertices(Guid avatarId)
        {
            if (avatarId == Guid.Empty || _activeFlexibleMesh is not { } mesh)
            {
                return 0;
            }

            var count = 0;
            foreach (var vertex in mesh.Vertices)
            {
                if (vertex.ObjectId == avatarId)
                {
                    count++;
                }
            }

            return count;
        }
    }
}
