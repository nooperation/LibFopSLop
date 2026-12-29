using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Builds the self avatar's HUD attachments into a screen-space mesh. HUD objects live on attachment points 31–38,
    /// which the official viewer parents to the virtual <c>mScreen</c> joint and draws with an orthographic camera after
    /// the world pass (LLViewerDisplay::render_hud_attachments). The mesh produced here is in render HUD space: x is
    /// horizontal, y is vertical, and z is depth. One HUD unit is the viewport height on both axes; only the attachment
    /// point anchor is spread by the viewport aspect, so HUD elements keep their aspect ratio on any window shape.
    /// </summary>
    public static class WorldHudOverlayBuilder
    {
        public static WorldMesh? Build(
            WorldSceneSnapshot scene,
            Guid selfAvatarId,
            float aspect,
            WorldHudPlacement? placement = null)
        {
            ArgumentNullException.ThrowIfNull(scene);
            if (selfAvatarId == Guid.Empty || aspect <= 0)
            {
                return null;
            }

            var objectsByLocalId = WorldSnapshotIndex.ObjectsByLocalId(scene);
            if (objectsByLocalId.Values.FirstOrDefault(item => item.Id == selfAvatarId) is not { Shape: WorldPrimitiveShape.Avatar } selfAvatar)
            {
                return null;
            }

            var avatarTransform = SecondLifeCoordinates.ResolveObjectTransform(selfAvatar, objectsByLocalId);
            if (Matrix4x4.Invert(avatarTransform, out var inverseAvatar) == false)
            {
                return null;
            }

            // HUD geometry and each element's local offset stay in uniform HUD units, matching the
            // official ortho(-0.5*aspect, 0.5*aspect, -0.5, 0.5) HUD camera: one HUD unit is the
            // viewport height on both axes. Baking the aspect into the geometry as well stretched
            // every HUD element horizontally whenever the window was wider than a square.
            var hudToBuilder = new Matrix4x4(
                0, -1, 0, 0,
                -1, 0, 0, 0,
                0, 0, 1, 0,
                0, 0, 0, 1);
            Vector3 RootOffset(WorldSceneObject root) => (SecondLifeCoordinates.ResolveObjectTransform(root, objectsByLocalId) * inverseAvatar).Translation;
            if (placement is not null)
            {
                foreach (var worldObject in scene.Objects)
                {
                    if (worldObject.ParentLocalId == selfAvatar.LocalId && WorldHudLayout.IsHudPoint(worldObject.AttachmentPoint))
                    {
                        placement.Add(worldObject.AttachmentPoint, WorldHudPlacement.PlaceOf(worldObject.AttachmentPoint, RootOffset(worldObject), aspect));
                    }
                }
            }

            var vertices = new List<WorldVertex>();
            var indices = new List<uint>();
            var groups = new Dictionary<WorldSurfaceMaterial, List<uint>>();
            foreach (var worldObject in scene.Objects)
            {
                if (WorldAttachmentHierarchy.IsHudAttachment(worldObject, objectsByLocalId) == false
                    || WorldAttachmentHierarchy.TryFindAvatarAncestor(worldObject, objectsByLocalId, out var owner) == false
                    || owner.Id != selfAvatarId
                    || WorldAttachmentHierarchy.TryFindAttachmentRoot(worldObject, objectsByLocalId, out var root) == false
                    || WorldHudLayout.IsHudPoint(root.AttachmentPoint) == false)
                {
                    continue;
                }

                var worldTransform = SecondLifeCoordinates.ResolveObjectTransform(worldObject, objectsByLocalId);
                var local = worldTransform * inverseAvatar;
                if (Matrix4x4.Decompose(local, out var scale, out var rotation, out var translation) == false)
                {
                    continue;
                }

                var hudPoint = WorldHudLayout.GetPointPosition(root.AttachmentPoint);
                var hudPosition = hudPoint + translation;
                // Only the point anchor is spread to the viewport edges by the aspect; the element's
                // own geometry and local offset keep their uniform HUD scale.
                var transform = Matrix4x4.CreateScale(scale)
                    * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation))
                    * Matrix4x4.CreateTranslation(hudPosition)
                    * hudToBuilder
                    * Matrix4x4.CreateTranslation((1f - aspect) * hudPoint.Y, 0, 0);
                if (placement is not null)
                {
                    var rootOffset = RootOffset(root);
                    var place = WorldHudPlacement.PlaceOf(root.AttachmentPoint, rootOffset, aspect);
                    var placed = placement.Place(root.AttachmentPoint, place);
                    // The vertices are still Z up here, with the depth in Y
                    var depth = -(hudPoint.X + rootOffset.X);
                    transform = transform
                        * Matrix4x4.CreateTranslation(-place.X, -depth, -place.Y)
                        * Matrix4x4.CreateScale(placement.Size)
                        * Matrix4x4.CreateTranslation(placed.X, depth, placed.Y);
                }

                var faceMaterials = worldObject.FaceMaterials.Count == 0
                    ? [new WorldSurfaceMaterial { Color = worldObject.Color }]
                    : worldObject.FaceMaterials;
                var startVertex = vertices.Count;
                var firstIndex = indices.Count;
                scene.AvatarPoses.TryGetValue(owner.Id, out var ownerPose);
                AddGeometry(vertices, indices, worldObject, transform, faceMaterials.Count, scene.AvatarAttachmentSkins, ownerPose, scene.AvatarPoseLock);
                if (vertices.Count == startVertex || indices.Count == firstIndex)
                {
                    vertices.RemoveRange(startVertex, vertices.Count - startVertex);
                    indices.RemoveRange(firstIndex, indices.Count - firstIndex);
                    continue;
                }

                foreach (ref var vertex in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(vertices)[startVertex..])
                {
                    vertex = vertex with { ObjectId = worldObject.Id };
                }

                var firstMaterialSlot = 0;
                for (var index = firstIndex; index + 2 < indices.Count; index += 3)
                {
                    var first = indices[index];
                    if (first >= vertices.Count)
                    {
                        continue;
                    }

                    var face = Math.Clamp(vertices[checked((int)first)].MaterialSlot - firstMaterialSlot, 0, faceMaterials.Count - 1);
                    var material = faceMaterials[face].ResolveTextureAlpha(scene.Textures);
                    if (groups.TryGetValue(material, out var groupIndices) == false)
                    {
                        groupIndices = [];
                        groups[material] = groupIndices;
                    }

                    for (var corner = 0; corner < 3; corner++)
                    {
                        var vertex = indices[index + corner];
                        if (vertex < vertices.Count)
                        {
                            groupIndices.Add(vertex);
                        }
                    }
                }
            }

            if (vertices.Count == 0 || groups.Count == 0)
            {
                return null;
            }

            // The official HUD camera (llviewerdisplay.cpp:get_hud_matrices) centres the HUD
            // bounding box in a depth range of 1.1x its extent, so the smallest HUD-local depth —
            // the button children floating in front of a panel — sits nearest the camera. The
            // builder's HUD x has become render z here, so mirror it and push the whole mesh in
            // front of the near plane. The mirror leaves each triangle's facing relative to the
            // fixed pick ray unchanged, so the HUD pass keeps drawing the same surfaces.
            var minimumDepth = float.MaxValue;
            foreach (var vertex in vertices)
            {
                minimumDepth = MathF.Min(minimumDepth, vertex.Position.Z);
            }

            const float NearPlane = 0.02f;
            for (var index = 0; index < vertices.Count; index++)
            {
                var vertex = vertices[index];
                vertices[index] = vertex with
                {
                    Position = new Vector3(vertex.Position.X, vertex.Position.Y, -NearPlane - (vertex.Position.Z - minimumDepth)),
                };
            }

            var ordered = groups
                .OrderBy(pair => pair.Key.AlphaMode == WorldAlphaMode.Blend ? 1 : 0)
                .ThenByDescending(pair => pair.Key.AlphaMode == WorldAlphaMode.Blend ? GroupCenter(pair.Value, vertices).Z : 0)
                .ToArray();
            var sortedIndices = new List<uint>(indices.Count);
            var batches = new List<WorldDrawBatch>(ordered.Length);
            foreach (var pair in ordered)
            {
                var start = sortedIndices.Count;
                sortedIndices.AddRange(pair.Value);
                var center = GroupCenter(pair.Value, vertices);
                var radius = 0f;
                foreach (var vertexIndex in pair.Value)
                {
                    radius = MathF.Max(radius, Vector3.DistanceSquared(vertices[checked((int)vertexIndex)].Position, center));
                }

                batches.Add(new WorldDrawBatch(
                    start,
                    pair.Value.Count,
                    pair.Key,
                    center,
                    false,
                    Array.Empty<Guid>())
                {
                    BoundingRadius = MathF.Max(0.01f, MathF.Sqrt(radius)),
                });
            }

            return new WorldMesh(vertices.ToArray(), sortedIndices.ToArray(), batches, scene.Textures, scene.Generation);
        }

        private static void AddGeometry(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 transform,
            int materialCount,
            IReadOnlyDictionary<Guid, Matrix4x4[]> attachmentSkins,
            SecondLifeSkeletonPose? ownerPose,
            object? avatarPoseLock)
        {
            if (worldObject.Geometry is { SculptMap: { } sculptMap })
            {
                WorldVolumeMeshBuilder.AddSculpt(vertices, indices, worldObject, sculptMap, transform, 0, materialCount);
            }
            else if (worldObject.Geometry is not null)
            {
                // Rigged HUD parts use the owner's current skeleton pose on the CPU; HUDs never enter the
                // animated overlay path, so this is the only place their bind pose is posed. Fall back to
                // the last published attachment palette when no pose is available.
                IReadOnlyList<Matrix4x4>? palette = null;
                if (worldObject.Geometry.Skin is { } riggedSkin)
                {
                    if (ownerPose is not null)
                    {
                        if (avatarPoseLock is not null)
                        {
                            lock (avatarPoseLock)
                            {
                                palette = WorldMeshSkinPalette.Build(SecondLifeAvatarGeometryBuilder.Skeleton, riggedSkin, ownerPose);
                            }
                        }
                        else
                        {
                            palette = WorldMeshSkinPalette.Build(SecondLifeAvatarGeometryBuilder.Skeleton, riggedSkin, ownerPose);
                        }
                    }
                    else
                    {
                        palette = attachmentSkins.TryGetValue(worldObject.Id, out var attachmentPalette) == true
                            ? attachmentPalette
                            : null;
                    }
                }

                WorldMeshBuilder.AddObjectMesh(vertices, indices, worldObject, transform, 0, materialCount, palette, null);
            }
            else if (worldObject.Shape is WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass)
            {
                WorldFoliageMeshBuilder.Add(vertices, indices, worldObject, transform);
            }
            else
            {
                WorldVolumeMeshBuilder.Add(vertices, indices, worldObject, transform, 0, materialCount, null);
            }
        }

        private static Vector3 GroupCenter(List<uint> indices, List<WorldVertex> vertices)
        {
            var center = Vector3.Zero;
            var count = 0;
            foreach (var index in indices)
            {
                if (index < vertices.Count)
                {
                    center += vertices[checked((int)index)].Position;
                    count++;
                }
            }

            return count == 0 ? Vector3.Zero : center / count;
        }
    }
}
