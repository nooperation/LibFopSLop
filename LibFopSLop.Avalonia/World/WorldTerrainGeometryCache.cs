using System.Runtime.CompilerServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Terrain geometry for one patch in patch-local vertex indices, reused across static mesh rebuilds.</summary>
    internal sealed record TerrainPatchGeometry(WorldVertex[] Vertices, uint[] Indices);

    /// <summary>
    /// Per edge, the render stride of a coarser neighbouring patch that the edge is stitched to (0: no stitching). The
    /// finer of two patches places its in-between edge vertices on the coarser one's edge, closing LOD cracks.
    /// </summary>
    internal readonly record struct TerrainEdgeSteps(int West, int East, int South, int North)
    {
        public bool Any => (West | East | South | North) != 0;
    }

    /// <summary>One patch to resolve through <see cref="WorldTerrainGeometryCache.ResolveBatch"/>.</summary>
    internal readonly record struct WorldTerrainPatchRequest(
        WorldTerrainPatch Patch,
        IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> Terrain,
        int DetailStep,
        int MaterialSlot,
        WorldTerrainComposition Composition,
        TerrainEdgeSteps Edges = default);

    /// <summary>
    /// Caches tessellated terrain per patch. Scene rebuilds triggered by camera movement, flexible prims or texture
    /// arrivals used to resample every patch's height field and rebuild its normals and UVs. A patch only depends on
    /// its own heights, its four same-sized neighbours (used for edge normals), the detail step and the material slot,
    /// so an unchanged patch can be replayed from its cached local geometry. Patches are immutable records: an update
    /// arrives as a new patch instance (and new height array), which rekeys the entry.
    /// </summary>
    public sealed class WorldTerrainGeometryCache
    {
        private const int MaximumPatches = 512;

        private readonly Lock _gate = new();
        private readonly Dictionary<TerrainPatchKey, TerrainPatchGeometry> _patches = [];
        private long _hits;
        private long _misses;

        public long Hits
        {
            get
            {
                lock (_gate)
                {
                    return _hits;
                }
            }
        }

        public long Misses
        {
            get
            {
                lock (_gate)
                {
                    return _misses;
                }
            }
        }

        public int PatchCount
        {
            get
            {
                lock (_gate)
                {
                    return _patches.Count;
                }
            }
        }

        /// <summary>Diagnostics: managed bytes retained by the cached patch vertex/index arrays.</summary>
        public long CachedBytes
        {
            get
            {
                lock (_gate)
                {
                    long bytes = 0;
                    foreach (var geometry in _patches.Values)
                    {
                        bytes += geometry.Vertices.LongLength * Unsafe.SizeOf<WorldVertex>()
                            + geometry.Indices.LongLength * sizeof(uint);
                    }

                    return bytes;
                }
            }
        }

        public void Append(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldTerrainPatch patch,
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
            int detailStep,
            int materialSlot,
            WorldTerrainComposition composition)
        {
            ArgumentNullException.ThrowIfNull(vertices);
            ArgumentNullException.ThrowIfNull(indices);
            ArgumentNullException.ThrowIfNull(patch);
            ArgumentNullException.ThrowIfNull(terrain);

            var key = CreateKey(patch, terrain, detailStep, materialSlot, composition);
            TerrainPatchGeometry geometry;
            lock (_gate)
            {
                if (_patches.TryGetValue(key, out var cached) == true)
                {
                    geometry = cached;
                    _hits++;
                }
                else
                {
                    geometry = WorldMeshBuilder.BuildTerrainPatch(patch, terrain, detailStep, materialSlot, composition);
                    if (_patches.Count >= MaximumPatches)
                    {
                        _patches.Clear();
                    }

                    _patches[key] = geometry;
                    _misses++;
                }
            }

            WorldMeshBuilder.AppendTerrainGeometry(vertices, indices, geometry);
        }

        /// <summary>
        /// Resolves a batch of visible patches against the cache, building cache misses in parallel on
        /// free work-budget slots while keeping the returned geometry in request order. Results match
        /// calling <see cref="Append"/> for each request in turn; callers append them deterministically.
        /// </summary>
        internal TerrainPatchGeometry[] ResolveBatch(IReadOnlyList<WorldTerrainPatchRequest> requests)
        {
            ArgumentNullException.ThrowIfNull(requests);
            var count = requests.Count;
            var results = new TerrainPatchGeometry[count];
            if (count == 0)
            {
                return results;
            }

            var keys = new TerrainPatchKey[count];
            var misses = new List<int>();
            lock (_gate)
            {
                for (var index = 0; index < count; index++)
                {
                    var request = requests[index];
                    var key = CreateKey(request.Patch, request.Terrain, request.DetailStep, request.MaterialSlot, request.Composition, request.Edges);
                    keys[index] = key;
                    if (_patches.TryGetValue(key, out var cached) == true)
                    {
                        results[index] = cached;
                        _hits++;
                    }
                    else
                    {
                        misses.Add(index);
                    }
                }
            }

            if (misses.Count > 0)
            {
                if (misses.Count >= 8)
                {
                    // Patch tessellation is independent; split a region/LOD rebuild over free budget
                    // slots while the static build's caller participates.
                    WorldWorkBudget.RunIndexed(
                        misses.Count,
                        missIndex =>
                        {
                            var index = misses[missIndex];
                            var request = requests[index];
                            results[index] = WorldMeshBuilder.BuildTerrainPatch(
                                request.Patch,
                                request.Terrain,
                                request.DetailStep,
                                request.MaterialSlot,
                                request.Composition,
                                request.Edges);
                        },
                        maximumHelpers: 3);
                }
                else
                {
                    foreach (var index in misses)
                    {
                        var request = requests[index];
                        results[index] = WorldMeshBuilder.BuildTerrainPatch(
                            request.Patch,
                            request.Terrain,
                            request.DetailStep,
                            request.MaterialSlot,
                            request.Composition,
                            request.Edges);
                    }
                }

                lock (_gate)
                {
                    foreach (var index in misses)
                    {
                        if (_patches.Count >= MaximumPatches)
                        {
                            _patches.Clear();
                        }

                        _patches[keys[index]] = results[index];
                        _misses++;
                    }
                }
            }

            return results;
        }

        private static TerrainPatchKey CreateKey(
            WorldTerrainPatch patch,
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
            int detailStep,
            int materialSlot,
            WorldTerrainComposition composition,
            TerrainEdgeSteps edges = default)
        {
            return new TerrainPatchKey(
                patch,
                Compatible(terrain, patch.PatchX - 1, patch.PatchY, patch.Size),
                Compatible(terrain, patch.PatchX + 1, patch.PatchY, patch.Size),
                Compatible(terrain, patch.PatchX, patch.PatchY - 1, patch.Size),
                Compatible(terrain, patch.PatchX, patch.PatchY + 1, patch.Size),
                detailStep,
                materialSlot,
                composition,
                edges);
        }

        private static WorldTerrainPatch? Compatible(
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
            int patchX,
            int patchY,
            int size)
        {
            return terrain.TryGetValue((patchX, patchY), out var neighbor) == true && neighbor.Size == size
                ? neighbor
                : null;
        }

        private readonly record struct TerrainPatchKey(
            WorldTerrainPatch Patch,
            WorldTerrainPatch? West,
            WorldTerrainPatch? East,
            WorldTerrainPatch? South,
            WorldTerrainPatch? North,
            int DetailStep,
            int MaterialSlot,
            WorldTerrainComposition Composition,
            TerrainEdgeSteps Edges);
    }
}
