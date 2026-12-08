using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    public enum WorldPrimitiveShape
    {
        Box,
        Cylinder,
        Sphere,
        Tree,
        Grass,
        Avatar,
    }

    /// <summary>The decoded RGB sculpt map and its topology flags; the mesh is generated per prim.</summary>
    public sealed record WorldSculptMap(byte[] Rgba, int Width, int Height, byte SculptType);

    public sealed record WorldObjectMesh(
        Vector3[] Positions,
        Vector3[] Normals,
        Vector2[] TextureCoordinates,
        uint[] Indices)
    {
        public int[]? MaterialSlots { get; init; }

        /// <summary>When set, Positions/Indices are empty and the volume builder samples this map.</summary>
        public WorldSculptMap? SculptMap { get; init; }

        public Vector2[]? TextureCoordinates1 { get; init; }

        public Vector2[]? TextureCoordinates2 { get; init; }

        public Vector2[]? TextureCoordinates3 { get; init; }

        /// <summary>Classic mesh skin bindings; null for unrigged meshes and GLTF assets.</summary>
        public WorldMeshSkin? Skin { get; init; }

        /// <summary>Per-vertex classic mesh joint influences; null when the asset carries no Weights block.</summary>
        public WorldMeshSkinWeights? SkinWeights { get; init; }

        public IReadOnlyList<WorldSurfaceMaterial> Materials { get; init; } = Array.Empty<WorldSurfaceMaterial>();

        /// <summary>The GLTF asset's node animation; null for static assets and classic meshes.</summary>
        public WorldGltfAnimation? GltfAnimation { get; init; }
    }

    /// <summary>The joint list, inverse bind matrices and bind-shape matrix from a mesh asset's skin block.</summary>
    public sealed record WorldMeshSkin(
        string[] JointNames,
        Matrix4x4[] InverseBindMatrices,
        Matrix4x4 BindShapeMatrix)
    {
        /// <summary>
        /// Full-rig meshes store the bind pose's joint local translations in the alternate inverse bind
        /// matrices. The viewer replaces each joint position with these translations before palette setup;
        /// without them every inverse bind is paired with the wrong joint transform.
        /// </summary>
        public Matrix4x4[]? AltInverseBindMatrices { get; init; }

        /// <summary>Pelvis Z fixup from the skin block, applied to the avatar root when the mesh is worn.</summary>
        public float PelvisOffset { get; init; }

        /// <summary>When set, joints bound by the alternate matrices keep the skeleton's default scale.</summary>
        public bool LockScaleIfJointPosition { get; init; }
    }

    /// <summary>Four joint influences per vertex. JointIndices has four entries per vertex.</summary>
    public sealed record WorldMeshSkinWeights(
        byte[] JointIndices,
        Vector4[] Weights);

    public sealed record WorldPrimitiveParameters
    {
        public byte PathCurve { get; init; } = 0x10;
        public byte ProfileCurve { get; init; } = 0x01;
        public ushort PathBegin { get; init; }
        public ushort PathEnd { get; init; }
        public byte PathScaleX { get; init; } = 100;
        public byte PathScaleY { get; init; } = 100;
        public byte PathShearX { get; init; }
        public byte PathShearY { get; init; }
        public sbyte PathTwist { get; init; }
        public sbyte PathTwistBegin { get; init; }
        public sbyte PathRadiusOffset { get; init; }
        public sbyte PathTaperX { get; init; }
        public sbyte PathTaperY { get; init; }
        public byte PathRevolutions { get; init; }
        public sbyte PathSkew { get; init; }
        public ushort ProfileBegin { get; init; }
        public ushort ProfileEnd { get; init; }
        public ushort ProfileHollow { get; init; }
    }

    public sealed record WorldSceneObject(
        Guid Id,
        uint LocalId,
        uint ParentLocalId,
        Vector3 Position,
        Quaternion Rotation,
        Vector3 Scale,
        WorldPrimitiveShape Shape,
        Vector4 Color)
    {
        public WorldPrimitiveParameters Parameters { get; init; } = new();

        public byte Variant { get; init; }

        public Guid GeometryAssetId { get; init; }

        public byte GeometryType { get; init; }

        /// <summary>The prim's sculpt type byte; the high bits carry mesh mirror/invert flags.</summary>
        public byte SculptType { get; init; }

        public int GeometryLod { get; init; } = 2;

        public WorldObjectMesh? Geometry { get; init; }

        public IReadOnlyList<WorldSurfaceMaterial> FaceMaterials { get; init; } = Array.Empty<WorldSurfaceMaterial>();

        /// <summary>A scripted particle source attached to this object, or null when the object emits none.</summary>
        public WorldParticleSystem? Particles { get; init; }

        /// <summary>A scripted local point light attached to this object, or null when it emits none.</summary>
        public WorldLocalLight? Light { get; init; }

        /// <summary>Decoded avatar body proportions for proxy rendering; null for non-avatars and unknown avatars.</summary>
        public WorldAvatarProportions? Avatar { get; init; }

        /// <summary>True avatar body geometry built from the viewer character assets; null uses the low-poly proxy.</summary>
        public WorldAvatarGeometry? AvatarGeometry { get; init; }

        /// <summary>Scripted flexible-path parameters; null for rigid prims.</summary>
        public WorldFlexibleParameters? Flexible { get; init; }

        /// <summary>Scripted reflection-probe parameters; null when the object is not a probe.</summary>
        public WorldReflectionProbeParameters? ReflectionProbe { get; init; }

        /// <summary>Scripted projector parameters; null for ordinary local lights.</summary>
        public WorldLightImageParameters? LightImage { get; init; }

        /// <summary>Viewer attachment point for a worn object, or zero when the object is not an attachment.</summary>
        public byte AttachmentPoint { get; init; }
    }

    public sealed record WorldTerrainPatch(int PatchX, int PatchY, int Size, float[] Heights)
    {
        public float HeightAt(int x, int y)
        {
            return Heights[y * Size + x];
        }
    }

    public sealed record WorldSceneSnapshot(
        long Revision,
        long Generation,
        IReadOnlyList<WorldSceneObject> Objects,
        IReadOnlyList<WorldTerrainPatch> Terrain,
        IReadOnlyDictionary<Guid, WorldTextureAsset> Textures,
        WorldTerrainMaterial TerrainMaterial)
    {
        /// <summary>The region's water plane height, or null when the region reported no water.</summary>
        public float? WaterHeight { get; init; }

        /// <summary>The agent region's wind lattice, sampled by flexible-object simulation.</summary>
        public WorldWindField Wind { get; init; } = WorldWindField.Default;

        /// <summary>Bone-following transforms for attachment objects, keyed by object id and expressed in region coordinates.</summary>
        public IReadOnlyDictionary<Guid, Matrix4x4> AvatarAttachmentTransforms { get; init; } = new Dictionary<Guid, Matrix4x4>();

        /// <summary>Classic mesh skin palettes for attachment objects, keyed by object id and expressed in avatar-local space.</summary>
        public IReadOnlyDictionary<Guid, Matrix4x4[]> AvatarAttachmentSkins { get; init; } = new Dictionary<Guid, Matrix4x4[]>();
    }

    public sealed class WorldScene
    {
        private const int MaximumTextureCount = 192;
        private const long MaximumTextureBytes = 128L * 1024 * 1024;

        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, WorldSceneObject> _objects = [];
        private readonly Dictionary<(int X, int Y), WorldTerrainPatch> _terrain = [];
        private readonly Dictionary<Guid, WorldTextureAsset> _textures = [];
        private readonly Dictionary<Guid, long> _textureAccess = [];
        private readonly Dictionary<Guid, WorldAvatarGeometry> _avatarGeometry = [];
        private readonly Dictionary<Guid, Matrix4x4> _avatarAttachmentTransforms = [];
        private readonly Dictionary<Guid, Matrix4x4[]> _avatarAttachmentSkins = [];
        private long _avatarGeometryVersion;
        private WorldTerrainMaterial _terrainMaterial = WorldTerrainMaterial.Default;
        private float? _waterHeight;
        private WorldWindField _wind = WorldWindField.Default;
        private long _textureBytes;
        private long _textureAccessSequence;
        private long _revision;
        private long _generation;

        public long Revision
        {
            get
            {
                lock (_gate)
                {
                    return _revision;
                }
            }
        }

        public void AddOrUpdate(WorldSceneObject worldObject, bool preserveGeometry = false)
        {
            ArgumentNullException.ThrowIfNull(worldObject);

            lock (_gate)
            {
                if (_objects.TryGetValue(worldObject.Id, out var existing)
                    && worldObject.Geometry is null
                    && existing.Geometry is { } geometry
                    && worldObject.GeometryAssetId == existing.GeometryAssetId
                    && worldObject.GeometryType == existing.GeometryType
                    && (preserveGeometry || worldObject.GeometryLod == existing.GeometryLod))
                {
                    worldObject = worldObject with
                    {
                        Geometry = geometry,
                        GeometryLod = existing.GeometryLod,
                        FaceMaterials = geometry.Materials.Count > 0 ? geometry.Materials : worldObject.FaceMaterials,
                    };
                }

                if (existing == worldObject)
                {
                    return;
                }

                _objects[worldObject.Id] = worldObject;
                _revision++;
            }
        }

        public bool Remove(Guid id)
        {
            lock (_gate)
            {
                if (_objects.Remove(id) == false)
                {
                    return false;
                }

                _avatarGeometry.Remove(id);
                _avatarAttachmentTransforms.Remove(id);
                _avatarAttachmentSkins.Remove(id);
                _avatarGeometryVersion++;
                _revision++;
                return true;
            }
        }

        /// <summary>
        /// Replaces one avatar's skinned geometry without advancing the object revision. The viewport builds
        /// avatars into a separate overlay mesh, so animation frames never rebuild the region's static mesh.
        /// </summary>
        public void SetAvatarGeometry(Guid avatarId, WorldAvatarGeometry geometry)
        {
            ArgumentNullException.ThrowIfNull(geometry);
            if (avatarId == Guid.Empty)
            {
                return;
            }

            lock (_gate)
            {
                if (_avatarGeometry.TryGetValue(avatarId, out var previous) == true && ReferenceEquals(previous, geometry) == true)
                {
                    return;
                }

                _avatarGeometry[avatarId] = geometry;
                _avatarGeometryVersion++;
            }
        }

        /// <summary>
        /// Moves a rendered avatar without advancing the object revision. The avatar overlay is rebuilt from
        /// the latest object transform, so the local avatar track can keep the self model on the simulated
        /// position without rebuilding the static region mesh.
        /// </summary>
        public void SetAvatarTransform(Guid avatarId, Vector3 position, Quaternion rotation)
        {
            if (avatarId == Guid.Empty)
            {
                return;
            }

            lock (_gate)
            {
                if (_objects.TryGetValue(avatarId, out var current) == false
                    || (current.Position == position && current.Rotation == rotation))
                {
                    return;
                }

                _objects[avatarId] = current with { Position = position, Rotation = rotation };
                _avatarGeometryVersion++;
            }
        }

        public long AvatarGeometryVersion
        {
            get
            {
                lock (_gate)
                {
                    return _avatarGeometryVersion;
                }
            }
        }

        public IReadOnlyDictionary<Guid, WorldAvatarGeometry> CaptureAvatarGeometry()
        {
            lock (_gate)
            {
                return new Dictionary<Guid, WorldAvatarGeometry>(_avatarGeometry);
            }
        }

        /// <summary>
        /// Replaces the bone-following transforms for worn attachments. Like avatar geometry, this advances the
        /// avatar version instead of the scene revision so animation frames do not rebuild the static mesh.
        /// </summary>
        public void SetAvatarAttachmentTransforms(IReadOnlyDictionary<Guid, Matrix4x4> transforms)
        {
            ArgumentNullException.ThrowIfNull(transforms);
            lock (_gate)
            {
                if (_avatarAttachmentTransforms.Count == transforms.Count
                    && transforms.All(pair => _avatarAttachmentTransforms.TryGetValue(pair.Key, out var current) && current == pair.Value))
                {
                    return;
                }

                _avatarAttachmentTransforms.Clear();
                foreach (var pair in transforms)
                {
                    _avatarAttachmentTransforms[pair.Key] = pair.Value;
                }

                _avatarGeometryVersion++;
            }
        }

        public IReadOnlyDictionary<Guid, Matrix4x4> CaptureAvatarAttachmentTransforms()
        {
            lock (_gate)
            {
                return new Dictionary<Guid, Matrix4x4>(_avatarAttachmentTransforms);
            }
        }

        /// <summary>
        /// Replaces classic mesh skin palettes for worn attachments. Palettes are avatar-local and, like
        /// attachment transforms, advance only the avatar version.
        /// </summary>
        public void SetAvatarAttachmentSkins(IReadOnlyDictionary<Guid, Matrix4x4[]> skins)
        {
            ArgumentNullException.ThrowIfNull(skins);
            lock (_gate)
            {
                if (_avatarAttachmentSkins.Count == skins.Count
                    && skins.All(pair => _avatarAttachmentSkins.TryGetValue(pair.Key, out var current)
                        && current.AsSpan().SequenceEqual(pair.Value)))
                {
                    return;
                }

                _avatarAttachmentSkins.Clear();
                foreach (var pair in skins)
                {
                    _avatarAttachmentSkins[pair.Key] = pair.Value;
                }

                _avatarGeometryVersion++;
            }
        }

        public IReadOnlyDictionary<Guid, Matrix4x4[]> CaptureAvatarAttachmentSkins()
        {
            lock (_gate)
            {
                return _avatarAttachmentSkins.ToDictionary(pair => pair.Key, pair => pair.Value);
            }
        }

        public bool ApplyGeometry(Guid objectId, Guid assetId, WorldObjectMesh geometry, int meshLod = 2, long? generation = null)
        {
            ArgumentNullException.ThrowIfNull(geometry);

            lock (_gate)
            {
                if (_objects.TryGetValue(objectId, out var current) == false
                    || current.GeometryAssetId != assetId
                    || current.GeometryLod != meshLod
                    || (generation.HasValue == true && _generation != generation.Value))
                {
                    return false;
                }

                var materials = geometry.Materials.Count > 0 ? geometry.Materials : current.FaceMaterials;
                if (ReferenceEquals(current.Geometry, geometry) && ReferenceEquals(current.FaceMaterials, materials))
                {
                    return false;
                }
                _objects[objectId] = current with { Geometry = geometry, FaceMaterials = materials };
                _revision++;
                return true;
            }
        }

        public void AddOrUpdate(WorldTerrainPatch patch)
        {
            ArgumentNullException.ThrowIfNull(patch);
            if (patch.Size < 2 || patch.Heights.Length != patch.Size * patch.Size)
            {
                throw new ArgumentException("Terrain patch dimensions do not match its height data.", nameof(patch));
            }

            lock (_gate)
            {
                _terrain[(patch.PatchX, patch.PatchY)] = patch;
                _revision++;
            }
        }

        public void SetTerrainMaterial(WorldTerrainMaterial material)
        {
            ArgumentNullException.ThrowIfNull(material);

            lock (_gate)
            {
                if (_terrainMaterial == material)
                {
                    return;
                }

                _terrainMaterial = material;
                _revision++;
            }
        }

        /// <summary>
        /// Replaces the wind lattice. Wind only drives per-frame simulation, so it does not invalidate built geometry.
        /// </summary>
        public void SetWind(WorldWindField wind)
        {
            ArgumentNullException.ThrowIfNull(wind);
            lock (_gate)
            {
                _wind = wind;
            }
        }

        public void SetWaterHeight(float? waterHeight)
        {
            if (waterHeight is { } height && float.IsFinite(height) == false)
            {
                waterHeight = null;
            }

            lock (_gate)
            {
                if (_waterHeight == waterHeight)
                {
                    return;
                }

                _waterHeight = waterHeight;
                _revision++;
            }
        }

        public bool ApplyTexture(long generation, WorldTextureAsset texture)
        {
            return ApplyTextureCore(generation, texture);
        }

        /// <summary>
        /// Applies an asset that is not tied to a scene generation, such as an avatar's baked texture. The texture
        /// still evicts by the usual bounds; it is simply not discarded when a teleport advanced the generation
        /// while the download was in flight.
        /// </summary>
        public void ApplyTexture(WorldTextureAsset texture)
        {
            _ = ApplyTextureCore(generation: null, texture);
        }

        private bool ApplyTextureCore(long? generation, WorldTextureAsset texture)
        {
            ArgumentNullException.ThrowIfNull(texture);

            lock (_gate)
            {
                if (generation.HasValue == true && _generation != generation.Value)
                {
                    return false;
                }

                if (_textures.TryGetValue(texture.Id, out var previous) == true)
                {
                    if (ReferenceEquals(previous, texture))
                    {
                        _textureAccess[texture.Id] = ++_textureAccessSequence;
                        return false;
                    }
                    if (previous.Retain && !texture.Retain)
                    {
                        texture = texture with { Retain = true };
                    }
                    _textureBytes -= previous.ByteCount;
                }

                _textures[texture.Id] = texture;
                _textureAccess[texture.Id] = ++_textureAccessSequence;
                _textureBytes += texture.ByteCount;
                while (_textures.Count > MaximumTextureCount || _textureBytes > MaximumTextureBytes)
                {
                    var oldest = _textureAccess
                        .Where(pair => _textures.TryGetValue(pair.Key, out var texture) == true && texture.Retain == false)
                        .MinBy(pair => pair.Value);
                    if (oldest.Equals(default(KeyValuePair<Guid, long>)))
                    {
                        oldest = _textureAccess.MinBy(pair => pair.Value);
                    }
                    if (oldest.Equals(default(KeyValuePair<Guid, long>)))
                    {
                        break;
                    }

                    _textureAccess.Remove(oldest.Key);
                    if (_textures.Remove(oldest.Key, out var removed) == true)
                    {
                        _textureBytes -= removed.ByteCount;
                    }
                }

                _revision++;
                return true;
            }
        }

        /// <summary>
        /// Replaces named face materials on whatever version of the object is currently in the scene. Unlike
        /// <see cref="ApplyFaceMaterials"/>, this does not require the caller's snapshot to still match, so a
        /// concurrent movement update cannot drop client-composed avatar textures.
        /// </summary>
        public bool ApplyFaceMaterialOverrides(
            Guid objectId,
            IReadOnlyDictionary<int, WorldSurfaceMaterial> overrides)
        {
            ArgumentNullException.ThrowIfNull(overrides);
            if (overrides.Count == 0)
            {
                return false;
            }

            lock (_gate)
            {
                if (_objects.TryGetValue(objectId, out var current) == false)
                {
                    return false;
                }

                var required = 0;
                foreach (var face in overrides.Keys)
                {
                    required = Math.Max(required, face + 1);
                }

                if (current.FaceMaterials.Count >= required)
                {
                    var unchanged = true;
                    foreach (var pair in overrides)
                    {
                        if (current.FaceMaterials[pair.Key] != pair.Value)
                        {
                            unchanged = false;
                            break;
                        }
                    }

                    if (unchanged == true)
                    {
                        return false;
                    }
                }

                var materials = new WorldSurfaceMaterial[Math.Max(current.FaceMaterials.Count, required)];
                for (var index = 0; index < current.FaceMaterials.Count; index++)
                {
                    materials[index] = current.FaceMaterials[index];
                }

                foreach (var pair in overrides)
                {
                    materials[pair.Key] = pair.Value;
                }

                _objects[objectId] = current with { FaceMaterials = Array.AsReadOnly(materials) };
                _revision++;
                return true;
            }
        }

        public bool ApplyFaceMaterials(
            Guid objectId,
            IReadOnlyList<WorldSurfaceMaterial> expected,
            IReadOnlyList<WorldSurfaceMaterial> materials)
        {
            ArgumentNullException.ThrowIfNull(expected);
            ArgumentNullException.ThrowIfNull(materials);

            lock (_gate)
            {
                if (_objects.TryGetValue(objectId, out var current) == false
                    || current.FaceMaterials.SequenceEqual(expected) == false)
                {
                    return false;
                }

                _objects[objectId] = current with { FaceMaterials = materials };
                _revision++;
                return true;
            }
        }

        public void ReplaceObjects(IEnumerable<WorldSceneObject> objects)
        {
            ArgumentNullException.ThrowIfNull(objects);

            lock (_gate)
            {
                _objects.Clear();
                foreach (var worldObject in objects)
                {
                    _objects[worldObject.Id] = worldObject;
                }

                _revision++;
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _objects.Clear();
                _terrain.Clear();
                _textures.Clear();
                _textureAccess.Clear();
                _avatarGeometry.Clear();
                _avatarAttachmentTransforms.Clear();
                _avatarAttachmentSkins.Clear();
                _avatarGeometryVersion++;
                _textureBytes = 0;
                _terrainMaterial = WorldTerrainMaterial.Default;
                _waterHeight = null;
                _wind = WorldWindField.Default;
                _generation++;
                _revision++;
            }
        }

        public WorldSceneSnapshot Capture()
        {
            lock (_gate)
            {
                return new WorldSceneSnapshot(
                    _revision,
                    _generation,
                    _objects.Values.ToArray(),
                    _terrain.Values.ToArray(),
                    new Dictionary<Guid, WorldTextureAsset>(_textures),
                    _terrainMaterial)
                {
                    WaterHeight = _waterHeight,
                    Wind = _wind,
                    AvatarAttachmentTransforms = new Dictionary<Guid, Matrix4x4>(_avatarAttachmentTransforms),
                    AvatarAttachmentSkins = _avatarAttachmentSkins.ToDictionary(pair => pair.Key, pair => pair.Value),
                };
            }
        }

        public bool IsCurrent(long revision, long generation)
        {
            lock (_gate)
            {
                return _revision == revision && _generation == generation;
            }
        }

        /// <summary>
        /// True while no Clear has occurred since the generation was captured. Renderer snapshots accepted by
        /// generation remain valid when object updates arrive faster than a mesh can be built.
        /// </summary>
        public bool IsCurrentGeneration(long generation)
        {
            lock (_gate)
            {
                return _generation == generation;
            }
        }
    }

    public readonly record struct WorldCameraPose(Vector3 Eye, Vector3 Focus);

    public sealed class WorldCamera
    {
        private const float RearViewHorizontalOffset = 3f;
        private const float RearViewVerticalOffset = 0.75f;
        private const float RearViewMinimumDistance = 1f;
        private const float RearViewMaximumDistance = 40f;

        private readonly Lock _gate = new();
        private Vector3 _position = new(128, 128, 25);
        private Vector3 _heading = Vector3.UnitX;
        private float _orbitYaw;
        private float _orbitPitch = MathF.Atan2(RearViewVerticalOffset, RearViewHorizontalOffset);
        private float _distance = MathF.Sqrt(
            RearViewHorizontalOffset * RearViewHorizontalOffset + RearViewVerticalOffset * RearViewVerticalOffset);

        public void Update(Vector3 position, Vector3 heading)
        {
            if (IsFinite(position) == false || IsFinite(heading) == false || heading.LengthSquared() < 0.0001f)
            {
                return;
            }

            lock (_gate)
            {
                _position = position;
                _heading = Vector3.Normalize(heading);
            }
        }

        public (Vector3 Position, Vector3 Heading) Capture()
        {
            lock (_gate)
            {
                return (_position, _heading);
            }
        }

        public (Vector3 Position, Vector3 Heading, float OrbitYaw, float OrbitPitch, float Distance) CaptureView()
        {
            lock (_gate)
            {
                return (_position, _heading, _orbitYaw, _orbitPitch, _distance);
            }
        }

        public static WorldCameraPose CalculateViewPose(
            (Vector3 Position, Vector3 Heading, float OrbitYaw, float OrbitPitch, float Distance) camera)
        {
            var heading = new Vector3(camera.Heading.X, camera.Heading.Y, 0);
            if (heading.LengthSquared() < 0.0001f)
            {
                heading = Vector3.UnitX;
            }
            else
            {
                heading = Vector3.Normalize(heading);
            }

            var orbitRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, camera.OrbitYaw);
            var viewHeading = Vector3.Transform(heading, orbitRotation);
            var horizontalDistance = MathF.Cos(camera.OrbitPitch) * camera.Distance;
            var verticalDistance = MathF.Sin(camera.OrbitPitch) * camera.Distance;
            var focus = camera.Position + heading + Vector3.UnitZ;
            var eye = camera.Position - viewHeading * horizontalDistance + Vector3.UnitZ * verticalDistance;
            return new WorldCameraPose(eye, focus);
        }

        public void Orbit(float yawDelta, float pitchDelta)
        {
            if (float.IsFinite(yawDelta) == false || float.IsFinite(pitchDelta) == false)
            {
                return;
            }

            lock (_gate)
            {
                _orbitYaw = MathF.IEEERemainder(_orbitYaw + yawDelta, MathF.Tau);
                _orbitPitch = Math.Clamp(_orbitPitch + pitchDelta, -0.15f, 1.2f);
            }
        }

        public void Zoom(float amount)
        {
            if (float.IsFinite(amount) == false)
            {
                return;
            }

            lock (_gate)
            {
                _distance = Math.Clamp(_distance * MathF.Pow(0.88f, amount), RearViewMinimumDistance, RearViewMaximumDistance);
            }
        }

        public void ResetView()
        {
            lock (_gate)
            {
                _orbitYaw = 0;
                _orbitPitch = MathF.Atan2(RearViewVerticalOffset, RearViewHorizontalOffset);
                _distance = MathF.Sqrt(
                    RearViewHorizontalOffset * RearViewHorizontalOffset + RearViewVerticalOffset * RearViewVerticalOffset);
            }
        }

        private static bool IsFinite(Vector3 value)
        {
            return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
        }
    }
}
