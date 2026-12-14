using System.Runtime.CompilerServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Terrain geometry for one patch in patch-local vertex indices, reused across static mesh rebuilds.</summary>
    internal sealed record TerrainPatchGeometry(WorldVertex[] Vertices, uint[] Indices);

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
            int materialSlot)
        {
            ArgumentNullException.ThrowIfNull(vertices);
            ArgumentNullException.ThrowIfNull(indices);
            ArgumentNullException.ThrowIfNull(patch);
            ArgumentNullException.ThrowIfNull(terrain);

            var key = new TerrainPatchKey(
                patch,
                Compatible(terrain, patch.PatchX - 1, patch.PatchY, patch.Size),
                Compatible(terrain, patch.PatchX + 1, patch.PatchY, patch.Size),
                Compatible(terrain, patch.PatchX, patch.PatchY - 1, patch.Size),
                Compatible(terrain, patch.PatchX, patch.PatchY + 1, patch.Size),
                detailStep,
                materialSlot);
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
                    geometry = WorldMeshBuilder.BuildTerrainPatch(patch, terrain, detailStep, materialSlot);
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
            int MaterialSlot);
    }
}
