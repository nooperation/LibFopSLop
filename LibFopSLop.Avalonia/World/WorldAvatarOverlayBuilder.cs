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
    /// Builds the avatar layer separately from the static scene mesh, as GPU-skinned geometry. Like LLViewerJointMesh and
    /// rigged LLFace geometry drawn through avatarSkinV.glsl, vertices stay in their bind pose and carry joint influences
    /// into a palette; animation ticks only refresh palette matrices and frames only refresh avatar roots, so the overlay
    /// is rebuilt only when an avatar's appearance, attachments, materials or textures change.
    /// </summary>
    public static class WorldAvatarOverlayBuilder
    {
        /// <summary>ATTACH_AVATAR_CENTER; a rigged mesh here is a mesh body or full-body outfit.</summary>
        private const byte AvatarCenterAttachmentPoint = 40;

        /// <summary>Avatars walk between rebuilds, so the build keeps everyone a little beyond the draw distance.</summary>
        private const float DrawDistanceMargin = 32f;

        /// <summary>Room for limbs and held items to swing beyond their bind-pose extent when culling against the root.</summary>
        private const float AnimationMargin = 0.75f;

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

            var objectsByLocalId = scene.Objects.ToDictionary(worldObject => worldObject.LocalId);
            var build = new OverlayBuild(scene, objectsByLocalId, flexibleSimulator is null ? null : new WorldFlexibleFrame(flexibleSimulator, cameraPosition, scene.Wind, timeSeconds), timeSeconds);

            // A rigged mesh attached at Avatar Center is a mesh body or outfit. The official viewer hides the default avatar
            // beneath it with an alpha layer; without that layer the two bodies z-fight and classic skin shows through.
            var meshBodyAvatars = new HashSet<Guid>();
            var wornByAvatar = new Dictionary<Guid, List<WorldSceneObject>>();
            var ownerless = new List<WorldSceneObject>();
            foreach (var worldObject in scene.Objects)
            {
                if (WorldAttachmentHierarchy.IsWorn(worldObject, objectsByLocalId) == false
                    || WorldAttachmentHierarchy.IsHudAttachment(worldObject, objectsByLocalId) == true)
                {
                    continue;
                }

                if (WorldAttachmentHierarchy.TryFindAvatarAncestor(worldObject, objectsByLocalId, out var owner) == false)
                {
                    ownerless.Add(worldObject);
                    continue;
                }

                if (wornByAvatar.TryGetValue(owner.Id, out var worn) == false)
                {
                    worn = [];
                    wornByAvatar[owner.Id] = worn;
                }

                worn.Add(worldObject);
                if (worldObject.AttachmentPoint == AvatarCenterAttachmentPoint && worldObject.Geometry?.Skin is not null)
                {
                    meshBodyAvatars.Add(owner.Id);
                }
            }

            // Pre-size the output buffers from the geometry we already know about. Growing large
            // List<WorldVertex>/List<uint> buffers by doubling was the overlay builder's dominant
            // allocation source in crowded regions.
            long estimatedVertices = 0;
            foreach (var avatar in scene.Objects)
            {
                if (avatar.Shape != WorldPrimitiveShape.Avatar)
                {
                    continue;
                }

                var isSelf = selfAvatarId != Guid.Empty && avatar.Id == selfAvatarId;
                if (filter != AvatarOverlayFilter.All && (filter == AvatarOverlayFilter.SelfOnly) != isSelf)
                {
                    continue;
                }

                if (meshBodyAvatars.Contains(avatar.Id) == false
                    && geometries.TryGetValue(avatar.Id, out var estimatedBody) == true)
                {
                    estimatedVertices += estimatedBody.VertexCount;
                }

                if (wornByAvatar.TryGetValue(avatar.Id, out var estimatedWorn) == true)
                {
                    foreach (var attachment in estimatedWorn)
                    {
                        estimatedVertices += attachment.Geometry is { Positions.Length: > 0 } attachmentGeometry ? attachmentGeometry.Positions.Length : 1024;
                    }
                }
            }

            if (filter != AvatarOverlayFilter.SelfOnly)
            {
                foreach (var attachment in ownerless)
                {
                    estimatedVertices += attachment.Geometry is { Positions.Length: > 0 } attachmentGeometry ? attachmentGeometry.Positions.Length : 1024;
                }
            }

            var vertexCapacity = (int)Math.Clamp(estimatedVertices, 4096, 2_500_000);
            build.Vertices.Capacity = vertexCapacity;
            build.Skins.Capacity = vertexCapacity;
            build.Indices.Capacity = Math.Min(vertexCapacity * 4, 16_000_000);

            var maximumDistanceSquared = (drawDistance + DrawDistanceMargin) * (drawDistance + DrawDistanceMargin);
            foreach (var avatar in scene.Objects)
            {
                if (avatar.Shape != WorldPrimitiveShape.Avatar)
                {
                    continue;
                }

                var isSelfAvatar = selfAvatarId != Guid.Empty && avatar.Id == selfAvatarId;
                if (filter != AvatarOverlayFilter.All && (filter == AvatarOverlayFilter.SelfOnly) != isSelfAvatar)
                {
                    continue;
                }

                var root = WorldAvatarRoot.FromObject(avatar, objectsByLocalId);
                if (HorizontalDistanceSquared(cameraPosition, root.Position) > maximumDistanceSquared)
                {
                    continue;
                }

                var context = build.BeginAvatar(avatar, root);
                if (meshBodyAvatars.Contains(avatar.Id) == false
                    && geometries.TryGetValue(avatar.Id, out var geometry) == true
                    && geometry.VertexCount > 0
                    && geometry.Indices.Length > 0)
                {
                    AddBody(build, context, avatar, geometry);
                }

                if (wornByAvatar.TryGetValue(avatar.Id, out var worn) == true)
                {
                    foreach (var attachment in worn)
                    {
                        AddAttachment(build, context, attachment);
                    }
                }
            }

            if (ownerless.Count > 0 && filter != AvatarOverlayFilter.SelfOnly)
            {
                var context = build.BeginRegionSpace();
                foreach (var attachment in ownerless)
                {
                    AddAttachment(build, context, attachment);
                }
            }

            return build.ToMesh(cameraPosition);
        }

        private static void AddBody(OverlayBuild build, AvatarContext context, WorldSceneObject avatar, WorldAvatarGeometry geometry)
        {
            var faceMaterials = avatar.FaceMaterials.Count == 0
                ? new[] { new WorldSurfaceMaterial { Color = avatar.Color } }
                : avatar.FaceMaterials;

            // Bind-pose bodies index their own palette; geometry posed on the CPU (tests, legacy callers) is already
            // avatar-local and needs only the root.
            var bodySlotStart = build.Slots.Count;
            var palette = geometry.IsBindPose ? geometry.Palette! : null;
            if (palette is not null)
            {
                for (var index = 0; index < palette.Count; index++)
                {
                    build.Slots.Add(new WorldSkinSlot(WorldSkinSlotKind.Body, avatar.Id, Guid.Empty, index, Matrix4x4.Identity));
                }
            }
            else
            {
                build.Slots.Add(new WorldSkinSlot(WorldSkinSlotKind.Fixed, avatar.Id, Guid.Empty, 0, Matrix4x4.Identity));
            }

            var jointOffset = bodySlotStart - context.SlotBase;
            var firstVertex = checked((uint)build.Vertices.Count);
            var radius = 0f;
            for (var index = 0; index < geometry.VertexCount; index++)
            {
                var position = geometry.Positions[index];
                var normal = geometry.Normals[index];
                if (normal.LengthSquared() < 0.000001f)
                {
                    normal = Vector3.UnitZ;
                }

                radius = MathF.Max(radius, position.Length());
                var face = Math.Clamp(geometry.MaterialSlots[index], 0, Math.Max(0, faceMaterials.Count - 1));
                build.Vertices.Add(new WorldVertex(
                    SecondLifeCoordinates.ToRenderPosition(position),
                    Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(normal)),
                    geometry.TextureCoordinates[index],
                    Vector4.One)
                {
                    MaterialSlot = face,
                    ObjectId = avatar.Id,
                });
                build.Skins.Add(palette is null
                    ? WorldVertexSkin.Single(jointOffset)
                    : new WorldVertexSkin(geometry.SkinJoints![index] + new Vector4(jointOffset), geometry.SkinWeights![index]));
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

            var scale = MathF.Max(MathF.Abs(context.Root.Scale.X), MathF.Max(MathF.Abs(context.Root.Scale.Y), MathF.Abs(context.Root.Scale.Z)));
            var boundingRadius = MathF.Max(1.5f, radius * scale + AnimationMargin);
            foreach (var pair in faceIndexes.OrderBy(pair => pair.Key))
            {
                build.AddGroup(context, faceMaterials[pair.Key].ResolveTextureAlpha(build.Scene.Textures), pair.Value, boundingRadius, avatar.Id);
            }
        }

        private static void AddAttachment(OverlayBuild build, AvatarContext context, WorldSceneObject attachment)
        {
            var scene = build.Scene;
            var rootMatrix = context.Root.ToMatrix();
            Matrix4x4.Invert(rootMatrix, out var inverseRoot);
            var ownerAvatar = context.Avatar;
            var localTransform = Matrix4x4.Identity;
            var hasLocalTransform = ownerAvatar is not null && scene.AvatarAttachmentLocalTransforms.TryGetValue(attachment.Id, out localTransform);
            var hasPosedTransform = scene.AvatarAttachmentTransforms.TryGetValue(attachment.Id, out var posedTransform);

            // The rigid avatar-local placement this build starts from; every tick replaces it with the posed joint.
            Matrix4x4 rigidLocal;
            if (hasLocalTransform == true)
            {
                rigidLocal = localTransform;
            }
            else if (hasPosedTransform == true)
            {
                rigidLocal = posedTransform * inverseRoot;
            }
            else
            {
                var resolved = SecondLifeCoordinates.ResolveObjectTransform(attachment, build.ObjectsByLocalId);
                rigidLocal = Matrix4x4.CreateScale(SafeReciprocal(attachment.Scale)) * resolved * inverseRoot;
            }

            var rigidWorld = rigidLocal * rootMatrix;
            if (attachment.Particles is { Particle.MaxAge: > 0, BurstPartCount: > 0 } particles)
            {
                // Worn particle sources ride on the presented root; the viewport moves them every frame.
                var emitterPosition = Vector3.Transform(Vector3.Zero, rigidWorld);
                var emitterRotation = Matrix4x4.Decompose(rigidWorld, out _, out var emitterQuaternion, out _) == true ? emitterQuaternion : Quaternion.Identity;
                build.Emitters.Add(new WorldParticleEmitter(attachment.Id, emitterPosition, emitterRotation, particles, emitterPosition));
                if (context.RootIndex > 0)
                {
                    build.EmitterRoots[attachment.Id] = context.RootIndex;
                }
            }

            var faceMaterials = ResolveFaceMaterials(attachment, ownerAvatar);
            var geometry = attachment.Geometry;
            var isRigged = ownerAvatar is not null
                && geometry?.Skin is { } skin
                && geometry.SkinWeights is { } skinWeights
                && skinWeights.JointIndices.Length == geometry.Positions.Length * 4
                && skinWeights.Weights.Length == geometry.Positions.Length
                && skin.JointNames.Length > 0;
            var isAnimated = WorldVolumeMeshBuilder.IsFlexible(attachment) || geometry?.GltfAnimation is not null;
            build.HasAnimatedObjects |= isAnimated;

            var startVertex = build.Vertices.Count;
            var startIndex = build.Indices.Count;
            var startSkin = build.Skins.Count;
            var startSlot = build.Slots.Count;
            if (isRigged == true)
            {
                // The viewer's rigged meshes ignore the attachment matrix: vertices are skinned in avatar space by the
                // joint palette, then placed by the avatar root. An identity palette leaves the bind-shape positions.
                WorldMeshBuilder.AddObjectMesh(build.Vertices, build.Indices, attachment, Matrix4x4.Identity, 0, faceMaterials.Count, [Matrix4x4.Identity], null);
                AddRiggedSkins(build, context, attachment, build.Vertices.Count - startVertex);
            }
            else if (isAnimated == true)
            {
                // Flexible and animated GLTF prims are simulated in region space when the overlay is built; carry them
                // into avatar space so the presented root keeps them on the avatar until the next rebuild.
                AddPrimitive(build, attachment, Matrix4x4.CreateScale(attachment.Scale) * rigidWorld, faceMaterials, startVertex);
                for (var index = startVertex; index < build.Vertices.Count; index++)
                {
                    var vertex = build.Vertices[index];
                    var local = Vector3.Transform(WorldSkinPalette.ToSecondLife(vertex.Position), inverseRoot);
                    var localNormal = Vector3.TransformNormal(WorldSkinPalette.ToSecondLife(vertex.Normal), inverseRoot);
                    build.Vertices[index] = vertex with
                    {
                        Position = SecondLifeCoordinates.ToRenderPosition(local),
                        Normal = localNormal.LengthSquared() > 0.000001f ? Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(localNormal)) : vertex.Normal,
                    };
                }

                var slot = build.Slots.Count;
                build.Slots.Add(new WorldSkinSlot(WorldSkinSlotKind.Fixed, context.AvatarId, attachment.Id, 0, Matrix4x4.Identity));
                for (var index = startVertex; index < build.Vertices.Count; index++)
                {
                    build.Skins.Add(WorldVertexSkin.Single(slot - context.SlotBase));
                }
            }
            else
            {
                // Rigid prims keep their own scale in the vertices; the slot carries the rigid joint placement, which SL
                // does not scale by the linkset root.
                AddPrimitive(build, attachment, Matrix4x4.CreateScale(attachment.Scale), faceMaterials, startVertex);
                var slot = build.Slots.Count;
                build.Slots.Add(new WorldSkinSlot(WorldSkinSlotKind.Rigid, context.AvatarId, attachment.Id, 0, rigidLocal));
                for (var index = startVertex; index < build.Vertices.Count; index++)
                {
                    build.Skins.Add(WorldVertexSkin.Single(slot - context.SlotBase));
                }
            }

            if (build.Vertices.Count == startVertex || build.Indices.Count - startIndex < 3)
            {
                build.Vertices.RemoveRange(startVertex, build.Vertices.Count - startVertex);
                build.Skins.RemoveRange(startSkin, build.Skins.Count - startSkin);
                build.Indices.RemoveRange(startIndex, build.Indices.Count - startIndex);
                build.Slots.RemoveRange(startSlot, build.Slots.Count - startSlot);
                return;
            }

            var radius = 0f;
            for (var index = startVertex; index < build.Vertices.Count; index++)
            {
                var vertex = build.Vertices[index];
                var avatarLocal = isRigged || isAnimated
                    ? WorldSkinPalette.ToSecondLife(vertex.Position)
                    : Vector3.Transform(WorldSkinPalette.ToSecondLife(vertex.Position), rigidLocal);
                radius = MathF.Max(radius, avatarLocal.Length());
                build.Vertices[index] = vertex with { ObjectId = attachment.Id };
            }

            var faceIndexes = new Dictionary<int, List<uint>>();
            for (var index = startIndex; index + 2 < build.Indices.Count; index += 3)
            {
                var first = build.Indices[index];
                if (first < startVertex || first >= build.Vertices.Count)
                {
                    continue;
                }

                var face = Math.Clamp(build.Vertices[checked((int)first)].MaterialSlot, 0, faceMaterials.Count - 1);
                if (faceIndexes.TryGetValue(face, out var faceList) == false)
                {
                    faceList = [];
                    faceIndexes[face] = faceList;
                }

                for (var corner = 0; corner < 3; corner++)
                {
                    var vertex = build.Indices[index + corner];
                    if (vertex >= startVertex && vertex < build.Vertices.Count)
                    {
                        faceList.Add(vertex);
                    }
                }
            }

            var boundingRadius = MathF.Max(0.5f, radius + AnimationMargin);
            foreach (var pair in faceIndexes.OrderBy(pair => pair.Key))
            {
                build.AddGroup(context, faceMaterials[pair.Key].ResolveTextureAlpha(build.Scene.Textures), pair.Value, boundingRadius, attachment.Id);
            }
        }

        /// <summary>
        /// Gives a rigged attachment one palette slot per joint its weights actually use, and remaps each vertex's
        /// influences onto them; LLSkinningUtil clamps out-of-range joints to the last palette entry the same way.
        /// </summary>
        private static void AddRiggedSkins(
            OverlayBuild build,
            AvatarContext context,
            WorldSceneObject attachment,
            int vertexCount)
        {
            var geometry = attachment.Geometry!;
            var skinWeights = geometry.SkinWeights!;
            var lastJoint = geometry.Skin!.JointNames.Length - 1;
            build.Scene.AvatarAttachmentSkins.TryGetValue(attachment.Id, out var buildPalette);
            var slotsByJoint = new Dictionary<int, int>();
            for (var index = 0; index < vertexCount; index++)
            {
                var weights = skinWeights.Weights[index];
                var joints = new Vector4();
                for (var influence = 0; influence < 4; influence++)
                {
                    if (weights[influence] <= 0)
                    {
                        continue;
                    }

                    var joint = Math.Clamp(skinWeights.JointIndices[index * 4 + influence], 0, lastJoint);
                    if (slotsByJoint.TryGetValue(joint, out var slot) == false)
                    {
                        slot = build.Slots.Count;
                        var fallback = buildPalette is { Length: > 0 } ? buildPalette[Math.Min(joint, buildPalette.Length - 1)] : Matrix4x4.Identity;
                        build.Slots.Add(new WorldSkinSlot(WorldSkinSlotKind.Rigged, context.AvatarId, attachment.Id, joint, fallback));
                        slotsByJoint[joint] = slot;
                    }

                    joints[influence] = slot - context.SlotBase;
                }

                build.Skins.Add(new WorldVertexSkin(joints, weights));
            }
        }

        private static void AddPrimitive(
            OverlayBuild build,
            WorldSceneObject worldObject,
            Matrix4x4 transform,
            IReadOnlyList<WorldSurfaceMaterial> faceMaterials,
            int firstVertex)
        {
            var vertices = build.Vertices;
            var indices = build.Indices;
            if (worldObject.Geometry is { SculptMap: { } sculptMap })
            {
                WorldVolumeMeshBuilder.AddSculpt(vertices, indices, worldObject, sculptMap, transform, 0, faceMaterials.Count);
            }
            else if (worldObject.Geometry is not null)
            {
                WorldMeshBuilder.AddObjectMesh(vertices, indices, worldObject, transform, 0, faceMaterials.Count, null, build.TimeSeconds);
            }
            else if (worldObject.Shape is WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass)
            {
                WorldFoliageMeshBuilder.Add(vertices, indices, worldObject, transform);
            }
            else
            {
                WorldVolumeMeshBuilder.Add(vertices, indices, worldObject, transform, 0, faceMaterials.Count, build.FlexibleFrame);
            }

            if (vertices.Count > firstVertex)
            {
                WorldMeshBuilder.ApplyPlanarMapping(vertices, firstVertex, worldObject, transform, faceMaterials, 0);
            }
        }

        private static Vector3 SafeReciprocal(Vector3 scale)
        {
            return new Vector3(
                MathF.Abs(scale.X) > 0.000001f ? 1f / scale.X : 1f,
                MathF.Abs(scale.Y) > 0.000001f ? 1f / scale.Y : 1f,
                MathF.Abs(scale.Z) > 0.000001f ? 1f / scale.Z : 1f);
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
            var byKey = new Dictionary<(WorldSurfaceMaterial Material, Guid TransparentIdentity, int RootIndex), int>();
            var merged = new List<AvatarBatchGroup>(groups.Count);
            foreach (var group in groups)
            {
                // Each batch is drawn with one avatar root, so geometry of different avatars never merges.
                // Transparent geometry merges per material within a root; the root is already part of the
                // key, so per-object identity only multiplied batches.
                var key = (
                    group.Material,
                    Guid.Empty,
                    group.RootIndex);
                if (byKey.TryGetValue(key, out var index) == false)
                {
                    byKey[key] = merged.Count;
                    merged.Add(group);
                    continue;
                }

                // Append into the existing destination instead of copying it into a new list for every
                // merge. Crowded regions previously allocated gigabytes per build in these copies.
                var existing = merged[index];
                existing.Indexes.AddRange(group.Indexes);
                merged[index] = existing with
                {
                    BoundingRadius = MathF.Max(existing.BoundingRadius, group.BoundingRadius),
                };
            }

            return merged;
        }

        private static float HorizontalDistanceSquared(Vector3 left, Vector3 right)
        {
            var x = left.X - right.X;
            var y = left.Y - right.Y;
            return x * x + y * y;
        }

        private sealed record AvatarBatchGroup(
            WorldSurfaceMaterial Material,
            List<uint> Indexes,
            Vector3 Center,
            float BoundingRadius,
            Guid ObjectId,
            int RootIndex,
            int SlotBase);

        /// <summary>The root and palette range one avatar's body and attachments are built against.</summary>
        private sealed record AvatarContext(WorldSceneObject? Avatar, Guid AvatarId, WorldAvatarRoot Root, int RootIndex, int SlotBase);

        private sealed class OverlayBuild(
            WorldSceneSnapshot scene,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId,
            WorldFlexibleFrame? flexibleFrame,
            float timeSeconds)
        {
            public WorldSceneSnapshot Scene { get; } = scene;

            public IReadOnlyDictionary<uint, WorldSceneObject> ObjectsByLocalId { get; } = objectsByLocalId;

            public WorldFlexibleFrame? FlexibleFrame { get; } = flexibleFrame;

            public float TimeSeconds { get; } = timeSeconds;

            public List<WorldVertex> Vertices { get; } = [];

            public List<uint> Indices { get; } = [];

            public List<WorldVertexSkin> Skins { get; } = [];

            public List<WorldSkinSlot> Slots { get; } = [];

            public List<Guid> Roots { get; } = [Guid.Empty];

            public List<WorldAvatarRoot> RootFallbacks { get; } = [WorldAvatarRoot.Identity];

            public List<AvatarBatchGroup> Groups { get; } = [];

            public List<WorldParticleEmitter> Emitters { get; } = [];

            public Dictionary<Guid, int> EmitterRoots { get; } = [];

            public bool HasAnimatedObjects { get; set; }

            public AvatarContext BeginAvatar(WorldSceneObject avatar, WorldAvatarRoot root)
            {
                Roots.Add(avatar.Id);
                RootFallbacks.Add(root);
                return new AvatarContext(avatar, avatar.Id, root, Roots.Count - 1, Slots.Count);
            }

            /// <summary>Worn objects whose avatar is unknown are drawn where the simulator put them, on the identity root.</summary>
            public AvatarContext BeginRegionSpace()
            {
                return new AvatarContext(null, Guid.Empty, WorldAvatarRoot.Identity, 0, Slots.Count);
            }

            public void AddGroup(AvatarContext context, WorldSurfaceMaterial material, List<uint> indexes, float boundingRadius, Guid objectId)
            {
                Groups.Add(new AvatarBatchGroup(
                    material,
                    indexes,
                    SecondLifeCoordinates.ToRenderPosition(context.Root.Position),
                    boundingRadius,
                    objectId,
                    context.RootIndex,
                    context.SlotBase));
            }

            public WorldMesh ToMesh(Vector3 cameraPosition)
            {
                var cameraRenderPosition = SecondLifeCoordinates.ToRenderPosition(cameraPosition);
                var ordered = MergeGroups(Groups)
                    .OrderBy(group => group.Material.AlphaMode == WorldAlphaMode.Blend ? 1 : 0)
                    .ThenByDescending(group => group.Material.AlphaMode == WorldAlphaMode.Blend ? Vector3.DistanceSquared(group.Center, cameraRenderPosition) : 0)
                    .ToArray();
                var indexes = new List<uint>(ordered.Sum(group => group.Indexes.Count));
                var batches = new List<WorldDrawBatch>(ordered.Length);
                foreach (var group in ordered)
                {
                    var start = indexes.Count;
                    indexes.AddRange(group.Indexes);
                    batches.Add(new WorldDrawBatch(start, group.Indexes.Count, group.Material, group.Center, false, Array.Empty<Guid>(), Array.Empty<float>(), Array.Empty<float>())
                    {
                        BoundingRadius = group.BoundingRadius,
                        SkinRoot = group.RootIndex,
                        SkinBase = Roots.Count + group.SlotBase,
                    });
                }

                return new WorldMesh(Vertices.ToArray(), indexes.ToArray(), batches, Scene.Textures, Scene.Generation)
                {
                    HasAnimatedObjects = HasAnimatedObjects,
                    ParticleEmitters = Emitters,
                    Skinning = Skins.ToArray(),
                    SkinLayout = new WorldSkinLayout(Roots.ToArray(), RootFallbacks.ToArray(), Slots.ToArray()) { EmitterRoots = EmitterRoots },
                };
            }
        }
    }
}
