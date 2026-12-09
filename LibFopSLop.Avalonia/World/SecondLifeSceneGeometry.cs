using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    public readonly record struct WorldVertex(Vector3 Position, Vector3 Normal, Vector2 TextureCoordinate, Vector4 Color)
    {
        public int MaterialSlot { get; init; }

        public Vector2 TextureCoordinate1 { get; init; }

        public Vector2 TextureCoordinate2 { get; init; }

        public Vector2 TextureCoordinate3 { get; init; }

        public Guid ObjectId { get; init; }
    }

    public sealed record WorldMesh(
        WorldVertex[] Vertices,
        uint[] Indices,
        IReadOnlyList<WorldDrawBatch> Batches,
        IReadOnlyDictionary<Guid, WorldTextureAsset> Textures,
        long Generation)
    {
        public IReadOnlyList<WorldParticleEmitter> ParticleEmitters { get; init; } = Array.Empty<WorldParticleEmitter>();

        public IReadOnlyList<WorldPointLight> Lights { get; init; } = Array.Empty<WorldPointLight>();

        /// <summary>True when the mesh contains flexible prims that need periodic rebuilds for animation.</summary>
        public bool HasAnimatedObjects { get; init; }

        public IReadOnlyList<WorldReflectionProbe> ReflectionProbes { get; init; } = Array.Empty<WorldReflectionProbe>();

        public IReadOnlyList<WorldSpotLight> SpotLights { get; init; } = Array.Empty<WorldSpotLight>();

        /// <summary>Per-vertex skinning for a GPU-skinned avatar overlay, parallel to <see cref="Vertices"/>.</summary>
        public WorldVertexSkin[]? Skinning { get; init; }

        /// <summary>The palette layout that <see cref="Skinning"/> indexes.</summary>
        public WorldSkinLayout? SkinLayout { get; init; }
    }

    /// <summary>A Second Life region-space position and rotation without scale.</summary>
    public readonly record struct WorldRigidPose(Vector3 Position, Quaternion Rotation);

    public static class SecondLifeCoordinates
    {
        private static readonly Matrix4x4 s_toRender = new(
            1, 0, 0, 0,
            0, 0, -1, 0,
            0, 1, 0, 0,
            0, 0, 0, 1);

        public static Vector3 ToRenderPosition(Vector3 position)
        {
            return Vector3.Transform(position, s_toRender);
        }

        /// <summary>
        /// The render-space matrix that carries geometry baked at <paramref name="from"/> rigidly to <paramref name="to"/>:
        /// back to Second Life space, out of the old root, into the new root, and back to render space.
        /// </summary>
        public static Matrix4x4 CreateRenderSpaceRigidDelta(WorldRigidPose from, WorldRigidPose to)
        {
            var fromRoot = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(from.Rotation)) * Matrix4x4.CreateTranslation(from.Position);
            var toRoot = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(to.Rotation)) * Matrix4x4.CreateTranslation(to.Position);
            if (Matrix4x4.Invert(fromRoot, out var inverseFrom) == false || Matrix4x4.Invert(s_toRender, out var toSecondLife) == false)
            {
                return Matrix4x4.Identity;
            }

            return toSecondLife * inverseFrom * toRoot * s_toRender;
        }

        public static Vector3 ToRenderDirection(Vector3 direction)
        {
            return Vector3.TransformNormal(direction, s_toRender);
        }

        public static Matrix4x4 ResolveObjectTransform(WorldSceneObject worldObject, IReadOnlyDictionary<uint, WorldSceneObject> byLocalId)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            ArgumentNullException.ThrowIfNull(byLocalId);

            var rigidTransform = ResolveRigidTransform(worldObject, byLocalId, []);
            return Matrix4x4.CreateScale(worldObject.Scale) * rigidTransform;
        }

        private static Matrix4x4 ResolveRigidTransform(
            WorldSceneObject worldObject,
            IReadOnlyDictionary<uint, WorldSceneObject> byLocalId,
            HashSet<uint> visited)
        {
            var local = Matrix4x4.CreateFromQuaternion(worldObject.Rotation)
                * Matrix4x4.CreateTranslation(worldObject.Position);
            if (visited.Add(worldObject.LocalId) == false)
            {
                return Matrix4x4.Identity;
            }

            try
            {
                if (worldObject.ParentLocalId == 0 || byLocalId.TryGetValue(worldObject.ParentLocalId, out var parent) == false)
                {
                    return local;
                }

                return local * ResolveRigidTransform(parent, byLocalId, visited);
            }
            finally
            {
                visited.Remove(worldObject.LocalId);
            }
        }
    }

    public static class WorldMeshBuilder
    {
        private const float TerrainCellSize = 1f;
        // The viewer's default RenderTerrainScale is 12 metres per detail-texture repeat.
        private const float TerrainDetailScale = 1f / 12f;

        public static int SelectMeshLod(WorldSceneObject worldObject, Vector3 cameraPosition)
        {
            ArgumentNullException.ThrowIfNull(worldObject);

            var radius = Math.Max(worldObject.Scale.Length() * 0.5f, 0.1f);
            var distance = Math.Max(Vector3.Distance(cameraPosition, worldObject.Position), radius);
            var projectedSize = radius / (distance * MathF.Tan(MathF.PI / 6f));
            if (projectedSize >= 0.35f)
            {
                return 3;
            }

            if (projectedSize >= 0.12f)
            {
                return 2;
            }

            if (projectedSize >= 0.04f)
            {
                return 1;
            }

            return 0;
        }

        /// <summary>
        /// Picks the sculpt map grid density the same way the viewer keys sculpt LOD off the
        /// projected size of the instance. Regions can contain thousands of small sculpted
        /// prims; regenerating a full 32x32 grid for every one of them dominates the static
        /// scene build, while the distant ones cover only a few pixels.
        /// </summary>
        public static float SelectSculptDetail(WorldSceneObject worldObject, Vector3 cameraPosition)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            return SelectMeshLod(worldObject, cameraPosition) switch
            {
                3 => 4f,
                2 => 3f,
                1 => 2f,
                _ => 1f,
            };
        }

        /// <summary>
        /// Identifies static prims whose geometry and world transform are exactly interchangeable.
        /// Regions occasionally contain thousands of coincident copies of one prim (object spam);
        /// drawing each copy multiplies the vertex count and fill cost without adding any detail.
        /// </summary>
        private sealed class DuplicatePrimKey : IEquatable<DuplicatePrimKey>
        {
            public Guid GeometryAssetId { get; init; }
            public WorldObjectMesh? Geometry { get; init; }
            public byte SculptType { get; init; }
            public int GeometryLod { get; init; }
            public Vector3 Position { get; init; }
            public Quaternion Rotation { get; init; }
            public Vector3 Scale { get; init; }
            public WorldPrimitiveParameters Parameters { get; init; } = new();
            public WorldPrimitiveShape Shape { get; init; }
            public byte Variant { get; init; }
            public Vector4 Color { get; init; }
            public WorldFlexibleParameters? Flexible { get; init; }
            public IReadOnlyList<WorldSurfaceMaterial> Materials { get; init; } = Array.Empty<WorldSurfaceMaterial>();

            public bool Equals(DuplicatePrimKey? other)
            {
                return other is not null
                    && GeometryAssetId == other.GeometryAssetId
                    && ReferenceEquals(Geometry, other.Geometry)
                    && SculptType == other.SculptType
                    && GeometryLod == other.GeometryLod
                    && Position == other.Position
                    && Rotation == other.Rotation
                    && Scale == other.Scale
                    && Parameters == other.Parameters
                    && Shape == other.Shape
                    && Variant == other.Variant
                    && Color == other.Color
                    && Flexible == other.Flexible
                    && Materials.SequenceEqual(other.Materials);
            }

            public override bool Equals(object? obj)
            {
                return Equals(obj as DuplicatePrimKey);
            }

            public override int GetHashCode()
            {
                var hash = new HashCode();
                hash.Add(GeometryAssetId);
                hash.Add(SculptType);
                hash.Add(GeometryLod);
                hash.Add(Position);
                hash.Add(Rotation);
                hash.Add(Scale);
                hash.Add(Parameters);
                hash.Add(Shape);
                hash.Add(Variant);
                hash.Add(Color);
                hash.Add(Flexible);
                hash.Add(Materials.Count);
                foreach (var material in Materials)
                {
                    hash.Add(material);
                }

                return hash.ToHashCode();
            }
        }

        private static bool CanDeduplicate(WorldSceneObject worldObject)
        {
            return worldObject.ParentLocalId == 0
                && worldObject.Shape != WorldPrimitiveShape.Avatar
                && worldObject.AttachmentPoint == 0
                && worldObject.Particles is null
                && worldObject.Light is null
                && worldObject.LightImage is null
                && worldObject.ReflectionProbe is null;
        }

        private static DuplicatePrimKey? CreateDuplicateKey(WorldSceneObject worldObject)
        {
            if (CanDeduplicate(worldObject) == false)
            {
                return null;
            }

            return new DuplicatePrimKey
            {
                GeometryAssetId = worldObject.GeometryAssetId,
                Geometry = worldObject.Geometry,
                SculptType = worldObject.SculptType,
                GeometryLod = worldObject.GeometryLod,
                Position = worldObject.Position,
                Rotation = worldObject.Rotation,
                Scale = worldObject.Scale,
                Parameters = worldObject.Parameters,
                Shape = worldObject.Shape,
                Variant = worldObject.Variant,
                Color = worldObject.Color,
                Flexible = worldObject.Flexible,
                Materials = worldObject.FaceMaterials,
            };
        }

        private static Dictionary<DuplicatePrimKey, int> CountDuplicatePrimitives(WorldSceneSnapshot scene)
        {
            var counts = new Dictionary<DuplicatePrimKey, int>();
            foreach (var worldObject in scene.Objects)
            {
                var key = CreateDuplicateKey(worldObject);
                if (key is null)
                {
                    continue;
                }

                counts[key] = counts.TryGetValue(key, out var count) ? count + 1 : 1;
            }

            return counts;
        }

        /// <summary>
        /// Replaces N coincident alpha-blended copies with one copy whose alpha accumulates the same
        /// coverage: repeated source-over blending of alpha a yields 1 - (1 - a)^N.
        /// </summary>
        private static IReadOnlyList<WorldSurfaceMaterial> CompensateDuplicateAlpha(
            IReadOnlyList<WorldSurfaceMaterial> materials,
            int duplicateCount)
        {
            if (duplicateCount <= 1)
            {
                return materials;
            }

            WorldSurfaceMaterial[]? adjusted = null;
            for (var index = 0; index < materials.Count; index++)
            {
                var material = materials[index];
                if (material.AlphaMode != WorldAlphaMode.Blend)
                {
                    continue;
                }

                adjusted ??= materials.ToArray();
                var alpha = Math.Clamp(material.Color.W, 0f, 1f);
                var stacked = 1f - MathF.Pow(1f - alpha, duplicateCount);
                adjusted[index] = material with
                {
                    Color = new Vector4(material.Color.X, material.Color.Y, material.Color.Z, stacked),
                };
            }

            return adjusted ?? materials;
        }

        public static WorldMesh Build(
            WorldSceneSnapshot scene,
            Vector3 cameraPosition,
            float drawDistance,
            bool includeAvatars = true,
            WorldFlexibleSimulator? flexibleSimulator = null,
            float timeSeconds = 0)
        {
            ArgumentNullException.ThrowIfNull(scene);

            var vertices = new List<WorldVertex>();
            var indices = new List<uint>();
            var slots = new List<MaterialSlot>();
            var hasAnimatedObjects = false;
            var flexibleFrame = flexibleSimulator is null
                ? null
                : new WorldFlexibleFrame(flexibleSimulator, cameraPosition, scene.Wind, timeSeconds);
            var maximumDistanceSquared = drawDistance * drawDistance;
            var objectsByLocalId = scene.Objects.ToDictionary(worldObject => worldObject.LocalId);
            var objectsById = scene.Objects.ToDictionary(worldObject => worldObject.Id);
            // Pre-size the build buffers from the static geometry we are about to tessellate.
            // Repeated List growth for hundreds of thousands of vertices was a large share of the
            // ~230 MB allocated by every region rebuild.
            long estimatedVertices = 0;
            foreach (var worldObject in scene.Objects)
            {
                if (WorldAttachmentHierarchy.IsWorn(worldObject, objectsByLocalId) == true)
                {
                    continue;
                }

                estimatedVertices += worldObject.Geometry is { Positions.Length: > 0 } geometry
                    ? geometry.Positions.Length
                    : 128;
            }

            var vertexCapacity = (int)Math.Clamp(estimatedVertices, 4096, 2_000_000);
            vertices.Capacity = vertexCapacity;
            indices.Capacity = Math.Min(vertexCapacity * 4, 8_000_000);
            var emitters = new List<WorldParticleEmitter>();
            var lights = new List<WorldPointLightCandidate>();
            var spotLights = new List<WorldSpotLightCandidate>();
            var reflectionProbes = new List<WorldReflectionProbeCandidate>();
            var terrainByCoordinate = scene.Terrain.ToDictionary(patch => (patch.PatchX, patch.PatchY));
            var terrainStep = TerrainDetailStep(drawDistance);
            var terrainSlot = slots.Count;
            var legacyTerrainTextureIds = scene.TerrainMaterial.LegacyTextureIds.Take(4).ToArray();

            // LLTerrainMaterials::getMaterialType: any ready detail texture selects legacy texture terrain;
            // otherwise the swatches render as GLTF materials once at least one has resolved.
            var terrainTextures = scene.Textures;
            WorldTerrainPbrLayers? terrainPbr = null;
            if (legacyTerrainTextureIds.Any(id => id != Guid.Empty && scene.Textures.ContainsKey(id)) == false)
            {
                terrainPbr = WorldTerrainPbrAtlas.Build(scene.TerrainMaterial.PbrMaterials, scene.Textures, out var atlases);
                if (terrainPbr is not null)
                {
                    terrainTextures = new WorldTextureOverlay(scene.Textures, atlases);
                }
            }

            slots.Add(new MaterialSlot(
                new WorldSurfaceMaterial { Color = Vector4.One },
                true,
                terrainPbr is null
                    ? legacyTerrainTextureIds
                    : [terrainPbr.BaseColorAtlasId, terrainPbr.NormalAtlasId, terrainPbr.MetallicRoughnessAtlasId, terrainPbr.EmissiveAtlasId],
                scene.TerrainMaterial.HeightStarts,
                scene.TerrainMaterial.HeightRanges)
            {
                TerrainPbr = terrainPbr,
            });

            foreach (var patch in scene.Terrain)
            {
                var patchCenter = new Vector3(
                    patch.PatchX * patch.Size + patch.Size / 2f,
                    patch.PatchY * patch.Size + patch.Size / 2f,
                    0);
                if (HorizontalDistanceSquared(cameraPosition, patchCenter) <= maximumDistanceSquared)
                {
                    AddTerrain(vertices, indices, patch, terrainByCoordinate, terrainStep, terrainSlot);
                }
            }

            if (scene.WaterHeight is { } waterHeight)
            {
                var waterSlot = slots.Count;
                slots.Add(new MaterialSlot(
                    new WorldSurfaceMaterial
                    {
                        Color = new Vector4(0.16f, 0.34f, 0.44f, 0.66f),
                        AlphaMode = WorldAlphaMode.Blend,
                        DoubleSided = true,
                        Roughness = 0.25f,
                        IsWater = true,
                    },
                    false,
                    Array.Empty<Guid>(),
                    Array.Empty<float>(),
                    Array.Empty<float>()));
                AddWaterPlane(vertices, indices, cameraPosition, drawDistance, waterHeight, waterSlot);
            }

            var duplicateCounts = CountDuplicatePrimitives(scene);
            HashSet<DuplicatePrimKey>? builtDuplicates = duplicateCounts.Count > 0 ? [] : null;

            foreach (var worldObject in scene.Objects)
            {
                if (includeAvatars == false && worldObject.Shape == WorldPrimitiveShape.Avatar)
                {
                    continue;
                }

                var worldPosition = ResolveWorldPosition(worldObject, objectsByLocalId);
                if (HorizontalDistanceSquared(cameraPosition, worldPosition) > maximumDistanceSquared)
                {
                    continue;
                }

                var faceMaterials = worldObject.FaceMaterials.Count == 0
                    ? [new WorldSurfaceMaterial { Color = worldObject.Color }]
                    : worldObject.FaceMaterials;
                if (builtDuplicates is not null
                    && CanDeduplicate(worldObject)
                    && CreateDuplicateKey(worldObject) is { } duplicateKey
                    && duplicateCounts.TryGetValue(duplicateKey, out var duplicateCount))
                {
                    if (builtDuplicates.Add(duplicateKey) == false)
                    {
                        continue;
                    }

                    faceMaterials = CompensateDuplicateAlpha(faceMaterials, duplicateCount);
                }
                var firstMaterialSlot = slots.Count;
                foreach (var material in faceMaterials)
                {
                    slots.Add(new MaterialSlot(material.ResolveTextureAlpha(scene.Textures), false, Array.Empty<Guid>(), Array.Empty<float>(), Array.Empty<float>()));
                }

                var firstVertex = vertices.Count;
                var transform = SecondLifeCoordinates.ResolveObjectTransform(worldObject, objectsByLocalId);
                if (worldObject.Particles is { Particle.MaxAge: > 0, BurstPartCount: > 0 } particles)
                {
                    var rotation = Matrix4x4.Decompose(transform, out _, out var decomposedRotation, out _) == true
                        ? decomposedRotation
                        : Quaternion.Identity;
                    var targetPosition = TryResolveObjectPosition(particles.TargetId, objectsById, objectsByLocalId) ?? worldPosition;
                    emitters.Add(new WorldParticleEmitter(worldObject.Id, worldPosition, rotation, particles, targetPosition));
                }
                if (worldObject.Light is { } light)
                {
                    var lightDistanceSquared = HorizontalDistanceSquared(cameraPosition, worldPosition);
                    if (worldObject.LightImage is { } lightImage)
                    {
                        var decomposed = Matrix4x4.Decompose(transform, out var scale, out var decomposedRotation, out _);
                        var rotation = decomposed == true ? decomposedRotation : Quaternion.Identity;
                        var renderPosition = SecondLifeCoordinates.ToRenderPosition(worldPosition);
                        var direction = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(-Vector3.UnitZ, rotation)));
                        var up = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitY, rotation)));
                        var fov = Math.Clamp(lightImage.Parameters.X, 0.1f, MathF.PI - 0.1f);
                        var aspect = MathF.Max(MathF.Abs(scale.X), 0.01f) / MathF.Max(MathF.Abs(scale.Y), 0.01f);
                        var near = 0.1f;
                        var far = MathF.Max(light.Radius * 1.5f, 1f);
                        var origin = renderPosition - direction * MathF.Max(MathF.Abs(scale.Z), 0.1f) * 0.5f;
                        var view = Matrix4x4.CreateLookAt(origin, origin + direction, up);
                        var projection = Matrix4x4.CreatePerspectiveFieldOfView(fov, aspect, near, far);
                        var bias = Matrix4x4.CreateScale(0.5f, -0.5f, 0.5f) * Matrix4x4.CreateTranslation(0.5f, 0.5f, 0.5f);
                        var viewProjection = view * projection;
                        spotLights.Add(new WorldSpotLightCandidate(
                            new WorldSpotLight(
                                renderPosition,
                                light.Color,
                                direction,
                                lightImage.TextureId,
                                viewProjection * bias,
                                viewProjection,
                                light.Radius,
                                light.Cutoff,
                                light.Falloff,
                                Math.Clamp(MathF.Cos(fov * 0.5f), 0.01f, 0.9f),
                                lightImage.Parameters.Y,
                                lightImage.Parameters.Z),
                            lightDistanceSquared));
                    }
                    else
                    {
                        lights.Add(new WorldPointLightCandidate(
                            new WorldPointLight(
                                SecondLifeCoordinates.ToRenderPosition(worldPosition),
                                light.Color,
                                light.Radius,
                                light.Cutoff,
                                light.Falloff),
                            lightDistanceSquared));
                    }
                }
                if (worldObject.ReflectionProbe is { } probe)
                {
                    var decomposed = Matrix4x4.Decompose(transform, out var probeScale, out var probeRotation, out _);
                    var rotation = decomposed == true ? probeRotation : Quaternion.Identity;
                    var axisX = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitX, rotation)));
                    var axisY = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitY, rotation)));
                    var axisZ = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitZ, rotation)));
                    reflectionProbes.Add(new WorldReflectionProbeCandidate(
                        new WorldReflectionProbe(
                            SecondLifeCoordinates.ToRenderPosition(worldPosition),
                            probe.Ambiance,
                            probe.ClipDistance,
                            probe.Flags,
                            axisX,
                            axisY,
                            axisZ,
                            new Vector3(
                                MathF.Max(MathF.Abs(probeScale.X), 0.05f) * 0.5f,
                                MathF.Max(MathF.Abs(probeScale.Y), 0.05f) * 0.5f,
                                MathF.Max(MathF.Abs(probeScale.Z), 0.05f) * 0.5f)),
                        HorizontalDistanceSquared(cameraPosition, worldPosition)));
                }

                if (WorldAttachmentHierarchy.IsWorn(worldObject, objectsByLocalId))
                {
                    // Worn objects and their child prims are rebuilt into the animated avatar overlay,
                    // where the attachment point follows the posed skeleton joint. Their lights, probes
                    // and particles were already collected above.
                    continue;
                }

                if (worldObject.Geometry is { SculptMap: { } sculptMap })
                {
                    WorldVolumeMeshBuilder.AddSculpt(
                        vertices,
                        indices,
                        worldObject,
                        sculptMap,
                        transform,
                        firstMaterialSlot,
                        faceMaterials.Count,
                        SelectSculptDetail(worldObject, cameraPosition));
                }
                else if (worldObject.Geometry is not null)
                {
                    hasAnimatedObjects |= worldObject.Geometry.GltfAnimation is not null;
                    AddObjectMesh(vertices, indices, worldObject, transform, firstMaterialSlot, faceMaterials.Count, gltfAnimationTime: timeSeconds);
                }
                else if (worldObject.Shape == WorldPrimitiveShape.Avatar)
                {
                    WorldAvatarMeshBuilder.Add(vertices, indices, worldObject, transform, firstMaterialSlot, faceMaterials.Count);
                }
                else if (worldObject.Shape is WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass)
                {
                    WorldFoliageMeshBuilder.Add(vertices, indices, worldObject, transform);
                    SetMaterialSlot(vertices, firstVertex, firstMaterialSlot);
                }
                else
                {
                    hasAnimatedObjects |= WorldVolumeMeshBuilder.IsFlexible(worldObject);
                    WorldVolumeMeshBuilder.Add(vertices, indices, worldObject, transform, firstMaterialSlot, faceMaterials.Count, flexibleFrame);
                }

                ApplyPlanarMapping(vertices, firstVertex, worldObject, transform, faceMaterials, firstMaterialSlot);
                SetObjectId(vertices, firstVertex, worldObject.Id);
            }

            if (vertices.Count == 0)
            {
                AddCheckerboard(vertices, indices, cameraPosition);
                slots[terrainSlot] = new MaterialSlot(new WorldSurfaceMaterial(), false, Array.Empty<Guid>(), Array.Empty<float>(), Array.Empty<float>());
            }

            var mesh = BuildBatches(vertices, indices, slots, terrainTextures, scene.Generation, cameraPosition);
            return mesh with
            {
                ParticleEmitters = emitters,
                Lights = lights
                    .OrderBy(candidate => candidate.DistanceSquared)
                    .Take(8)
                    .Select(candidate => candidate.Light)
                    .ToArray(),
                HasAnimatedObjects = hasAnimatedObjects,
                ReflectionProbes = reflectionProbes
                    .OrderBy(candidate => candidate.DistanceSquared)
                    .Take(4)
                    .Select(candidate => candidate.Probe)
                    .ToArray(),
                SpotLights = spotLights
                    .OrderBy(candidate => candidate.DistanceSquared)
                    .Take(2)
                    .Select(candidate => candidate.Light)
                    .ToArray(),
            };
        }

        private static Vector3? TryResolveObjectPosition(
            Guid objectId,
            IReadOnlyDictionary<Guid, WorldSceneObject> objectsById,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId)
        {
            if (objectId == Guid.Empty || objectsById.TryGetValue(objectId, out var target) == false)
            {
                return null;
            }

            return Vector3.Transform(Vector3.Zero, SecondLifeCoordinates.ResolveObjectTransform(target, objectsByLocalId));
        }

        internal static void AddObjectMesh(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 transform,
            int firstMaterialSlot,
            int materialCount,
            IReadOnlyList<Matrix4x4>? skinPalette = null,
            float? gltfAnimationTime = null)
        {
            var mesh = worldObject.Geometry!;
            if (mesh.GltfAnimation is { } animation && gltfAnimationTime is { } animationTime)
            {
                mesh = animation.Pose(mesh, animationTime);
            }

            var textureCoordinates1 = mesh.TextureCoordinates1;
            var textureCoordinates2 = mesh.TextureCoordinates2;
            var textureCoordinates3 = mesh.TextureCoordinates3;
            var vertexColors = mesh.VertexColors;
            if (mesh.Positions.Length == 0
                || mesh.Normals.Length != mesh.Positions.Length
                || mesh.TextureCoordinates.Length != mesh.Positions.Length
                || (textureCoordinates1 is not null && textureCoordinates1.Length != mesh.Positions.Length)
                || (textureCoordinates2 is not null && textureCoordinates2.Length != mesh.Positions.Length)
                || (textureCoordinates3 is not null && textureCoordinates3.Length != mesh.Positions.Length)
                || (vertexColors is not null && vertexColors.Length != mesh.Positions.Length))
            {
                return;
            }

            var firstVertex = checked((uint)vertices.Count);
            Matrix4x4.Invert(transform, out var inverse);
            var normalTransform = Matrix4x4.Transpose(inverse);
            // Classic mesh assets share the sculpt flags: mirror reflects local X and invert flips
            // normals. Both reverse triangle winding, so setting both cancels the winding flip.
            var mirror = (worldObject.SculptType & 0x80) != 0;
            var invert = (worldObject.SculptType & 0x40) != 0;
            var reverseWinding = mirror != invert;
            var skin = mesh.Skin;
            var skinWeights = mesh.SkinWeights;
            var skinned = skinPalette is { Count: > 0 }
                && skin is not null
                && skinWeights is not null
                && skinWeights.JointIndices.Length == mesh.Positions.Length * 4
                && skinWeights.Weights.Length == mesh.Positions.Length;
            for (var index = 0; index < mesh.Positions.Length; index++)
            {
                var localPosition = mesh.Positions[index];
                var localNormal = mesh.Normals[index];
                if (mirror == true)
                {
                    localPosition.X = -localPosition.X;
                    localNormal.X = -localNormal.X;
                }

                if (invert == true)
                {
                    localNormal = -localNormal;
                }

                Vector3 position;
                Vector3 normal;
                if (skinned == true)
                {
                    var bindPosition = Vector3.Transform(localPosition, skin!.BindShapeMatrix);
                    // llface.cpp: rigged normal matrices use the inverse-transpose of the bind shape.
                    var normalBindMatrix = Matrix4x4.Invert(skin.BindShapeMatrix, out var inverseBindShape) == true
                        ? Matrix4x4.Transpose(inverseBindShape)
                        : skin.BindShapeMatrix;
                    var bindNormal = Vector3.TransformNormal(localNormal, normalBindMatrix);
                    var weightedPosition = Vector3.Zero;
                    var weightedNormal = Vector3.Zero;
                    var weightSum = 0f;
                    var vertexWeights = skinWeights!.Weights[index];
                    var jointOffset = index * 4;
                    for (var influence = 0; influence < 4; influence++)
                    {
                        var amount = vertexWeights[influence];
                        if (amount <= 0f)
                        {
                            continue;
                        }

                        // llskinningutil.cpp clamps indices to the palette's last joint.
                        var joint = Math.Min(skinWeights.JointIndices[jointOffset + influence], skinPalette!.Count - 1);
                        var jointMatrix = skinPalette[joint];
                        weightedPosition += Vector3.Transform(bindPosition, jointMatrix) * amount;
                        weightedNormal += Vector3.TransformNormal(bindNormal, jointMatrix) * amount;
                        weightSum += amount;
                    }

                    if (weightSum > 0.000001f)
                    {
                        position = Vector3.Transform(weightedPosition / weightSum, transform);
                        normal = Vector3.TransformNormal(weightedNormal / weightSum, normalTransform);
                    }
                    else
                    {
                        position = Vector3.Transform(bindPosition, transform);
                        normal = Vector3.TransformNormal(bindNormal, normalTransform);
                    }
                }
                else
                {
                    position = Vector3.Transform(localPosition, transform);
                    normal = Vector3.TransformNormal(localNormal, normalTransform);
                }

                if (normal.LengthSquared() < 0.000001f)
                {
                    normal = Vector3.UnitZ;
                }

                var face = mesh.MaterialSlots is { Length: > 0 } materialSlots && index < materialSlots.Length
                    ? materialSlots[index]
                    : 0;
                vertices.Add(new WorldVertex(
                    SecondLifeCoordinates.ToRenderPosition(position),
                    Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(normal)),
                    mesh.TextureCoordinates[index],
                    vertexColors is not null ? vertexColors[index] : Vector4.One)
                {
                    TextureCoordinate1 = textureCoordinates1 is not null ? textureCoordinates1[index] : Vector2.Zero,
                    TextureCoordinate2 = textureCoordinates2 is not null ? textureCoordinates2[index] : Vector2.Zero,
                    TextureCoordinate3 = textureCoordinates3 is not null ? textureCoordinates3[index] : Vector2.Zero,
                    MaterialSlot = firstMaterialSlot + Math.Clamp(face, 0, Math.Max(0, materialCount - 1)),
                });
            }

            for (var index = 0; index + 2 < mesh.Indices.Length; index += 3)
            {
                var a = mesh.Indices[index];
                var b = mesh.Indices[index + 1];
                var c = mesh.Indices[index + 2];
                if (a >= mesh.Positions.Length || b >= mesh.Positions.Length || c >= mesh.Positions.Length)
                {
                    continue;
                }

                indices.Add(firstVertex + a);
                if (reverseWinding == true)
                {
                    indices.Add(firstVertex + c);
                    indices.Add(firstVertex + b);
                }
                else
                {
                    indices.Add(firstVertex + b);
                    indices.Add(firstVertex + c);
                }
            }
        }

        private static Vector3 ResolveWorldPosition(WorldSceneObject worldObject, IReadOnlyDictionary<uint, WorldSceneObject> byLocalId)
        {
            var transform = SecondLifeCoordinates.ResolveObjectTransform(worldObject, byLocalId);
            return Vector3.Transform(Vector3.Zero, transform);
        }

        private static void AddTerrain(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldTerrainPatch patch,
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
            int detailStep,
            int materialSlot)
        {
            var hasEast = HasCompatibleTerrainPatch(terrain, patch.PatchX + 1, patch.PatchY, patch.Size);
            var hasNorth = HasCompatibleTerrainPatch(terrain, patch.PatchX, patch.PatchY + 1, patch.Size);
            var maximumLocalX = hasEast == true ? patch.Size : patch.Size - 1;
            var maximumLocalY = hasNorth == true ? patch.Size : patch.Size - 1;
            var localXCoordinates = BuildTerrainCoordinates(maximumLocalX, detailStep);
            var localYCoordinates = BuildTerrainCoordinates(maximumLocalY, detailStep);
            var rowWidth = localXCoordinates.Count;
            var firstVertex = checked((uint)vertices.Count);
            // Terrain detail comes entirely from the four height-blended textures; the viewer does not
            // tint the surface with a vertex colour.
            var color = Vector4.One;
            var patchOriginX = patch.PatchX * patch.Size;
            var patchOriginY = patch.PatchY * patch.Size;

            foreach (var localY in localYCoordinates)
            {
                foreach (var localX in localXCoordinates)
                {
                    var globalX = patchOriginX + localX;
                    var globalY = patchOriginY + localY;
                    var left = SampleTerrainHeight(terrain, patch, globalX - detailStep, globalY);
                    var right = SampleTerrainHeight(terrain, patch, globalX + detailStep, globalY);
                    var down = SampleTerrainHeight(terrain, patch, globalX, globalY - detailStep);
                    var up = SampleTerrainHeight(terrain, patch, globalX, globalY + detailStep);
                    var normal = Vector3.Normalize(new Vector3(left - right, down - up, 2f * detailStep));
                    var position = new Vector3(
                        globalX * TerrainCellSize,
                        globalY * TerrainCellSize,
                        SampleTerrainHeight(terrain, patch, globalX, globalY));
                    vertices.Add(new WorldVertex(
                        SecondLifeCoordinates.ToRenderPosition(position),
                        Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(normal)),
                        new Vector2(globalX * TerrainDetailScale, globalY * TerrainDetailScale),
                        color)
                    {
                        MaterialSlot = materialSlot,
                    });
                }
            }

            for (var y = 0; y < localYCoordinates.Count - 1; y++)
            {
                for (var x = 0; x < localXCoordinates.Count - 1; x++)
                {
                    var lowerLeft = firstVertex + checked((uint)(y * rowWidth + x));
                    var lowerRight = lowerLeft + 1;
                    var upperLeft = lowerLeft + checked((uint)rowWidth);
                    var upperRight = upperLeft + 1;
                    indices.Add(lowerLeft);
                    indices.Add(lowerRight);
                    indices.Add(upperRight);
                    indices.Add(lowerLeft);
                    indices.Add(upperRight);
                    indices.Add(upperLeft);
                }
            }
        }

        private static WorldMesh BuildBatches(
            List<WorldVertex> vertices,
            List<uint> indices,
            IReadOnlyList<MaterialSlot> slots,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures,
            long generation,
            Vector3 cameraPosition)
        {
            var groups = new Dictionary<BatchKey, BatchAccumulator>();
            for (var index = 0; index + 2 < indices.Count; index += 3)
            {
                var firstVertex = vertices[checked((int)indices[index])];
                var slotIndex = Math.Clamp(firstVertex.MaterialSlot, 0, slots.Count - 1);
                var slot = slots[slotIndex];
                var transparentIdentity = slot.Material.AlphaMode == WorldAlphaMode.Blend ? slotIndex : -1;
                var key = new BatchKey(slot.Material, slot.IsTerrain, string.Join(";", slot.TerrainTextureIds), transparentIdentity);
                if (groups.TryGetValue(key, out var group) == false)
                {
                    group = new BatchAccumulator(slot);
                    groups[key] = group;
                }

                for (var offset = 0; offset < 3; offset++)
                {
                    var vertexIndex = indices[index + offset];
                    group.Indices.Add(vertexIndex);
                    group.PositionSum += vertices[checked((int)vertexIndex)].Position;
                    group.PositionCount++;
                }
            }

            var cameraRenderPosition = SecondLifeCoordinates.ToRenderPosition(cameraPosition);
            var ordered = groups.Values
                .OrderBy(group => group.Slot.Material.AlphaMode == WorldAlphaMode.Blend ? 1 : 0)
                .ThenByDescending(group => group.Slot.Material.AlphaMode == WorldAlphaMode.Blend
                    ? Vector3.DistanceSquared(group.Center, cameraRenderPosition)
                    : 0)
                .ToArray();
            var sortedIndices = new List<uint>(indices.Count);
            var batches = new List<WorldDrawBatch>(ordered.Length);
            foreach (var group in ordered)
            {
                var start = sortedIndices.Count;
                sortedIndices.AddRange(group.Indices);
                var center = group.Center;
                var maximumDistanceSquared = 0f;
                foreach (var vertexIndex in group.Indices)
                {
                    var offset = vertices[checked((int)vertexIndex)].Position - center;
                    maximumDistanceSquared = MathF.Max(maximumDistanceSquared, offset.LengthSquared());
                }

                batches.Add(new WorldDrawBatch(
                    start,
                    group.Indices.Count,
                    group.Slot.Material,
                    center,
                    group.Slot.IsTerrain,
                    group.Slot.TerrainTextureIds,
                    group.Slot.TerrainHeightStarts,
                    group.Slot.TerrainHeightRanges)
                {
                    BoundingRadius = MathF.Sqrt(maximumDistanceSquared),
                    TerrainPbr = group.Slot.TerrainPbr,
                });
            }

            return new WorldMesh(vertices.ToArray(), sortedIndices.ToArray(), batches, textures, generation);
        }

        internal static void ApplyPlanarMapping(List<WorldVertex> vertices, int firstVertex, WorldSceneObject worldObject, Matrix4x4 transform, IReadOnlyList<WorldSurfaceMaterial> materials, int firstMaterialSlot)
        {
            if (materials.Any(material => material.PlanarMapping) == false || Matrix4x4.Invert(transform, out var inverse) == false)
            {
                return;
            }

            var normalToLocal = Matrix4x4.Transpose(transform);
            for (var index = firstVertex; index < vertices.Count; index++)
            {
                var vertex = vertices[index];
                var face = vertex.MaterialSlot - firstMaterialSlot;
                if (face < 0 || face >= materials.Count || materials[face].PlanarMapping == false)
                {
                    continue;
                }

                var position = Vector3.Transform(new Vector3(vertex.Position.X, -vertex.Position.Z, vertex.Position.Y), inverse) * worldObject.Scale;
                var normal = Vector3.Normalize(Vector3.TransformNormal(new Vector3(vertex.Normal.X, -vertex.Normal.Z, vertex.Normal.Y), normalToLocal));
                var binormal = MathF.Abs(normal.X) >= 0.5f
                    ? new Vector3(0, normal.X < 0 ? -1 : 1, 0)
                    : new Vector3(normal.Y > 0 ? -1 : 1, 0, 0);
                var tangent = Vector3.Cross(binormal, normal);
                vertices[index] = vertex with { TextureCoordinate = new Vector2(0.5f + 2 * Vector3.Dot(binormal, position), 0.5f - 2 * Vector3.Dot(tangent, position)) };
            }
        }

        private static void SetMaterialSlot(List<WorldVertex> vertices, int firstVertex, int materialSlot)
        {
            for (var index = firstVertex; index < vertices.Count; index++)
            {
                vertices[index] = vertices[index] with { MaterialSlot = materialSlot };
            }
        }

        private static void SetObjectId(List<WorldVertex> vertices, int firstVertex, Guid objectId)
        {
            for (var index = firstVertex; index < vertices.Count; index++)
            {
                vertices[index] = vertices[index] with { ObjectId = objectId };
            }
        }

        private static bool HasCompatibleTerrainPatch(
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
            int patchX,
            int patchY,
            int size)
        {
            return terrain.TryGetValue((patchX, patchY), out var neighbor) == true && neighbor.Size == size;
        }

        private static List<int> BuildTerrainCoordinates(int maximum, int detailStep)
        {
            var coordinates = new List<int>(maximum / detailStep + 2);
            for (var coordinate = 0; coordinate <= maximum; coordinate += detailStep)
            {
                coordinates.Add(coordinate);
            }
            if (coordinates[^1] != maximum)
            {
                coordinates.Add(maximum);
            }

            return coordinates;
        }

        private static float SampleTerrainHeight(
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
            WorldTerrainPatch fallback,
            int globalX,
            int globalY)
        {
            var patchX = Math.DivRem(globalX, fallback.Size, out var localX);
            var patchY = Math.DivRem(globalY, fallback.Size, out var localY);
            if (localX < 0)
            {
                patchX--;
                localX += fallback.Size;
            }
            if (localY < 0)
            {
                patchY--;
                localY += fallback.Size;
            }

            if (terrain.TryGetValue((patchX, patchY), out var patch) == true && patch.Size == fallback.Size)
            {
                return patch.HeightAt(localX, localY);
            }

            var fallbackX = Math.Clamp(globalX - fallback.PatchX * fallback.Size, 0, fallback.Size - 1);
            var fallbackY = Math.Clamp(globalY - fallback.PatchY * fallback.Size, 0, fallback.Size - 1);
            return fallback.HeightAt(fallbackX, fallbackY);
        }

        private static int TerrainDetailStep(float drawDistance)
        {
            if (drawDistance >= 192f)
            {
                return 4;
            }
            if (drawDistance >= 96f)
            {
                return 2;
            }

            return 1;
        }

        private static void AddWaterPlane(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 center,
            float drawDistance,
            float height,
            int materialSlot)
        {
            var extent = drawDistance + 32;
            var minimumX = center.X - extent;
            var maximumX = center.X + extent;
            var minimumY = center.Y - extent;
            var maximumY = center.Y + extent;
            var first = checked((uint)vertices.Count);
            AddWaterVertex(vertices, new Vector3(minimumX, minimumY, height), materialSlot);
            AddWaterVertex(vertices, new Vector3(maximumX, minimumY, height), materialSlot);
            AddWaterVertex(vertices, new Vector3(maximumX, maximumY, height), materialSlot);
            AddWaterVertex(vertices, new Vector3(minimumX, maximumY, height), materialSlot);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
            indices.Add(first);
            indices.Add(first + 2);
            indices.Add(first + 3);
        }

        private static void AddWaterVertex(List<WorldVertex> vertices, Vector3 position, int materialSlot)
        {
            vertices.Add(new WorldVertex(
                SecondLifeCoordinates.ToRenderPosition(position),
                SecondLifeCoordinates.ToRenderDirection(Vector3.UnitZ),
                new Vector2(position.X / 8f, position.Y / 8f),
                Vector4.One)
            {
                MaterialSlot = materialSlot,
            });
        }

        private static void AddCheckerboard(List<WorldVertex> vertices, List<uint> indices, Vector3 center)
        {
            const int cells = 8;
            const float cellSize = 2f;
            var start = center - new Vector3(cells * cellSize / 2f, cells * cellSize / 2f, center.Z - 0.05f);
            for (var y = 0; y < cells; y++)
            {
                for (var x = 0; x < cells; x++)
                {
                    var x0 = start.X + x * cellSize;
                    var y0 = start.Y + y * cellSize;
                    var x1 = x0 + cellSize;
                    var y1 = y0 + cellSize;
                    var textureOffset = new Vector2(x & 1, y & 1);
                    AddQuad(
                        vertices,
                        indices,
                        new Vector3(x0, y0, start.Z),
                        new Vector3(x1, y0, start.Z),
                        new Vector3(x1, y1, start.Z),
                        new Vector3(x0, y1, start.Z),
                        Vector3.UnitZ,
                        Vector4.One,
                        textureOffset);
                }
            }
        }

        private static void AddBox(List<WorldVertex> vertices, List<uint> indices, Matrix4x4 transform, Vector4 color)
        {
            var corners = new[]
            {
                new Vector3(-0.5f, -0.5f, -0.5f), new Vector3(0.5f, -0.5f, -0.5f),
                new Vector3(0.5f, 0.5f, -0.5f), new Vector3(-0.5f, 0.5f, -0.5f),
                new Vector3(-0.5f, -0.5f, 0.5f), new Vector3(0.5f, -0.5f, 0.5f),
                new Vector3(0.5f, 0.5f, 0.5f), new Vector3(-0.5f, 0.5f, 0.5f),
            };
            var faces = new[]
            {
                (0, 3, 2, 1, -Vector3.UnitZ), (4, 5, 6, 7, Vector3.UnitZ),
                (0, 1, 5, 4, -Vector3.UnitY), (3, 7, 6, 2, Vector3.UnitY),
                (0, 4, 7, 3, -Vector3.UnitX), (1, 2, 6, 5, Vector3.UnitX),
            };

            foreach (var (a, b, c, d, normal) in faces)
            {
                AddTransformedQuad(vertices, indices, corners[a], corners[b], corners[c], corners[d], normal, transform, color);
            }
        }

        private static void AddCylinder(List<WorldVertex> vertices, List<uint> indices, Matrix4x4 transform, Vector4 color)
        {
            const int segments = 12;
            for (var segment = 0; segment < segments; segment++)
            {
                var angle0 = segment * MathF.Tau / segments;
                var angle1 = (segment + 1) * MathF.Tau / segments;
                var p0 = new Vector3(MathF.Cos(angle0) * 0.5f, MathF.Sin(angle0) * 0.5f, -0.5f);
                var p1 = new Vector3(MathF.Cos(angle1) * 0.5f, MathF.Sin(angle1) * 0.5f, -0.5f);
                var p2 = p1 with { Z = 0.5f };
                var p3 = p0 with { Z = 0.5f };
                var normal = Vector3.Normalize(new Vector3(p0.X + p1.X, p0.Y + p1.Y, 0));
                AddTransformedQuad(vertices, indices, p0, p1, p2, p3, normal, transform, color);
                AddTransformedTriangle(vertices, indices, Vector3.Zero with { Z = -0.5f }, p1, p0, -Vector3.UnitZ, transform, color);
                AddTransformedTriangle(vertices, indices, Vector3.Zero with { Z = 0.5f }, p3, p2, Vector3.UnitZ, transform, color);
            }
        }

        private static void AddSphere(List<WorldVertex> vertices, List<uint> indices, Matrix4x4 transform, Vector4 color)
        {
            const int rings = 8;
            const int segments = 12;
            var firstVertex = checked((uint)vertices.Count);
            for (var ring = 0; ring <= rings; ring++)
            {
                var latitude = -MathF.PI / 2 + ring * MathF.PI / rings;
                var z = MathF.Sin(latitude) * 0.5f;
                var radius = MathF.Cos(latitude) * 0.5f;
                for (var segment = 0; segment <= segments; segment++)
                {
                    var longitude = segment * MathF.Tau / segments;
                    var local = new Vector3(MathF.Cos(longitude) * radius, MathF.Sin(longitude) * radius, z);
                    AddTransformedVertex(vertices, local, Vector3.Normalize(local), new Vector2(-1, -1), transform, color);
                }
            }

            for (var ring = 0; ring < rings; ring++)
            {
                for (var segment = 0; segment < segments; segment++)
                {
                    var a = firstVertex + checked((uint)(ring * (segments + 1) + segment));
                    var b = a + 1;
                    var c = a + checked((uint)(segments + 1));
                    var d = c + 1;
                    indices.Add(a);
                    indices.Add(b);
                    indices.Add(d);
                    indices.Add(a);
                    indices.Add(d);
                    indices.Add(c);
                }
            }
        }

        private static void AddTransformedQuad(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 d,
            Vector3 normal,
            Matrix4x4 transform,
            Vector4 color)
        {
            var first = checked((uint)vertices.Count);
            AddTransformedVertex(vertices, a, normal, new Vector2(-1, -1), transform, color);
            AddTransformedVertex(vertices, b, normal, new Vector2(-1, -1), transform, color);
            AddTransformedVertex(vertices, c, normal, new Vector2(-1, -1), transform, color);
            AddTransformedVertex(vertices, d, normal, new Vector2(-1, -1), transform, color);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
            indices.Add(first);
            indices.Add(first + 2);
            indices.Add(first + 3);
        }

        private static void AddTransformedTriangle(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 normal,
            Matrix4x4 transform,
            Vector4 color)
        {
            var first = checked((uint)vertices.Count);
            AddTransformedVertex(vertices, a, normal, new Vector2(-1, -1), transform, color);
            AddTransformedVertex(vertices, b, normal, new Vector2(-1, -1), transform, color);
            AddTransformedVertex(vertices, c, normal, new Vector2(-1, -1), transform, color);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
        }

        private static void AddTransformedVertex(
            List<WorldVertex> vertices,
            Vector3 position,
            Vector3 normal,
            Vector2 textureCoordinate,
            Matrix4x4 transform,
            Vector4 color)
        {
            var scenePosition = Vector3.Transform(position, transform);
            var sceneNormal = Vector3.Normalize(Vector3.TransformNormal(normal, transform));
            vertices.Add(new WorldVertex(
                SecondLifeCoordinates.ToRenderPosition(scenePosition),
                Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(sceneNormal)),
                textureCoordinate,
                color));
        }

        private static void AddQuad(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 d,
            Vector3 normal,
            Vector4 color,
            Vector2 textureOffset)
        {
            var first = checked((uint)vertices.Count);
            vertices.Add(new WorldVertex(SecondLifeCoordinates.ToRenderPosition(a), SecondLifeCoordinates.ToRenderDirection(normal), textureOffset, color));
            vertices.Add(new WorldVertex(SecondLifeCoordinates.ToRenderPosition(b), SecondLifeCoordinates.ToRenderDirection(normal), textureOffset + Vector2.UnitX, color));
            vertices.Add(new WorldVertex(SecondLifeCoordinates.ToRenderPosition(c), SecondLifeCoordinates.ToRenderDirection(normal), textureOffset + Vector2.One, color));
            vertices.Add(new WorldVertex(SecondLifeCoordinates.ToRenderPosition(d), SecondLifeCoordinates.ToRenderDirection(normal), textureOffset + Vector2.UnitY, color));
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
            indices.Add(first);
            indices.Add(first + 2);
            indices.Add(first + 3);
        }

        private readonly record struct WorldPointLightCandidate(WorldPointLight Light, float DistanceSquared);

        private readonly record struct WorldReflectionProbeCandidate(WorldReflectionProbe Probe, float DistanceSquared);

        private readonly record struct WorldSpotLightCandidate(WorldSpotLight Light, float DistanceSquared);

        private sealed record MaterialSlot(
            WorldSurfaceMaterial Material,
            bool IsTerrain,
            IReadOnlyList<Guid> TerrainTextureIds,
            IReadOnlyList<float> TerrainHeightStarts,
            IReadOnlyList<float> TerrainHeightRanges)
        {
            public WorldTerrainPbrLayers? TerrainPbr { get; init; }
        }

        private readonly record struct BatchKey(
            WorldSurfaceMaterial Material,
            bool IsTerrain,
            string TerrainTextureKey,
            int TransparentIdentity);

        private sealed class BatchAccumulator(MaterialSlot slot)
        {
            public MaterialSlot Slot { get; } = slot;

            public List<uint> Indices { get; } = [];

            public Vector3 PositionSum { get; set; }

            public int PositionCount { get; set; }

            public Vector3 Center => PositionCount == 0 ? Vector3.Zero : PositionSum / PositionCount;
        }

        private static float HorizontalDistanceSquared(Vector3 left, Vector3 right)
        {
            var x = left.X - right.X;
            var y = left.Y - right.Y;
            return x * x + y * y;
        }
    }
}
