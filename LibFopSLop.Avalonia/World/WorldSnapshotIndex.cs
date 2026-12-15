namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Shared lookup tables for mesh builders, published per immutable snapshot object array. The
    /// arrays are cached by the scene until an object changes, so every build from the same snapshot
    /// (static, flexible, overlays, roster/UI callers on any thread) can read the same dictionary
    /// concurrently. This replaces per-thread caches, which rebuilt a full 15k-entry dictionary (and
    /// the lazily built Guid index for particle targets) whenever a Task.Run build landed on a
    /// different worker thread, and keeps old indexes alive only while a concurrent build uses them.
    /// </summary>
    internal static class WorldSnapshotIndex
    {
        private sealed record LocalIdIndex(IReadOnlyList<WorldSceneObject> Source, Dictionary<uint, WorldSceneObject> Index);

        private sealed record IdIndex(IReadOnlyList<WorldSceneObject> Source, Dictionary<Guid, WorldSceneObject> Index);

        private sealed record TerrainIndex(IReadOnlyList<WorldTerrainPatch> Source, Dictionary<(int X, int Y), WorldTerrainPatch> Index);

        private static readonly Lock s_gate = new();
        private static LocalIdIndex? s_localIdIndex;
        private static IdIndex? s_idIndex;
        private static TerrainIndex? s_terrainIndex;

        public static Dictionary<uint, WorldSceneObject> ObjectsByLocalId(WorldSceneSnapshot scene)
        {
            ArgumentNullException.ThrowIfNull(scene);
            var source = scene.Objects;
            var cached = Volatile.Read(ref s_localIdIndex);
            if (cached is not null && ReferenceEquals(cached.Source, source) == true)
            {
                return cached.Index;
            }

            lock (s_gate)
            {
                cached = s_localIdIndex;
                if (cached is not null && ReferenceEquals(cached.Source, source) == true)
                {
                    return cached.Index;
                }

                var index = new Dictionary<uint, WorldSceneObject>(source.Count);
                foreach (var worldObject in source)
                {
                    index[worldObject.LocalId] = worldObject;
                }

                Volatile.Write(ref s_localIdIndex, new LocalIdIndex(source, index));
                return index;
            }
        }

        public static Dictionary<Guid, WorldSceneObject> ObjectsById(WorldSceneSnapshot scene)
        {
            ArgumentNullException.ThrowIfNull(scene);
            var source = scene.Objects;
            var cached = Volatile.Read(ref s_idIndex);
            if (cached is not null && ReferenceEquals(cached.Source, source) == true)
            {
                return cached.Index;
            }

            lock (s_gate)
            {
                cached = s_idIndex;
                if (cached is not null && ReferenceEquals(cached.Source, source) == true)
                {
                    return cached.Index;
                }

                var index = new Dictionary<Guid, WorldSceneObject>(source.Count);
                foreach (var worldObject in source)
                {
                    index[worldObject.Id] = worldObject;
                }

                Volatile.Write(ref s_idIndex, new IdIndex(source, index));
                return index;
            }
        }

        public static Dictionary<(int X, int Y), WorldTerrainPatch> TerrainByCoordinate(WorldSceneSnapshot scene)
        {
            ArgumentNullException.ThrowIfNull(scene);
            var source = scene.Terrain;
            var cached = Volatile.Read(ref s_terrainIndex);
            if (cached is not null && ReferenceEquals(cached.Source, source) == true)
            {
                return cached.Index;
            }

            lock (s_gate)
            {
                cached = s_terrainIndex;
                if (cached is not null && ReferenceEquals(cached.Source, source) == true)
                {
                    return cached.Index;
                }

                var index = new Dictionary<(int X, int Y), WorldTerrainPatch>(source.Count);
                foreach (var patch in source)
                {
                    index[(patch.PatchX, patch.PatchY)] = patch;
                }

                Volatile.Write(ref s_terrainIndex, new TerrainIndex(source, index));
                return index;
            }
        }
    }
}
