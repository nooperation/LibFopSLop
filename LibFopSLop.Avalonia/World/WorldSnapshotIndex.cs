namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Thread-local lookup tables for mesh builders. Each build consumes these only for the duration of one
    /// call, so one dictionary per worker thread removes the per-build ToDictionary allocation. The entries
    /// stay referenced until the next build on that thread clears them.
    /// </summary>
    internal static class WorldSnapshotIndex
    {
        [ThreadStatic]
        private static Dictionary<uint, WorldSceneObject>? t_objectsByLocalId;

        [ThreadStatic]
        private static Dictionary<(int X, int Y), WorldTerrainPatch>? t_terrainByCoordinate;

        public static Dictionary<uint, WorldSceneObject> ObjectsByLocalId(WorldSceneSnapshot scene)
        {
            ArgumentNullException.ThrowIfNull(scene);
            var index = t_objectsByLocalId;
            if (index is null)
            {
                index = new Dictionary<uint, WorldSceneObject>(scene.Objects.Count);
                t_objectsByLocalId = index;
            }
            else
            {
                index.EnsureCapacity(scene.Objects.Count);
                index.Clear();
            }

            foreach (var worldObject in scene.Objects)
            {
                index[worldObject.LocalId] = worldObject;
            }

            return index;
        }

        public static Dictionary<(int X, int Y), WorldTerrainPatch> TerrainByCoordinate(WorldSceneSnapshot scene)
        {
            ArgumentNullException.ThrowIfNull(scene);
            var index = t_terrainByCoordinate;
            if (index is null)
            {
                index = new Dictionary<(int X, int Y), WorldTerrainPatch>(scene.Terrain.Count);
                t_terrainByCoordinate = index;
            }
            else
            {
                index.EnsureCapacity(scene.Terrain.Count);
                index.Clear();
            }

            foreach (var patch in scene.Terrain)
            {
                index[(patch.PatchX, patch.PatchY)] = patch;
            }

            return index;
        }
    }
}
