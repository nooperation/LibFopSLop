namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// One avatar's contiguous vertex slice of an avatar overlay mesh. <see cref="ContentKey"/> is the cached
    /// bind-pose fragment the slice was copied from (compared by reference); null marks content that is rebuilt
    /// on every overlay build (animated or uncached avatars, region-space attachments), which is never reused.
    /// </summary>
    public readonly record struct WorldAvatarMeshSegment(Guid AvatarId, int RootIndex, int VertexStart, int VertexCount, object? ContentKey);

    /// <summary>
    /// The part of a draw batch the arena bookkeeping needs: its avatar root, index range and the material it
    /// draws with. A resident segment is reused only when each batch keeps its count and material, so two
    /// equal-sized batches that swap order cannot draw each other's triangles (A9).
    /// </summary>
    public readonly record struct WorldAvatarBatchRange(int SkinRoot, int StartIndex, int IndexCount, object? Material = null);

    /// <summary>
    /// How one overlay upload maps onto the shared remote-avatar GPU arena: which segment every batch belongs
    /// to, which segments keep their resident ranges and which need fresh ranges, and (after a commit) the
    /// absolute arena index start of every batch.
    /// </summary>
    internal sealed class WorldAvatarArenaPlan
    {
        public bool Valid { get; init; }

        public string? InvalidReason { get; init; }

        public WorldAvatarMeshSegment[] Segments { get; init; } = [];

        /// <summary>Mesh batch indexes per segment, in mesh (draw) order.</summary>
        public int[][] SegmentBatches { get; init; } = [];

        public int[] SegmentIndexCounts { get; init; } = [];

        /// <summary>True for segments whose content must be written this upload.</summary>
        public bool[] Upload { get; init; } = [];

        internal WorldAvatarArenaResidency.Entry?[] Reuse { get; init; } = [];

        /// <summary>Arena vertex start per segment: placed (uploads) or resident (reuses).</summary>
        public long[] VertexStarts { get; init; } = [];

        /// <summary>Arena index block start per uploaded segment.</summary>
        public long[] IndexStarts { get; init; } = [];

        /// <summary>Absolute arena index start per mesh batch; filled by a commit.</summary>
        public int[] BatchGpuStarts { get; init; } = [];

        /// <summary>Mesh index start per batch, as built.</summary>
        public int[] BatchStartIndexes { get; init; } = [];

        /// <summary>Index count per batch.</summary>
        public int[] BatchIndexCounts { get; init; } = [];

        /// <summary>Material per batch (null when the caller does not supply one).</summary>
        public object?[] BatchMaterials { get; init; } = [];

        public int UploadSegments { get; init; }

        public int ReusedSegments { get; init; }

        public long UploadVertices { get; init; }

        public long UploadIndices { get; init; }

        public long TotalVertices { get; init; }

        public long TotalIndices { get; init; }

        public bool Repacked { get; internal set; }

        public bool Placed { get; internal set; }
    }

    /// <summary>
    /// CPU bookkeeping for the shared remote-avatar arena: one vertex range and per-batch index ranges for each
    /// resident avatar segment, keyed by the fragment the segment was built from. An unchanged avatar keeps its
    /// ranges across overlay rebuilds; a changed one gets fresh ranges, and the ranges it replaced are freed only
    /// <see cref="FreeDelayFrames"/> frames later so a write never lands in storage a frame still in flight reads.
    /// A repack lays the whole mesh out exactly as it was built (vertex and index offsets equal the mesh's own),
    /// which lets the GPU side re-specify both buffers in one call each, like the old single-buffer upload.
    /// No GL here: the viewport performs the writes the plan describes.
    /// </summary>
    internal sealed class WorldAvatarArenaResidency
    {
        public const int DefaultFreeDelayFrames = 3;

        /// <summary>One resident segment: its vertex range and the index range of each of its batches.</summary>
        internal sealed class Entry
        {
            public object? Key;
            public long VertexStart;
            public int VertexCount;
            public long[] BatchStarts = [];
            public int[] BatchCounts = [];
            public object?[] BatchMaterials = [];
            public bool Live;
        }

        private readonly record struct PendingFree(Entry Retired, long RetiredFrame);

        private readonly Dictionary<object, Entry> _byKey = new(ReferenceEqualityComparer.Instance);
        private readonly List<Entry> _entries = [];
        private readonly List<PendingFree> _pending = [];
        private WorldRangeAllocator? _vertices;
        private WorldRangeAllocator? _indices;
        private IReadOnlyDictionary<object, int>? _residentSnapshot;

        public WorldAvatarArenaResidency(int freeDelayFrames = DefaultFreeDelayFrames)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(freeDelayFrames);
            FreeDelayFrames = freeDelayFrames;
        }

        public int FreeDelayFrames { get; }

        public long Frame { get; private set; }

        /// <summary>False until the first repack sizes the arena, and again after <see cref="Clear"/>.</summary>
        public bool HasStorage => _vertices is not null && _indices is not null;

        public long VertexCapacity => _vertices?.Capacity ?? 0;

        public long VerticesUsed => _vertices?.Used ?? 0;

        public int VertexFreeRanges => _vertices?.FreeRangeCount ?? 0;

        public long IndexCapacity => _indices?.Capacity ?? 0;

        public long IndicesUsed => _indices?.Used ?? 0;

        public int IndexFreeRanges => _indices?.FreeRangeCount ?? 0;

        public int ResidentSegments => _entries.Count;

        public int PendingFrees => _pending.Count;

        /// <summary>
        /// Immutable snapshot of the resident content keys and their vertex counts, republished by every commit
        /// and cleared with the storage. Safe to read from any thread: a build worker uses it to skip packing
        /// vertices whose bytes are already resident (see <see cref="SelectSkippablePacking"/>).
        /// </summary>
        public IReadOnlyDictionary<object, int>? ResidentVertexCounts => Volatile.Read(ref _residentSnapshot);

        /// <summary>
        /// Chooses the segments of a built overlay whose vertices a build worker may leave unpacked because the
        /// same content (by key) with the same vertex count is resident and the upload is expected to be
        /// incremental. Null means pack everything: nothing resident, no segment matches, the segments do not
        /// tile the vertices, or the changed share exceeds <paramref name="repackFraction"/> (a repack writes the
        /// whole mesh). The prediction is only an optimization: the uploader packs any skipped segment it turns
        /// out to need (stale snapshot, repack, invalid plan) before writing it.
        /// </summary>
        public static bool[]? SelectSkippablePacking(
            IReadOnlyList<WorldAvatarMeshSegment> segments,
            int totalVertices,
            IReadOnlyDictionary<object, int>? resident,
            double repackFraction)
        {
            ArgumentNullException.ThrowIfNull(segments);
            if (resident is null || resident.Count == 0 || segments.Count == 0)
            {
                return null;
            }

            var skip = new bool[segments.Count];
            var seenKeys = new HashSet<object>(ReferenceEqualityComparer.Instance);
            long expectedVertex = 0;
            long changedVertices = 0;
            var any = false;
            for (var index = 0; index < segments.Count; index++)
            {
                var segment = segments[index];
                if (segment.VertexStart != expectedVertex || segment.VertexCount < 0)
                {
                    return null;
                }

                expectedVertex += segment.VertexCount;
                if (segment.VertexCount > 0
                    && segment.ContentKey is { } key
                    && seenKeys.Add(key) == true
                    && resident.TryGetValue(key, out var residentCount) == true
                    && residentCount == segment.VertexCount)
                {
                    skip[index] = true;
                    any = true;
                    continue;
                }

                changedVertices += segment.VertexCount;
            }

            if (any == false || expectedVertex != totalVertices)
            {
                return null;
            }

            if (totalVertices > 0 && changedVertices > totalVertices * repackFraction)
            {
                return null;
            }

            return skip;
        }

        /// <summary>Capacity a repack reserves: 1.5x the live size so later per-avatar uploads fit without a repack.</summary>
        public static long RepackCapacity(long used, long minimum)
        {
            return Math.Max(minimum, used + (used / 2));
        }

        /// <summary>
        /// Rebases one batch's mesh indices from the segment's mesh vertex start to its arena vertex start.
        /// False when an index points outside the segment (the segment table does not describe the mesh).
        /// </summary>
        public static bool TryRebaseIndices(ReadOnlySpan<uint> source, Span<uint> destination, uint segmentStart, uint segmentCount, uint arenaStart)
        {
            if (destination.Length < source.Length)
            {
                return false;
            }

            for (var index = 0; index < source.Length; index++)
            {
                var local = source[index] - segmentStart;
                if (local >= segmentCount)
                {
                    return false;
                }

                destination[index] = arenaStart + local;
            }

            return true;
        }

        /// <summary>Starts a new render frame and returns retired ranges whose delay has elapsed.</summary>
        public void AdvanceFrame()
        {
            Frame++;
            if (_pending.Count == 0 || _vertices is null || _indices is null)
            {
                return;
            }

            var kept = 0;
            for (var index = 0; index < _pending.Count; index++)
            {
                var pending = _pending[index];
                if (Frame - pending.RetiredFrame >= FreeDelayFrames)
                {
                    FreeEntry(pending.Retired);
                    continue;
                }

                _pending[kept++] = pending;
            }

            _pending.RemoveRange(kept, _pending.Count - kept);
        }

        /// <summary>Forgets every range: the buffers were re-specified outside the arena or deleted.</summary>
        public void Clear()
        {
            _vertices = null;
            _indices = null;
            _entries.Clear();
            _byKey.Clear();
            _pending.Clear();
            Volatile.Write(ref _residentSnapshot, null);
        }

        /// <summary>
        /// Maps a built overlay onto the arena. Invalid (use the whole-buffer upload) when the segments do not
        /// tile the vertices, the batches do not tile the indices in order, or a batch's root has no segment.
        /// </summary>
        public WorldAvatarArenaPlan Plan(
            IReadOnlyList<WorldAvatarMeshSegment> segments,
            IReadOnlyList<WorldAvatarBatchRange> batches,
            int totalVertices,
            int totalIndices)
        {
            ArgumentNullException.ThrowIfNull(segments);
            ArgumentNullException.ThrowIfNull(batches);

            var segmentArray = new WorldAvatarMeshSegment[segments.Count];
            var segmentByRoot = new Dictionary<int, int>(segments.Count);
            long expectedVertex = 0;
            for (var index = 0; index < segments.Count; index++)
            {
                var segment = segments[index];
                if (segment.VertexStart != expectedVertex || segment.VertexCount < 0)
                {
                    return Invalid("segments do not tile the vertices");
                }

                if (segmentByRoot.TryAdd(segment.RootIndex, index) == false)
                {
                    return Invalid("duplicate segment root");
                }

                expectedVertex += segment.VertexCount;
                segmentArray[index] = segment;
            }

            if (expectedVertex != totalVertices)
            {
                return Invalid("segments do not cover the vertices");
            }

            var batchLists = new List<int>?[segmentArray.Length];
            var indexCounts = new int[segmentArray.Length];
            var batchStarts = new int[batches.Count];
            var batchCounts = new int[batches.Count];
            var batchMaterials = new object?[batches.Count];
            long expectedIndex = 0;
            for (var index = 0; index < batches.Count; index++)
            {
                var batch = batches[index];
                if (batch.StartIndex != expectedIndex || batch.IndexCount < 0)
                {
                    return Invalid("batches do not tile the indices");
                }

                batchStarts[index] = batch.StartIndex;
                batchCounts[index] = batch.IndexCount;
                batchMaterials[index] = batch.Material;
                expectedIndex += batch.IndexCount;
                if (segmentByRoot.TryGetValue(batch.SkinRoot, out var segmentIndex) == false
                    || segmentArray[segmentIndex].VertexCount == 0)
                {
                    return Invalid("batch root has no segment");
                }

                (batchLists[segmentIndex] ??= new List<int>()).Add(index);
                indexCounts[segmentIndex] += batch.IndexCount;
            }

            if (expectedIndex != totalIndices)
            {
                return Invalid("batches do not cover the indices");
            }

            var segmentBatches = new int[segmentArray.Length][];
            var upload = new bool[segmentArray.Length];
            var reuse = new Entry?[segmentArray.Length];
            var vertexStarts = new long[segmentArray.Length];
            var seenKeys = new HashSet<object>(ReferenceEqualityComparer.Instance);
            var uploadSegments = 0;
            var reusedSegments = 0;
            long uploadVertices = 0;
            long uploadIndices = 0;
            for (var index = 0; index < segmentArray.Length; index++)
            {
                var list = batchLists[index];
                segmentBatches[index] = list is null ? Array.Empty<int>() : list.ToArray();
                vertexStarts[index] = -1;
                if (list is null)
                {
                    // Nothing draws from this segment (a loading cloud, emitters only); it needs no ranges.
                    continue;
                }

                var segment = segmentArray[index];
                var key = segment.ContentKey;
                if (key is not null
                    && seenKeys.Add(key) == true
                    && HasStorage == true
                    && _byKey.TryGetValue(key, out var entry) == true
                    && Matches(entry, segment, segmentBatches[index], batches))
                {
                    reuse[index] = entry;
                    vertexStarts[index] = entry.VertexStart;
                    reusedSegments++;
                    continue;
                }

                upload[index] = true;
                uploadSegments++;
                uploadVertices += segment.VertexCount;
                uploadIndices += indexCounts[index];
            }

            return new WorldAvatarArenaPlan
            {
                Valid = true,
                Segments = segmentArray,
                SegmentBatches = segmentBatches,
                SegmentIndexCounts = indexCounts,
                Upload = upload,
                Reuse = reuse,
                VertexStarts = vertexStarts,
                IndexStarts = new long[segmentArray.Length],
                BatchGpuStarts = new int[batches.Count],
                BatchStartIndexes = batchStarts,
                BatchIndexCounts = batchCounts,
                BatchMaterials = batchMaterials,
                UploadSegments = uploadSegments,
                ReusedSegments = reusedSegments,
                UploadVertices = uploadVertices,
                UploadIndices = uploadIndices,
                TotalVertices = totalVertices,
                TotalIndices = totalIndices,
            };
        }

        /// <summary>
        /// Allocates fresh ranges for every changed segment. Returns false, with nothing allocated, when the
        /// arena has no storage yet, nothing resident survives (one whole upload is cheaper than many partial
        /// writes), the changed share exceeds <paramref name="repackFraction"/>, or free space cannot hold it;
        /// the caller then repacks.
        /// </summary>
        public bool TryPlaceIncremental(WorldAvatarArenaPlan plan, double repackFraction)
        {
            ArgumentNullException.ThrowIfNull(plan);
            if (plan.Valid == false || _vertices is null || _indices is null || plan.ReusedSegments == 0)
            {
                return false;
            }

            if (plan.TotalVertices > 0 && plan.UploadVertices > plan.TotalVertices * repackFraction)
            {
                return false;
            }

            for (var index = 0; index < plan.Segments.Length; index++)
            {
                if (plan.Upload[index] == false)
                {
                    continue;
                }

                var vertexCount = plan.Segments[index].VertexCount;
                var indexCount = plan.SegmentIndexCounts[index];
                if (_vertices.TryAllocate(vertexCount, out var vertexStart) == false)
                {
                    RollBack(plan, index);
                    return false;
                }

                if (_indices.TryAllocate(indexCount, out var indexStart) == false
                    || indexStart + indexCount > int.MaxValue)
                {
                    if (indexStart >= 0)
                    {
                        _indices.Free(indexStart, indexCount);
                    }

                    _vertices.Free(vertexStart, vertexCount);
                    RollBack(plan, index);
                    return false;
                }

                plan.VertexStarts[index] = vertexStart;
                plan.IndexStarts[index] = indexStart;
            }

            plan.Placed = true;
            return true;
        }

        /// <summary>
        /// Records a placed plan after its changed segments were written: reused entries stay, uploaded ones become
        /// resident, entries the new mesh no longer uses retire (freed after the frame delay), and every batch gets
        /// its absolute arena index start.
        /// </summary>
        public void CommitIncremental(WorldAvatarArenaPlan plan)
        {
            ArgumentNullException.ThrowIfNull(plan);
            if (plan.Placed == false)
            {
                throw new InvalidOperationException("The plan was not placed.");
            }

            var live = new List<Entry>(plan.Segments.Length);
            for (var index = 0; index < plan.Segments.Length; index++)
            {
                var batchIndexes = plan.SegmentBatches[index];
                if (batchIndexes.Length == 0)
                {
                    continue;
                }

                var entry = plan.Reuse[index];
                if (entry is null)
                {
                    var segment = plan.Segments[index];
                    var starts = new long[batchIndexes.Length];
                    var counts = new int[batchIndexes.Length];
                    var materials = new object?[batchIndexes.Length];
                    var running = plan.IndexStarts[index];
                    for (var batch = 0; batch < batchIndexes.Length; batch++)
                    {
                        var count = plan.BatchIndexCounts[batchIndexes[batch]];
                        starts[batch] = running;
                        counts[batch] = count;
                        materials[batch] = plan.BatchMaterials[batchIndexes[batch]];
                        running += count;
                    }

                    entry = new Entry
                    {
                        Key = segment.ContentKey,
                        VertexStart = plan.VertexStarts[index],
                        VertexCount = segment.VertexCount,
                        BatchStarts = starts,
                        BatchCounts = counts,
                        BatchMaterials = materials,
                    };
                }

                entry.Live = true;
                live.Add(entry);
                for (var batch = 0; batch < batchIndexes.Length; batch++)
                {
                    plan.BatchGpuStarts[batchIndexes[batch]] = checked((int)entry.BatchStarts[batch]);
                }
            }

            foreach (var entry in _entries)
            {
                if (entry.Live == false)
                {
                    _pending.Add(new PendingFree(entry, Frame));
                }
            }

            ReplaceEntries(live);
        }

        /// <summary>
        /// Re-sizes the arena for a whole-mesh upload: vertex and index offsets equal the mesh's own, retired
        /// ranges are dropped with the old storage, and every drawn segment becomes resident.
        /// </summary>
        public void CommitRepack(WorldAvatarArenaPlan plan, long vertexCapacity, long indexCapacity)
        {
            ArgumentNullException.ThrowIfNull(plan);
            if (plan.Valid == false)
            {
                throw new InvalidOperationException("An invalid plan cannot be committed.");
            }

            ArgumentOutOfRangeException.ThrowIfLessThan(vertexCapacity, plan.TotalVertices);
            ArgumentOutOfRangeException.ThrowIfLessThan(indexCapacity, plan.TotalIndices);
            if (plan.TotalIndices > int.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(plan), "The index count exceeds the draw offset range.");
            }

            _pending.Clear();
            _vertices = new WorldRangeAllocator(vertexCapacity);
            _indices = new WorldRangeAllocator(indexCapacity);
            _vertices.TryAllocate(plan.TotalVertices, out _);
            _indices.TryAllocate(plan.TotalIndices, out _);

            var live = new List<Entry>(plan.Segments.Length);
            for (var index = 0; index < plan.Segments.Length; index++)
            {
                var segment = plan.Segments[index];
                var batchIndexes = plan.SegmentBatches[index];
                if (batchIndexes.Length == 0)
                {
                    // Vertices nothing draws from: hand them straight back.
                    _vertices.Free(segment.VertexStart, segment.VertexCount);
                    plan.VertexStarts[index] = -1;
                    continue;
                }

                var starts = new long[batchIndexes.Length];
                var counts = new int[batchIndexes.Length];
                var materials = new object?[batchIndexes.Length];
                for (var batch = 0; batch < batchIndexes.Length; batch++)
                {
                    var batchIndex = batchIndexes[batch];
                    var start = plan.BatchStartIndexes[batchIndex];
                    starts[batch] = start;
                    counts[batch] = plan.BatchIndexCounts[batchIndex];
                    materials[batch] = plan.BatchMaterials[batchIndex];
                    plan.BatchGpuStarts[batchIndex] = start;
                }

                plan.VertexStarts[index] = segment.VertexStart;
                live.Add(new Entry
                {
                    Key = segment.ContentKey,
                    VertexStart = segment.VertexStart,
                    VertexCount = segment.VertexCount,
                    BatchStarts = starts,
                    BatchCounts = counts,
                    BatchMaterials = materials,
                    Live = true,
                });
            }

            plan.Repacked = true;
            ReplaceEntries(live);
        }

        private void ReplaceEntries(List<Entry> live)
        {
            _entries.Clear();
            _byKey.Clear();
            var snapshot = new Dictionary<object, int>(live.Count, ReferenceEqualityComparer.Instance);
            foreach (var entry in live)
            {
                entry.Live = false;
                _entries.Add(entry);
                if (entry.Key is not null)
                {
                    _byKey[entry.Key] = entry;
                    snapshot[entry.Key] = entry.VertexCount;
                }
            }

            Volatile.Write(ref _residentSnapshot, snapshot);
        }

        private void RollBack(WorldAvatarArenaPlan plan, int failedSegment)
        {
            for (var index = 0; index < failedSegment; index++)
            {
                if (plan.Upload[index] == false)
                {
                    continue;
                }

                _vertices!.Free(plan.VertexStarts[index], plan.Segments[index].VertexCount);
                _indices!.Free(plan.IndexStarts[index], plan.SegmentIndexCounts[index]);
                plan.VertexStarts[index] = -1;
                plan.IndexStarts[index] = 0;
            }
        }

        private void FreeEntry(Entry entry)
        {
            _vertices!.Free(entry.VertexStart, entry.VertexCount);
            for (var index = 0; index < entry.BatchStarts.Length; index++)
            {
                _indices!.Free(entry.BatchStarts[index], entry.BatchCounts[index]);
            }
        }

        /// <summary>
        /// A resident entry still describes the segment when the vertex count and the batch index counts, in
        /// draw order, are unchanged. The content key already pins the bytes: a fragment is never mutated
        /// while it is cached, and a rebuilt fragment is a new instance.
        /// </summary>
        private static bool Matches(Entry entry, WorldAvatarMeshSegment segment, int[] batchIndexes, IReadOnlyList<WorldAvatarBatchRange> batches)
        {
            if (entry.VertexCount != segment.VertexCount || entry.BatchCounts.Length != batchIndexes.Length)
            {
                return false;
            }

            for (var index = 0; index < batchIndexes.Length; index++)
            {
                var batch = batches[batchIndexes[index]];
                if (entry.BatchCounts[index] != batch.IndexCount)
                {
                    return false;
                }

                // A9: equal counts are not enough; the batch must also draw with the same material.
                var residentMaterial = index < entry.BatchMaterials.Length ? entry.BatchMaterials[index] : null;
                if (Equals(residentMaterial, batch.Material) == false)
                {
                    return false;
                }
            }

            return true;
        }

        private static WorldAvatarArenaPlan Invalid(string reason)
        {
            return new WorldAvatarArenaPlan
            {
                Valid = false,
                InvalidReason = reason,
            };
        }
    }
}
