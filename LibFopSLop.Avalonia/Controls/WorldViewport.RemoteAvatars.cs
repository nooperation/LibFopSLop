using System.Buffers;
using System.Diagnostics;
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
    public sealed partial class WorldViewport
    {
        /// <summary>Minimum arena reservation: 64K skinned vertices (3.75 MB) and 256K indices (1 MB).</summary>
        private const long RemoteArenaMinimumVertices = 64L << 10;
        private const long RemoteArenaMinimumIndices = 256L << 10;

        /// <summary>Beyond these the overlay uses the exact-size whole-buffer path.</summary>
        private const long RemoteArenaMaximumVertices = 8L << 20;
        private const long RemoteArenaMaximumIndices = 32L << 20;

        private readonly WorldAvatarArenaResidency _remoteArena = new();
        private readonly RemoteAvatarArenaStats _remoteArenaStats = new();
        private bool _remoteArenaEnabled = true;

        /// <summary>
        /// Repack instead of writing per avatar once more than this share of the vertices changed. 0 means any
        /// changed vertex repacks (a rebuild that changed nothing still writes nothing); 1 never repacks by share.
        /// Default 0: measured live on ANGLE/D3D11 (Ahern, Iris Xe), orphaning repacks of ~16 MB averaged
        /// 3.8 ms (max 7.1 ms) while one incremental glBufferSubData into the live arena took 15.2 ms, the same
        /// ANGLE stall the static arena showed for writes into a buffer the GPU may still be reading. The
        /// incremental path stays available for other drivers through the remoteAvatarArena diagnostics action.
        /// </summary>
        private double _remoteArenaRepackFraction = 0.0;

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
        }

        /// <summary>
        /// What a remote build needs to skip packing resident avatars: the residency snapshot published by the
        /// last commit and the repack threshold the uploader will apply.
        /// </summary>
        private sealed record RemoteAvatarPackingHint(IReadOnlyDictionary<object, int> Resident, double RepackFraction);

        /// <summary>
        /// Segments of a prepared remote overlay whose vertex bytes the build worker left unpacked (uninitialized)
        /// because the same content was resident in the arena. Every upload path packs a skipped segment before
        /// it writes it, so the prediction can only cost render-thread packing, never wrong vertices.
        /// </summary>
        private sealed class RemoteAvatarDeferredPacking(bool[] skipped, long skippedVertices, long copiedVertices)
        {
            public bool[] Skipped { get; } = skipped;

            public long SkippedVertices { get; } = skippedVertices;

            /// <summary>Vertices block-copied from cached fragments' packed bytes instead of packed per vertex.</summary>
            public long CopiedVertices { get; } = copiedVertices;
        }

        /// <summary>Captures the packing hint on the thread that queues the build; null packs everything.</summary>
        private RemoteAvatarPackingHint? CaptureRemoteAvatarPackingHint()
        {
            if (_remoteArenaEnabled == false || _remoteArena.ResidentVertexCounts is not { Count: > 0 } resident)
            {
                return null;
            }

            return new RemoteAvatarPackingHint(resident, _remoteArenaRepackFraction);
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
        private static PreparedMesh PrepareRemoteAvatarMesh(WorldMesh mesh, RemoteAvatarPackingHint? hint)
        {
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
            long expectedVertex = 0;
            foreach (var segment in segments)
            {
                if (segment.VertexStart != expectedVertex || segment.VertexCount < 0)
                {
                    return PrepareMesh(mesh);
                }

                expectedVertex += segment.VertexCount;
            }

            if (expectedVertex != mesh.Vertices.Length)
            {
                return PrepareMesh(mesh);
            }

            // Null (pack everything) whenever a repack is expected, so always-repack never skips a slice.
            var skipped = hint is null
                ? null
                : WorldAvatarArenaResidency.SelectSkippablePacking(segments, mesh.Vertices.Length, hint.Resident, hint.RepackFraction);
            var byteCount = checked(mesh.Vertices.Length * SkinnedVertexStride);
            var pooled = byteCount > 0 && byteCount <= MaximumPooledMeshBytes;
            var vertexData = pooled
                ? ArrayPool<byte>.Shared.Rent(byteCount)
                : GC.AllocateUninitializedArray<byte>(byteCount);
            long skippedVertices = 0;
            long copiedVertices = 0;
            for (var index = 0; index < segments.Count; index++)
            {
                var segment = segments[index];
                if (skipped is not null && skipped[index] == true)
                {
                    skippedVertices += segment.VertexCount;
                    continue;
                }

                if (segment.VertexCount > 0
                    && segment.ContentKey is WorldAvatarOverlayBuilder.AvatarFragment fragment
                    && fragment.VertexCount == segment.VertexCount
                    && fragment.GetPackedSkinnedVertices() is { } fragmentBytes)
                {
                    var length = segment.VertexCount * SkinnedVertexStride;
                    fragmentBytes.AsSpan(0, length).CopyTo(vertexData.AsSpan(segment.VertexStart * SkinnedVertexStride, length));
                    copiedVertices += segment.VertexCount;
                    continue;
                }

                PackSkinnedVertices(mesh.Vertices, skins, vertexData, segment.VertexStart, segment.VertexCount);
            }

            return new PreparedMesh(mesh, vertexData, byteCount, pooled)
            {
                DeferredPacking = new RemoteAvatarDeferredPacking(skipped ?? new bool[segments.Count], skippedVertices, copiedVertices),
            };
        }

        /// <summary>Packs a vertex range in the skinned GPU layout, exactly as <see cref="PrepareMesh"/> does.</summary>
        private static void PackSkinnedVertices(WorldVertex[] vertices, WorldVertexSkin[] skins, byte[] destination, int start, int count)
        {
            if (count <= 0)
            {
                return;
            }

            WorldSkinnedVertexPacking.Pack(
                vertices.AsSpan(start, count),
                skins.AsSpan(start, count),
                destination.AsSpan(start * SkinnedVertexStride, count * SkinnedVertexStride));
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
                || prepared.Mesh.Skinning is not { } skins)
            {
                return;
            }

            var segment = segments[segmentIndex];
            PackSkinnedVertices(prepared.Mesh.Vertices, skins, prepared.VertexData, segment.VertexStart, segment.VertexCount);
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
        /// Diagnostics A/B: false uploads the remote overlay as one exact-size buffer pair again (the pre-arena
        /// path). <paramref name="repackFraction"/> (0–1) tunes when a mostly-changed overlay repacks instead.
        /// </summary>
        public void SetRemoteAvatarArena(bool enabled, double? repackFraction = null)
        {
            _remoteArenaEnabled = enabled;
            if (repackFraction is { } fraction && double.IsFinite(fraction) == true)
            {
                _remoteArenaRepackFraction = Math.Clamp(fraction, 0.0, 1.0);
            }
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
                UploadArray(api, OpenGlApi.ArrayBuffer, prepared.VertexData, prepared.VertexDataLength, OpenGlApi.DynamicDraw);
                api.BindBuffer(OpenGlApi.ElementArrayBuffer, _remoteAvatarIndexBuffer);
                UploadArray(api, OpenGlApi.ElementArrayBuffer, mesh.Indices, OpenGlApi.DynamicDraw);
                ConfigureSkinnedVertexAttributes(api, mesh.Skinning is not null);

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
                || mesh.Skinning is not { } skinning
                || skinning.Length != mesh.Vertices.Length
                || (long)mesh.Vertices.Length * SkinnedVertexStride != prepared.VertexDataLength
                || mesh.Batches is not List<WorldDrawBatch> batches)
            {
                return false;
            }

            if (mesh.Vertices.Length > RemoteArenaMaximumVertices || mesh.Indices.Length > RemoteArenaMaximumIndices)
            {
                return false;
            }

            var ranges = new WorldAvatarBatchRange[batches.Count];
            for (var index = 0; index < ranges.Length; index++)
            {
                var batch = batches[index];
                ranges[index] = new WorldAvatarBatchRange(batch.SkinRoot, batch.StartIndex, batch.IndexCount, batch.Material);
            }

            var plan = _remoteArena.Plan(segments, ranges, mesh.Vertices.Length, mesh.Indices.Length);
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
            var vertexHandle = GCHandle.Alloc(prepared.VertexData, GCHandleType.Pinned);
            uint[]? scratch = null;
            try
            {
                var vertexBase = vertexHandle.AddrOfPinnedObject();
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
                    EnsureRemoteSegmentPacked(prepared, segmentIndex);
                    var segmentVertexBytes = (long)segment.VertexCount * SkinnedVertexStride;
                    WriteArenaRange(
                        api,
                        _remoteAvatarVertexBuffer,
                        arenaVertex * SkinnedVertexStride,
                        segmentVertexBytes,
                        vertexBase + (nint)((long)segment.VertexStart * SkinnedVertexStride));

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
                vertexHandle.Free();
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

            // A repack writes every vertex: pack whatever the worker skipped as resident.
            EnsureRemoteVertexDataPacked(prepared);
            api.BindVertexArray(_remoteAvatarVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _remoteAvatarVertexBuffer);
            var vertexCapacityBytes = vertexCapacity * SkinnedVertexStride;
            var vertexHandle = GCHandle.Alloc(prepared.VertexData, GCHandleType.Pinned);
            try
            {
                if (prepared.VertexData.LongLength >= vertexCapacityBytes)
                {
                    // A pooled upload array is usually larger than the packed size; its tail becomes free space.
                    api.BufferData(OpenGlApi.ArrayBuffer, new IntPtr(vertexCapacityBytes), vertexHandle.AddrOfPinnedObject(), OpenGlApi.DynamicDraw);
                }
                else
                {
                    api.BufferData(OpenGlApi.ArrayBuffer, new IntPtr(vertexCapacityBytes), IntPtr.Zero, OpenGlApi.DynamicDraw);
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

            ConfigureSkinnedVertexAttributes(api, true);

            // The element binding is VAO state; the remote VAO is bound.
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _remoteAvatarIndexBuffer);
            api.BufferData(OpenGlApi.ElementArrayBuffer, new IntPtr(indexCapacity * sizeof(uint)), IntPtr.Zero, OpenGlApi.DynamicDraw);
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
