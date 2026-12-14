using System.Numerics;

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
        public static WorldMesh? Build(
            WorldSceneSnapshot scene,
            Vector3 cameraPosition,
            float drawDistance,
            Guid selfAvatarId,
            int maximumFullRemoteAvatars,
            IReadOnlySet<Guid>? hiddenAvatars = null)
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
            var vertices = new List<WorldVertex>();
            var indices = new List<uint>();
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
                WorldAvatarMeshBuilder.Add(vertices, indices, proxy, transform, firstMaterialSlot: 0, materialCount: 1);
                if (vertices.Count == startVertex || indices.Count == startIndex)
                {
                    continue;
                }

                for (var vertexIndex = startVertex; vertexIndex < vertices.Count; vertexIndex++)
                {
                    vertices[vertexIndex] = vertices[vertexIndex] with { ObjectId = avatar.Id };
                }

                var renderPosition = SecondLifeCoordinates.ToRenderPosition(transform.Translation);
                var center = renderPosition + new Vector3(0, 0.9f, 0);
                batches.Add(new WorldDrawBatch(
                    startIndex,
                    indices.Count - startIndex,
                    material,
                    center,
                    false,
                    Array.Empty<Guid>(),
                    Array.Empty<float>(),
                    Array.Empty<float>())
                {
                    BoundingRadius = 1.2f,
                });
            }

            if (batches.Count == 0)
            {
                return null;
            }

            return new WorldMesh(
                vertices.ToArray(),
                indices.ToArray(),
                batches,
                scene.Textures,
                scene.Generation)
            {
                HasDynamicPrims = true,
            };
        }
    }
}
