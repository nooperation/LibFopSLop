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

        public Vector4[]? VertexColors { get; init; }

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

        /// <summary>The simulator's last reported velocity, used to dead-reckon avatars between updates.</summary>
        public Vector3 Velocity { get; init; }

        /// <summary>The simulator's last reported acceleration.</summary>
        public Vector3 Acceleration { get; init; }

        /// <summary>The <see cref="System.Diagnostics.Stopwatch"/> timestamp of the update that carried the motion above.</summary>
        public long MotionTimestamp { get; init; }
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

        /// <summary>The agent region's wind lattice, sampled by flexible objects and particles.</summary>
        public WorldWindField Wind { get; init; } = WorldWindField.Default;

        /// <summary>Bone-following transforms for attachment objects, keyed by object id and expressed in region coordinates.</summary>
        public IReadOnlyDictionary<Guid, Matrix4x4> AvatarAttachmentTransforms { get; init; } = new Dictionary<Guid, Matrix4x4>();

        /// <summary>
        /// The same attachment transforms without the avatar root transform. The overlay composes them
        /// with the avatar's current transform so held items track the body exactly.
        /// </summary>
        public IReadOnlyDictionary<Guid, Matrix4x4> AvatarAttachmentLocalTransforms { get; init; } = new Dictionary<Guid, Matrix4x4>();

        /// <summary>Classic mesh skin palettes for attachment objects, keyed by object id and expressed in avatar-local space.</summary>
        public IReadOnlyDictionary<Guid, Matrix4x4[]> AvatarAttachmentSkins { get; init; } = new Dictionary<Guid, Matrix4x4[]>();

        /// <summary>Advances when textures arrive without changing object geometry, so the viewport can coalesce them.</summary>
        public long TextureRevision { get; init; }
    }

    /// <summary>Change classification for the static scene, used to see what keeps bumping the revision.</summary>
    public sealed record WorldSceneUpdateDiagnostics(
        long Updates,
        long Adds,
        long Removes,
        long PositionChanges,
        long RotationChanges,
        long ScaleChanges,
        long ColorChanges,
        long MaterialListChanges,
        long MaterialContentChanges,
        long OtherChanges,
        long TransformChangesOnAvatars,
        long TransformChangesOnAttachments,
        long TransformChangesOnChildren,
        long TransformChangesOnRoots,
        long RevisionFromObjects,
        long RevisionFromRemovals,
        long RevisionFromFaceMaterials,
        long RevisionFromTerrain,
        long RevisionFromWater,
        long RevisionFromReplace,
        long RevisionFromClear,
        long TextureRevisionChanges,
        long AvatarVersionChanges,
        string LastStaticUpdateDetail);

    public sealed class WorldScene
    {
        private const int MaximumTextureCount = 4096;
        // Mesh bodies, bakes and terrain atlases easily exceed the old 128 MB budget; evicting
        // textures that active materials still reference leaves permanent holes and forces the
        // viewport to re-upload them. Keep enough headroom for a busy region.
        private const long MaximumTextureBytes = 1024L * 1024 * 1024;

        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, WorldSceneObject> _objects = [];
        private readonly Dictionary<uint, Guid> _objectIdsByLocalId = [];
        private readonly Dictionary<(int X, int Y), WorldTerrainPatch> _terrain = [];
        private readonly Dictionary<Guid, WorldTextureAsset> _textures = [];
        private readonly Dictionary<Guid, long> _textureAccess = [];
        private IReadOnlySet<Guid>? _activeTextureIds;
        private readonly Dictionary<Guid, WorldAvatarGeometry> _avatarGeometry = [];
        private readonly Dictionary<Guid, Matrix4x4> _avatarAttachmentTransforms = [];
        private readonly Dictionary<Guid, Matrix4x4> _avatarAttachmentLocalTransforms = [];
        private readonly Dictionary<Guid, Matrix4x4[]> _avatarAttachmentSkins = [];
        private long _avatarGeometryVersion;
        private WorldAvatarSkinFrame _avatarSkinFrame = WorldAvatarSkinFrame.Empty;
        private Guid _selfAvatarId;
        private WorldRigidPose? _selfAvatarPose;
        private WorldTerrainMaterial _terrainMaterial = WorldTerrainMaterial.Default;
        private float? _waterHeight;
        private WorldWindField _wind = WorldWindField.Default;
        private long _textureBytes;
        private long _textureAccessSequence;
        private long _revision;
        private long _generation;
        private long _textureRevision;
        private long _updates;
        private long _adds;
        private long _removes;
        private long _positionChanges;
        private long _rotationChanges;
        private long _scaleChanges;
        private long _colorChanges;
        private long _materialListChanges;
        private long _materialContentChanges;
        private long _otherChanges;
        private long _transformChangesOnAvatars;
        private long _transformChangesOnAttachments;
        private long _transformChangesOnChildren;
        private long _transformChangesOnRoots;
        private long _revisionFromObjects;
        private long _revisionFromRemovals;
        private long _revisionFromFaceMaterials;
        private long _revisionFromTerrain;
        private long _revisionFromWater;
        private long _revisionFromReplace;
        private long _revisionFromClear;
        private long _textureRevisionChanges;
        private long _avatarVersionChanges;
        private string _lastStaticUpdateDetail = string.Empty;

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

        public (long Revision, long Generation, long AvatarGeometryVersion, long TextureRevision) CaptureVersion()
        {
            lock (_gate)
            {
                return (_revision, _generation, _avatarGeometryVersion, _textureRevision);
            }
        }

        /// <summary>The number of objects currently in the region scene; used to decide when world loading has settled.</summary>
        public int ObjectCount
        {
            get
            {
                lock (_gate)
                {
                    return _objects.Count;
                }
            }
        }

        public bool TryGetObject(Guid id, out WorldSceneObject? worldObject)
        {
            lock (_gate)
            {
                return _objects.TryGetValue(id, out worldObject);
            }
        }

        public bool TryGetObjectByLocalId(uint localId, out WorldSceneObject? worldObject)
        {
            lock (_gate)
            {
                if (_objectIdsByLocalId.TryGetValue(localId, out var id) == true
                    && _objects.TryGetValue(id, out worldObject) == true)
                {
                    return true;
                }

                worldObject = null;
                return false;
            }
        }

        public bool TryGetAvatarAttachmentTransform(Guid objectId, out Matrix4x4 transform)
        {
            lock (_gate)
            {
                return _avatarAttachmentTransforms.TryGetValue(objectId, out transform);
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

                if (existing is null)
                {
                    _adds++;
                }
                else
                {
                    RecordUpdate(existing, worldObject);
                }

                // Worn attachments and avatars are rebuilt into the avatar overlay, not the static
                // region mesh. Their updates must not advance the static revision or every animation
                // tick would rebuild the entire region mesh for geometry that it does not contain.
                // Motion alone does not rebuild the overlay either: the renderer places avatars and
                // their attachments from the per-tick skin frame and the per-frame presented roots.
                var avatarOnlyUpdate = existing is not null && IsAvatarOverlayUpdate(existing, worldObject);
                _objects[worldObject.Id] = worldObject;
                _objectIdsByLocalId[worldObject.LocalId] = worldObject.Id;
                if (avatarOnlyUpdate)
                {
                    if (IsMotionOnlyUpdate(existing!, worldObject) == false)
                    {
                        _avatarGeometryVersion++;
                        _avatarVersionChanges++;
                    }
                }
                else
                {
                    _revision++;
                    _revisionFromObjects++;
                    if (existing is not null)
                    {
                        _lastStaticUpdateDetail = DescribeDifference(existing, worldObject);
                    }
                    else if (IsAvatarOrAttachmentLocked(worldObject) == true)
                    {
                        _avatarGeometryVersion++;
                        _avatarVersionChanges++;
                    }
                }
            }
        }

        public WorldSceneUpdateDiagnostics CaptureUpdateDiagnostics()
        {
            lock (_gate)
            {
                return new WorldSceneUpdateDiagnostics(
                    _updates,
                    _adds,
                    _removes,
                    _positionChanges,
                    _rotationChanges,
                    _scaleChanges,
                    _colorChanges,
                    _materialListChanges,
                    _materialContentChanges,
                    _otherChanges,
                    _transformChangesOnAvatars,
                    _transformChangesOnAttachments,
                    _transformChangesOnChildren,
                    _transformChangesOnRoots,
                    _revisionFromObjects,
                    _revisionFromRemovals,
                    _revisionFromFaceMaterials,
                    _revisionFromTerrain,
                    _revisionFromWater,
                    _revisionFromReplace,
                    _revisionFromClear,
                    _textureRevisionChanges,
                    _avatarVersionChanges,
                    _lastStaticUpdateDetail);
            }
        }

        private void RecordUpdate(WorldSceneObject existing, WorldSceneObject updated)
        {            _updates++;
            var position = existing.Position != updated.Position;
            var rotation = existing.Rotation != updated.Rotation;
            var scale = existing.Scale != updated.Scale;
            var color = existing.Color != updated.Color;
            var materialList = ReferenceEquals(existing.FaceMaterials, updated.FaceMaterials) == false;
            if (position)
            {
                _positionChanges++;
            }
            if (rotation)
            {
                _rotationChanges++;
            }
            if (scale)
            {
                _scaleChanges++;
            }
            if (color)
            {
                _colorChanges++;
            }
            if (position || rotation || scale)
            {
                if (updated.Shape == WorldPrimitiveShape.Avatar)
                {
                    _transformChangesOnAvatars++;
                }
                else if (updated.AttachmentPoint != 0)
                {
                    _transformChangesOnAttachments++;
                }
                else if (updated.ParentLocalId != 0)
                {
                    _transformChangesOnChildren++;
                }
                else
                {
                    _transformChangesOnRoots++;
                }
            }
            if (materialList)
            {
                _materialListChanges++;
                if (existing.FaceMaterials.SequenceEqual(updated.FaceMaterials) == false)
                {
                    _materialContentChanges++;
                }
            }

            if (position == false
                && rotation == false
                && scale == false
                && color == false
                && materialList == false
                && (existing.LocalId != updated.LocalId
                    || existing.ParentLocalId != updated.ParentLocalId
                    || existing.Shape != updated.Shape
                    || existing.Variant != updated.Variant
                    || existing.GeometryAssetId != updated.GeometryAssetId
                    || existing.GeometryType != updated.GeometryType
                    || existing.SculptType != updated.SculptType
                    || existing.GeometryLod != updated.GeometryLod
                    || ReferenceEquals(existing.Geometry, updated.Geometry) == false
                    || existing.Parameters != updated.Parameters
                    || existing.Particles != updated.Particles
                    || existing.Light != updated.Light
                    || existing.Avatar != updated.Avatar
                    || existing.AvatarGeometry != updated.AvatarGeometry
                    || existing.Flexible != updated.Flexible
                    || existing.ReflectionProbe != updated.ReflectionProbe
                    || existing.LightImage != updated.LightImage
                    || existing.AttachmentPoint != updated.AttachmentPoint))
            {
                _otherChanges++;
            }
        }

        /// <summary>
        /// True when an update targets an avatar or a worn attachment. Those objects are rendered by
        /// the animated avatar overlay, so the change advances the avatar geometry version instead of
        /// the static revision and does not force a region mesh rebuild. Lights, light images and
        /// reflection probes are still collected by the static builder even for worn objects, so those
        /// changes must keep advancing the static revision. Worn particle emitters are rebuilt into the
        /// avatar overlay instead.
        /// </summary>
        private bool IsAvatarOverlayUpdate(WorldSceneObject existing, WorldSceneObject updated)
        {
            if (IsAvatarOrAttachmentLocked(updated) == false)
            {
                return false;
            }

            return existing.Light == updated.Light
                && existing.ReflectionProbe == updated.ReflectionProbe
                && existing.LightImage == updated.LightImage;
        }

        /// <summary>
        /// True when only the transform or simulator motion changed. Rigid attachments are composed from their position and
        /// rotation every animation tick, and avatar roots every frame, so these never need a new overlay.
        /// </summary>
        private static bool IsMotionOnlyUpdate(WorldSceneObject existing, WorldSceneObject updated)
        {
            return existing with
            {
                Position = updated.Position,
                Rotation = updated.Rotation,
                Velocity = updated.Velocity,
                Acceleration = updated.Acceleration,
                MotionTimestamp = updated.MotionTimestamp,
            } == updated;
        }

        private bool IsAvatarOrAttachmentLocked(WorldSceneObject worldObject)
        {
            if (worldObject.Shape == WorldPrimitiveShape.Avatar || worldObject.AttachmentPoint != 0)
            {
                return true;
            }

            var parentLocalId = worldObject.ParentLocalId;
            for (var depth = 0; parentLocalId != 0 && depth < 8; depth++)
            {
                if (_objectIdsByLocalId.TryGetValue(parentLocalId, out var parentId) == false
                    || _objects.TryGetValue(parentId, out var parent) == false)
                {
                    return false;
                }

                if (parent.Shape == WorldPrimitiveShape.Avatar || parent.AttachmentPoint != 0)
                {
                    return true;
                }

                parentLocalId = parent.ParentLocalId;
            }

            return false;
        }

        /// <summary>Names the record properties that differ, to identify what keeps rebuilding the static mesh.</summary>
        private static string DescribeDifference(WorldSceneObject existing, WorldSceneObject updated)
        {
            var parts = new List<string>();
            if (existing.Position != updated.Position)
            {
                parts.Add("position");
            }
            if (existing.Rotation != updated.Rotation)
            {
                parts.Add("rotation");
            }
            if (existing.Scale != updated.Scale)
            {
                parts.Add("scale");
            }
            if (existing.Color != updated.Color)
            {
                parts.Add("color");
            }
            if (existing.LocalId != updated.LocalId || existing.ParentLocalId != updated.ParentLocalId)
            {
                parts.Add("hierarchy");
            }
            if (existing.Shape != updated.Shape || existing.Variant != updated.Variant)
            {
                parts.Add("shape");
            }
            if (existing.GeometryAssetId != updated.GeometryAssetId
                || existing.GeometryType != updated.GeometryType
                || existing.SculptType != updated.SculptType
                || existing.GeometryLod != updated.GeometryLod)
            {
                parts.Add("geometryKey");
            }
            if (ReferenceEquals(existing.Geometry, updated.Geometry) == false)
            {
                parts.Add("geometry");
            }
            if (ReferenceEquals(existing.FaceMaterials, updated.FaceMaterials) == false
                && existing.FaceMaterials.SequenceEqual(updated.FaceMaterials) == false)
            {
                parts.Add("materials");
            }
            if (existing.Parameters != updated.Parameters)
            {
                parts.Add("parameters");
            }
            if (existing.Particles != updated.Particles)
            {
                parts.Add("particles");
            }
            if (existing.Light != updated.Light || existing.LightImage != updated.LightImage)
            {
                parts.Add("light");
            }
            if (existing.Avatar != updated.Avatar || existing.AvatarGeometry != updated.AvatarGeometry)
            {
                parts.Add("avatar");
            }
            if (existing.Flexible != updated.Flexible)
            {
                parts.Add("flexible");
            }
            if (existing.ReflectionProbe != updated.ReflectionProbe)
            {
                parts.Add("probe");
            }
            if (existing.AttachmentPoint != updated.AttachmentPoint)
            {
                parts.Add("attachmentPoint");
            }

            return parts.Count == 0 ? "none" : string.Join(",", parts);
        }

        public bool Remove(Guid id)
        {
            lock (_gate)
            {
                if (_objects.Remove(id, out var removed) == false)
                {
                    return false;
                }

                if (_objectIdsByLocalId.TryGetValue(removed.LocalId, out var mappedId) == true && mappedId == id)
                {
                    _objectIdsByLocalId.Remove(removed.LocalId);
                }

                _removes++;
                _avatarGeometry.Remove(id);
                _avatarAttachmentTransforms.Remove(id);
                _avatarAttachmentSkins.Remove(id);
                _avatarGeometryVersion++;
                _revision++;
                _revisionFromRemovals++;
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
                _avatarVersionChanges++;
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
                // The renderer places avatars from per-frame roots, so moving one never rebuilds the overlay.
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

        /// <summary>
        /// Names the local avatar and the dead-reckoned pose it is presented at this frame. The scene object keeps the
        /// simulator transform; the renderer roots the self avatar's skinned overlay at this pose instead. A null pose
        /// presents the avatar from the skin frame like any other avatar.
        /// </summary>
        public void SetSelfAvatarPresentation(Guid avatarId, WorldRigidPose? pose)
        {
            lock (_gate)
            {
                _selfAvatarId = avatarId;
                _selfAvatarPose = pose;
            }
        }

        public (Guid AvatarId, WorldRigidPose? Pose) CaptureSelfAvatarPresentation()
        {
            lock (_gate)
            {
                return (_selfAvatarId, _selfAvatarPose);
            }
        }

        /// <summary>Bilinear land height at a region position, as LLSurface::resolveHeightRegion; false when the patch is unknown.</summary>
        public bool TryGetLandHeight(float x, float y, out float height)
        {
            height = 0;
            if (float.IsFinite(x) == false || float.IsFinite(y) == false)
            {
                return false;
            }

            lock (_gate)
            {
                if (TrySampleHeight((int)MathF.Floor(x), (int)MathF.Floor(y), out var h00) == false)
                {
                    return false;
                }

                var fx = x - MathF.Floor(x);
                var fy = y - MathF.Floor(y);
                var h10 = TrySampleHeight((int)MathF.Floor(x) + 1, (int)MathF.Floor(y), out var right) ? right : h00;
                var h01 = TrySampleHeight((int)MathF.Floor(x), (int)MathF.Floor(y) + 1, out var up) ? up : h00;
                var h11 = TrySampleHeight((int)MathF.Floor(x) + 1, (int)MathF.Floor(y) + 1, out var diagonal) ? diagonal : h00;
                height = float.Lerp(float.Lerp(h00, h10, fx), float.Lerp(h01, h11, fx), fy);
                return true;
            }

            bool TrySampleHeight(int sampleX, int sampleY, out float sample)
            {
                sample = 0;
                foreach (var patch in _terrain.Values)
                {
                    var localX = sampleX - patch.PatchX * patch.Size;
                    var localY = sampleY - patch.PatchY * patch.Size;
                    if (localX >= 0 && localY >= 0 && localX < patch.Size && localY < patch.Size)
                    {
                        sample = patch.HeightAt(localX, localY);
                        return true;
                    }
                }

                return false;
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
        public void SetAvatarAttachmentTransforms(
            IReadOnlyDictionary<Guid, Matrix4x4> transforms,
            IReadOnlyDictionary<Guid, Matrix4x4>? localTransforms = null)
        {
            ArgumentNullException.ThrowIfNull(transforms);
            lock (_gate)
            {
                var changed = _avatarAttachmentTransforms.Count != transforms.Count
                    || transforms.Any(pair => _avatarAttachmentTransforms.TryGetValue(pair.Key, out var current) == false
                        || current != pair.Value);
                var localChanged = localTransforms is not null
                    && (_avatarAttachmentLocalTransforms.Count != localTransforms.Count
                        || localTransforms.Any(pair => _avatarAttachmentLocalTransforms.TryGetValue(pair.Key, out var current) == false
                            || current != pair.Value));
                if (changed == false && localChanged == false)
                {
                    return;
                }

                if (changed == true)
                {
                    _avatarAttachmentTransforms.Clear();
                    foreach (var pair in transforms)
                    {
                        _avatarAttachmentTransforms[pair.Key] = pair.Value;
                    }
                }

                if (localChanged == true)
                {
                    _avatarAttachmentLocalTransforms.Clear();
                    foreach (var pair in localTransforms!)
                    {
                        _avatarAttachmentLocalTransforms[pair.Key] = pair.Value;
                    }
                }

                // World transforms change with every step and local transforms with every animation tick; the renderer
                // reads both from the skin frame, so neither needs a new overlay.
            }
        }

        public IReadOnlyDictionary<Guid, Matrix4x4> CaptureAvatarAttachmentTransforms()
        {
            lock (_gate)
            {
                return new Dictionary<Guid, Matrix4x4>(_avatarAttachmentTransforms);
            }
        }

        public IReadOnlyDictionary<Guid, Matrix4x4> CaptureAvatarAttachmentLocalTransforms()
        {
            lock (_gate)
            {
                return new Dictionary<Guid, Matrix4x4>(_avatarAttachmentLocalTransforms);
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
            }
        }

        /// <summary>
        /// Publishes one animation tick of avatar placement. The renderer reads it every frame without copying the scene, so
        /// animation and movement never rebuild avatar geometry.
        /// </summary>
        public void SetAvatarSkinFrame(WorldAvatarSkinFrame frame)
        {
            ArgumentNullException.ThrowIfNull(frame);
            Volatile.Write(ref _avatarSkinFrame, frame);
        }

        public WorldAvatarSkinFrame CaptureAvatarSkinFrame()
        {
            return Volatile.Read(ref _avatarSkinFrame);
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
                if (IsAvatarOrAttachmentLocked(current) == true)
                {
                    _avatarGeometryVersion++;
                    _avatarVersionChanges++;
                }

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
                _revisionFromTerrain++;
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
                _revisionFromTerrain++;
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

        public WorldWindField GetWind()
        {
            lock (_gate)
            {
                return _wind;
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
                _revisionFromWater++;
            }
        }

        public bool ApplyTexture(long generation, WorldTextureAsset texture)
        {
            return ApplyTextureCore(generation, texture);
        }

        /// <summary>
        /// Looks up a decoded texture without taking a scene snapshot. Renderer upload queues use this
        /// so textures that arrive after the last mesh build still upload instead of waiting for the
        /// next full mesh rebuild.
        /// </summary>
        public bool TryGetTexture(Guid textureId, out WorldTextureAsset? texture)
        {
            lock (_gate)
            {
                if (_textures.TryGetValue(textureId, out texture) == true)
                {
                    _textureAccess[textureId] = ++_textureAccessSequence;
                    return true;
                }
            }

            texture = null;
            return false;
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

        /// <summary>
        /// Tells the cache which textures the active render meshes reference. Eviction prefers other
        /// entries so a streaming region does not drop and immediately re-download visible textures.
        /// </summary>
        public void SetActiveTextureIds(IReadOnlySet<Guid>? textureIds)
        {
            lock (_gate)
            {
                _activeTextureIds = textureIds;
            }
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
                    // Prefer textures no active mesh references; an active texture dropped here is
                    // immediately re-requested and re-decoded by the renderer's missing-texture
                    // sweep, which used to make the cache oscillate during streaming.
                    var candidate = Guid.Empty;
                    var candidateAccess = long.MaxValue;
                    var fallback = Guid.Empty;
                    var fallbackAccess = long.MaxValue;
                    foreach (var pair in _textureAccess)
                    {
                        if (_textures.TryGetValue(pair.Key, out var resident) == false || resident.Retain == true)
                        {
                            continue;
                        }

                        if (pair.Value < fallbackAccess)
                        {
                            fallback = pair.Key;
                            fallbackAccess = pair.Value;
                        }

                        if (_activeTextureIds?.Contains(pair.Key) == true)
                        {
                            continue;
                        }

                        if (pair.Value < candidateAccess)
                        {
                            candidate = pair.Key;
                            candidateAccess = pair.Value;
                        }
                    }

                    var victim = candidate != Guid.Empty
                        ? candidate
                        : fallback != Guid.Empty
                            ? fallback
                            : Guid.Empty;
                    if (victim == Guid.Empty)
                    {
                        break;
                    }

                    _textureAccess.Remove(victim);
                    if (_textures.Remove(victim, out var removed) == true)
                    {
                        _textureBytes -= removed.ByteCount;
                    }
                }

                // Texture arrivals are coalesced separately; they change materials but not geometry.
                _textureRevision++;
                _textureRevisionChanges++;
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
                if (IsAvatarOrAttachmentLocked(current))
                {
                    _avatarGeometryVersion++;
                    _avatarVersionChanges++;
                }
                else
                {
                    _revision++;
                    _revisionFromFaceMaterials++;
                }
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
                if (IsAvatarOrAttachmentLocked(current))
                {
                    _avatarGeometryVersion++;
                    _avatarVersionChanges++;
                }
                else
                {
                    _revision++;
                    _revisionFromFaceMaterials++;
                }
                return true;
            }
        }

        public void ReplaceObjects(IEnumerable<WorldSceneObject> objects)
        {
            ArgumentNullException.ThrowIfNull(objects);

            lock (_gate)
            {
                _objects.Clear();
                _objectIdsByLocalId.Clear();
                foreach (var worldObject in objects)
                {
                    _objects[worldObject.Id] = worldObject;
                    _objectIdsByLocalId[worldObject.LocalId] = worldObject.Id;
                }

                _revision++;
                _revisionFromReplace++;
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _objects.Clear();
                _objectIdsByLocalId.Clear();
                _terrain.Clear();
                _textures.Clear();
                _textureAccess.Clear();
                _avatarGeometry.Clear();
                _avatarAttachmentTransforms.Clear();
                _avatarAttachmentLocalTransforms.Clear();
                _avatarAttachmentSkins.Clear();
                Volatile.Write(ref _avatarSkinFrame, WorldAvatarSkinFrame.Empty);
                _avatarGeometryVersion++;
                _textureBytes = 0;
                _terrainMaterial = WorldTerrainMaterial.Default;
                _waterHeight = null;
                _wind = WorldWindField.Default;
                _generation++;
                _revision++;
                _revisionFromClear++;
                _textureRevision++;
                _textureRevisionChanges++;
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
                    AvatarAttachmentLocalTransforms = new Dictionary<Guid, Matrix4x4>(_avatarAttachmentLocalTransforms),
                    AvatarAttachmentSkins = _avatarAttachmentSkins.ToDictionary(pair => pair.Key, pair => pair.Value),
                    TextureRevision = _textureRevision,
                };
            }
        }

        /// <summary>
        /// Shallow snapshot of the object list and generation for avatar animation. The animation
        /// tick does not need the textures, terrain, water or wind that <see cref="Capture"/> copies.
        /// </summary>
        public (WorldSceneObject[] Objects, long Generation) CaptureObjectList()
        {
            lock (_gate)
            {
                return (_objects.Values.ToArray(), _generation);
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
        private const float MaximumFocusDistance = 512f;
        private const float SmoothingHalfLife = 0.04f;
        private static readonly float s_defaultPitch = MathF.Atan2(RearViewVerticalOffset, RearViewHorizontalOffset);
        private static readonly float s_defaultDistance = MathF.Sqrt(RearViewHorizontalOffset * RearViewHorizontalOffset + RearViewVerticalOffset * RearViewVerticalOffset);
        private static readonly Vector3 s_defaultOffset = new(-RearViewHorizontalOffset - 1, 0, RearViewVerticalOffset - 1);

        private readonly Lock _gate = new();
        private Vector3 _position = new(128, 128, 25);
        private Vector3 _heading = Vector3.UnitX;
        private float _orbitYaw;
        private float _orbitPitch = s_defaultPitch;
        private float _distance = s_defaultDistance;
        private Vector3? _focus;
        private Vector3 _focusOffset;
        private Vector3 _smoothedOffset;
        private bool _hasSmoothedOffset;

        public bool IsFollowingAvatar
        {
            get
            {
                lock (_gate)
                {
                    return _focus is null;
                }
            }
        }

        public void Update(Vector3 position, Vector3 heading)
        {
            if (IsFinite(position) == false || IsFinite(heading) == false || heading.LengthSquared() < 0.0001f)
            {
                return;
            }

            lock (_gate)
            {
                if (Vector3.DistanceSquared(position, _position) > 50f * 50f)
                {
                    _focus = null;
                    _hasSmoothedOffset = false;
                }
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
            var focus = camera.Position + heading + Vector3.UnitZ;
            var elevation = MathF.Atan2(s_defaultOffset.Z, -s_defaultOffset.X) + camera.OrbitPitch - s_defaultPitch;
            var radius = s_defaultOffset.Length() * camera.Distance / s_defaultDistance;
            var offset = -viewHeading * (MathF.Cos(elevation) * radius) + Vector3.UnitZ * (MathF.Sin(elevation) * radius);
            var eye = focus + offset;
            return new WorldCameraPose(eye, focus);
        }

        public WorldCameraPose CapturePose()
        {
            lock (_gate)
            {
                return CapturePoseCore();
            }
        }

        /// <summary>Smooths the camera offset, not avatar translation, so movement never leaves the camera behind.</summary>
        public void Advance(float deltaSeconds)
        {
            if (float.IsFinite(deltaSeconds) == false || deltaSeconds <= 0)
            {
                return;
            }

            lock (_gate)
            {
                var target = CaptureTargetPose();
                var offset = target.Eye - target.Focus;
                var amount = 1 - MathF.Pow(0.5f, deltaSeconds / SmoothingHalfLife);
                if (_hasSmoothedOffset)
                {
                    var currentRadius = _smoothedOffset.Length();
                    var targetRadius = offset.Length();
                    var currentYaw = MathF.Atan2(_smoothedOffset.Y, _smoothedOffset.X);
                    var targetYaw = MathF.Atan2(offset.Y, offset.X);
                    var yaw = currentYaw + MathF.IEEERemainder(targetYaw - currentYaw, MathF.Tau) * amount;
                    var currentPitch = MathF.Asin(Math.Clamp(_smoothedOffset.Z / currentRadius, -1, 1));
                    var targetPitch = MathF.Asin(Math.Clamp(offset.Z / targetRadius, -1, 1));
                    var pitch = currentPitch + (targetPitch - currentPitch) * amount;
                    var radius = currentRadius + (targetRadius - currentRadius) * amount;
                    _smoothedOffset = new Vector3(MathF.Cos(yaw) * MathF.Cos(pitch), MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch)) * radius;
                }
                else
                {
                    _smoothedOffset = offset;
                }
                _hasSmoothedOffset = true;
            }
        }

        public void FocusAt(Vector3 position)
        {
            if (IsFinite(position) == false)
            {
                return;
            }

            lock (_gate)
            {
                var pose = CapturePoseCore();
                var offset = pose.Eye - position;
                if (offset.LengthSquared() < 0.04f)
                {
                    return;
                }

                _focus = position;
                _focusOffset = offset;
                _smoothedOffset = offset;
                _hasSmoothedOffset = true;
            }
        }

        public void Pan(float horizontal, float vertical)
        {
            if (float.IsFinite(horizontal) == false || float.IsFinite(vertical) == false)
            {
                return;
            }

            lock (_gate)
            {
                var pose = CapturePoseCore();
                var forward = Vector3.Normalize(pose.Focus - pose.Eye);
                var right = Vector3.Cross(forward, Vector3.UnitZ);
                right = right.LengthSquared() > 0.000001f ? Vector3.Normalize(right) : Vector3.UnitY;
                var up = Vector3.Cross(right, forward);
                _focus = pose.Focus + right * horizontal + up * vertical;
                _focusOffset = pose.Eye - pose.Focus;
                _smoothedOffset = _focusOffset;
                _hasSmoothedOffset = true;
            }
        }

        public void Dolly(float logarithmicDistance)
        {
            if (float.IsFinite(logarithmicDistance))
            {
                Zoom(logarithmicDistance / MathF.Log(0.88f));
            }
        }

        private WorldCameraPose CaptureTargetPose()
        {
            return _focus is { } focus
                ? new WorldCameraPose(focus + _focusOffset, focus)
                : CalculateViewPose((_position, _heading, _orbitYaw, _orbitPitch, _distance));
        }

        private WorldCameraPose CapturePoseCore()
        {
            var target = CaptureTargetPose();
            return _hasSmoothedOffset ? new WorldCameraPose(target.Focus + _smoothedOffset, target.Focus) : target;
        }

        public void Orbit(float yawDelta, float pitchDelta)
        {
            if (float.IsFinite(yawDelta) == false || float.IsFinite(pitchDelta) == false)
            {
                return;
            }

            lock (_gate)
            {
                if (_focus is not null)
                {
                    var radius = _focusOffset.Length();
                    var yaw = MathF.Atan2(_focusOffset.Y, _focusOffset.X) + yawDelta;
                    var pitch = Math.Clamp(MathF.Asin(Math.Clamp(_focusOffset.Z / radius, -1, 1)) + pitchDelta, -1.5f, 1.5f);
                    _focusOffset = new Vector3(MathF.Cos(yaw) * MathF.Cos(pitch), MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch)) * radius;
                    return;
                }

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
                if (_focus is not null)
                {
                    var radius = _focusOffset.Length();
                    _focusOffset *= Math.Clamp(radius * MathF.Pow(0.88f, amount), 0.2f, MaximumFocusDistance) / radius;
                    return;
                }

                _distance = Math.Clamp(_distance * MathF.Pow(0.88f, amount), RearViewMinimumDistance, RearViewMaximumDistance);
            }
        }

        public void FollowAvatar()
        {
            lock (_gate)
            {
                _focus = null;
                _orbitYaw = 0;
                _orbitPitch = s_defaultPitch;
            }
        }

        public void ResetView()
        {
            lock (_gate)
            {
                _focus = null;
                _orbitYaw = 0;
                _orbitPitch = s_defaultPitch;
                _distance = s_defaultDistance;
            }
        }

        private static bool IsFinite(Vector3 value)
        {
            return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
        }
    }
}
