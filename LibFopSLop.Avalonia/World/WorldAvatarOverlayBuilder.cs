using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Builds the animated avatar layer separately from the static scene mesh. Avatar geometry changes every
    /// hundred milliseconds, while region geometry changes only as objects arrive; keeping them in separate
    /// vertex buffers avoids rebuilding hundreds of thousands of static triangles for every animation frame.
    /// </summary>
    public static class WorldAvatarOverlayBuilder
    {
        public static WorldMesh Build(
            WorldSceneSnapshot scene,
            IReadOnlyDictionary<Guid, WorldAvatarGeometry> geometries,
            Vector3 cameraPosition,
            float drawDistance)
        {
            ArgumentNullException.ThrowIfNull(scene);
            ArgumentNullException.ThrowIfNull(geometries);

            var vertices = new List<WorldVertex>();
            var groups = new List<AvatarBatchGroup>();
            var objectsByLocalId = scene.Objects.ToDictionary(worldObject => worldObject.LocalId);
            var maximumDistanceSquared = drawDistance * drawDistance;
            foreach (var avatar in scene.Objects)
            {
                if (avatar.Shape != WorldPrimitiveShape.Avatar
                    || geometries.TryGetValue(avatar.Id, out var geometry) == false
                    || geometry.VertexCount == 0
                    || geometry.Indices.Length == 0)
                {
                    continue;
                }

                var worldPosition = Vector3.Transform(Vector3.Zero, SecondLifeCoordinates.ResolveObjectTransform(avatar, objectsByLocalId));
                if (HorizontalDistanceSquared(cameraPosition, worldPosition) > maximumDistanceSquared)
                {
                    continue;
                }

                var transform = SecondLifeCoordinates.ResolveObjectTransform(avatar, objectsByLocalId);
                var faceMaterials = avatar.FaceMaterials.Count == 0
                    ? new[] { new WorldSurfaceMaterial { Color = avatar.Color } }
                    : avatar.FaceMaterials;
                Matrix4x4.Invert(transform, out var inverse);
                var normalTransform = Matrix4x4.Transpose(inverse);
                var renderCenter = SecondLifeCoordinates.ToRenderPosition(worldPosition);
                var localRadius = geometry.Positions.Max(position => position.Length());
                var scale = Matrix4x4.Decompose(transform, out var decomposedScale, out _, out _) == true
                    ? MathF.Max(MathF.Abs(decomposedScale.X), MathF.Max(MathF.Abs(decomposedScale.Y), MathF.Abs(decomposedScale.Z)))
                    : 1;
                var boundingRadius = MathF.Max(1.5f, localRadius * scale + 0.5f);

                var firstVertex = checked((uint)vertices.Count);
                for (var index = 0; index < geometry.VertexCount; index++)
                {
                    var position = geometry.Positions[index];
                    var normal = geometry.Normals[index];
                    var world = Vector3.Transform(position, transform);
                    var worldNormal = Vector3.TransformNormal(normal, normalTransform);
                    if (worldNormal.LengthSquared() < 0.000001f)
                    {
                        worldNormal = Vector3.UnitZ;
                    }

                    var face = Math.Clamp(geometry.MaterialSlots[index], 0, Math.Max(0, faceMaterials.Count - 1));
                    vertices.Add(new WorldVertex(
                        SecondLifeCoordinates.ToRenderPosition(world),
                        Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(worldNormal)),
                        geometry.TextureCoordinates[index],
                        Vector4.One)
                    {
                        MaterialSlot = face,
                        ObjectId = avatar.Id,
                    });
                }

                var faceIndexes = new Dictionary<int, List<uint>>();
                for (var index = 0; index + 2 < geometry.Indices.Length; index += 3)
                {
                    var first = geometry.Indices[index];
                    if (first >= geometry.VertexCount)
                    {
                        continue;
                    }

                    var face = Math.Clamp(geometry.MaterialSlots[first], 0, Math.Max(0, faceMaterials.Count - 1));
                    if (faceIndexes.TryGetValue(face, out var faceList) == false)
                    {
                        faceList = [];
                        faceIndexes[face] = faceList;
                    }

                    for (var corner = 0; corner < 3; corner++)
                    {
                        var vertex = geometry.Indices[index + corner];
                        if (vertex < geometry.VertexCount)
                        {
                            faceList.Add(firstVertex + vertex);
                        }
                    }
                }

                foreach (var pair in faceIndexes.OrderBy(pair => pair.Key))
                {
                    groups.Add(new AvatarBatchGroup(
                        faceMaterials[pair.Key],
                        pair.Value,
                        renderCenter,
                        boundingRadius));
                }
            }

            var cameraRenderPosition = SecondLifeCoordinates.ToRenderPosition(cameraPosition);
            var ordered = groups
                .OrderBy(group => group.Material.AlphaMode == WorldAlphaMode.Blend ? 1 : 0)
                .ThenByDescending(group => group.Material.AlphaMode == WorldAlphaMode.Blend
                    ? Vector3.DistanceSquared(group.Center, cameraRenderPosition)
                    : 0)
                .ToArray();
            var indexes = new List<uint>();
            var batches = new List<WorldDrawBatch>(ordered.Length);
            foreach (var group in ordered)
            {
                var start = indexes.Count;
                indexes.AddRange(group.Indexes);
                batches.Add(new WorldDrawBatch(
                    start,
                    group.Indexes.Count,
                    group.Material,
                    group.Center,
                    false,
                    Array.Empty<Guid>(),
                    Array.Empty<float>(),
                    Array.Empty<float>())
                {
                    BoundingRadius = group.BoundingRadius,
                });
            }

            return new WorldMesh(
                vertices.ToArray(),
                indexes.ToArray(),
                batches,
                scene.Textures,
                scene.Generation);
        }

        private sealed record AvatarBatchGroup(
            WorldSurfaceMaterial Material,
            List<uint> Indexes,
            Vector3 Center,
            float BoundingRadius);

        private static float HorizontalDistanceSquared(Vector3 left, Vector3 right)
        {
            var x = left.X - right.X;
            var y = left.Y - right.Y;
            return x * x + y * y;
        }
    }
}
