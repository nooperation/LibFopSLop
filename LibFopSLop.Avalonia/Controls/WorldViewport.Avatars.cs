using System.Diagnostics;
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

        internal readonly record struct ImpostorCardInfo(Guid AvatarId, int Bakes, double AgeMilliseconds);

        /// <summary>Bake age and count for every cached impostor card.</summary>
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
