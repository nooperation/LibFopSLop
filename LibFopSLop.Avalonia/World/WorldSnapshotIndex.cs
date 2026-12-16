using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;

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
        private static readonly ConditionalWeakTable<Dictionary<uint, WorldSceneObject>, TransformCache> s_transformCaches = new();

        /// <summary>
        /// Memoized parent-chain rigid transforms for one snapshot's shared local-id dictionary. The
        /// dictionary keeps its entries small (only queried objects), so overlay builders touching a
        /// few objects do not pay for the whole scene while static cell workers reuse the same chains.
        /// </summary>
        private sealed class TransformCache(Dictionary<uint, WorldSceneObject> objectsByLocalId)
        {
            // Linksets nest one level and attachments a few more; anything deeper is a parent cycle.
            private const int MaximumChainDepth = 64;

            // Per-thread chain scratch: a fresh List/HashSet per resolve was ~2.5 MB/s of garbage, because
            // every new snapshot starts an empty cache and re-resolves the whole scene.
            [ThreadStatic]
            private static List<(WorldSceneObject Object, Matrix4x4 Local)>? t_chain;

            private readonly ConcurrentDictionary<uint, (WorldSceneObject Object, Matrix4x4 Rigid)> _rigid = new();

            /// <summary>
            /// Local ids of children, attachments and seated avatars whose parent chain does not reach a
            /// root in this snapshot (a parent has not streamed yet, or the chain cycles). Computed once
            /// when the index is published; null when the snapshot has none.
            /// </summary>
            public HashSet<uint>? OrphanLocalIds { get; init; }

            public bool TryResolve(WorldSceneObject worldObject, out Matrix4x4 transform)
            {
                if (_rigid.TryGetValue(worldObject.LocalId, out var cached) == false
                    || ReferenceEquals(cached.Object, worldObject) == false)
                {
                    if (TryComputeRigid(worldObject, out cached) == false)
                    {
                        transform = default;
                        return false;
                    }
                }

                transform = Matrix4x4.CreateScale(worldObject.Scale) * cached.Rigid;
                return true;
            }

            private bool TryComputeRigid(
                WorldSceneObject worldObject,
                out (WorldSceneObject Object, Matrix4x4 Rigid) resolved)
            {
                // Walk up to a memoized ancestor (or a root/missing parent), then compose back down in
                // the same association as SecondLifeCoordinates.ResolveRigidTransform's recursion.
                var chain = t_chain ??= new List<(WorldSceneObject Object, Matrix4x4 Local)>(8);
                chain.Clear();
                var current = worldObject;
                var hasParentRigid = false;
                var parentRigid = Matrix4x4.Identity;
                while (true)
                {
                    if (_rigid.TryGetValue(current.LocalId, out var cached) == true)
                    {
                        if (ReferenceEquals(cached.Object, current) == false)
                        {
                            resolved = default;
                            return false;
                        }

                        parentRigid = cached.Rigid;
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
                    chain.Add((current, local));
                    if (current.ParentLocalId == 0
                        || objectsByLocalId.TryGetValue(current.ParentLocalId, out current) == false)
                    {
                        break;
                    }
                }

                var rigid = parentRigid;
                for (var index = chain.Count - 1; index >= 0; index--)
                {
                    var (entryObject, entryLocal) = chain[index];
                    if (index == chain.Count - 1 && hasParentRigid == false)
                    {
                        rigid = entryLocal;
                    }
                    else
                    {
                        rigid = entryLocal * rigid;
                    }

                    _rigid[entryObject.LocalId] = (entryObject, rigid);
                }

                chain.Clear();

                resolved = (worldObject, rigid);
                return true;
            }
        }

        public static bool TryResolveObjectTransform(
            WorldSceneObject worldObject,
            IReadOnlyDictionary<uint, WorldSceneObject> byLocalId,
            out Matrix4x4 transform)
        {
            if (byLocalId is Dictionary<uint, WorldSceneObject> shared
                && s_transformCaches.TryGetValue(shared, out var cache) == true)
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

            if (byLocalId is Dictionary<uint, WorldSceneObject> shared
                && s_transformCaches.TryGetValue(shared, out var cache) == true)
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

        private static HashSet<uint>? FindOrphans(IReadOnlyList<WorldSceneObject> source, Dictionary<uint, WorldSceneObject> index)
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

                s_transformCaches.Add(index, new TransformCache(index) { OrphanLocalIds = FindOrphans(source, index) });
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
