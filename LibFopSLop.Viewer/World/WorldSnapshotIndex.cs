using System.Numerics;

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
        private sealed record LocalIdIndex(IReadOnlyList<WorldSceneObject> Source, WorldLocalIdIndex Index);

        private sealed record IdIndex(IReadOnlyList<WorldSceneObject> Source, Dictionary<Guid, WorldSceneObject> Index);

        private sealed record TerrainIndex(IReadOnlyList<WorldTerrainPatch> Source, Dictionary<(int X, int Y), WorldTerrainPatch> Index);

        private static readonly Lock s_gate = new();
        private static LocalIdIndex? s_localIdIndex;
        private static IdIndex? s_idIndex;
        private static TerrainIndex? s_terrainIndex;

        /// <summary>
        /// Memoized parent-chain rigid transforms for one snapshot. A position-to-slot map (4 bytes per
        /// object, allocated on the first store) points into densely appended 256-matrix chunks (16 KB), so a
        /// build that resolves a few scattered objects stays small and a full static build costs ~68 bytes per
        /// object, all below the large object heap. A per-entry <c>ConcurrentDictionary</c> node was ~100 bytes
        /// (48 MB per 21 s of streaming); chunks indexed by position allocated every chunk a sparse build
        /// touched. A slot is published only after its matrix is written; racing writers of one position
        /// waste a slot but store the same value.
        /// </summary>
        internal sealed class TransformCache(WorldLocalIdIndex index)
        {
            // Linksets nest one level and attachments a few more; anything deeper is a parent cycle.
            private const int MaximumChainDepth = 64;
            private const int ChunkShift = 8;
            private const int ChunkMask = (1 << ChunkShift) - 1;

            // Per-thread chain scratch: a fresh List per resolve was ~2.5 MB/s of garbage, because every new
            // snapshot starts an empty cache and re-resolves the whole scene. Position -1 is an object that is
            // not this snapshot's (never memoized).
            [ThreadStatic]
            private static List<(int Position, WorldSceneObject Object, Matrix4x4 Local)>? t_chain;

            // One spare chunk absorbs slots wasted by racing writers; past it a result is simply not memoized.
            private readonly Matrix4x4[]?[] _chunks = new Matrix4x4[]?[((index.Source.Count + ChunkMask) >> ChunkShift) + 1];
            private int[]? _slotByPosition;
            private int _lastSlot = -1;

            /// <summary>
            /// Local ids of children, attachments and seated avatars whose parent chain does not reach a
            /// root in this snapshot (a parent has not streamed yet, or the chain cycles). Computed once
            /// when the index is published; null when the snapshot has none.
            /// </summary>
            public HashSet<uint>? OrphanLocalIds { get; init; }

            public bool TryResolve(WorldSceneObject worldObject, out Matrix4x4 transform)
            {
                if (TryComputeRigid(worldObject, out var rigid) == false)
                {
                    transform = default;
                    return false;
                }

                transform = Matrix4x4.CreateScale(worldObject.Scale) * rigid;
                return true;
            }

            private bool TryGetRigid(int position, out Matrix4x4 rigid)
            {
                var map = Volatile.Read(ref _slotByPosition);
                var slot = map is null ? -1 : Volatile.Read(ref map[position]) - 1;
                if (slot >= 0)
                {
                    rigid = _chunks[slot >> ChunkShift]![slot & ChunkMask];
                    return true;
                }

                rigid = default;
                return false;
            }

            private void StoreRigid(int position, in Matrix4x4 rigid)
            {
                var map = Volatile.Read(ref _slotByPosition);
                if (map is null)
                {
                    var createdMap = new int[index.Source.Count];
                    map = Interlocked.CompareExchange(ref _slotByPosition, createdMap, null) ?? createdMap;
                }

                if (Volatile.Read(ref map[position]) != 0)
                {
                    return;
                }

                var slot = Interlocked.Increment(ref _lastSlot);
                if ((slot >> ChunkShift) >= _chunks.Length)
                {
                    return;
                }

                ref var chunkSlot = ref _chunks[slot >> ChunkShift];
                var chunk = Volatile.Read(ref chunkSlot);
                if (chunk is null)
                {
                    var created = new Matrix4x4[1 << ChunkShift];
                    chunk = Interlocked.CompareExchange(ref chunkSlot, created, null) ?? created;
                }

                chunk[slot & ChunkMask] = rigid;
                Volatile.Write(ref map[position], slot + 1);
            }

            private bool TryComputeRigid(WorldSceneObject worldObject, out Matrix4x4 resolved)
            {
                // Walk up to a memoized ancestor (or a root/missing parent), then compose back down in
                // the same association as SecondLifeCoordinates.ResolveRigidTransform's recursion. An object
                // from another snapshot resolves against this one's ancestors without being memoized.
                var position = index.TryGetPosition(worldObject.LocalId, out var found)
                    && ReferenceEquals(index.ObjectAt(found), worldObject)
                    ? found
                    : -1;
                if (position >= 0 && TryGetRigid(position, out resolved) == true)
                {
                    return true;
                }

                var chain = t_chain ??= new List<(int, WorldSceneObject, Matrix4x4)>(8);
                chain.Clear();
                var current = worldObject;
                var hasParentRigid = false;
                var parentRigid = Matrix4x4.Identity;
                while (true)
                {
                    if (chain.Count > 0 && TryGetRigid(position, out parentRigid) == true)
                    {
                        hasParentRigid = true;
                        break;
                    }

                    if (chain.Count >= MaximumChainDepth)
                    {
                        chain.Clear();
                        resolved = default;
                        return false;
                    }

                    var local = Matrix4x4.CreateFromQuaternion(current.Rotation)
                        * Matrix4x4.CreateTranslation(current.Position);
                    chain.Add((position, current, local));
                    if (current.ParentLocalId == 0
                        || index.TryGetPosition(current.ParentLocalId, out position) == false)
                    {
                        break;
                    }

                    current = index.ObjectAt(position);
                }

                var rigid = parentRigid;
                for (var entryIndex = chain.Count - 1; entryIndex >= 0; entryIndex--)
                {
                    var (entryPosition, _, entryLocal) = chain[entryIndex];
                    rigid = entryIndex == chain.Count - 1 && hasParentRigid == false
                        ? entryLocal
                        : entryLocal * rigid;
                    if (entryPosition >= 0)
                    {
                        StoreRigid(entryPosition, rigid);
                    }
                }

                chain.Clear();
                resolved = rigid;
                return true;
            }
        }

        public static bool TryResolveObjectTransform(
            WorldSceneObject worldObject,
            IReadOnlyDictionary<uint, WorldSceneObject> byLocalId,
            out Matrix4x4 transform)
        {
            if (byLocalId is WorldLocalIdIndex { Transforms: { } cache })
            {
                return cache.TryResolve(worldObject, out transform);
            }

            transform = default;
            return false;
        }

        /// <summary>
        /// True when a child, attachment or seated avatar's parent chain does not reach a root in this
        /// snapshot: a parent has not streamed yet (or was removed) or the chain cycles. Such objects
        /// must not be drawn, picked or lit, because their stored transform is parent-relative and
        /// would land near the region origin. Mirrors <c>LLViewerObjectList::orphanize</c>, which hides
        /// orphans with FORCE_INVISIBLE until <c>findOrphans</c> re-parents them. O(1) for the shared
        /// snapshot dictionary; other dictionaries walk the chain.
        /// </summary>
        public static bool IsOrphan(WorldSceneObject worldObject, IReadOnlyDictionary<uint, WorldSceneObject> byLocalId)
        {
            if (worldObject.ParentLocalId == 0)
            {
                return false;
            }

            if (byLocalId is WorldLocalIdIndex { Transforms: { } cache })
            {
                return cache.OrphanLocalIds is { } orphans && orphans.Contains(worldObject.LocalId);
            }

            return HasCompleteParentChain(worldObject, byLocalId) == false;
        }

        /// <summary>Walks the parent chain; false when an ancestor is missing or the chain cycles.</summary>
        internal static bool HasCompleteParentChain(WorldSceneObject worldObject, IReadOnlyDictionary<uint, WorldSceneObject> byLocalId)
        {
            var current = worldObject;
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.ParentLocalId == 0)
                {
                    return true;
                }

                if (byLocalId.TryGetValue(current.ParentLocalId, out var parent) == false)
                {
                    return false;
                }

                current = parent;
            }

            return false;
        }

        private static HashSet<uint>? FindOrphans(IReadOnlyList<WorldSceneObject> source, WorldLocalIdIndex index)
        {
            HashSet<uint>? orphans = null;
            foreach (var worldObject in source)
            {
                if (worldObject.ParentLocalId != 0 && HasCompleteParentChain(worldObject, index) == false)
                {
                    (orphans ??= []).Add(worldObject.LocalId);
                }
            }

            return orphans;
        }

        /// <summary>For a view that is closed: the indexes keep every object of the last scene.</summary>
        internal static void Forget()
        {
            lock (s_gate)
            {
                Volatile.Write(ref s_localIdIndex, null);
                Volatile.Write(ref s_idIndex, null);
                Volatile.Write(ref s_terrainIndex, null);
            }
        }

        public static WorldLocalIdIndex ObjectsByLocalId(WorldSceneSnapshot scene)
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

                var index = new WorldLocalIdIndex(source);
                index.Transforms = new TransformCache(index) { OrphanLocalIds = FindOrphans(source, index) };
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
