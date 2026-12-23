using System.Numerics;
using System.Runtime.CompilerServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Reusable static geometry for one 32 m region cell. Geometry is baked in render space with material
    /// slot indices local to the cell's <see cref="Materials"/> list. <see cref="LocalIndices"/> is the
    /// already-batched index order (indices into <see cref="Vertices"/>) and <see cref="LocalBatches"/> the
    /// matching batch runs, so replaying a cell skips both tessellation and regrouping; only slot/index
    /// offsets and material alpha re-resolution are applied.
    /// </summary>
    public sealed class WorldStaticCellGeometry
    {
        public WorldStaticCellGeometry(
            WorldVertex[] vertices,
            uint[] localIndices,
            IReadOnlyList<WorldSurfaceMaterial> materials,
            IReadOnlyList<WorldDrawBatch> localBatches,
            Vector3 center,
            float boundsRadius,
            Vector3 cameraPosition,
            WorldPickTable? pickTable = null)
        {
            Vertices = vertices;
            LocalIndices = localIndices;
            Materials = materials;
            LocalBatches = localBatches;
            Center = center;
            BoundsRadius = boundsRadius;
            CameraPosition = cameraPosition;
            PickTable = pickTable;
        }

        public WorldVertex[] Vertices { get; }

        /// <summary>GPU-packed vertices retained from the build (44 bytes each), or null for legacy cells.</summary>
        public byte[]? PackedVertices { get; init; }

        /// <summary>Per-vertex pick tags matching <see cref="PackedVertices"/>.</summary>
        public uint[]? PickTags { get; init; }

        /// <summary>
        /// Identifies the exact bytes of <see cref="PackedVertices"/> (equal serial, equal content); 0 when unknown.
        /// The renderer patches a GPU cell in place only when it holds the content a new assembly was diffed against.
        /// </summary>
        public long VertexContentSerial { get; init; }

        /// <summary>The object table <see cref="PickTags"/> indexes.</summary>
        public IReadOnlyList<WorldPickVertexObject>? PickVertexObjects { get; init; }

        /// <summary>Vertices in the cached cell, whichever storage it uses.</summary>
        public int VertexCount => PackedVertices is { Length: > 0 } packed
            ? packed.Length / WorldVertexPacker.Stride
            : Vertices.Length;

        /// <summary>Batched vertex indices local to <see cref="Vertices"/>.</summary>
        public uint[] LocalIndices { get; }

        public IReadOnlyList<WorldSurfaceMaterial> Materials { get; }

        /// <summary>Batch runs with <see cref="WorldDrawBatch.StartIndex"/> local to <see cref="LocalIndices"/>.</summary>
        public IReadOnlyList<WorldDrawBatch> LocalBatches { get; }

        public Vector3 Center { get; }

        public float BoundsRadius { get; }

        /// <summary>Render-space camera position this geometry's LOD choices were built for.</summary>
        public Vector3 CameraPosition { get; }

        /// <summary>Per-object pick bounds and triangle runs recorded in the batched index order.</summary>
        public WorldPickTable? PickTable { get; }
    }

    /// <summary>
    /// Key for the base terrain/water geometry. Camera X/Y are quantized to 8 m: terrain inclusion and
    /// the water plane only depend on horizontal position, the 48 m culling margin keeps an 8 m shift
    /// from changing any drawn patch, and the water plane extends drawDistance + 32 m so it still covers
    /// the view. TextureRevision invalidates when terrain PBR atlases or legacy detail textures may have
    /// changed.
    /// </summary>
    public readonly record struct WorldStaticBaseKey(
        long Generation,
        long TerrainRevision,
        long TextureRevision,
        float DrawDistance,
        int CameraX,
        int CameraY)
    {
        public static WorldStaticBaseKey Create(
            long generation,
            long terrainRevision,
            long textureRevision,
            float drawDistance,
            Vector3 cameraPosition)
        {
            return new WorldStaticBaseKey(
                generation,
                terrainRevision,
                textureRevision,
                drawDistance,
                (int)MathF.Round(cameraPosition.X / 8f),
                (int)MathF.Round(cameraPosition.Y / 8f));
        }
    }

    /// <summary>
    /// Content key for one object's cached static-cell tessellation. Reference hashes cover immutable
    /// scene records (geometry asset, primitive parameters, face-material list, avatar geometry) that
    /// WorldScene replaces rather than mutates; value fields cover pose, shape, camera-dependent LOD
    /// choices and (for grass) the terrain revision that blade heights depend on. Any change makes the
    /// object tessellate again instead of reusing stale geometry.
    /// </summary>
    public readonly record struct StaticObjectCacheKey(
        Matrix4x4 Transform,
        Guid GeometryAssetId,
        int GeometryLod,
        int GeometryRef,
        int ParametersRef,
        int FaceMaterialsRef,
        int FaceMaterialCount,
        int DuplicateCount,
        int AvatarGeometryRef,
        float Detail,
        int TreeLod,
        int GrassBlades,
        WorldPrimitiveShape Shape,
        byte Variant,
        byte GeometryType,
        byte SculptType,
        Vector4 Color,
        long GrassTerrainRevision,
        float FlatFaceSize = 0f);

    /// <summary>
    /// A contiguous run of triangles in an object's raw index array that share one object-local
    /// material slot, with the bounds and centroid sum of the positions its indices reference. Cells
    /// merge runs into batches without walking triangles again.
    /// </summary>
    public readonly record struct StaticBatchRun(
        int IndexStart,
        int IndexCount,
        int MaterialSlot,
        Vector3 Minimum,
        Vector3 Maximum,
        Vector3 PositionSum,
        int PositionCount);

    /// <summary>
    /// One object's tessellated contribution to a static cell, stored cell-ready: GPU-packed vertices
    /// (world space, planar mapping and legacy UV baking applied), a per-vertex face slot for pick
    /// tags, the raw object-local index array, and index runs grouped by local material slot. A cell
    /// rebuild concatenates these fragments and merges their precomputed run bounds into batches,
    /// without unpacking vertices, re-tessellating, or re-walking triangles.
    /// </summary>
    public sealed class StaticObjectGeometry
    {
        public required StaticObjectCacheKey Key { get; init; }
        public required byte[] PackedVertices { get; init; }
        public required byte[] FaceSlots { get; init; }
        public required uint[] RawIndices { get; init; }
        public required StaticBatchRun[] Runs { get; init; }
        public required WorldSurfaceMaterial[] Materials { get; init; }
        /// <summary>Precomputed <see cref="WorldSurfaceMaterial"/> hash per material, so cell assembly does not rehash ~50 fields per face.</summary>
        public required int[] MaterialHashes { get; init; }
        /// <summary>Hash of the material with alpha auto-resolution applied to Blend (same as <see cref="MaterialHashes"/> when not applicable).</summary>
        public required int[] MaterialBlendHashes { get; init; }
        /// <summary>
        /// Hash of the alpha-tested auto-mask variant (<see cref="WorldSurfaceMaterial.WithAutoAlphaMask"/>)
        /// for materials that may auto-mask (same as <see cref="MaterialHashes"/> when not applicable).
        /// </summary>
        public required int[] MaterialMaskHashes { get; init; }
        public bool HasPick { get; init; }
        public Vector3 PickCenter { get; init; }
        public float PickRadius { get; init; }
        public int PickIndexCount { get; init; }
        public int TreeLod { get; init; }
        public int GrassBlades { get; init; }
        public int BucketX { get; init; }
        public int BucketY { get; init; }
        public int BucketZ { get; init; }
        public Vector3 VertexMinimum { get; init; }
        public Vector3 VertexMaximum { get; init; }
        public long Bytes { get; init; }
        public int VertexCount => FaceSlots.Length;
        public int IndexCount => RawIndices.Length;
    }

    /// <summary>
    /// The fragment sequence and assembled geometry of a cell's last rebuild. When a scene revision
    /// bumps a cell serial but every object still replays the same fragment (and textures / camera
    /// sorting cannot change the result), the cell content is unchanged and the previous assembled
    /// arrays and GPU upload can be reused without copying or re-batching 35 MB of vertices.
    /// </summary>
    public sealed class StaticCellAssembly
    {
        public required (Guid ObjectId, StaticObjectGeometry Geometry)[] Fragments { get; init; }

        public required WorldStaticCellGeometry Geometry { get; init; }

        public required Vector3 CameraPosition { get; init; }

        public required long TextureAlphaRevision { get; init; }

        public required bool HasBlend { get; init; }

        public bool Matches(IReadOnlyList<(Guid ObjectId, StaticObjectGeometry Geometry)> fragments)
        {
            if (Fragments.Length != fragments.Count)
            {
                return false;
            }

            for (var index = 0; index < Fragments.Length; index++)
            {
                if (Fragments[index].ObjectId != fragments[index].ObjectId
                    || ReferenceEquals(Fragments[index].Geometry, fragments[index].Geometry) == false)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Per-cell static geometry cache for spatial rebuilds. A cell entry is valid while the scene's
    /// per-cell serial and bulk epoch are unchanged and the caller allows reuse (the camera has not
    /// moved far enough to change projected LOD or the culling ring). Entries include the cell's own
    /// material definitions, which are re-resolved against the current scene textures on replay.
    /// The base terrain/water geometry is cached separately under a <see cref="WorldStaticBaseKey"/>.
    /// Per-object tessellations are kept separately so a cell invalidated by one new or changed object
    /// only re-tessellates that object; the LRU budget bounds their extra memory.
    /// </summary>
    public sealed class WorldStaticCellCache : LibFopSLop.Avalonia.Services.ITrimmableCache
    {
        /// <summary>Total bytes of per-object tessellations retained across cells.</summary>
        public const long MaximumObjectCacheBytes = 96L * 1024 * 1024;

        private sealed class CellObjectCache(
            Dictionary<Guid, StaticObjectGeometry> entries,
            long bytes,
            long lastUse)
        {
            public Dictionary<Guid, StaticObjectGeometry> Entries { get; } = entries;
            public long Bytes { get; } = bytes;
            public long LastUse { get; set; } = lastUse;
        }

        private readonly CellObjectCache?[] _objectCaches = new CellObjectCache?[WorldScene.StaticCellCount];
        private readonly StaticCellAssembly?[] _assemblies = new StaticCellAssembly?[WorldScene.StaticCellCount];
        private readonly StaticCellBufferPool _bufferPool = new();
        private long _buildSequence;
        private long _assembledFullCells;
        private long _assembledPatchedCells;
        private long _assembledSharedCells;
        private long _objectCacheBytes;
        private long _objectCacheUseSequence;
        private long _objectCacheGeneration = -1;

        private sealed class Entry(long serial, WorldStaticCellGeometry geometry)
        {
            public long Serial { get; } = serial;

            public WorldStaticCellGeometry Geometry { get; } = geometry;
        }

        private readonly Entry?[] _cells = new Entry?[WorldScene.StaticCellCount];
        private long _epoch = long.MinValue;
        private long _generation = -1;
        private long _hits;
        private long _misses;
        private long _objectHits;
        private long _objectMisses;
        private WorldStaticCellGeometry? _baseGeometry;
        private WorldStaticBaseKey _baseKey;
        private bool _hasBase;

        public long Hits => Interlocked.Read(ref _hits);

        /// <summary>
        /// Sequence number of the most recent static build (incremented by every build). Capture it after a
        /// build returns and pass it to <see cref="ReleaseRetiredAssemblyBuffers"/> once that build's mesh
        /// is the only static mesh in use.
        /// </summary>
        public long BuildSequence => Interlocked.Read(ref _buildSequence);

        /// <summary>Exact-length pool for retired cell assembly arrays (see <see cref="StaticCellBufferPool"/>).</summary>
        internal StaticCellBufferPool BufferPool => _bufferPool;

        /// <summary>
        /// Lets cell assemblies reuse the arrays retired at or before <paramref name="buildSequence"/>.
        /// Call only when the mesh produced by that build (or a newer one) is active, every static-cell GPU
        /// upload from older builds has completed or been abandoned, and nothing else (picking snapshots,
        /// selection extraction, a pending prepared build) still holds an older mesh's cell layouts.
        /// Never calling it is safe: retired arrays are then left to the GC and assembly allocates.
        /// </summary>
        public void ReleaseRetiredAssemblyBuffers(long buildSequence) => _bufferPool.Release(buildSequence);

        /// <summary>Diagnostics: retired assembly bytes waiting for <see cref="ReleaseRetiredAssemblyBuffers"/>.</summary>
        public long AssemblyBufferPendingBytes => _bufferPool.PendingBytes;

        /// <summary>Diagnostics: released assembly bytes available for reuse.</summary>
        public long AssemblyBufferPooledBytes => _bufferPool.PooledBytes;

        /// <summary>Diagnostics: assembly arrays served from the pool since the last reset.</summary>
        public long AssemblyBufferRents => _bufferPool.Rents;

        /// <summary>Diagnostics: bytes served from the pool since the last reset (allocations avoided).</summary>
        public long AssemblyBufferRentedBytes => _bufferPool.RentedBytes;

        /// <summary>Cells assembled from scratch (no usable previous assembly) since the last reset.</summary>
        public long AssembledFullCells => Interlocked.Read(ref _assembledFullCells);

        /// <summary>
        /// Cells whose fragment layout (object order and per-fragment sizes) matched the previous assembly,
        /// so unchanged fragment ranges were block-copied from it and only changed fragments rewritten.
        /// </summary>
        public long AssembledPatchedCells => Interlocked.Read(ref _assembledPatchedCells);

        /// <summary>
        /// Cells reassembled with an identical fragment sequence (texture-alpha change only), which share the
        /// previous assembly's immutable vertex, pick-tag and pick-index arrays and only rebuild batches.
        /// </summary>
        public long AssembledSharedCells => Interlocked.Read(ref _assembledSharedCells);

        internal void NoteAssembly(int mode)
        {
            switch (mode)
            {
                case 1:
                    Interlocked.Increment(ref _assembledFullCells);
                    break;
                case 2:
                    Interlocked.Increment(ref _assembledPatchedCells);
                    break;
                case 3:
                    Interlocked.Increment(ref _assembledSharedCells);
                    break;
            }
        }

        /// <summary>Diagnostics: bytes retained by the per-object tessellation caches.</summary>
        public long ObjectCacheBytes => Interlocked.Read(ref _objectCacheBytes);

        /// <summary>Objects replayed from a cell's per-object cache.</summary>
        public long ObjectHits => Interlocked.Read(ref _objectHits);

        /// <summary>Objects tessellated in rebuilt cells.</summary>
        public long ObjectMisses => Interlocked.Read(ref _objectMisses);

        internal void NoteObjectReuse() => Interlocked.Increment(ref _objectHits);

        internal void NoteObjectTessellated() => Interlocked.Increment(ref _objectMisses);

        internal void NoteObjectReuse(long count)
        {
            if (count != 0)
            {
                Interlocked.Add(ref _objectHits, count);
            }
        }

        internal void NoteObjectTessellated(long count)
        {
            if (count != 0)
            {
                Interlocked.Add(ref _objectMisses, count);
            }
        }

        /// <summary>Diagnostics: bytes retained by cached cell geometry and its pick tables.</summary>
        public long CachedBytes
        {
            get
            {
                long bytes = 0;
                foreach (var entry in _cells)
                {
                    if (entry is not null)
                    {
                        bytes += GeometryBytes(entry.Geometry);
                    }
                }

                if (_baseGeometry is not null)
                {
                    bytes += GeometryBytes(_baseGeometry);
                }

                return bytes + Interlocked.Read(ref _objectCacheBytes);
            }
        }

        private static long GeometryBytes(WorldStaticCellGeometry geometry)
        {
            long bytes = (geometry.PackedVertices?.LongLength ?? 0)
                + (geometry.Vertices.LongLength * Unsafe.SizeOf<WorldVertex>())
                + (geometry.LocalIndices.LongLength * sizeof(uint))
                + ((geometry.PickTable?.Indices.LongLength ?? 0) * sizeof(uint))
                + ((geometry.PickTags?.LongLength ?? 0) * sizeof(uint));
            return bytes;
        }

        public long Misses => Interlocked.Read(ref _misses);

        public int CachedCells
        {
            get
            {
                var count = 0;
                foreach (var entry in _cells)
                {
                    if (entry is not null)
                    {
                        count++;
                    }
                }

                return count;
            }
        }

        public WorldStaticCellCache()
        {
            // The cache is owned by the viewport, which does not wire services; registration is weak,
            // so a disposed viewport's cache is still collected.
            LibFopSLop.Avalonia.Services.MemoryBudget.Shared.Register(this);
        }

        // Memory-budget trim request, applied by the build thread at the next BeginBuild: the caches
        // are only touched by the static build, so the budget's timer thread must not mutate them.
        // 0 none, 1 Elevated, 2 Critical.
        private int _pendingTrimLevel;
        private long _deferredTrimBytes;

        /// <summary>Bytes released by memory-budget trims applied at build start.</summary>
        public long DeferredTrimBytes => Interlocked.Read(ref _deferredTrimBytes);

        string LibFopSLop.Avalonia.Services.ITrimmableCache.Name => "staticObjectCache";

        // Losing per-object tessellations only costs CPU on the next rebuild of that cell.
        int LibFopSLop.Avalonia.Services.ITrimmableCache.TrimPriority => 30;

        long LibFopSLop.Avalonia.Services.ITrimmableCache.EstimatedBytes => CachedBytes;

        /// <summary>
        /// Records the request and returns 0; the trim (Elevated: object caches down to half their
        /// budget; Critical: every object cache plus the pooled assembly buffers) runs at the next
        /// build start, on the build thread.
        /// </summary>
        long LibFopSLop.Avalonia.Services.ITrimmableCache.Trim(LibFopSLop.Avalonia.Services.MemoryPressure level)
        {
            var requested = level switch
            {
                LibFopSLop.Avalonia.Services.MemoryPressure.Critical => 2,
                LibFopSLop.Avalonia.Services.MemoryPressure.Elevated => 1,
                _ => 0,
            };
            int current;
            do
            {
                current = Volatile.Read(ref _pendingTrimLevel);
                if (requested <= current)
                {
                    return 0;
                }
            }
            while (Interlocked.CompareExchange(ref _pendingTrimLevel, requested, current) != current);

            return 0;
        }

        /// <summary>Applies a pending memory-budget trim. Build thread only (start of a build).</summary>
        private void ApplyPendingTrim()
        {
            var level = Interlocked.Exchange(ref _pendingTrimLevel, 0);
            if (level == 0)
            {
                return;
            }

            var before = Interlocked.Read(ref _objectCacheBytes);
            var target = level >= 2 ? 0 : MaximumObjectCacheBytes / 2;
            while (Interlocked.Read(ref _objectCacheBytes) > target)
            {
                var victim = -1;
                var oldest = long.MaxValue;
                for (var index = 0; index < _objectCaches.Length; index++)
                {
                    if (_objectCaches[index] is { } candidate && candidate.LastUse < oldest)
                    {
                        oldest = candidate.LastUse;
                        victim = index;
                    }
                }

                if (victim < 0)
                {
                    break;
                }

                var evicted = _objectCaches[victim]!;
                _objectCaches[victim] = null;
                _assemblies[victim] = null;
                Interlocked.Add(ref _objectCacheBytes, -evicted.Bytes);
            }

            if (level >= 2)
            {
                // Pooled retired assembly arrays are only an allocation saving; the GC takes them.
                _bufferPool.Clear();
            }

            var released = before - Interlocked.Read(ref _objectCacheBytes);
            if (released > 0)
            {
                Interlocked.Add(ref _deferredTrimBytes, released);
            }
        }

        public void Reset()
        {
            Array.Clear(_cells);
            Array.Clear(_objectCaches);
            Array.Clear(_assemblies);
            Interlocked.Exchange(ref _objectCacheBytes, 0);
            _objectCacheUseSequence = 0;
            _objectCacheGeneration = -1;
            _baseGeometry = null;
            _hasBase = false;
            _epoch = long.MinValue;
            _generation = -1;
            Interlocked.Exchange(ref _hits, 0);
            Interlocked.Exchange(ref _misses, 0);
            Interlocked.Exchange(ref _objectHits, 0);
            Interlocked.Exchange(ref _objectMisses, 0);
            Interlocked.Exchange(ref _assembledFullCells, 0);
            Interlocked.Exchange(ref _assembledPatchedCells, 0);
            Interlocked.Exchange(ref _assembledSharedCells, 0);
            _bufferPool.Clear();
        }

        /// <summary>
        /// Clears entries built for another scene epoch. Called at the start of a static build.
        /// </summary>
        internal void BeginBuild(long epoch, long generation)
        {
            Interlocked.Increment(ref _buildSequence);
            ApplyPendingTrim();
            if (_epoch == epoch && _generation == generation)
            {
                return;
            }

            Array.Clear(_cells);
            // Object caches are keyed by content (transform, shape, geometry, materials, LOD), not by
            // cell serial, so a cell-epoch bump (MarkAllStaticCells, e.g. a moved/added root) must
            // not discard them; only a new scene generation/region or Reset does.
            if (generation != _objectCacheGeneration)
            {
                Array.Clear(_objectCaches);
                Array.Clear(_assemblies);
                Interlocked.Exchange(ref _objectCacheBytes, 0);
                Interlocked.Exchange(ref _objectHits, 0);
                Interlocked.Exchange(ref _objectMisses, 0);
                _objectCacheUseSequence = 0;
                _objectCacheGeneration = generation;
                // A new region/generation shares no cell sizes with the old one; let the GC take them.
                _bufferPool.Clear();
            }

            _baseGeometry = null;
            _hasBase = false;
            _epoch = epoch;
            _generation = generation;
        }

        /// <summary>
        /// The last geometry stored for a cell, independent of whether its serial or camera LOD is
        /// still valid. Used to pre-size rebuild scratch buffers and to detect identical replays.
        /// </summary>
        internal bool TryGetCachedGeometry(int cell, out WorldStaticCellGeometry geometry)
        {
            if ((uint)cell < (uint)_cells.Length && _cells[cell] is { } entry)
            {
                geometry = entry.Geometry;
                return true;
            }

            geometry = null!;
            return false;
        }

        /// <summary>
        /// Per-object tessellations saved with the last build of this cell, independent of whether the
        /// whole cell is still reusable. Null when nothing was cached or the LRU budget evicted it.
        /// </summary>
        /// <summary>Fragment sequence and assembled geometry from the last build of this cell.</summary>
        internal StaticCellAssembly? GetAssembly(int cell)
        {
            return (uint)cell < (uint)_assemblies.Length ? _assemblies[cell] : null;
        }

        /// <summary>
        /// Whether replaced assemblies' large arrays are retired to the buffer pool. On by default: the
        /// viewport releases them through <see cref="StaticAssemblyReleaseSchedule"/> once the build that
        /// follows the retiring one is active and fully uploaded. Turn it off (diagnostics action
        /// <c>staticAssemblyPool</c>) to leave replaced arrays to the GC; anything already pending is
        /// still released on schedule.
        /// </summary>
        internal bool RetireAssemblyBuffers { get; set; } = true;

        /// <summary>
        /// Publishes a cell's new assembly. Call after <see cref="Store"/> for the same cell so the retire
        /// check sees the cell entry this build left behind. The replaced assembly's large arrays that
        /// neither the new assembly nor the cached cell entry still reference are retired to the buffer
        /// pool under the current <see cref="BuildSequence"/>; they become rentable only after
        /// <see cref="ReleaseRetiredAssemblyBuffers"/>.
        /// </summary>
        internal void StoreAssembly(int cell, StaticCellAssembly assembly)
        {
            if ((uint)cell >= (uint)_assemblies.Length)
            {
                return;
            }

            var previous = _assemblies[cell];
            // S17 guard: a published assembly must never hold an array that is pending or free in the
            // pool, or a later rental would overwrite geometry a mesh still draws (garbage triangles).
            CheckNotPooled(assembly.Geometry);
            _assemblies[cell] = assembly;
            if (RetireAssemblyBuffers == false
                || previous is null
                || ReferenceEquals(previous.Geometry, assembly.Geometry) == true)
            {
                return;
            }

            var sequence = Interlocked.Read(ref _buildSequence);
            var keep = assembly.Geometry;
            var entry = _cells[cell]?.Geometry;
            var old = previous.Geometry;
            RetireIfUnreferenced(sequence, old.PackedVertices, keep, entry);
            RetireIfUnreferenced(sequence, old.PickTags, keep, entry);
            RetireIfUnreferenced(sequence, old.LocalIndices, keep, entry);
            RetireIfUnreferenced(sequence, old.PickTable?.Indices, keep, entry);
        }

        private void RetireIfUnreferenced(
            long sequence,
            Array? buffer,
            WorldStaticCellGeometry keep,
            WorldStaticCellGeometry? entry)
        {
            if (buffer is null
                || buffer.Length == 0
                || References(keep, buffer) == true
                || (entry is not null && References(entry, buffer) == true))
            {
                return;
            }

            if ((buffer is byte[] ? (long)buffer.Length : (long)buffer.Length * sizeof(uint)) >= StaticCellBufferPool.MinimumPooledBytes
                && IsReferencedByAnyCell(buffer) == true)
            {
                // Another cell's live assembly or cache entry still uses this array (S17 guard). Leave it
                // to the GC instead of handing it to a later rental.
                Interlocked.Increment(ref _poolLifetimeViolations);
                System.Diagnostics.Debug.Fail("Static cell assembly array retired while another cell still references it.");
                return;
            }

            _bufferPool.Retire(sequence, buffer);
        }

        private long _poolLifetimeViolations;

        /// <summary>
        /// Diagnostics (S17): times a live assembly was found holding a pooled array, or an array was about
        /// to be retired while another cell still referenced it. Must stay zero; anything else means a mesh
        /// could draw a rented, overwritten vertex or index range.
        /// </summary>
        public long AssemblyPoolLifetimeViolations => Interlocked.Read(ref _poolLifetimeViolations);

        private void CheckNotPooled(WorldStaticCellGeometry geometry)
        {
            if (IsPooled(geometry.PackedVertices)
                || IsPooled(geometry.PickTags)
                || IsPooled(geometry.LocalIndices)
                || IsPooled(geometry.PickTable?.Indices))
            {
                Interlocked.Increment(ref _poolLifetimeViolations);
                System.Diagnostics.Debug.Fail("A published static cell assembly references a pooled array.");
            }
        }

        private bool IsPooled(Array? buffer)
        {
            return buffer is { Length: > 0 } && _bufferPool.Contains(buffer) == true;
        }

        // Scans the 64 cells' assemblies and cache entries; runs at most four times per replaced assembly
        // and only for arrays large enough to pool.
        private bool IsReferencedByAnyCell(Array buffer)
        {
            for (var cell = 0; cell < _assemblies.Length; cell++)
            {
                if ((_assemblies[cell] is { } assembly && References(assembly.Geometry, buffer) == true)
                    || (_cells[cell] is { } cached && References(cached.Geometry, buffer) == true))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>True when any large array of <paramref name="geometry"/> is <paramref name="buffer"/>.</summary>
        internal static bool References(WorldStaticCellGeometry geometry, Array buffer)
        {
            return ReferenceEquals(geometry.PackedVertices, buffer)
                || ReferenceEquals(geometry.PickTags, buffer)
                || ReferenceEquals(geometry.LocalIndices, buffer)
                || ReferenceEquals(geometry.PickTable?.Indices, buffer)
                || ReferenceEquals(geometry.Vertices, buffer);
        }

        internal IReadOnlyDictionary<Guid, StaticObjectGeometry>? GetObjectCache(int cell)
        {
            if ((uint)cell >= (uint)_objectCaches.Length || _objectCaches[cell] is not { } cache)
            {
                return null;
            }

            cache.LastUse = ++_objectCacheUseSequence;
            return cache.Entries;
        }

        /// <summary>
        /// Replaces a cell's object cache and evicts the least recently used other cells until the
        /// total is within <see cref="MaximumObjectCacheBytes"/>. A single cell larger than the budget
        /// is dropped rather than allowing an unbounded allocation.
        /// </summary>
        internal void StoreObjectCache(int cell, Dictionary<Guid, StaticObjectGeometry> entries, long bytes)
        {
            if ((uint)cell >= (uint)_objectCaches.Length)
            {
                return;
            }

            if (_objectCaches[cell] is { } previous)
            {
                _objectCaches[cell] = null;
                Interlocked.Add(ref _objectCacheBytes, -previous.Bytes);
            }

            if (entries.Count == 0 || bytes <= 0 || bytes > MaximumObjectCacheBytes)
            {
                _assemblies[cell] = null;
                return;
            }

            _objectCaches[cell] = new CellObjectCache(entries, bytes, ++_objectCacheUseSequence);
            Interlocked.Add(ref _objectCacheBytes, bytes);
            while (Interlocked.Read(ref _objectCacheBytes) > MaximumObjectCacheBytes)
            {
                var victim = -1;
                var oldest = long.MaxValue;
                for (var index = 0; index < _objectCaches.Length; index++)
                {
                    if (index == cell || _objectCaches[index] is not { } candidate)
                    {
                        continue;
                    }

                    if (candidate.LastUse < oldest)
                    {
                        oldest = candidate.LastUse;
                        victim = index;
                    }
                }

                if (victim < 0)
                {
                    break;
                }

                var evicted = _objectCaches[victim]!;
                _objectCaches[victim] = null;
                _assemblies[victim] = null;
                Interlocked.Add(ref _objectCacheBytes, -evicted.Bytes);
            }
        }

        internal bool TryGetBase(WorldStaticBaseKey key, out WorldStaticCellGeometry geometry)
        {
            if (_hasBase == true && _baseKey.Equals(key) == true)
            {
                geometry = _baseGeometry!;
                return true;
            }

            geometry = null!;
            return false;
        }

        internal void StoreBase(WorldStaticBaseKey key, WorldStaticCellGeometry geometry)
        {
            _baseKey = key;
            _baseGeometry = geometry;
            _hasBase = true;
        }

        /// <summary>
        /// Reuses a cell when its serial is unchanged and the camera's distance to the cell centre has not
        /// shifted enough to change the baked LOD choices. <paramref name="cameraPosition"/> is render space,
        /// matching <see cref="WorldStaticCellGeometry.Center"/>.
        /// </summary>
        internal bool TryGet(int cell, long serial, Vector3 cameraPosition, out WorldStaticCellGeometry geometry)
        {
            if ((uint)cell < (uint)_cells.Length
                && _cells[cell] is { } entry
                && entry.Serial == serial
                && (entry.Geometry.VertexCount == 0 || IsCameraCloseEnough(entry.Geometry, cameraPosition) == true))
            {
                Interlocked.Increment(ref _hits);
                geometry = entry.Geometry;
                if ((uint)cell < (uint)_objectCaches.Length && _objectCaches[cell] is { } objectCache)
                {
                    // Keep an active cell's object cache from being evicted while the cell itself is
                    // being replayed whole.
                    objectCache.LastUse = ++_objectCacheUseSequence;
                }

                return true;
            }

            Interlocked.Increment(ref _misses);
            geometry = null!;
            return false;
        }

        private static bool IsCameraCloseEnough(WorldStaticCellGeometry geometry, Vector3 cameraPosition)
        {
            var previousDistance = Vector3.Distance(geometry.CameraPosition, geometry.Center);
            var currentDistance = Vector3.Distance(cameraPosition, geometry.Center);
            // Cell geometry bakes distance-dependent LOD. The old additive tolerance (4 m or 15%)
            // invalidated essentially every cell beyond ~27 m on a 48 m camera-margin rebuild, so a
            // walk re-tessellated most of the region. A smooth multiplicative band (25%) reuses far
            // cells across the move while still re-tessellating the near cells where a distance change
            // visibly changes LOD. A step bucket was worse: a tiny move that crossed a boundary threw
            // the cell away even when its LOD band had not meaningfully changed.
            var near = MathF.Min(previousDistance, currentDistance);
            var far = MathF.Max(previousDistance, currentDistance);
            return far - near <= 4f || far <= near * 1.25f;
        }

        internal void Store(int cell, long serial, WorldStaticCellGeometry geometry)
        {
            if ((uint)cell < (uint)_cells.Length)
            {
                _cells[cell] = new Entry(serial, geometry);
            }
        }
    }
}
