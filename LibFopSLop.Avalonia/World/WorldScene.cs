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

    public sealed record WorldObjectMesh(
        Vector3[] Positions,
        Vector3[] Normals,
        Vector2[] TextureCoordinates,
        uint[] Indices)
    {
        public int[]? MaterialSlots { get; init; }

        public Vector2[]? TextureCoordinates1 { get; init; }

        public Vector2[]? TextureCoordinates2 { get; init; }

        public Vector2[]? TextureCoordinates3 { get; init; }

        public IReadOnlyList<WorldSurfaceMaterial> Materials { get; init; } = Array.Empty<WorldSurfaceMaterial>();
    }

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

        public int GeometryLod { get; init; } = 2;

        public WorldObjectMesh? Geometry { get; init; }

        public IReadOnlyList<WorldSurfaceMaterial> FaceMaterials { get; init; } = Array.Empty<WorldSurfaceMaterial>();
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
        WorldTerrainMaterial TerrainMaterial);

    public sealed class WorldScene
    {
        private const int MaximumTextureCount = 96;
        private const long MaximumTextureBytes = 96L * 1024 * 1024;

        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, WorldSceneObject> _objects = [];
        private readonly Dictionary<(int X, int Y), WorldTerrainPatch> _terrain = [];
        private readonly Dictionary<Guid, WorldTextureAsset> _textures = [];
        private readonly Dictionary<Guid, long> _textureAccess = [];
        private WorldTerrainMaterial _terrainMaterial = WorldTerrainMaterial.Default;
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

        public void AddOrUpdate(WorldSceneObject worldObject)
        {
            ArgumentNullException.ThrowIfNull(worldObject);

            lock (_gate)
            {
                if (_objects.TryGetValue(worldObject.Id, out var existing) == true && existing == worldObject)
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

                _revision++;
                return true;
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

        public bool ApplyTexture(long generation, WorldTextureAsset texture)
        {
            ArgumentNullException.ThrowIfNull(texture);

            lock (_gate)
            {
                if (_generation != generation)
                {
                    return false;
                }

                if (_textures.TryGetValue(texture.Id, out var previous) == true)
                {
                    _textureBytes -= previous.ByteCount;
                }

                _textures[texture.Id] = texture;
                _textureAccess[texture.Id] = ++_textureAccessSequence;
                _textureBytes += texture.ByteCount;
                while (_textures.Count > MaximumTextureCount || _textureBytes > MaximumTextureBytes)
                {
                    var oldest = _textureAccess.MinBy(pair => pair.Value);
                    if (oldest.Equals(default(KeyValuePair<Guid, long>)))
                    {
                        break;
                    }

                    _textureAccess.Remove(oldest.Key);
                    _textureBytes -= _textures[oldest.Key].ByteCount;
                    _textures.Remove(oldest.Key);
                }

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
                _textureBytes = 0;
                _terrainMaterial = WorldTerrainMaterial.Default;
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
                    _terrainMaterial);
            }
        }

        public bool IsCurrent(long revision, long generation)
        {
            lock (_gate)
            {
                return _revision == revision && _generation == generation;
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
