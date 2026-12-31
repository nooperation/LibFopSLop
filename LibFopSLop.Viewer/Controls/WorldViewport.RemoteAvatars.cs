using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Remote-avatar overlay GPU arena. The remote overlay is still built as one merged mesh, but its vertex and
    /// index buffers are managed as an arena of per-avatar ranges: an avatar whose cached bind-pose fragment did
    /// not change keeps its resident ranges, and only changed avatars are written (glBufferSubData) into freshly
    /// allocated ranges. Ranges an upload replaces are freed a few frames later, so a write never targets storage
    /// a frame still in flight reads. Draw batches keep one VAO and get absolute arena index starts through
    /// <see cref="WorldDrawBatch.GpuStartIndex"/> (indices are rebased on upload: GLES 3.0 has no base-vertex
    /// draws), while <see cref="WorldDrawBatch.StartIndex"/> keeps indexing the CPU mesh for picking and bounds.
    /// Draw order, alpha sorting and palette binding are those of the merged mesh, unchanged.
    ///
    /// When most of the overlay changed (or nothing survives, or free space runs out) the arena is repacked:
    /// both buffers are re-specified with 1.5x slack and the whole mesh is written at its own offsets, which costs
    /// the same as the old single-buffer upload. Meshes without segment data, unskinned meshes or a disabled
    /// arena use that old path directly. Per-avatar buffers were rejected: one VAO per avatar costs ~30–40 µs per
    /// switch on ANGLE in every pass (opaque, transparent, shadow cascades, water mask) every frame, against a
    /// one-off upload saving.
    /// </summary>
    public partial class WorldViewport
    {
        /// <summary>Minimum arena reservation: 64K skinned vertices (3.75 MB) and 256K indices (1 MB).</summary>
        private const long RemoteArenaMinimumVertices = 64L << 10;
        private const long RemoteArenaMinimumIndices = 256L << 10;

        /// <summary>Beyond these the overlay uses the exact-size whole-buffer path.</summary>
        private const long RemoteArenaMaximumVertices = 8L << 20;
        private const long RemoteArenaMaximumIndices = 32L << 20;

        private static readonly LargePackBuffer s_remotePackBuffer = new();

        /// <summary>
        /// One retained upload array for packed meshes too large for the shared pool. A rent takes the
        /// retained array when it is big enough (and not more than twice the need, so one huge crowd does
        /// not pin its buffer forever); a miss allocates with 1/8 headroom so a growing crowd keeps fitting.
        /// </summary>
        internal sealed class LargePackBuffer
        {
            private byte[]? _retained;
            private long _rents;
            private long _reuses;

            public long Rents => Interlocked.Read(ref _rents);

            public long Reuses => Interlocked.Read(ref _reuses);

            public long RetainedBytes => Volatile.Read(ref _retained)?.LongLength ?? 0;

            public byte[] Rent(int byteCount)
            {
                Interlocked.Increment(ref _rents);
                var retained = Interlocked.Exchange(ref _retained, null);
                if (retained is not null && retained.Length >= byteCount && retained.Length / 2 <= byteCount)
                {
                    Interlocked.Increment(ref _reuses);
                    return retained;
                }

                var capacity = (int)Math.Min(Array.MaxLength, byteCount + ((long)byteCount / 8));
                return GC.AllocateUninitializedArray<byte>(capacity);
            }

            public void Return(byte[] buffer)
            {
                Volatile.Write(ref _retained, buffer);
            }

            /// <summary>Drops the retained array (memory pressure).</summary>
            public long Trim()
            {
                return Interlocked.Exchange(ref _retained, null)?.LongLength ?? 0;
            }
        }

        private readonly WorldAvatarArenaResidency _remoteArena = new();
        private readonly RemoteAvatarArenaStats _remoteArenaStats = new();
        private bool _remoteArenaEnabled = true;

        /// <summary>
        /// Repack instead of writing per avatar once more than this share of the vertices changed. 0 means any
        /// changed vertex repacks (a rebuild that changed nothing still writes nothing); 1 never repacks by share.
        /// Default 0.5 (AR8, 2026-12-21): with the arena on STATIC_DRAW (AR2a) incremental writes no longer stall.
        /// Live Ahern, draw distance 256, two alternating 40 s rounds: repack-every-change uploaded ~7.5 GB per
        /// 40 s at 19-22 ms per upload (26-29 ms of render thread per second); 0.5 uploaded 0.46-0.69 GB at
        /// 3.0-3.6 ms per upload (4.5-4.7 ms per second). The earlier default of 0 was measured while the buffers
        /// were DYNAMIC_DRAW (one incremental write 15.2 ms against a 3.8 ms orphaning repack). Above 0.5 the
        /// changed avatars rarely fit the 1.5x slack anyway, so a repack follows either way.
        /// </summary>
        private double _remoteArenaRepackFraction = 0.5;

        /// <summary>
        /// Repacks copy resident avatars GPU-side into a fresh buffer instead of re-sending every byte
        /// (<see cref="TryRepackRemoteVerticesOnGpu"/>). Off by default: measured live on ANGLE/D3D11 (Ahern, Iris Xe,
        /// 2026-12-16) a GPU-copy repack of 6–7 MB took 9–17 ms (max 77 ms) while a CPU repack of 7–9 MB took
        /// 1.5–2 ms; ANGLE synchronises on a copy whose source buffer frames still read. Kept for native GLES drivers
        /// (mobile) through the remoteAvatarArena diagnostics action (<c>gpuCopy:true</c>). Not re-measured on
        /// STATIC_DRAW: with incremental uploads the remaining repacks are mostly <c>nothingReused</c> (every avatar
        /// changed), where there is nothing to copy.
        /// </summary>
        private bool _remoteArenaGpuCopy;

        /// <summary>
        /// AR9: a rebuilt avatar whose packed bytes and batch triangles equal its resident segment keeps that segment
        /// instead of re-uploading it. <c>LIBFOPSLOP_REMOTE_CONTENT_REUSE=0</c> or the remoteAvatarArena action
        /// (<c>contentReuse</c>) turns it off for A/B.
        /// </summary>
        private bool _remoteArenaContentReuse = Environment.GetEnvironmentVariable("LIBFOPSLOP_REMOTE_CONTENT_REUSE") != "0";

        private sealed class RemoteAvatarArenaStats
        {
            public long IncrementalUploads;
            public long Repacks;
            public long LegacyUploads;
            public long InvalidPlans;
            public string? LastInvalidReason;
            public long AvatarsUploadedTotal;
            public long AvatarsReusedTotal;
            public long BytesUploadedTotal;
            public string LastMode = "none";
            public int LastAvatarsUploaded;
            public int LastAvatarsReused;
            public int LastSegments;
            public long LastVertexBytes;
            public long LastIndexBytes;
            public double LastMilliseconds;
            public double IncrementalTotalMilliseconds;
            public double IncrementalMaxMilliseconds;
            public double RepackTotalMilliseconds;
            public double RepackMaxMilliseconds;
            public double LegacyTotalMilliseconds;
            public double LegacyMaxMilliseconds;
            public long PackSkippedVerticesTotal;
            public long LatePackedVerticesTotal;
            public long LastPackSkippedVertices;
            public long LastLatePackedVertices;
            public long BlockCopiedVerticesTotal;
            public long LastBlockCopiedVertices;
            public long GpuRepacks;
            public long GpuCopiedBytesTotal;
            public long LastGpuCopiedBytes;

            /// <summary>Repacks per <see cref="ArenaPlaceFailure"/> cause (index = enum value).</summary>
            public readonly long[] RepackCauses = new long[6];
            public long KeyMissesTotal;
            public long CountMismatchesTotal;
            public long MaterialMismatchesTotal;
            public long ContentReusesTotal;
            public long ComparedVerticesTotal;
            public long EqualVerticesTotal;

            /// <summary>Per avatar: segments uploaded, and how many of those had no content key (rebuilt every build).</summary>
            public readonly Dictionary<Guid, (long Uploads, long Uncached, long Bytes)> UploadsByAvatar = new();
        }

        /// <summary>
        /// What a remote build needs to skip packing resident avatars: the residency snapshot published by the
        /// last commit and the repack threshold the uploader will apply.
        /// </summary>
        internal sealed record RemoteAvatarPackingHint(IReadOnlyDictionary<object, int> Resident, double RepackFraction)
        {
            /// <summary>Per avatar: the resident key and the bytes it was written from (AR9 content reuse).</summary>
            public IReadOnlyDictionary<Guid, WorldAvatarArenaResidency.ResidentAvatar>? ResidentByAvatar { get; init; }
        }

        /// <summary>
        /// Segments of a prepared remote overlay whose vertex bytes the build worker left unpacked (uninitialized)
        /// because the same content was resident in the arena. Every upload path packs a skipped segment before
        /// it writes it, so the prediction can only cost render-thread packing, never wrong vertices.
        /// </summary>
        internal sealed class RemoteAvatarDeferredPacking(
            bool[] skipped,
            long skippedVertices,
            long copiedVertices,
            byte[]?[] sources,
            long[] residualOffsets)
        {
            public bool[] Skipped { get; } = skipped;

            public long SkippedVertices { get; } = skippedVertices;

            /// <summary>Vertices uploaded straight from cached fragments' packed bytes (no pack, no staging copy).</summary>
            public long CopiedVertices { get; } = copiedVertices;

            /// <summary>
            /// Per segment: the cached fragment's packed bytes the uploader writes from directly, or null when the
            /// segment's bytes are in <see cref="PreparedMesh.VertexData"/> at <see cref="ResidualOffsets"/>.
            /// </summary>
            public byte[]?[] Sources { get; } = sources;

            /// <summary>Per segment: byte offset of a residual segment in <see cref="PreparedMesh.VertexData"/>.</summary>
            public long[] ResidualOffsets { get; } = residualOffsets;

            /// <summary>
            /// True when any segment is uploaded from its fragment: <see cref="PreparedMesh.VertexData"/> then holds
            /// only the residual segments, not the whole mesh, and must be written segment by segment.
            /// </summary>
            public bool HasDirectSources { get; } = sources.Any(source => source is not null);

            /// <summary>
            /// Per segment: the resident key whose packed bytes equal this segment's although its own key is new
            /// (the avatar's fragment was rebuilt without changing its vertices), or null. Null array: none.
            /// </summary>
            public object?[]? EqualResidentKeys { get; init; }

            /// <summary>Per mesh batch: relative index hash for segments that are not resident by key (0 = none).</summary>
            public ulong[]? BatchHashes { get; init; }

            /// <summary>Vertices whose bytes the worker compared against a resident avatar, and how many matched.</summary>
            public long ComparedVertices { get; init; }

            public long EqualVertices { get; init; }
        }

        /// <summary>Captures the packing hint on the thread that queues the build; null packs everything.</summary>
        private RemoteAvatarPackingHint? CaptureRemoteAvatarPackingHint()
        {
            if (_remoteArenaEnabled == false || _remoteArena.ResidentVertexCounts is not { Count: > 0 } resident)
            {
                return null;
            }

            return new RemoteAvatarPackingHint(resident, _remoteArenaRepackFraction)
            {
                ResidentByAvatar = _remoteArenaContentReuse ? _remoteArena.ResidentByAvatar : null,
            };
        }

        private long _wornAnimeshSignatureRevision = -1;
        private IReadOnlyDictionary<Guid, Matrix4x4[]>? _wornAnimeshSignaturePalettes;
        private long _wornAnimeshSignature;

        /// <summary>
        /// Signature of the animesh palette keys that are worn. The avatar overlays leave a worn animesh to the
        /// dynamic mesh, so only this set changes them; free-standing animesh starting or stopping (most of the
        /// animesh revision churn, ~20 per 15 s at London City) no longer rebuilds and repacks the remote crowd.
        /// Recomputed only when the palette revision moves (a few dozen keys, each a short parent walk); an
        /// attach or detach bumps the avatar geometry version, which rebuilds the overlays on its own.
        /// </summary>
        private long WornAnimeshSignature(WorldScene? scene, IReadOnlyDictionary<Guid, Matrix4x4[]>? palettes)
        {
            var revision = AnimeshPaletteRevision;
            if (revision == _wornAnimeshSignatureRevision && ReferenceEquals(palettes, _wornAnimeshSignaturePalettes))
            {
                return _wornAnimeshSignature;
            }

            var signature = 0L;
            var count = 0;
            if (scene is not null && palettes is { Count: > 0 })
            {
                foreach (var id in palettes.Keys)
                {
                    if (IsWornObject(scene, id) == true)
                    {
                        signature ^= id.GetHashCode();
                        count++;
                    }
                }
            }

            _wornAnimeshSignatureRevision = revision;
            _wornAnimeshSignaturePalettes = palettes;
            _wornAnimeshSignature = (signature << 16) ^ count;
            return _wornAnimeshSignature;
        }

        private static bool IsWornObject(WorldScene scene, Guid id)
        {
            if (scene.TryGetObject(id, out var current) == false || current is null)
            {
                return false;
            }

            for (var depth = 0; depth < 64 && current.ParentLocalId != 0; depth++)
            {
                if (scene.TryGetObjectByLocalId(current.ParentLocalId, out var parent) == false || parent is null)
                {
                    return false;
                }

                if (parent.Shape == WorldPrimitiveShape.Avatar)
                {
                    return true;
                }

                current = parent;
            }

            return false;
        }

        /// <summary>
        /// <see cref="PrepareMesh"/> for the remote overlay, on the build worker. Each avatar slice whose content
        /// key is a cached fragment is block-copied from that fragment's packed bytes (packed once per fragment,
        /// <see cref="WorldAvatarOverlayBuilder.AvatarFragment.GetPackedSkinnedVertices"/>) instead of packed
        /// vertex by vertex; this helps every upload mode, repacks included. In addition, when the hint predicts
        /// an incremental upload (only possible with a non-zero repack fraction or an unchanged overlay), slices
        /// already resident in the arena are left unwritten; every upload path packs such a slice before it is
        /// written. CPU vertices, indices and batches are untouched, so picking, bounds, impostor bakes and
        /// shadows are unaffected.
        /// </summary>
        internal static PreparedMesh PrepareRemoteAvatarMesh(WorldMesh mesh, RemoteAvatarPackingHint? hint)
        {
            if (mesh.VertexParts is { } parts)
            {
                // A parted overlay has no merged arrays: PrepareMesh cannot pack it, so it always packs here.
                if (SkinnedVertexStride != WorldSkinnedVertexPacking.Stride
                    || SkinWeightByteOffset != WorldSkinnedVertexPacking.SkinWeightByteOffset)
                {
                    throw new InvalidOperationException("The skinned vertex layout does not match the parted overlay packer.");
                }

                if (mesh.AvatarSegments is not { } partedSegments || SegmentsTile(partedSegments, parts.VertexCount) == false)
                {
                    partedSegments = [new WorldAvatarMeshSegment(Guid.Empty, 0, 0, parts.VertexCount, null)];
                    hint = null;
                }

                return PackRemoteAvatarSegments(mesh, partedSegments, parts.VertexCount, hint);
            }

            if (SkinnedVertexStride != WorldSkinnedVertexPacking.Stride
                || SkinWeightByteOffset != WorldSkinnedVertexPacking.SkinWeightByteOffset
                || mesh.AvatarSegments is not { } segments
                || mesh.Skinning is not { } skins
                || skins.Length != mesh.Vertices.Length)
            {
                return PrepareMesh(mesh);
            }

            // Every byte must be written by exactly one slice: segments that do not tile the vertices take the
            // plain per-vertex path.
            if (SegmentsTile(segments, mesh.Vertices.Length) == false)
            {
                return PrepareMesh(mesh);
            }

            return PackRemoteAvatarSegments(mesh, segments, mesh.Vertices.Length, hint);
        }

        private static bool SegmentsTile(IReadOnlyList<WorldAvatarMeshSegment> segments, int vertexCount)
        {
            long expectedVertex = 0;
            foreach (var segment in segments)
            {
                if (segment.VertexStart != expectedVertex || segment.VertexCount < 0)
                {
                    return false;
                }

                expectedVertex += segment.VertexCount;
            }

            return expectedVertex == vertexCount;
        }

        /// <summary>
        /// Uploads read cached fragments' packed bytes directly instead of copying them into one mesh-sized staging
        /// array first (London City: a 104 MB retained array duplicating bytes the fragments already hold).
        /// <c>LIBFOPSLOP_REMOTE_DIRECT_SOURCES=0</c> restores the staging copy for A/B.
        /// </summary>
        private static readonly bool s_remoteDirectSources =
            Environment.GetEnvironmentVariable("LIBFOPSLOP_REMOTE_DIRECT_SOURCES") != "0";

        private static PreparedMesh PackRemoteAvatarSegments(WorldMesh mesh, IReadOnlyList<WorldAvatarMeshSegment> segments, int vertexCount, RemoteAvatarPackingHint? hint)
        {
            // Null (pack everything) whenever a repack is expected, so always-repack never skips a slice.
            var skipped = hint is null
                ? null
                : WorldAvatarArenaResidency.SelectSkippablePacking(segments, vertexCount, hint.Resident, hint.RepackFraction);
            skipped ??= new bool[segments.Count];
            var byteCount = checked(vertexCount * SkinnedVertexStride);

            // Segments backed by a cached fragment's packed bytes are uploaded from those bytes; the rest (animated
            // avatars, region-space attachments, uncached builds) are packed into the residual array in order. With
            // no fragment sources the residual layout is the whole mesh at its own offsets.
            var sources = new byte[]?[segments.Count];
            var residualOffsets = new long[segments.Count];
            long residualBytes = 0;
            long copiedVertices = 0;
            for (var index = 0; index < segments.Count; index++)
            {
                var segment = segments[index];
                if (segment.VertexCount > 0
                    && segment.ContentKey is WorldAvatarOverlayBuilder.AvatarFragment fragment
                    && fragment.VertexCount == segment.VertexCount
                    && fragment.GetPackedSkinnedVertices() is { } fragmentBytes)
                {
                    sources[index] = fragmentBytes;
                    if (s_remoteDirectSources == true)
                    {
                        // Nothing to pack or copy: the bytes already exist.
                        skipped[index] = false;
                        copiedVertices += segment.VertexCount;
                        continue;
                    }
                }

                residualOffsets[index] = residualBytes;
                residualBytes += (long)segment.VertexCount * SkinnedVertexStride;
            }

            var residualLength = checked((int)residualBytes);
            var pooled = residualLength > 0 && residualLength <= MaximumPooledMeshBytes;
            // A crowd of uncached or animated avatars can still pack past the shared-pool cap; one retained
            // buffer serves consecutive builds instead of a fresh large-object allocation each time.
            var owner = residualLength > MaximumPooledMeshBytes ? s_remotePackBuffer : null;
            var vertexData = residualLength == 0
                ? Array.Empty<byte>()
                : pooled
                    ? Services.MeshUploadBuffers.Instance.Rent(residualLength)
                    : owner is not null
                        ? owner.Rent(residualLength)
                        : GC.AllocateUninitializedArray<byte>(residualLength);
            long skippedVertices = 0;
            for (var index = 0; index < segments.Count; index++)
            {
                var segment = segments[index];
                if (skipped[index] == true)
                {
                    skippedVertices += segment.VertexCount;
                    continue;
                }

                if (sources[index] is { } fragmentBytes)
                {
                    if (s_remoteDirectSources == false)
                    {
                        var length = segment.VertexCount * SkinnedVertexStride;
                        fragmentBytes.AsSpan(0, length).CopyTo(vertexData.AsSpan(checked((int)residualOffsets[index]), length));
                        copiedVertices += segment.VertexCount;
                    }

                    continue;
                }

                PackSkinnedVertices(mesh, vertexData, residualOffsets[index], segment.VertexStart, segment.VertexCount);
            }

            if (s_remoteDirectSources == false)
            {
                // The staging A/B: fragment bytes were copied into the residual (whole-mesh) layout above.
                Array.Clear(sources);
            }

            var content = hint is null ? default : FindEqualResidentContent(mesh, segments, sources, hint);
            return new PreparedMesh(mesh, vertexData, byteCount, pooled)
            {
                DeferredPacking = new RemoteAvatarDeferredPacking(skipped, skippedVertices, copiedVertices, sources, residualOffsets)
                {
                    EqualResidentKeys = content.EqualKeys,
                    BatchHashes = content.BatchHashes,
                    ComparedVertices = content.ComparedVertices,
                    EqualVertices = content.EqualVertices,
                },
                Owner = owner,
            };
        }

        /// <summary>
        /// AR9, on the build worker: for every drawn segment whose key is not resident (its avatar's fragment was
        /// rebuilt or is new), hashes its batches' relative indices so the arena can keep them, and when the avatar's
        /// resident bytes are known compares them with the new bytes exactly. A scripted colour or alpha change
        /// rebuilds a fragment without moving a vertex (colour lives in the material); such a segment then reuses
        /// its resident ranges instead of re-uploading megabytes. Only segments uploaded from fragment bytes take
        /// part, so the comparison reads two existing arrays.
        /// </summary>
        private static (object?[]? EqualKeys, ulong[]? BatchHashes, long ComparedVertices, long EqualVertices) FindEqualResidentContent(
            WorldMesh mesh,
            IReadOnlyList<WorldAvatarMeshSegment> segments,
            byte[]?[] sources,
            RemoteAvatarPackingHint hint)
        {
            if (hint.ResidentByAvatar is not { } residentByAvatar || mesh.Batches is not { Count: > 0 } batches)
            {
                return default;
            }

            object?[]? equalKeys = null;
            Dictionary<int, int>? hashedRoots = null;
            long compared = 0;
            long equal = 0;
            for (var index = 0; index < segments.Count; index++)
            {
                var segment = segments[index];
                if (segment.VertexCount <= 0
                    || segment.ContentKey is not { } key
                    || hint.Resident.ContainsKey(key) == true)
                {
                    continue;
                }

                (hashedRoots ??= new Dictionary<int, int>()).TryAdd(segment.RootIndex, index);
                if (sources[index] is not { } bytes
                    || residentByAvatar.TryGetValue(segment.AvatarId, out var resident) == false
                    || resident.VertexCount != segment.VertexCount
                    || ReferenceEquals(resident.Key, key) == true)
                {
                    continue;
                }

                var length = segment.VertexCount * SkinnedVertexStride;
                if (bytes.Length < length || resident.Bytes.Length < length)
                {
                    continue;
                }

                compared += segment.VertexCount;

                // A rebuilt fragment that adopted its predecessor's packed array (unchanged bytes) shares it.
                if (ReferenceEquals(bytes, resident.Bytes) == true
                    || bytes.AsSpan(0, length).SequenceEqual(resident.Bytes.AsSpan(0, length)) == true)
                {
                    (equalKeys ??= new object?[segments.Count])[index] = resident.Key;
                    equal += segment.VertexCount;
                }
            }

            if (hashedRoots is null)
            {
                return default;
            }

            var hashes = new ulong[batches.Count];
            var indices = mesh.Indices;
            for (var batchIndex = 0; batchIndex < batches.Count; batchIndex++)
            {
                var batch = batches[batchIndex];
                if (hashedRoots.TryGetValue(batch.SkinRoot, out var segmentIndex) == false
                    || batch.StartIndex < 0
                    || batch.IndexCount < 0
                    || (long)batch.StartIndex + batch.IndexCount > indices.Length)
                {
                    continue;
                }

                hashes[batchIndex] = WorldAvatarArenaResidency.HashRelativeIndices(
                    indices.AsSpan(batch.StartIndex, batch.IndexCount),
                    (uint)segments[segmentIndex].VertexStart);
            }

            return (equalKeys, hashes, compared, equal);
        }

        /// <summary>
        /// Packs a vertex range of a merged or parted overlay in the skinned GPU layout, exactly as
        /// <see cref="PrepareMesh"/> does, at byte <paramref name="destinationOffset"/> of <paramref name="destination"/>.
        /// </summary>
        private static void PackSkinnedVertices(WorldMesh mesh, byte[] destination, long destinationOffset, int start, int count)
        {
            if (count <= 0)
            {
                return;
            }

            var target = destination.AsSpan(checked((int)destinationOffset), count * SkinnedVertexStride);
            if (mesh.VertexParts is { } parts)
            {
                parts.PackSkinned(start, count, target);
                return;
            }

            WorldSkinnedVertexPacking.Pack(
                mesh.Vertices.AsSpan(start, count),
                mesh.Skinning.AsSpan(start, count),
                target);
        }

        /// <summary>Packs one segment the build worker skipped, if it did; called before the segment is written.</summary>
        private void EnsureRemoteSegmentPacked(PreparedMesh prepared, int segmentIndex)
        {
            if (prepared.DeferredPacking is not { } deferred
                || segmentIndex < 0
                || segmentIndex >= deferred.Skipped.Length
                || deferred.Skipped[segmentIndex] == false
                || prepared.Mesh.AvatarSegments is not { } segments
                || segmentIndex >= segments.Count
                || (prepared.Mesh.Skinning is null && prepared.Mesh.VertexParts is null))
            {
                return;
            }

            var segment = segments[segmentIndex];
            PackSkinnedVertices(prepared.Mesh, prepared.VertexData, deferred.ResidualOffsets[segmentIndex], segment.VertexStart, segment.VertexCount);
            deferred.Skipped[segmentIndex] = false;
            _remoteArenaStats.LatePackedVerticesTotal += segment.VertexCount;
            _remoteArenaStats.LastLatePackedVertices += segment.VertexCount;
        }

        /// <summary>Packs every skipped segment: the whole packed array is about to be uploaded.</summary>
        private void EnsureRemoteVertexDataPacked(PreparedMesh prepared)
        {
            if (prepared.DeferredPacking is not { } deferred)
            {
                return;
            }

            for (var index = 0; index < deferred.Skipped.Length; index++)
            {
                EnsureRemoteSegmentPacked(prepared, index);
            }
        }

        /// <summary>
        /// Where segment <paramref name="segmentIndex"/>'s packed vertex bytes are: its cached fragment's bytes, or
        /// <see cref="PreparedMesh.VertexData"/> at the residual offset (the whole-mesh offset when the prepared
        /// mesh has no direct sources). Packs the segment first if the worker skipped it.
        /// </summary>
        private (byte[] Array, long Offset) RemoteSegmentVertexBytes(PreparedMesh prepared, int segmentIndex, in WorldAvatarMeshSegment segment)
        {
            EnsureRemoteSegmentPacked(prepared, segmentIndex);
            return LocateRemoteSegmentVertexBytes(prepared, segmentIndex, segment);
        }

        /// <summary><see cref="RemoteSegmentVertexBytes"/> without packing a skipped segment.</summary>
        internal static (byte[] Array, long Offset) LocateRemoteSegmentVertexBytes(PreparedMesh prepared, int segmentIndex, in WorldAvatarMeshSegment segment)
        {
            if (prepared.DeferredPacking is { HasDirectSources: true } deferred)
            {
                return deferred.Sources[segmentIndex] is { } source
                    ? (source, 0)
                    : (prepared.VertexData, deferred.ResidualOffsets[segmentIndex]);
            }

            return (prepared.VertexData, (long)segment.VertexStart * SkinnedVertexStride);
        }

        /// <summary>
        /// Writes every segment's vertex bytes into the buffer bound to <paramref name="target"/> at the segment's
        /// own mesh offset (+ <paramref name="destinationBase"/>). Used when the prepared mesh has direct sources, so
        /// there is no single mesh-sized array to upload. The target storage must be fresh (just specified), so no
        /// write lands in a buffer an in-flight frame reads.
        /// </summary>
        private void WriteRemoteVerticesBySegment(OpenGlApi api, uint target, PreparedMesh prepared, IReadOnlyList<WorldAvatarMeshSegment> segments)
        {
            for (var index = 0; index < segments.Count; index++)
            {
                var segment = segments[index];
                if (segment.VertexCount <= 0)
                {
                    continue;
                }

                var (array, offset) = RemoteSegmentVertexBytes(prepared, index, segment);
                var handle = GCHandle.Alloc(array, GCHandleType.Pinned);
                try
                {
                    api.BufferSubData(
                        target,
                        new IntPtr((long)segment.VertexStart * SkinnedVertexStride),
                        new IntPtr((long)segment.VertexCount * SkinnedVertexStride),
                        handle.AddrOfPinnedObject() + (nint)offset);
                }
                finally
                {
                    handle.Free();
                }
            }
        }

        /// <summary>
        /// Diagnostics A/B: false uploads the remote overlay as one exact-size buffer pair again (the pre-arena
        /// path). <paramref name="repackFraction"/> (0–1) tunes when a mostly-changed overlay repacks instead.
        /// </summary>
        public void SetRemoteAvatarArena(bool enabled, double? repackFraction = null, bool? gpuCopy = null, bool? contentReuse = null)
        {
            _remoteArenaEnabled = enabled;
            if (contentReuse is { } reuse)
            {
                _remoteArenaContentReuse = reuse;
            }

            if (gpuCopy is { } copy)
            {
                _remoteArenaGpuCopy = copy;
            }

            if (repackFraction is { } fraction && double.IsFinite(fraction) == true)
            {
                _remoteArenaRepackFraction = Math.Clamp(fraction, 0.0, 1.0);
            }
        }

        /// <summary>
        /// Diagnostics: rebuilds the self and remote avatar overlays on the next frames (cached fragments are reused,
        /// so only the merge and upload run), e.g. after a build-time A/B switch such as avatarBlendMerge.
        /// </summary>
        internal void RequestAvatarOverlayRebuild()
        {
            _preparedRemoteAvatarGeneration = -1;
            _preparedAvatarGeneration = -1;
            RequestNextFrameRendering();
        }

        /// <summary>Called once per rendered frame before uploads; releases ranges retired long enough ago.</summary>
        private void AdvanceRemoteAvatarArenaFrame()
        {
            _remoteArena.AdvanceFrame();
        }

        /// <summary>/status meshBuilds.remoteAvatarArena: occupancy and cumulative reuse counters.</summary>
        private object DescribeRemoteAvatarArena()
        {
            var stats = _remoteArenaStats;
            return new
            {
                enabled = _remoteArenaEnabled,
                repackFraction = _remoteArenaRepackFraction,
                gpuCopy = _remoteArenaGpuCopy,
                gpuRepacks = stats.GpuRepacks,
                gpuCopiedBytesTotal = stats.GpuCopiedBytesTotal,
                hasStorage = _remoteArena.HasStorage,
                vertexCapacity = _remoteArena.VertexCapacity,
                verticesUsed = _remoteArena.VerticesUsed,
                vertexFreeRanges = _remoteArena.VertexFreeRanges,
                indexCapacity = _remoteArena.IndexCapacity,
                indicesUsed = _remoteArena.IndicesUsed,
                indexFreeRanges = _remoteArena.IndexFreeRanges,
                residentSegments = _remoteArena.ResidentSegments,
                pendingFrees = _remoteArena.PendingFrees,
                freeDelayFrames = _remoteArena.FreeDelayFrames,
                incrementalUploads = stats.IncrementalUploads,
                repacks = stats.Repacks,
                repackCauses = new
                {
                    noStorage = stats.RepackCauses[(int)ArenaPlaceFailure.NoStorage],
                    nothingReused = stats.RepackCauses[(int)ArenaPlaceFailure.NothingReused],
                    overFraction = stats.RepackCauses[(int)ArenaPlaceFailure.OverFraction],
                    noVertexSpace = stats.RepackCauses[(int)ArenaPlaceFailure.NoVertexSpace],
                    noIndexSpace = stats.RepackCauses[(int)ArenaPlaceFailure.NoIndexSpace],
                },
                segmentKeyMisses = stats.KeyMissesTotal,
                segmentCountMismatches = stats.CountMismatchesTotal,
                segmentMaterialMismatches = stats.MaterialMismatchesTotal,
                contentReuse = _remoteArenaContentReuse,
                chunkFragmentRents = WorldAvatarOverlayBuilder.ChunkFragmentPool.Rents,
                chunkFragmentRentHits = WorldAvatarOverlayBuilder.ChunkFragmentPool.Hits,
                chunkFragmentPooledBytes = WorldAvatarOverlayBuilder.ChunkFragmentPool.PooledBytes,
                overlayStageMilliseconds = new
                {
                    setup = WorldAvatarOverlayBuilder.StageTicks(WorldAvatarOverlayBuilder.BuildStage.Setup) * 1000.0 / Stopwatch.Frequency,
                    units = WorldAvatarOverlayBuilder.StageTicks(WorldAvatarOverlayBuilder.BuildStage.Units) * 1000.0 / Stopwatch.Frequency,
                    append = WorldAvatarOverlayBuilder.StageTicks(WorldAvatarOverlayBuilder.BuildStage.Append) * 1000.0 / Stopwatch.Frequency,
                    toMesh = WorldAvatarOverlayBuilder.StageTicks(WorldAvatarOverlayBuilder.BuildStage.ToMesh) * 1000.0 / Stopwatch.Frequency,
                    prepare = Interlocked.Read(ref _remoteAvatarPrepareTicks) * 1000.0 / Stopwatch.Frequency,
                },
                overlayStageAllocatedBytes = new
                {
                    setup = WorldAvatarOverlayBuilder.StageAllocatedBytes(WorldAvatarOverlayBuilder.BuildStage.Setup),
                    units = WorldAvatarOverlayBuilder.StageAllocatedBytes(WorldAvatarOverlayBuilder.BuildStage.Units),
                    append = WorldAvatarOverlayBuilder.StageAllocatedBytes(WorldAvatarOverlayBuilder.BuildStage.Append),
                    toMesh = WorldAvatarOverlayBuilder.StageAllocatedBytes(WorldAvatarOverlayBuilder.BuildStage.ToMesh),
                    unitSetup = WorldAvatarOverlayBuilder.StageAllocatedBytes(WorldAvatarOverlayBuilder.BuildStage.UnitSetup),
                    unitBody = WorldAvatarOverlayBuilder.StageAllocatedBytes(WorldAvatarOverlayBuilder.BuildStage.UnitBody),
                    unitAttachments = WorldAvatarOverlayBuilder.StageAllocatedBytes(WorldAvatarOverlayBuilder.BuildStage.UnitAttachments),
                    unitCapture = WorldAvatarOverlayBuilder.StageAllocatedBytes(WorldAvatarOverlayBuilder.BuildStage.UnitCapture),
                },
                contentReusedSegments = stats.ContentReusesTotal,
                contentComparedVertices = stats.ComparedVerticesTotal,
                contentEqualVertices = stats.EqualVerticesTotal,
                topUploadedAvatars = stats.UploadsByAvatar
                    .OrderByDescending(pair => pair.Value.Bytes)
                    .Take(8)
                    .Select(pair => new
                    {
                        avatarId = pair.Key,
                        uploads = pair.Value.Uploads,
                        uncached = pair.Value.Uncached,
                        megabytes = Math.Round(pair.Value.Bytes / 1048576.0, 1),
                    })
                    .ToArray(),
                packBufferRents = s_remotePackBuffer.Rents,
                packBufferReuses = s_remotePackBuffer.Reuses,
                packBufferBytes = s_remotePackBuffer.RetainedBytes,
                legacyUploads = stats.LegacyUploads,
                invalidPlans = stats.InvalidPlans,
                lastInvalidReason = stats.LastInvalidReason,
                avatarsUploadedTotal = stats.AvatarsUploadedTotal,
                avatarsReusedTotal = stats.AvatarsReusedTotal,
                bytesUploadedTotal = stats.BytesUploadedTotal,
                incrementalAverageMs = stats.IncrementalUploads == 0 ? 0 : Math.Round(stats.IncrementalTotalMilliseconds / stats.IncrementalUploads, 2),
                incrementalMaxMs = Math.Round(stats.IncrementalMaxMilliseconds, 2),
                repackAverageMs = stats.Repacks == 0 ? 0 : Math.Round(stats.RepackTotalMilliseconds / stats.Repacks, 2),
                repackMaxMs = Math.Round(stats.RepackMaxMilliseconds, 2),
                legacyAverageMs = stats.LegacyUploads == 0 ? 0 : Math.Round(stats.LegacyTotalMilliseconds / stats.LegacyUploads, 2),
                legacyMaxMs = Math.Round(stats.LegacyMaxMilliseconds, 2),
                packSkippedVerticesTotal = stats.PackSkippedVerticesTotal,
                latePackedVerticesTotal = stats.LatePackedVerticesTotal,
                blockCopiedVerticesTotal = stats.BlockCopiedVerticesTotal,
            };
        }

        /// <summary>/status frameLoop.remoteAvatarUploadDetail: what the last remote overlay upload wrote.</summary>
        private object DescribeRemoteAvatarUploadDetail()
        {
            var stats = _remoteArenaStats;
            return new
            {
                mode = stats.LastMode,
                segments = stats.LastSegments,
                avatarsUploaded = stats.LastAvatarsUploaded,
                avatarsReused = stats.LastAvatarsReused,
                vertexBytes = stats.LastVertexBytes,
                indexBytes = stats.LastIndexBytes,
                bytes = stats.LastVertexBytes + stats.LastIndexBytes,
                ms = Math.Round(stats.LastMilliseconds, 2),
                packSkippedVertices = stats.LastPackSkippedVertices,
                latePackedVertices = stats.LastLatePackedVertices,
                blockCopiedVertices = stats.LastBlockCopiedVertices,
                gpuCopiedBytes = stats.LastGpuCopiedBytes,
            };
        }

        /// <summary>
        /// Uploads the remote overlay's geometry into <see cref="_remoteAvatarVertexArray"/>'s buffers and returns
        /// the bytes written. Releases the prepared vertex data.
        /// </summary>
        private long UploadRemoteAvatarGeometry(OpenGlApi api, PreparedMesh prepared)
        {
            var started = Stopwatch.GetTimestamp();
            var skippedVertices = prepared.DeferredPacking?.SkippedVertices ?? 0;
            _remoteArenaStats.LastPackSkippedVertices = skippedVertices;
            _remoteArenaStats.PackSkippedVerticesTotal += skippedVertices;
            _remoteArenaStats.LastLatePackedVertices = 0;
            var copiedVertices = prepared.DeferredPacking?.CopiedVertices ?? 0;
            _remoteArenaStats.LastBlockCopiedVertices = copiedVertices;
            _remoteArenaStats.BlockCopiedVerticesTotal += copiedVertices;
            try
            {
                if (TryUploadRemoteAvatarArena(api, prepared, started, out var arenaBytes) == true)
                {
                    return arenaBytes;
                }

                // Whole-buffer path: exact-size re-specification. Whatever the arena held is gone with it.
                _remoteArena.Clear();
                EnsureRemoteVertexDataPacked(prepared);
                var mesh = prepared.Mesh;
                api.BindVertexArray(_remoteAvatarVertexArray);
                api.BindBuffer(OpenGlApi.ArrayBuffer, _remoteAvatarVertexBuffer);
                if (prepared.DeferredPacking is { HasDirectSources: true } && mesh.AvatarSegments is { } directSegments)
                {
                    api.BufferData(OpenGlApi.ArrayBuffer, new IntPtr(prepared.VertexDataLength), IntPtr.Zero, MeshBufferUsage);
                    WriteRemoteVerticesBySegment(api, OpenGlApi.ArrayBuffer, prepared, directSegments);
                }
                else
                {
                    UploadArray(api, OpenGlApi.ArrayBuffer, prepared.VertexData, prepared.VertexDataLength, MeshBufferUsage);
                }
                api.BindBuffer(OpenGlApi.ElementArrayBuffer, _remoteAvatarIndexBuffer);
                UploadArray(api, OpenGlApi.ElementArrayBuffer, mesh.Indices, MeshBufferUsage);
                ConfigureSkinnedVertexAttributes(api, mesh.Skinning is not null || mesh.VertexParts is not null);

                var segments = mesh.AvatarSegments?.Count ?? 0;
                var indexBytes = (long)mesh.Indices.Length * sizeof(uint);
                RecordRemoteArenaUpload("legacy", segments, segments, 0, prepared.VertexDataLength, indexBytes, started);
                return prepared.VertexDataLength + indexBytes;
            }
            finally
            {
                prepared.ReleaseVertexData();
            }
        }

        private bool TryUploadRemoteAvatarArena(OpenGlApi api, PreparedMesh prepared, long started, out long uploadedBytes)
        {
            uploadedBytes = 0;
            var mesh = prepared.Mesh;
            if (_remoteArenaEnabled == false
                || api.CopyBufferSubData is null
                || mesh.AvatarSegments is not { } segments
                || (mesh.VertexParts is null && (mesh.Skinning is not { } skinning || skinning.Length != mesh.Vertices.Length))
                || (long)mesh.VertexCount * SkinnedVertexStride != prepared.VertexDataLength
                || mesh.Batches is not List<WorldDrawBatch> batches)
            {
                return false;
            }

            if (mesh.VertexCount > RemoteArenaMaximumVertices || mesh.Indices.Length > RemoteArenaMaximumIndices)
            {
                return false;
            }

            var ranges = new WorldAvatarBatchRange[batches.Count];
            for (var index = 0; index < ranges.Length; index++)
            {
                var batch = batches[index];
                ranges[index] = new WorldAvatarBatchRange(batch.SkinRoot, batch.StartIndex, batch.IndexCount, batch.Material);
            }

            var deferred = prepared.DeferredPacking;
            var plan = _remoteArena.Plan(
                segments,
                ranges,
                mesh.VertexCount,
                mesh.Indices.Length,
                deferred?.EqualResidentKeys,
                deferred?.BatchHashes,
                deferred is { HasDirectSources: true } ? deferred.Sources : null);
            if (plan.Valid == false)
            {
                _remoteArenaStats.InvalidPlans++;
                _remoteArenaStats.LastInvalidReason = plan.InvalidReason;
                return false;
            }

            string mode;
            long vertexBytes;
            long indexBytes;
            int uploadedAvatars;
            int reusedAvatars;
            _remoteArenaStats.KeyMissesTotal += plan.KeyMisses;
            _remoteArenaStats.CountMismatchesTotal += plan.CountMismatches;
            _remoteArenaStats.MaterialMismatchesTotal += plan.MaterialMismatches;
            _remoteArenaStats.ContentReusesTotal += plan.ContentReuses;
            if (deferred is not null)
            {
                _remoteArenaStats.ComparedVerticesTotal += deferred.ComparedVertices;
                _remoteArenaStats.EqualVerticesTotal += deferred.EqualVertices;
            }

            if (_remoteArena.TryPlaceIncremental(plan, _remoteArenaRepackFraction) == true)
            {
                if (WriteRemoteArenaSegments(api, prepared, plan, out vertexBytes, out indexBytes) == false)
                {
                    // The segment table does not describe the indices; draw from an exact upload instead.
                    _remoteArenaStats.InvalidPlans++;
                    _remoteArenaStats.LastInvalidReason = "index outside its segment";
                    return false;
                }

                _remoteArena.CommitIncremental(plan);
                mode = "incremental";
                uploadedAvatars = plan.UploadSegments;
                reusedAvatars = plan.ReusedSegments;
            }
            else
            {
                _remoteArenaStats.RepackCauses[(int)_remoteArena.LastPlaceFailure]++;
                RepackRemoteArena(api, prepared, plan, out vertexBytes, out indexBytes);
                mode = "repack";
                uploadedAvatars = plan.UploadSegments + plan.ReusedSegments;
                reusedAvatars = 0;
            }

            // Point the draws at the arena; StartIndex keeps addressing mesh.Indices for CPU users.
            for (var index = 0; index < batches.Count; index++)
            {
                var gpuStart = plan.BatchGpuStarts[index];
                if (gpuStart != batches[index].StartIndex)
                {
                    batches[index] = batches[index] with { GpuStartIndex = gpuStart };
                }
            }

            RecordRemoteArenaUploadsByAvatar(plan, mode == "repack");
            uploadedBytes = vertexBytes + indexBytes;
            RecordRemoteArenaUpload(mode, plan.Segments.Length, uploadedAvatars, reusedAvatars, vertexBytes, indexBytes, started);
            return true;
        }

        /// <summary>
        /// Writes every changed segment into its placed ranges: vertex bytes straight from the packed upload data,
        /// indices rebased from the segment's mesh vertex start to its arena start. False when an index falls
        /// outside its segment (nothing is committed; the caller falls back to the whole-buffer path).
        /// </summary>
        private bool WriteRemoteArenaSegments(OpenGlApi api, PreparedMesh prepared, WorldAvatarArenaPlan plan, out long vertexBytes, out long indexBytes)
        {
            vertexBytes = 0;
            indexBytes = 0;
            var mesh = prepared.Mesh;
            var indices = mesh.Indices;
            uint[]? scratch = null;
            try
            {
                for (var segmentIndex = 0; segmentIndex < plan.Segments.Length; segmentIndex++)
                {
                    if (plan.Upload[segmentIndex] == false)
                    {
                        continue;
                    }

                    var segment = plan.Segments[segmentIndex];
                    var arenaVertex = plan.VertexStarts[segmentIndex];
                    var indexCount = plan.SegmentIndexCounts[segmentIndex];
                    if (scratch is null || scratch.Length < indexCount)
                    {
                        if (scratch is not null)
                        {
                            ArrayPool<uint>.Shared.Return(scratch);
                        }

                        scratch = ArrayPool<uint>.Shared.Rent(Math.Max(indexCount, 1));
                    }

                    var written = 0;
                    foreach (var batchIndex in plan.SegmentBatches[segmentIndex])
                    {
                        var start = plan.BatchStartIndexes[batchIndex];
                        var count = plan.BatchIndexCounts[batchIndex];
                        if (WorldAvatarArenaResidency.TryRebaseIndices(
                                indices.AsSpan(start, count),
                                scratch.AsSpan(written, count),
                                (uint)segment.VertexStart,
                                (uint)segment.VertexCount,
                                (uint)arenaVertex) == false)
                        {
                            return false;
                        }

                        written += count;
                    }

                    // A segment the worker left unpacked (predicted resident) is packed now if it must be written.
                    var (vertexArray, vertexOffset) = RemoteSegmentVertexBytes(prepared, segmentIndex, segment);
                    var segmentVertexBytes = (long)segment.VertexCount * SkinnedVertexStride;
                    var vertexHandle = GCHandle.Alloc(vertexArray, GCHandleType.Pinned);
                    try
                    {
                        WriteArenaRange(
                            api,
                            _remoteAvatarVertexBuffer,
                            arenaVertex * SkinnedVertexStride,
                            segmentVertexBytes,
                            vertexHandle.AddrOfPinnedObject() + (nint)vertexOffset);
                    }
                    finally
                    {
                        vertexHandle.Free();
                    }

                    var segmentIndexBytes = (long)indexCount * sizeof(uint);
                    var scratchHandle = GCHandle.Alloc(scratch, GCHandleType.Pinned);
                    try
                    {
                        WriteArenaRange(
                            api,
                            _remoteAvatarIndexBuffer,
                            plan.IndexStarts[segmentIndex] * sizeof(uint),
                            segmentIndexBytes,
                            scratchHandle.AddrOfPinnedObject());
                    }
                    finally
                    {
                        scratchHandle.Free();
                    }

                    vertexBytes += segmentVertexBytes;
                    indexBytes += segmentIndexBytes;
                }
            }
            finally
            {
                if (scratch is not null)
                {
                    ArrayPool<uint>.Shared.Return(scratch);
                }
            }

            return true;
        }

        /// <summary>
        /// Re-specifies both arena buffers with slack and writes the whole mesh at its own offsets, so the mesh's
        /// indices are valid as uploaded. Old storage is orphaned (the driver keeps it for in-flight frames).
        /// </summary>
        private void RepackRemoteArena(OpenGlApi api, PreparedMesh prepared, WorldAvatarArenaPlan plan, out long vertexBytes, out long indexBytes)
        {
            var mesh = prepared.Mesh;
            var vertexCapacity = Math.Min(
                RemoteArenaMaximumVertices,
                WorldAvatarArenaResidency.RepackCapacity(plan.TotalVertices, RemoteArenaMinimumVertices));
            var indexCapacity = Math.Min(
                RemoteArenaMaximumIndices,
                WorldAvatarArenaResidency.RepackCapacity(plan.TotalIndices, RemoteArenaMinimumIndices));
            vertexBytes = prepared.VertexDataLength;
            indexBytes = (long)mesh.Indices.Length * sizeof(uint);

            api.BindVertexArray(_remoteAvatarVertexArray);
            var vertexCapacityBytes = vertexCapacity * SkinnedVertexStride;
            if (TryRepackRemoteVerticesOnGpu(api, prepared, plan, vertexCapacityBytes, out var cpuVertexBytes) == true)
            {
                vertexBytes = cpuVertexBytes;
            }
            else
            {
                RepackRemoteVerticesFromCpu(api, prepared, vertexCapacityBytes, vertexBytes);
            }

            ConfigureSkinnedVertexAttributes(api, true);

            // The element binding is VAO state; the remote VAO is bound.
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _remoteAvatarIndexBuffer);
            api.BufferData(OpenGlApi.ElementArrayBuffer, new IntPtr(indexCapacity * sizeof(uint)), IntPtr.Zero, MeshBufferUsage);
            if (indexBytes > 0)
            {
                var indexHandle = GCHandle.Alloc(mesh.Indices, GCHandleType.Pinned);
                try
                {
                    api.BufferSubData(OpenGlApi.ElementArrayBuffer, IntPtr.Zero, new IntPtr(indexBytes), indexHandle.AddrOfPinnedObject());
                }
                finally
                {
                    indexHandle.Free();
                }
            }

            _remoteArena.CommitRepack(plan, vertexCapacity, indexCapacity);
            _remoteArenaSettling.Written(leavesCopy: true);
        }

        /// <summary>
        /// Repack without re-sending unchanged avatars: a fresh vertex buffer is allocated, avatars whose packed
        /// bytes are resident in the old arena are copied GPU-side (glCopyBufferSubData), and only changed avatars
        /// are written from the CPU. The destination is new storage, so no write targets a buffer an in-flight frame
        /// reads (the ANGLE stall that made incremental writes slower than a repack). The old buffer is deleted;
        /// the driver keeps it alive for frames still using it. False (nothing changed) when nothing is resident.
        /// </summary>
        private bool TryRepackRemoteVerticesOnGpu(OpenGlApi api, PreparedMesh prepared, WorldAvatarArenaPlan plan, long vertexCapacityBytes, out long cpuVertexBytes)
        {
            cpuVertexBytes = 0;
            if (_remoteArenaGpuCopy == false
                || api.CopyBufferSubData is not { } copy
                || plan.ReusedSegments == 0
                || _remoteArena.HasStorage == false
                || _remoteAvatarVertexBuffer == 0)
            {
                return false;
            }

            api.GenBuffers(1, out uint fresh);
            if (fresh == 0)
            {
                return false;
            }

            var old = _remoteAvatarVertexBuffer;
            api.BindBuffer(OpenGlApi.CopyWriteBuffer, fresh);
            api.BufferData(OpenGlApi.CopyWriteBuffer, new IntPtr(vertexCapacityBytes), IntPtr.Zero, MeshBufferUsage);
            api.BindBuffer(OpenGlApi.CopyReadBuffer, old);
            long copiedBytes = 0;
            for (var index = 0; index < plan.Segments.Length; index++)
            {
                var segment = plan.Segments[index];
                if (segment.VertexCount == 0)
                {
                    continue;
                }

                var destination = (long)segment.VertexStart * SkinnedVertexStride;
                var length = (long)segment.VertexCount * SkinnedVertexStride;
                if (plan.Reuse[index] is { } resident && resident.VertexCount == segment.VertexCount)
                {
                    copy(OpenGlApi.CopyReadBuffer, OpenGlApi.CopyWriteBuffer, new IntPtr(resident.VertexStart * SkinnedVertexStride), new IntPtr(destination), new IntPtr(length));
                    copiedBytes += length;
                    continue;
                }

                // Segments that draw nothing still occupy their mesh range; write them so every byte is defined.
                var (array, offset) = RemoteSegmentVertexBytes(prepared, index, segment);
                var vertexHandle = GCHandle.Alloc(array, GCHandleType.Pinned);
                try
                {
                    api.BufferSubData(OpenGlApi.CopyWriteBuffer, new IntPtr(destination), new IntPtr(length), vertexHandle.AddrOfPinnedObject() + (nint)offset);
                }
                finally
                {
                    vertexHandle.Free();
                }

                cpuVertexBytes += length;
            }

            api.BindBuffer(OpenGlApi.ArrayBuffer, fresh);
            api.DeleteBuffers(1, ref old);
            _remoteAvatarVertexBuffer = fresh;
            _remoteArenaStats.GpuCopiedBytesTotal += copiedBytes;
            _remoteArenaStats.LastGpuCopiedBytes = copiedBytes;
            _remoteArenaStats.GpuRepacks++;
            return true;
        }

        /// <summary>The original repack: every vertex byte is re-sent from the CPU into re-specified storage.</summary>
        private void RepackRemoteVerticesFromCpu(OpenGlApi api, PreparedMesh prepared, long vertexCapacityBytes, long vertexBytes)
        {
            // A CPU repack writes every vertex: pack whatever the worker skipped as resident.
            EnsureRemoteVertexDataPacked(prepared);
            _remoteArenaStats.LastGpuCopiedBytes = 0;
            api.BindBuffer(OpenGlApi.ArrayBuffer, _remoteAvatarVertexBuffer);
            if (prepared.DeferredPacking is { HasDirectSources: true } && prepared.Mesh.AvatarSegments is { } directSegments)
            {
                // Fresh storage, then each avatar straight from its fragment's packed bytes.
                api.BufferData(OpenGlApi.ArrayBuffer, new IntPtr(vertexCapacityBytes), IntPtr.Zero, MeshBufferUsage);
                WriteRemoteVerticesBySegment(api, OpenGlApi.ArrayBuffer, prepared, directSegments);
                return;
            }

            var vertexHandle = GCHandle.Alloc(prepared.VertexData, GCHandleType.Pinned);
            try
            {
                if (prepared.VertexData.LongLength >= vertexCapacityBytes)
                {
                    // A pooled upload array is usually larger than the packed size; its tail becomes free space.
                    api.BufferData(OpenGlApi.ArrayBuffer, new IntPtr(vertexCapacityBytes), vertexHandle.AddrOfPinnedObject(), MeshBufferUsage);
                }
                else
                {
                    api.BufferData(OpenGlApi.ArrayBuffer, new IntPtr(vertexCapacityBytes), IntPtr.Zero, MeshBufferUsage);
                    if (vertexBytes > 0)
                    {
                        api.BufferSubData(OpenGlApi.ArrayBuffer, IntPtr.Zero, new IntPtr(vertexBytes), vertexHandle.AddrOfPinnedObject());
                    }
                }
            }
            finally
            {
                vertexHandle.Free();
            }
        }

        /// <summary>Attributes the segments an upload wrote to their avatars (repacks rewrite every drawn segment).</summary>
        private void RecordRemoteArenaUploadsByAvatar(WorldAvatarArenaPlan plan, bool repack)
        {
            var byAvatar = _remoteArenaStats.UploadsByAvatar;
            if (byAvatar.Count > 512)
            {
                byAvatar.Clear();
            }

            for (var index = 0; index < plan.Segments.Length; index++)
            {
                if (plan.SegmentBatches[index].Length == 0 || (repack == false && plan.Upload[index] == false))
                {
                    continue;
                }

                var segment = plan.Segments[index];
                ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(byAvatar, segment.AvatarId, out _);
                entry.Uploads++;
                entry.Bytes += (long)segment.VertexCount * SkinnedVertexStride;
                if (segment.ContentKey is null)
                {
                    entry.Uncached++;
                }
            }
        }

        private void RecordRemoteArenaUpload(string mode, int segments, int uploaded, int reused, long vertexBytes, long indexBytes, long started)
        {
            var stats = _remoteArenaStats;
            var milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            stats.LastMode = mode;
            stats.LastSegments = segments;
            stats.LastAvatarsUploaded = uploaded;
            stats.LastAvatarsReused = reused;
            stats.LastVertexBytes = vertexBytes;
            stats.LastIndexBytes = indexBytes;
            stats.LastMilliseconds = milliseconds;
            stats.AvatarsUploadedTotal += uploaded;
            stats.AvatarsReusedTotal += reused;
            stats.BytesUploadedTotal += vertexBytes + indexBytes;
            switch (mode)
            {
                case "incremental":
                    stats.IncrementalUploads++;
                    stats.IncrementalTotalMilliseconds += milliseconds;
                    stats.IncrementalMaxMilliseconds = Math.Max(stats.IncrementalMaxMilliseconds, milliseconds);
                    break;
                case "repack":
                    stats.Repacks++;
                    stats.RepackTotalMilliseconds += milliseconds;
                    stats.RepackMaxMilliseconds = Math.Max(stats.RepackMaxMilliseconds, milliseconds);
                    break;
                default:
                    stats.LegacyUploads++;
                    stats.LegacyTotalMilliseconds += milliseconds;
                    stats.LegacyMaxMilliseconds = Math.Max(stats.LegacyMaxMilliseconds, milliseconds);
                    break;
            }
        }
    }
}
