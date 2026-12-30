using System.Numerics;
using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Low-poly stand-in bodies for remote avatars beyond the full-overlay limit (RenderAvatarMaxNonImpostors).
    /// The full skinned body, attachments and animation are skipped for these peers; a cheap mannequin built from the
    /// existing avatar proxy geometry keeps the crowd readable without the per-avatar overlay cost. These meshes are
    /// unskinned and ride in the dynamic-prim mesh, which already rebuilds on the flexible cadence.
    /// </summary>
    public static class WorldAvatarProxyBuilder
    {
        // Task.Run flexible builds hop between worker threads, so pool the growing lists globally
        // instead of per thread. Bounded like WorldMeshBuilder's build lists.
        private static readonly Lock s_poolGate = new();
        private static readonly Stack<List<WorldVertex>> s_vertexListPool = new();
        private static readonly Stack<List<uint>> s_indexListPool = new();

        /// <summary>For a view that is closed.</summary>
        internal static void DropPooledLists()
        {
            lock (s_poolGate)
            {
                s_vertexListPool.Clear();
                s_indexListPool.Clear();
            }
        }

        private static List<WorldVertex> RentVertexList()
        {
            lock (s_poolGate)
            {
                if (s_vertexListPool.Count > 0)
                {
                    var list = s_vertexListPool.Pop();
                    list.Clear();
                    return list;
                }
            }

            return new List<WorldVertex>(1024);
        }

        private static void ReturnVertexList(List<WorldVertex> list)
        {
            WorldPooledLists.ClearAndTrim(list, 65_536);
            lock (s_poolGate)
            {
                if (s_vertexListPool.Count < 2)
                {
                    s_vertexListPool.Push(list);
                }
            }
        }

        private static List<uint> RentIndexList()
        {
            lock (s_poolGate)
            {
                if (s_indexListPool.Count > 0)
                {
                    var list = s_indexListPool.Pop();
                    list.Clear();
                    return list;
                }
            }

            return new List<uint>(4096);
        }

        private static void ReturnIndexList(List<uint> list)
        {
            WorldPooledLists.ClearAndTrim(list, 262_144);
            lock (s_poolGate)
            {
                if (s_indexListPool.Count < 2)
                {
                    s_indexListPool.Push(list);
                }
            }
        }

        public static WorldMesh? Build(
            WorldSceneSnapshot scene,
            Vector3 cameraPosition,
            float drawDistance,
            Guid selfAvatarId,
            int maximumFullRemoteAvatars,
            IReadOnlySet<Guid>? hiddenAvatars = null,
            WorldVertex[]? reuseVertices = null,
            uint[]? reuseIndices = null,
            bool coarse = false)
        {
            ArgumentNullException.ThrowIfNull(scene);
            if (maximumFullRemoteAvatars < 0)
            {
                return null;
            }

            var objectsByLocalId = WorldSnapshotIndex.ObjectsByLocalId(scene);
            var selection = WorldAvatarLodSelector.Select(
                scene,
                cameraPosition,
                drawDistance,
                selfAvatarId,
                maximumFullRemoteAvatars,
                objectsByLocalId,
                hiddenAvatars);
            if (selection.ProxyAvatars.Count == 0)
            {
                return null;
            }

            var material = new WorldSurfaceMaterial { Color = Vector4.One };
            var vertices = RentVertexList();
            var indices = RentIndexList();
            try
            {
                var batches = new List<WorldDrawBatch>();
                foreach (var avatar in scene.Objects)
                {
                    if (avatar.Shape != WorldPrimitiveShape.Avatar || selection.ProxyAvatars.Contains(avatar.Id) == false)
                    {
                        continue;
                    }

                    if (hiddenAvatars is not null && hiddenAvatars.Contains(avatar.Id))
                    {
                        // Blocked residents are AOA_INVISIBLE on the official viewer; no proxy either.
                        continue;
                    }

                    if (avatar.AppearanceLoaded == false)
                    {
                        // A loading avatar is drawn as the cloud particle source, never as a proxy body
                        // (lldrawpoolavatar.cpp:709-731).
                        continue;
                    }

                    var transform = Matrix4x4.CreateScale(1f, 1f, 1.35f)
                        * SecondLifeCoordinates.ResolveObjectTransform(avatar, objectsByLocalId);
                    var proxy = avatar with
                    {
                        AvatarGeometry = null,
                        Avatar = null,
                        FaceMaterials = Array.Empty<WorldSurfaceMaterial>(),
                        Scale = Vector3.One,
                    };
                    var startVertex = vertices.Count;
                    var startIndex = indices.Count;
                    WorldAvatarMeshBuilder.Add(vertices, indices, proxy, transform, firstMaterialSlot: 0, materialCount: 1, coarse);
                    if (vertices.Count == startVertex || indices.Count == startIndex)
                    {
                        continue;
                    }

                    foreach (ref var vertex in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(vertices)[startVertex..])
                    {
                        vertex = vertex with { ObjectId = avatar.Id };
                    }

                    var renderPosition = SecondLifeCoordinates.ToRenderPosition(transform.Translation);
                    var center = renderPosition + new Vector3(0, 0.9f, 0);
                    batches.Add(new WorldDrawBatch(
                        startIndex,
                        indices.Count - startIndex,
                        material,
                        center,
                        false,
                        Array.Empty<Guid>())
                    {
                        BoundingRadius = 1.2f,
                    });
                }

                if (batches.Count == 0)
                {
                    return null;
                }

                var outputVertices = reuseVertices is not null && reuseVertices.Length == vertices.Count
                    ? reuseVertices
                    : GC.AllocateUninitializedArray<WorldVertex>(vertices.Count);
                CollectionsMarshal.AsSpan(vertices).CopyTo(outputVertices);
                var outputIndices = reuseIndices is not null && reuseIndices.Length == indices.Count
                    ? reuseIndices
                    : GC.AllocateUninitializedArray<uint>(indices.Count);
                CollectionsMarshal.AsSpan(indices).CopyTo(outputIndices);
                return new WorldMesh(
                    outputVertices,
                    outputIndices,
                    batches,
                    scene.Textures,
                    scene.Generation)
                {
                    HasDynamicPrims = true,
                };
            }
            finally
            {
                ReturnVertexList(vertices);
                ReturnIndexList(indices);
            }
        }
    }
}
