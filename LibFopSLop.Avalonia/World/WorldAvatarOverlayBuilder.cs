using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Which avatars an overlay build should include.</summary>
    public enum AvatarOverlayFilter
    {
        All,
        SelfOnly,
        RemoteOnly,
    }

    /// <summary>
    /// Builds the animated avatar layer separately from the static scene mesh. Avatar geometry changes every
    /// hundred milliseconds, while region geometry changes only as objects arrive; keeping them in separate
    /// vertex buffers avoids rebuilding hundreds of thousands of static triangles for every animation frame.
    /// </summary>
    public static class WorldAvatarOverlayBuilder
    {
        /// <summary>ATTACH_AVATAR_CENTER; a rigged mesh here is a mesh body or full-body outfit.</summary>
        private const byte AvatarCenterAttachmentPoint = 40;

        public static WorldMesh Build(
            WorldSceneSnapshot scene,
            IReadOnlyDictionary<Guid, WorldAvatarGeometry> geometries,
            Vector3 cameraPosition,
            float drawDistance,
            WorldFlexibleSimulator? flexibleSimulator = null,
            float timeSeconds = 0,
            Guid selfAvatarId = default,
            AvatarOverlayFilter filter = AvatarOverlayFilter.All)
        {
            ArgumentNullException.ThrowIfNull(scene);
            ArgumentNullException.ThrowIfNull(geometries);

            var vertices = new List<WorldVertex>();
            var groups = new List<AvatarBatchGroup>();
            var emitters = new List<WorldParticleEmitter>();
            var objectsByLocalId = scene.Objects.ToDictionary(worldObject => worldObject.LocalId);
            // A rigged mesh attached at Avatar Center is a mesh body/outfit. The official viewer
            // hides the default avatar beneath it with an alpha layer; without that layer the two
            // bodies z-fight and classic skin speckles through the mesh clothing.
            var meshBodyAvatars = new HashSet<Guid>();
            foreach (var worldObject in scene.Objects)
            {
                if (worldObject.AttachmentPoint == AvatarCenterAttachmentPoint
                    && worldObject.Geometry?.Skin is not null
                    && WorldAttachmentHierarchy.TryFindAvatarAncestor(worldObject, objectsByLocalId, out var owner) == true)
                {
                    meshBodyAvatars.Add(owner.Id);
                }
            }
            var maximumDistanceSquared = drawDistance * drawDistance;
            var flexibleFrame = flexibleSimulator is null
                ? null
                : new WorldFlexibleFrame(flexibleSimulator, cameraPosition, scene.Wind, timeSeconds);
            var hasAnimatedObjects = false;
            WorldRigidPose? selfAnchor = null;
            foreach (var avatar in scene.Objects)
            {
                if (avatar.Shape == WorldPrimitiveShape.Avatar && avatar.Id == selfAvatarId && selfAvatarId != Guid.Empty && avatar.ParentLocalId == 0)
                {
                    selfAnchor = new WorldRigidPose(avatar.Position, avatar.Rotation);
                }

                var isSelfAvatar = selfAvatarId != Guid.Empty && avatar.Id == selfAvatarId;
                if (filter != AvatarOverlayFilter.All
                    && (filter == AvatarOverlayFilter.SelfOnly) != isSelfAvatar)
                {
                    continue;
                }

                if (meshBodyAvatars.Contains(avatar.Id) == true)
                {
                    continue;
                }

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
                        faceMaterials[pair.Key].ResolveTextureAlpha(scene.Textures),
                        pair.Value,
                        renderCenter,
                        boundingRadius,
                        avatar.Id,
                        selfAvatarId != Guid.Empty && avatar.Id == selfAvatarId));
                }
            }

            foreach (var attachment in scene.Objects)
            {
                if (WorldAttachmentHierarchy.IsWorn(attachment, objectsByLocalId) == false)
                {
                    continue;
                }

                var ownerAvatar = WorldAttachmentHierarchy.TryFindAvatarAncestor(attachment, objectsByLocalId, out var owner)
                    ? owner
                    : null;
                var ownerIsSelf = selfAvatarId != Guid.Empty && ownerAvatar?.Id == selfAvatarId;
                if (filter != AvatarOverlayFilter.All
                    && (filter == AvatarOverlayFilter.SelfOnly) != ownerIsSelf)
                {
                    continue;
                }

                Matrix4x4 localTransform = default;
                var hasLocalTransform = ownerAvatar is not null
                    && scene.AvatarAttachmentLocalTransforms.TryGetValue(attachment.Id, out localTransform);
                var hasPosedTransform = scene.AvatarAttachmentTransforms.TryGetValue(attachment.Id, out var posedTransform);
                // Rebase the authored pose onto the avatar transform from this snapshot. Using the
                // pre-composed world transform made rigid attachments lead or trail the body by a
                // frame whenever the avatar transform advanced between the pose tick and this build.
                var transform = hasLocalTransform
                    ? localTransform * SecondLifeCoordinates.ResolveObjectTransform(ownerAvatar!, objectsByLocalId)
                    : hasPosedTransform
                        ? posedTransform
                        : SecondLifeCoordinates.ResolveObjectTransform(attachment, objectsByLocalId);
                if (attachment.Particles is { Particle.MaxAge: > 0, BurstPartCount: > 0 } particles)
                {
                    // Worn particle sources follow the posed attachment transform; the viewport merges
                    // these into the particle simulator so they do not require a static mesh rebuild.
                    var attachmentPosition = Vector3.Transform(Vector3.Zero, transform);
                    var attachmentRotation = Matrix4x4.Decompose(transform, out _, out var attachmentQuaternion, out _) == true
                        ? attachmentQuaternion
                        : Quaternion.Identity;
                    emitters.Add(new WorldParticleEmitter(
                        attachment.Id,
                        attachmentPosition,
                        attachmentRotation,
                        particles,
                        attachmentPosition));
                }
                AddAttachment(
                    vertices,
                    groups,
                    attachment,
                    transform,
                    hasPosedTransform,
                    scene.Textures,
                    cameraPosition,
                    maximumDistanceSquared,
                    scene.AvatarAttachmentSkins,
                    objectsByLocalId,
                    ownerAvatar,
                    flexibleFrame,
                    timeSeconds,
                    selfAvatarId != Guid.Empty && ownerAvatar?.Id == selfAvatarId);
                hasAnimatedObjects |= WorldVolumeMeshBuilder.IsFlexible(attachment) || attachment.Geometry?.GltfAnimation is not null;
            }

            var cameraRenderPosition = SecondLifeCoordinates.ToRenderPosition(cameraPosition);
            var ordered = MergeGroups(groups)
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
                    FollowsSelf = group.FollowsSelf,
                });
            }

            return new WorldMesh(
                vertices.ToArray(),
                indexes.ToArray(),
                batches,
                scene.Textures,
                scene.Generation)
            {
                HasAnimatedObjects = hasAnimatedObjects,
                SelfAnchor = selfAnchor,
                ParticleEmitters = emitters,
            };
        }

        private static void AddAttachment(
            List<WorldVertex> vertices,
            List<AvatarBatchGroup> groups,
            WorldSceneObject worldObject,
            Matrix4x4 transform,
            bool transformIsRigid,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures,
            Vector3 cameraPosition,
            float maximumDistanceSquared,
            IReadOnlyDictionary<Guid, Matrix4x4[]> attachmentSkins,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId,
            WorldSceneObject? ownerAvatar,
            WorldFlexibleFrame? flexibleFrame,
            float timeSeconds,
            bool followsSelf)
        {
            IReadOnlyList<Matrix4x4>? skinPalette = null;
            if (worldObject.Geometry?.Skin is not null
                && attachmentSkins.TryGetValue(worldObject.Id, out var palette) == true
                && ownerAvatar is not null)
            {
                // The viewer's rigged meshes ignore the attachment model matrix: vertices are
                // skinned in avatar space and then placed by the avatar's root transform.
                skinPalette = palette;
                transform = SecondLifeCoordinates.ResolveObjectTransform(ownerAvatar, objectsByLocalId);
            }
            else if (transformIsRigid)
            {
                // Attachment transforms are rigid; SL does not inherit linkset root scale.
                transform = Matrix4x4.CreateScale(worldObject.Scale) * transform;
            }

            var worldPosition = Vector3.Transform(Vector3.Zero, transform);
            if (HorizontalDistanceSquared(cameraPosition, worldPosition) > maximumDistanceSquared)
            {
                return;
            }

            var faceMaterials = ResolveFaceMaterials(worldObject, ownerAvatar);
            var tempVertices = new List<WorldVertex>();
            var tempIndices = new List<uint>();
            if (worldObject.Geometry is { SculptMap: { } sculptMap })
            {
                WorldVolumeMeshBuilder.AddSculpt(
                    tempVertices,
                    tempIndices,
                    worldObject,
                    sculptMap,
                    transform,
                    0,
                    faceMaterials.Count);
            }
            else if (worldObject.Geometry is not null)
            {
                WorldMeshBuilder.AddObjectMesh(tempVertices, tempIndices, worldObject, transform, 0, faceMaterials.Count, skinPalette, timeSeconds);
            }
            else if (worldObject.Shape is WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass)
            {
                WorldFoliageMeshBuilder.Add(tempVertices, tempIndices, worldObject, transform);
            }
            else
            {
                WorldVolumeMeshBuilder.Add(tempVertices, tempIndices, worldObject, transform, 0, faceMaterials.Count, flexibleFrame);
            }

            if (tempVertices.Count == 0 || tempIndices.Count < 3)
            {
                return;
            }

            WorldMeshBuilder.ApplyPlanarMapping(tempVertices, 0, worldObject, transform, faceMaterials, 0);
            var firstVertex = checked((uint)vertices.Count);
            var center = Vector3.Zero;
            var maximumDistanceFromCenter = 0f;
            foreach (var vertex in tempVertices)
            {
                center += vertex.Position;
            }
            center /= tempVertices.Count;
            foreach (var vertex in tempVertices)
            {
                maximumDistanceFromCenter = MathF.Max(maximumDistanceFromCenter, Vector3.DistanceSquared(vertex.Position, center));
                vertices.Add(vertex with { ObjectId = worldObject.Id });
            }

            var faceIndexes = new Dictionary<int, List<uint>>();
            for (var index = 0; index + 2 < tempIndices.Count; index += 3)
            {
                var first = tempIndices[index];
                if (first >= tempVertices.Count)
                {
                    continue;
                }

                var face = Math.Clamp(tempVertices[checked((int)first)].MaterialSlot, 0, faceMaterials.Count - 1);
                if (faceIndexes.TryGetValue(face, out var faceList) == false)
                {
                    faceList = [];
                    faceIndexes[face] = faceList;
                }

                for (var corner = 0; corner < 3; corner++)
                {
                    var vertex = tempIndices[index + corner];
                    if (vertex < tempVertices.Count)
                    {
                        faceList.Add(firstVertex + vertex);
                    }
                }
            }

            var boundingRadius = MathF.Max(0.5f, MathF.Sqrt(maximumDistanceFromCenter) + 0.25f);
            foreach (var pair in faceIndexes.OrderBy(pair => pair.Key))
            {
                groups.Add(new AvatarBatchGroup(
                    faceMaterials[pair.Key].ResolveTextureAlpha(textures),
                    pair.Value,
                    center,
                    boundingRadius,
                    worldObject.Id,
                    followsSelf));
            }
        }

        /// <summary>
        /// Replaces Bakes-on-Mesh sentinel textures with the owning avatar's baked or client-composed
        /// face, matching LLViewerObject::getBakedTextureForMagicId for worn attachments.
        /// </summary>
        private static IReadOnlyList<WorldSurfaceMaterial> ResolveFaceMaterials(
            WorldSceneObject worldObject,
            WorldSceneObject? ownerAvatar)
        {
            if (worldObject.FaceMaterials.Count == 0)
            {
                return [new WorldSurfaceMaterial { Color = worldObject.Color }];
            }

            var faceMaterials = worldObject.FaceMaterials;
            if (ownerAvatar is null || ownerAvatar.FaceMaterials.Count == 0)
            {
                return faceMaterials;
            }

            WorldSurfaceMaterial[]? resolved = null;
            for (var index = 0; index < faceMaterials.Count; index++)
            {
                if (SecondLifeAvatarTextureIds.TryGetBakedFaceIndex(faceMaterials[index].TextureId, out var bakedFace) == false
                    || bakedFace >= ownerAvatar.FaceMaterials.Count)
                {
                    continue;
                }

                resolved ??= faceMaterials.ToArray();
                resolved[index] = faceMaterials[index] with
                {
                    TextureId = ownerAvatar.FaceMaterials[bakedFace].TextureId,
                };
            }

            return resolved ?? faceMaterials;
        }

        private static List<AvatarBatchGroup> MergeGroups(List<AvatarBatchGroup> groups)
        {
            var byKey = new Dictionary<(WorldSurfaceMaterial Material, Guid TransparentIdentity, bool FollowsSelf), int>();
            var merged = new List<AvatarBatchGroup>(groups.Count);
            foreach (var group in groups)
            {
                // Self batches move by a per-frame model matrix, so they never merge with other avatars' geometry.
                var key = (
                    group.Material,
                    group.Material.AlphaMode == WorldAlphaMode.Blend ? group.ObjectId : Guid.Empty,
                    group.FollowsSelf);
                if (byKey.TryGetValue(key, out var index) == false)
                {
                    byKey[key] = merged.Count;
                    merged.Add(group);
                    continue;
                }

                var existing = merged[index];
                var indexCount = existing.Indexes.Count + group.Indexes.Count;
                var center = indexCount == 0
                    ? existing.Center
                    : (existing.Center * existing.Indexes.Count + group.Center * group.Indexes.Count) / indexCount;
                var radius = MathF.Max(
                    existing.BoundingRadius + Vector3.Distance(existing.Center, center),
                    group.BoundingRadius + Vector3.Distance(group.Center, center));
                var indexes = new List<uint>(existing.Indexes);
                indexes.AddRange(group.Indexes);
                merged[index] = existing with
                {
                    Indexes = indexes,
                    Center = center,
                    BoundingRadius = radius,
                };
            }

            return merged;
        }

        private sealed record AvatarBatchGroup(
            WorldSurfaceMaterial Material,
            List<uint> Indexes,
            Vector3 Center,
            float BoundingRadius,
            Guid ObjectId,
            bool FollowsSelf);

        private static float HorizontalDistanceSquared(Vector3 left, Vector3 right)
        {
            var x = left.X - right.X;
            var y = left.Y - right.Y;
            return x * x + y * y;
        }
    }
}
