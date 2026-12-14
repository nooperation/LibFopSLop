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
    /// Per-cell static geometry cache for spatial rebuilds. A cell entry is valid while the scene's
    /// per-cell serial and bulk epoch are unchanged and the caller allows reuse (the camera has not
    /// moved far enough to change projected LOD or the culling ring). Entries include the cell's own
    /// material definitions, which are re-resolved against the current scene textures on replay.
    /// The base terrain/water geometry is cached separately under a <see cref="WorldStaticBaseKey"/>.
    /// </summary>
    public sealed class WorldStaticCellCache
    {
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
        private WorldStaticCellGeometry? _baseGeometry;
        private WorldStaticBaseKey _baseKey;
        private bool _hasBase;

        public long Hits => Interlocked.Read(ref _hits);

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

                return bytes;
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

        public void Reset()
        {
            Array.Clear(_cells);
            _baseGeometry = null;
            _hasBase = false;
            _epoch = long.MinValue;
            _generation = -1;
            Interlocked.Exchange(ref _hits, 0);
            Interlocked.Exchange(ref _misses, 0);
        }

        /// <summary>
        /// Clears entries built for another scene epoch. Called at the start of a static build.
        /// </summary>
        internal void BeginBuild(long epoch, long generation)
        {
            if (_epoch == epoch && _generation == generation)
            {
                return;
            }

            Array.Clear(_cells);
            _baseGeometry = null;
            _hasBase = false;
            _epoch = epoch;
            _generation = generation;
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
