using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Rlv;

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
        /// <summary>Rough managed bytes of the decoded arrays, used by the /memory census.</summary>
        public long EstimateMemoryBytes()
        {
            long bytes = (Positions.LongLength * 12)
                + (Normals.LongLength * 12)
                + (TextureCoordinates.LongLength * 8)
                + (Indices.LongLength * 4)
                + ((MaterialSlots?.LongLength ?? 0) * 4)
                + ((TextureCoordinates1?.LongLength ?? 0) * 8)
                + ((TextureCoordinates2?.LongLength ?? 0) * 8)
                + ((TextureCoordinates3?.LongLength ?? 0) * 8)
                + ((VertexColors?.LongLength ?? 0) * 16)
                + (Materials.Count * 256);
            if (SkinWeights is { } weights)
            {
                bytes += weights.JointIndices.LongLength + (weights.Weights.LongLength * 16);
            }

            if (Skin is { } skin)
            {
                bytes += (skin.InverseBindMatrices.LongLength * 64)
                    + ((skin.AltInverseBindMatrices?.LongLength ?? 0) * 64)
                    + skin.JointNames.Sum(name => (long)name.Length * 2);
            }

            return bytes;
        }

        public int[]? MaterialSlots
        {
            get;
            init
            {
                field = value;
                MaterialSlotCount = value is { Length: > 0 } ? value.Max() + 1 : 0;
            }
        }

        /// <summary>The faces up to the last one that has triangles, or 0 when the mesh does not say.</summary>
        public int MaterialSlotCount { get; private init; }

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
        /// <summary>
        /// The simulator that owns this object (0 for local/fixture content). Particles sample this
        /// region's wind lattice; region-assigned water and terrain use the same handle.
        /// </summary>
        public ulong RegionHandle { get; init; }

        private readonly uint _simulatorLocalId;

        /// <summary>
        /// The id the owning simulator knows this object by. <see cref="LocalId"/> and
        /// <see cref="ParentLocalId"/> are scene keys (see <see cref="WorldSceneLocalIds"/>): they are
        /// unique across every region in the scene and may differ from the simulator's numbers, so any
        /// message sent to a simulator must use this value together with <see cref="RegionHandle"/>.
        /// Defaults to <see cref="LocalId"/> for fixture and synthetic content.
        /// </summary>
        public uint SimulatorLocalId
        {
            get => _simulatorLocalId != 0 ? _simulatorLocalId : LocalId;
            init => _simulatorLocalId = value;
        }

        public WorldPrimitiveParameters Parameters { get; init; } = new();

        /// <summary>
        /// Set by the scene on a worn, unrigged prim whose script keeps changing what the avatar overlay bakes (colour,
        /// glow, cut, particles): it then renders from the dynamic prim mesh like a flexible attachment
        /// (<see cref="WorldAttachmentHierarchy.IsDynamicAttachment"/>), so each change re-tessellates that prim on the
        /// next dynamic rebuild instead of its owner's whole outfit and the remote overlay upload. Sticky until the
        /// object is removed.
        /// </summary>
        public bool VolatileAttachment { get; init; }

        /// <summary>
        /// The simulator's prim flags from the object update (physics, touch handling, move permission).
        /// The grab tool uses them to decide whether a plain click grabs, touches or only selects
        /// (LLToolPie::handleLeftClickPick).
        /// </summary>
        public LibFopSLop.Client.ObjectFlags Flags { get; init; }

        /// <summary>
        /// The prim's click action from the object update (Touch/Sit/Pay/Buy/...). A plain click runs it the
        /// way LLToolPie::handleLeftClickPick does; the linkset root's action applies when the part's own
        /// action is Touch (final_click_action, lltoolpie.cpp:477-497).
        /// </summary>
        public LibFopSLop.Client.ObjectClickAction ClickAction { get; init; }

        /// <summary>
        /// The object's owner from the object update. Used to skip particle sources owned by a muted
        /// resident (llviewerpartsim.cpp:743-746); worn attachments carry the avatar's id.
        /// </summary>
        public Guid OwnerId { get; init; }

        /// <summary>
        /// False while an avatar's shape or essential baked textures have not arrived, so the
        /// overlay draws the official particle cloud instead of a default body
        /// (LLVOAvatar::getHasMissingParts / idleUpdateLoadingEffect).
        /// </summary>
        public bool AppearanceLoaded { get; init; } = true;

        public byte Variant { get; init; }

        /// <summary>
        /// llSetText hover text from the ObjectUpdate Text block, or null. Drawn above the object's
        /// render position by the screen-space hover-text pass (LLViewerObject::updateText places it
        /// at render position + scale.z * 0.6).
        /// </summary>
        public string? HoverText { get; init; }

        /// <summary>Hover text RGBA (alpha included) from the ObjectUpdate TextColor block.</summary>
        public Vector4 HoverTextColor { get; init; } = Vector4.One;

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

        /// <summary>
        /// The avatar hover height from its AppearanceHover block (or the local AgentPreferences
        /// hover), in region-space metres. Rendering roots add it to the body; the simulator
        /// position used for movement, picking and radar is unchanged. Zero unless set.
        /// </summary>
        public float AvatarHoverHeight { get; init; }

        /// <summary>Scripted flexible-path parameters; null for rigid prims.</summary>
        public WorldFlexibleParameters? Flexible { get; init; }

        /// <summary>Scripted reflection-probe parameters; null when the object is not a probe.</summary>
        public WorldReflectionProbeParameters? ReflectionProbe { get; init; }

        /// <summary>
        /// ExtendedMesh ANIMATED_MESH_ENABLED_FLAG. On a linkset root it makes the linkset an animated object
        /// (LLVOVolume::isAnimatedObject), skinned by its own control avatar instead of its wearer.
        /// </summary>
        public bool IsAnimatedMesh { get; init; }

        /// <summary>Scripted projector parameters; null for ordinary local lights.</summary>
        public WorldLightImageParameters? LightImage { get; init; }

        /// <summary>Viewer attachment point for a worn object, or zero when the object is not an attachment.</summary>
        public byte AttachmentPoint { get; init; }

        /// <summary>The simulator's last reported velocity, used to dead-reckon avatars between updates.</summary>
        public Vector3 Velocity { get; init; }

        /// <summary>The simulator's last reported acceleration.</summary>
        public Vector3 Acceleration { get; init; }

        /// <summary>
        /// Angular velocity in Second Life axes (radians/second) from the last terse update, used by
        /// the viewer-side motion interpolation (LLViewerObject::applyAngularVelocity).
        /// </summary>
        public Vector3 AngularVelocity { get; init; }

        /// <summary>The <see cref="System.Diagnostics.Stopwatch"/> timestamp of the update that carried the motion above.</summary>
        public long MotionTimestamp { get; init; }

        /// <summary>
        /// True once the object has received a transform-only update. Moving prims render from the dynamic mesh,
        /// which rebakes their transforms on its own cadence, so their motion no longer rebuilds the whole region.
        /// </summary>
        public bool IsMoving { get; init; }

        /// <summary>The scene revision at which the prim became dynamic; the static mesh drops it from this revision on.</summary>
        public long MovingSinceRevision { get; init; }

        /// <summary>
        /// Set by the scene on an object in the world whose script keeps changing how it looks (a sign that blinks, a lamp
        /// that flickers). It leaves the static mesh like a moving prim, <see cref="MovingSinceRevision"/> says since when,
        /// but stays where it is and says nothing about its children. Sticky until the object is removed.
        /// </summary>
        public bool IsRestyled { get; init; }

        /// <summary>Drawn from the dynamic mesh and not from the static cells.</summary>
        public bool IsApart => IsMoving || IsRestyled;
    }

    public sealed record WorldTerrainPatch(int PatchX, int PatchY, int Size, float[] Heights)
    {
        /// <summary>
        /// The simulator that sent the patch. Each region has its own terrain detail textures and height
        /// bands (LLViewerRegion::getComposition for its terrain pool), so the renderer groups slots by it.
        /// </summary>
        public ulong RegionHandle { get; init; }

        public float HeightAt(int x, int y)
        {
            return Heights[y * Size + x];
        }
    }

    /// <summary>
    /// One connected region's water body in the scene's region-local Second Life frame. Each simulator owns
    /// its own water height (LLViewerRegion::getWaterHeight); the viewer activates every connected region's
    /// water object (LLWorld::updateWaterObjects).
    /// </summary>
    public readonly record struct WorldWaterBody(float Height, float MinimumX, float MinimumY, float MaximumX, float MaximumY);

    public sealed record WorldSceneSnapshot(
        long Revision,
        long Generation,
        IReadOnlyList<WorldSceneObject> Objects,
        IReadOnlyList<WorldTerrainPatch> Terrain,
        IReadOnlyDictionary<Guid, WorldTextureAsset> Textures,
        WorldTerrainMaterial TerrainMaterial)
    {
        /// <summary>The agent region's water plane height, or null when the region reported no water.</summary>
        public float? WaterHeight { get; init; }

        /// <summary>
        /// Connected regions' water bodies at their own heights. Empty falls back to one water plane at
        /// <see cref="WaterHeight"/> (the fixture and pre-neighbour path).
        /// </summary>
        public IReadOnlyList<WorldWaterBody> WaterBodies { get; init; } = Array.Empty<WorldWaterBody>();

        /// <summary>
        /// Terrain materials by simulator handle for neighbour patches; patches whose region has no entry
        /// use <see cref="TerrainMaterial"/> (the agent region's material).
        /// </summary>
        public IReadOnlyDictionary<ulong, WorldTerrainMaterial> TerrainMaterials { get; init; } = new Dictionary<ulong, WorldTerrainMaterial>();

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

        /// <summary>
        /// The latest published skeleton pose per avatar, used by overlay/HUD builders to compose rigged
        /// attachment fallback palettes without the animation tick precomputing per-attachment arrays.
        /// </summary>
        public IReadOnlyDictionary<Guid, SecondLifeSkeletonPose> AvatarPoses { get; init; } =
            new Dictionary<Guid, SecondLifeSkeletonPose>();

        /// <summary>
        /// Lock coordinating the animation tick's reuse of published matrix-only pose buffers with
        /// snapshot/overlay/HUD readers. Null only for snapshots constructed manually by tests.
        /// </summary>
        public object? AvatarPoseLock { get; init; }

        /// <summary>Advances when textures arrive without changing object geometry, so the viewport can coalesce them.</summary>
        public long TextureRevision { get; init; }

        /// <summary>
        /// Advances only when a texture's presence or alpha classification changes, which is the only
        /// texture state that affects static-cell material alpha resolution. Lets a cell whose
        /// fragments are unchanged skip reassembly across unrelated texture arrivals.
        /// </summary>
        public long TextureAlphaRevision { get; init; }

        /// <summary>
        /// Per-cell change serials for spatial static geometry caching, row-major over the 32 m cells of the
        /// 256 m region. A cell serial changes only when geometry assigned to that cell changes, so a rebuild
        /// can reuse every unchanged cell's vertices and indices.
        /// </summary>
        public IReadOnlyList<long> StaticCellSerials { get; init; } = Array.Empty<long>();

        /// <summary>Increments whenever every cell must be treated as changed (clear or bulk replace).</summary>
        public long StaticCellEpoch { get; init; }

        /// <summary>
        /// Sum of every <see cref="WorldScene.TranslateAll"/> offset when the snapshot was taken. Geometry built from
        /// it is drawn shifted by the scene's current origin minus this one until its rebuild in the new frame lands.
        /// </summary>
        public Vector3 FrameOrigin { get; init; }

        /// <summary>Advances when terrain patches, the terrain material or the water height change.</summary>
        public long TerrainRevision { get; init; }

        /// <summary>Shared empty attachment state for snapshots that do not need it (the static mesh build).</summary>
        internal static readonly IReadOnlyDictionary<Guid, Matrix4x4> EmptyTransforms = new Dictionary<Guid, Matrix4x4>();

        internal static readonly IReadOnlyDictionary<Guid, Matrix4x4[]> EmptySkins = new Dictionary<Guid, Matrix4x4[]>();
    }

    /// <summary>
    /// Per-avatar overlay revisions for incremental avatar builds. <paramref name="Epoch"/> changes on bulk
    /// scene operations and invalidates every cached fragment; each avatar's revision changes only when that
    /// avatar's own appearance, garment geometry or materials change.
    /// </summary>
    public sealed record WorldAvatarRevisionSet(
        long Epoch,
        IReadOnlyDictionary<Guid, long> Revisions);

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
        long AvatarVersionChangesFromUpdates,
        long AvatarVersionChangesFromRemovals,
        long AvatarVersionChangesFromGeometry,
        long AvatarVersionChangesFromMaterials,
        long AvatarVersionChangesFromBulk,
        long StaticCellEpochBumps,
        long StaticCellUnresolvedChildMarks,
        long StaticCellMarks,
        string LastStaticUpdateDetail)
    {
        /// <summary>Worn-object updates that rebuilt the owner's overlay fragment, by the first changed field.</summary>
        public IReadOnlyDictionary<string, long> AvatarGeometryUpdateFields { get; init; } = new Dictionary<string, long>();

        public string LastAvatarGeometryUpdateDetail { get; init; } = string.Empty;

        /// <summary>Worn prims moved to the dynamic mesh because scripts kept changing them (VolatileAttachment).</summary>
        public long VolatileAttachmentsMarked { get; init; }

        /// <summary>Changes to dynamic-mesh attachments that refreshed the dynamic mesh instead of the owner's overlay.</summary>
        public long DynamicWornUpdates { get; init; }

        /// <summary>
        /// The avatars whose overlay fragment was invalidated most often, with the cause counts and the last
        /// field/object that did it ("avatar: n (update u, geometry g, materials m) last field object").
        /// </summary>
        public IReadOnlyList<string> TopAvatarBumps { get; init; } = Array.Empty<string>();
    }

    public sealed class WorldScene : LibFopSLop.Avalonia.Services.ITrimmableCache
    {
        string LibFopSLop.Avalonia.Services.ITrimmableCache.Name => "sceneTextures";

        // Scene textures are the costliest to lose (a re-request, disk-cache read and GPU re-upload when
        // the surface comes back into view), so the budget trims them last.
        int LibFopSLop.Avalonia.Services.ITrimmableCache.TrimPriority => 40;

        long LibFopSLop.Avalonia.Services.ITrimmableCache.EstimatedBytes => TextureBytes;

        /// <summary>
        /// Elevated: drop the coldest quarter of the resident bytes (inactive textures only). Critical:
        /// drop every texture the last frame did not draw and that has been held undrawn for
        /// <see cref="CriticalTrimGraceSeconds"/>.
        /// </summary>
        long LibFopSLop.Avalonia.Services.ITrimmableCache.Trim(LibFopSLop.Avalonia.Services.MemoryPressure level)
        {
            var current = TextureBytes;
            return level switch
            {
                LibFopSLop.Avalonia.Services.MemoryPressure.Critical =>
                    TrimInactiveTextures(0, Stopwatch.GetTimestamp(), CriticalTrimGraceSeconds),
                LibFopSLop.Avalonia.Services.MemoryPressure.Elevated => TrimInactiveTextures(current - (current / 4)),
                _ => 0,
            };
        }

        // Records, not bytes: an uploaded texture's record holds no pixels (payload released), and the byte budget
        // below bounds memory. At 4,096 a crowded region (London City keeps ~7,000 textures referenced) was over the
        // cap permanently, so every arrival evicted an inactive record whose GPU copy the next update then reloaded.
        internal const int MaximumTextureCount = 32_768;
        // Mesh bodies, bakes and terrain atlases easily exceed the old 128 MB budget; evicting
        // textures that active materials still reference leaves permanent holes and forces the
        // viewport to re-upload them. Keep enough headroom for a busy region.
        private const long MaximumTextureBytes = 1024L * 1024 * 1024;

        /// <summary>Region-space edge of one static geometry cell. A 256 m region is 8×8 of them.</summary>
        public const float StaticCellSize = 32f;

        /// <summary>
        /// Cells kept on each side of the agent's region: one neighbouring region. Objects of neighbouring regions
        /// sit at region positions below 0 or above 256; clamped into the region's own edge cells they made one
        /// cell hold most of the scene near a border (2,770 of 3,846 objects in a 98 m sphere at a corner), which
        /// no frustum, distance or small-object test could cull. Positions further out clamp to the outer ring.
        /// </summary>
        public const int StaticCellMargin = 8;

        public const int StaticCellGrid = 8 + (2 * StaticCellMargin);

        public const int StaticCellCount = StaticCellGrid * StaticCellGrid;

        /// <summary>The static geometry cell of a region-space position.</summary>
        public static int StaticCellIndex(Vector3 position)
        {
            var x = Math.Clamp((int)MathF.Floor(position.X / StaticCellSize) + StaticCellMargin, 0, StaticCellGrid - 1);
            var y = Math.Clamp((int)MathF.Floor(position.Y / StaticCellSize) + StaticCellMargin, 0, StaticCellGrid - 1);
            return (y * StaticCellGrid) + x;
        }

        /// <summary>Region-space centre of a static geometry cell.</summary>
        public static Vector2 StaticCellCenter(int cell)
        {
            return new Vector2(
                ((cell % StaticCellGrid) - StaticCellMargin + 0.5f) * StaticCellSize,
                ((cell / StaticCellGrid) - StaticCellMargin + 0.5f) * StaticCellSize);
        }

        private readonly Lock _gate = new();
        private readonly long[] _staticCellSerials = new long[StaticCellCount];
        private long _staticCellSerial;
        private long _staticCellEpoch;
        private Vector3 _frameOrigin;
        private long _terrainRevision;
        private readonly Dictionary<Guid, WorldSceneObject> _objects = [];
        private long _objectsVersion;
        private WorldSceneObject[]? _snapshotObjectsCache;
        private long _snapshotObjectsVersion = -1;
        private WorldTerrainPatch[]? _snapshotTerrainCache;
        private long _snapshotTerrainRevision = -1;
        private readonly Dictionary<uint, Guid> _objectIdsByLocalId = [];
        private readonly Dictionary<Guid, Matrix4x4> _rigidRenderTransformCache = [];
        private long _rigidRenderTransformCacheObjectsVersion = -1;
        private long _rigidRenderTransformCacheTransformVersion = -1;
        // Parent local id -> child object ids, maintained incrementally so the animation tick can walk
        // avatar subtrees instead of copying every region object at 30 Hz.
        private readonly Dictionary<uint, List<Guid>> _childIdsByParentLocalId = [];
        private readonly HashSet<Guid> _avatarForestVisited = [];
        private readonly Stack<uint> _avatarForestStack = [];
        private int _flexibleObjectCount;
        private int _animatedWornObjectCount;
        private int _avatarCount;
        private readonly HashSet<Guid> _avatarIds = [];
        // Ids of the objects stored with IsMoving set. The per-frame motion step walks these instead of every object
        // in the scene (62,000 objects at draw distance 256 cost ~3 ms a frame for a handful of movers).
        private readonly HashSet<Guid> _movingObjectIds = [];
        // The same for IsRestyled, with the changes of look that each object not yet marked has had lately
        private readonly HashSet<Guid> _restyledObjectIds = [];
        private readonly Dictionary<Guid, (long WindowStart, int Count)> _restyleBursts = [];
        private long _apartUpdates;
        private readonly Dictionary<(int X, int Y), WorldTerrainPatch> _terrain = [];
        private readonly List<WorldWaterBody> _waterBodies = [];
        private readonly Dictionary<ulong, WorldTerrainMaterial> _terrainMaterialsByRegion = [];
        private readonly Dictionary<Guid, WorldTextureAsset> _textures = [];
        // O(1) usage order for texture eviction: touches move a node to the tail, eviction walks from the head.
        private readonly LinkedList<Guid> _textureLru = [];
        private readonly Dictionary<Guid, LinkedListNode<Guid>> _textureLruNodes = [];
        private IReadOnlySet<Guid>? _activeTextureIds;
        private readonly Dictionary<Guid, WorldAvatarGeometry> _avatarGeometry = [];
        private Dictionary<Guid, Matrix4x4> _avatarAttachmentTransforms = [];
        private Dictionary<Guid, Matrix4x4> _avatarAttachmentLocalTransforms = [];
        private readonly Dictionary<Guid, Matrix4x4[]> _avatarAttachmentSkins = [];
        private long _avatarGeometryVersion;
        // Why the avatar geometry version moved. The global version triggers a remote-overlay merge even
        // when one avatar's fragment is reused, so a high count from one cause is a rebuild-churn lead.
        private long _avatarVersionChangesFromUpdates;
        private long _avatarCloudChanges;
        private long _avatarVersionChangesFromRemovals;
        private long _avatarVersionChangesFromGeometry;
        private long _avatarVersionChangesFromMaterials;
        private long _avatarVersionChangesFromBulk;
        // Per-avatar change sequence for incremental overlay builds: a fragment is rebuilt only when its
        // own avatar (or one of its worn attachments) changed, instead of rebuilding the whole crowd.
        private readonly Dictionary<Guid, long> _avatarRevisions = [];
        private long _avatarRevisionSequence;
        private long _avatarRevisionEpoch;
        private WorldAvatarSkinFrame _avatarSkinFrame = WorldAvatarSkinFrame.Empty;
        private Guid _selfAvatarId;
        private WorldRigidPose? _selfAvatarPose;
        private WorldTerrainMaterial _terrainMaterial = WorldTerrainMaterial.Default;
        private float? _waterHeight;
        private WorldWindField _wind = WorldWindField.Default;
        private readonly Dictionary<ulong, WorldWindField> _regionWinds = [];
        private IReadOnlyDictionary<ulong, WorldWindField>? _regionWindsSnapshot;
        private long _regionWindRevision;
        private long _regionWindsSnapshotRevision = -1;
        private long _probeRevision;
        private long _textureBytes;
        private long _revision;
        // Advances only for content the static mesh actually consumes. Avatar/attachment adds,
        // removals and mesh-LOD applications still bump _revision (snapshots and diagnostics need
        // them) but must not schedule a region-wide static rebuild.
        private long _staticRevision;
        private long _generation;
        private long _textureRevision;
        private long _textureAlphaRevision;
        // Capture-cache invalidators for state that has no public revision of its own.
        private long _attachmentStateVersion;
        private long _objectTransformVersion;
        // Advances when viewer-side motion interpolation moves objects. Kept out of _revision so the
        // mesh rebuild scheduler does not rebuild static geometry on every dead-reckoned frame, but
        // included in the snapshot cache key so diagnostics/picking captures see live positions.
        private long _motionRevision;
        // The share of _objectTransformVersion that came from motion interpolation alone, so the dynamic
        // build can tell "only dead-reckoned poses moved" apart from real transform updates.
        private long _motionTransformBumps;
        // Motion frames that moved something an avatar overlay reads: a worn attachment (or a prim of one), or
        // a root carrying a seated avatar. Overlay captures only tolerate motion that leaves these untouched.
        private long _avatarMotionBumps;
        private long _cachedStaticTimestamp;
        private long _cachedStaticAvatarMotionBumps;
        // Motion frames that moved a flexible, rigged (animesh) or glTF-animated prim, or the root of a
        // linkset holding one. The dynamic build bakes those in world space from the snapshot, so a
        // motion-tolerant basis would draw them up to the tolerance behind their moving root (S16).
        private long _worldSpaceDynamicMotionBumps;
        private long _cachedStaticWorldSpaceDynamicMotionBumps;
        private long _dynamicBasisReuses;
        private long _snapshotContentVersion;
        private WorldSceneSnapshot? _cachedStaticSnapshot;
        private WorldSceneSnapshot? _cachedFullSnapshot;
        private SnapshotBaseKey _cachedStaticKey;
        private (SnapshotBaseKey Base, long Attachment) _cachedFullKey;
        private bool _hasCachedStatic;
        private bool _hasCachedFull;
        private readonly record struct SnapshotBaseKey(
            long Revision,
            long Generation,
            long TextureRevision,
            long TerrainRevision,
            long StaticCellEpoch,
            long AvatarGeometryVersion,
            long ObjectTransformVersion,
            long ContentVersion,
            long MotionRevision,
            long MotionTransformBumps,
            float? WaterHeight,
            WorldWindField Wind,
            WorldTerrainMaterial TerrainMaterial);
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
        private long _texturePreviewDowngradesIgnored;

        /// <summary>Previews that arrived for a texture the scene already held in full and were ignored.</summary>
        public long TexturePreviewDowngradesIgnored
        {
            get
            {
                lock (_gate)
                {
                    return _texturePreviewDowngradesIgnored;
                }
            }
        }
        private long _avatarVersionChanges;
        private (WorldSceneObject Existing, WorldSceneObject Updated)? _lastStaticUpdate;
        // The last few overlay-invalidating worn updates per field, described lazily for `/status`.
        private readonly Dictionary<string, (WorldSceneObject Existing, WorldSceneObject Updated)> _lastAvatarGeometryUpdateByField = new(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _avatarGeometryUpdateFields = new(StringComparer.Ordinal);
        // Burst window of overlay-invalidating, script-animatable changes per worn prim (VolatileAttachment).
        private readonly Dictionary<Guid, (long WindowStart, int Count)> _wornUpdateBursts = [];
        private const int VolatileAttachmentUpdates = 4;
        private const int MaximumWornUpdateBursts = 16_384;
        private static readonly long VolatileAttachmentWindowTicks = Stopwatch.Frequency * 10;
        private long _volatileAttachmentsMarked;
        private long _dynamicWornUpdates;

        /// <summary>Per-avatar fragment invalidations (diagnostics; cleared past 1024 avatars).</summary>
        private readonly Dictionary<Guid, AvatarBumpStats> _avatarBumps = new();

        private sealed class AvatarBumpStats
        {
            public long Count;
            public long Updates;
            public long Geometry;
            public long Materials;
            public string? LastField;
            public Guid LastObject;
        }
        private long _staticCellEpochBumps;
        private long _staticCellUnresolvedChildMarks;
        private long _staticCellMarks;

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

        /// <summary>
        /// Advances when viewer-side motion interpolation moves an object. Kept out of the mesh
        /// rebuild revisions (static geometry carries velocity/acceleration instead), but UI overlays
        /// such as the edit manipulator must follow the presented pose.
        /// </summary>
        public long MotionRevision
        {
            get
            {
                lock (_gate)
                {
                    return _motionRevision;
                }
            }
        }

        /// <summary>Advances when terrain patches, the terrain material or the water height change.</summary>
        public long TerrainRevision
        {
            get
            {
                lock (_gate)
                {
                    return _terrainRevision;
                }
            }
        }

        /// <summary>
        /// Revision of the static (non-avatar) content. The static mesh scheduler uses this instead
        /// of <see cref="CaptureVersion"/>'s Revision so peer appearance streaming does not re-tessellate
        /// and re-upload the whole region.
        /// </summary>
        public long StaticRevision
        {
            get
            {
                lock (_gate)
                {
                    return _staticRevision;
                }
            }
        }

        /// <summary>The <see cref="StaticRevision"/> whose geometry the view can draw. Kept up to date under the arrival cover only.</summary>
        public long ShownStaticRevision
        {
            get => Interlocked.Read(ref _shownStaticRevision);
            set => Interlocked.Exchange(ref _shownStaticRevision, value);
        }

        private long _shownStaticRevision = -1;

        public (long Revision, long Generation, long AvatarGeometryVersion, long TextureRevision, long ObjectTransformVersion) CaptureVersion()
        {
            lock (_gate)
            {
                return (_revision, _generation, _avatarGeometryVersion, _textureRevision, _objectTransformVersion);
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

        /// <summary>The number of terrain patches currently in the scene.</summary>
        public int TerrainPatchCount
        {
            get
            {
                lock (_gate)
                {
                    return _terrain.Count;
                }
            }
        }

        /// <summary>The number of decoded textures currently held by the scene.</summary>
        public int TextureCount
        {
            get
            {
                lock (_gate)
                {
                    return _textures.Count;
                }
            }
        }

        private long _textureUploads;

        /// <summary>Textures uploaded to the GPU since the process started; drives the load timeline.</summary>
        public long TextureUploadCount => Interlocked.Read(ref _textureUploads);

        /// <summary>Called by the renderer after a texture upload completes.</summary>
        public void NoteTextureUpload()
        {
            Interlocked.Increment(ref _textureUploads);
        }

        private long _releasedTexturePixels;

        /// <summary>Textures whose RGBA/mip pixels were released after a compressed GPU upload.</summary>
        public long ReleasedTexturePixels => Interlocked.Read(ref _releasedTexturePixels);

        /// <summary>
        /// CPU bytes the decoded scene textures currently hold: resident RGBA, the mip chain and the
        /// compressed BC payload retained for a later GPU re-upload. The compressed payload must count
        /// here or a released texture looks free while its BC levels stay resident, and the cache grows
        /// past its byte budget.
        /// </summary>
        public long TextureBytes
        {
            get
            {
                lock (_gate)
                {
                    return _textureBytes;
                }
            }
        }

        /// <summary>Of <see cref="TextureBytes"/>: the compressed BC payload currently retained.</summary>
        public long TextureCompressedBytes
        {
            get
            {
                lock (_gate)
                {
                    long bytes = 0;
                    foreach (var texture in _textures.Values)
                    {
                        bytes += texture.Compressed?.ByteCount ?? 0;
                    }

                    return bytes;
                }
            }
        }

        /// <summary>
        /// Drops every decoded scene texture. Diagnostics only: the renderer's missing-texture sweep
        /// re-requests what is still visible on the next frame.
        /// </summary>
        public int ForgetAllTextures()
        {
            lock (_gate)
            {
                var count = _textures.Count;
                _textures.Clear();
                _textureLru.Clear();
                _textureLruNodes.Clear();
                _textureBytes = 0;
                InvalidateTextureArrivalCursorsLocked();
                _textureRevision++;
                _textureAlphaRevision++;
                _textureRevisionChanges++;
                return count;
            }
        }

        /// <summary>
        /// Drops the CPU RGBA and mip chain for a texture whose compressed payload is already resident.
        /// ApplyTexture does this eagerly; this remains for callers holding a texture that gained a BC
        /// payload later. The BC levels stay resident for a later GPU re-upload after eviction, and the
        /// asset service's decoded cache still holds the original pixels if a CPU consumer needs them.
        /// Terrain PBR swatches are excluded because the atlas builder resamples their RGBA during
        /// later static mesh builds.
        /// </summary>
        /// <summary>
        /// Drops the decoded RGBA/mips of every texture that already carries a BC payload, once the GL context has
        /// confirmed BC uploads. Textures applied before the context existed (everything streamed during login,
        /// before the world view first rendered) skipped the apply-time release and used to keep their full RGBA
        /// for the whole session (~0.7–0.9 GB in Ahern). Pick masks are built outside the lock; a texture replaced
        /// meanwhile is left to its own apply-time release. Returns the number of textures released.
        /// </summary>
        public int ReleaseCompressedTexturePixels()
        {
            if (WorldTextureCompressionSupport.BcAvailable == false && WorldTextureCompressionSupport.Etc2Preferred == false)
            {
                return 0;
            }

            List<WorldTextureAsset> candidates = [];
            lock (_gate)
            {
                foreach (var texture in _textures.Values)
                {
                    if (texture.Compressed is { } compressed
                        && WorldTextureCompressionSupport.CanUpload(compressed.Format)
                        && texture.Rgba.Length > 0
                        && IsTerrainPbrTextureLocked(texture.Id) == false)
                    {
                        candidates.Add(texture);
                    }
                }
            }

            var released = 0;
            foreach (var texture in candidates)
            {
                // The alpha-mask verdict is cached on the asset and survives the copy below; force it before the
                // pixels go so the auto alpha-mask decision never sees an empty buffer.
                _ = texture.IsAlphaMask;
                var pickAlphaMask = texture.HasAlpha && texture.PickAlphaMask is null
                    ? WorldTextureAsset.BuildPickAlphaMask(texture.Width, texture.Height, texture.Rgba)
                    : texture.PickAlphaMask;
                lock (_gate)
                {
                    if (_textures.TryGetValue(texture.Id, out var current) == false || ReferenceEquals(current, texture) == false)
                    {
                        continue;
                    }

                    var slim = texture with
                    {
                        Rgba = [],
                        MipLevels = null,
                        PickAlphaMask = pickAlphaMask,
                    };
                    _textureBytes += slim.RetainedByteCount - texture.RetainedByteCount;
                    _textures[texture.Id] = slim;
                    _snapshotContentVersion++;
                    Interlocked.Increment(ref _releasedTexturePixels);
                    released++;
                }
            }

            return released;
        }

        /// <summary>
        /// A/B switch (<c>LIBFOPSLOP_KEEP_TEXTURE_PAYLOADS=1</c> keeps the old behaviour): drop a reloadable
        /// texture's compressed payload once the renderer has uploaded it.
        /// </summary>
        public static bool ReleaseUploadedTexturePayloads { get; set; } =
            Environment.GetEnvironmentVariable("LIBFOPSLOP_KEEP_TEXTURE_PAYLOADS") != "1";

        private readonly HashSet<Guid> _reloadableTextureIds = new();
        private readonly HashSet<Guid> _textureReloadRequests = new();

        // Ids the byte budget or the GPU eviction dropped while no active mesh referenced them. Object updates
        // for undrawn avatars (proxies, impostors) and off-screen prims referenced them again every few
        // seconds; each request decoded the texture (disk read and BC compress), the arrival evicted another
        // inactive texture, and that one came back on the next update: 329 textures reloaded 1,517 times in
        // 4 minutes at London City. Updates now skip these until the renderer's active set lists them again,
        // which queues them as reload requests.
        private readonly HashSet<Guid> _inactiveEvictedTextures = new();
        private readonly List<Guid> _inactiveEvictedScratch = [];

        // Lite mode: textures whose first load waits until a built mesh references them (DeferTextureUntilReferenced).
        private readonly HashSet<Guid> _deferredTextureIds = new();
        private long _texturesDeferred;
        private long _deferredTexturesActivated;

        /// <summary>Texture loads held back by <see cref="DeferTextureUntilReferenced"/> (distinct ids, cumulative).</summary>
        public long TexturesDeferred => Interlocked.Read(ref _texturesDeferred);

        /// <summary>Deferred textures a built mesh referenced, so their load was queued.</summary>
        public long DeferredTexturesActivated => Interlocked.Read(ref _deferredTexturesActivated);

        /// <summary>Deferred textures still waiting for a mesh to reference them.</summary>
        public int DeferredTextureCount
        {
            get
            {
                lock (_gate)
                {
                    return _deferredTextureIds.Count;
                }
            }
        }

        /// <summary>
        /// Set by the renderer while its shading reads no normal, specular, roughness or occlusion map (lite shading): then those
        /// are neither loaded nor counted as in use. One that is a surface's picture as well is loaded as that.
        /// </summary>
        public bool AreSurfaceMapsUnread
        {
            get => _areSurfaceMapsUnread;
            set => _areSurfaceMapsUnread = value;
        }

        private volatile bool _areSurfaceMapsUnread;

        /// <summary>
        /// Lite mode (not official behaviour): holds a texture's first load back until the renderer's active set
        /// lists it, that is until a mesh that uses it has been built and uploaded. Every object update used to
        /// queue all six texture slots of every face at once, drawn or not: in a lite session (draw distance 64 m)
        /// 3,281 textures were decoded while the active set held 427 (582 uploads in all); the rest belonged to objects beyond
        /// the draw distance, culled by size, or worn by avatars that are not drawn. Returns true when the caller
        /// should skip the load; <see cref="SetActiveTextureIds"/> queues it as a reload request on first reference.
        /// False when the texture is already held or already referenced.
        /// </summary>
        public bool DeferTextureUntilReferenced(Guid textureId)
        {
            lock (_gate)
            {
                if (_textures.ContainsKey(textureId) == true || _activeTextureIds?.Contains(textureId) == true)
                {
                    return false;
                }

                if (_deferredTextureIds.Add(textureId) == true)
                {
                    _texturesDeferred++;
                }

                return true;
            }
        }

        /// <summary>
        /// Queues every deferred texture for loading (lite mode was switched off, or the deferral was). Returns the
        /// number queued.
        /// </summary>
        public int ReleaseDeferredTextures()
        {
            lock (_gate)
            {
                var queued = 0;
                foreach (var textureId in _deferredTextureIds)
                {
                    if (_textures.ContainsKey(textureId) == false && _textureReloadRequests.Add(textureId) == true)
                    {
                        queued++;
                    }
                }

                _deferredTextureIds.Clear();
                return queued;
            }
        }
        private const int MaximumInactiveEvictedTextures = 65_536;
        private long _inactiveEvictedReactivated;

        /// <summary>Inactive-evicted textures queued for reload when an active mesh referenced them again.</summary>
        public long InactiveEvictedTexturesReactivated => Interlocked.Read(ref _inactiveEvictedReactivated);

        /// <summary>
        /// True when the texture was evicted while inactive and is still not referenced by an active mesh, so an
        /// object update should not load it (<see cref="SetActiveTextureIds"/> reloads it once it is drawn).
        /// </summary>
        public bool IsInactiveEvictedTexture(Guid textureId)
        {
            lock (_gate)
            {
                return _inactiveEvictedTextures.Contains(textureId) && _activeTextureIds?.Contains(textureId) != true;
            }
        }

        private void NoteInactiveEvictionLocked(Guid textureId)
        {
            if (_inactiveEvictedTextures.Count >= MaximumInactiveEvictedTextures)
            {
                _inactiveEvictedTextures.Clear();
            }

            _inactiveEvictedTextures.Add(textureId);
        }
        private long _texturePayloadsReleased;
        private long _texturePayloadBytesReleased;
        private long _textureReloadsRequested;

        /// <summary>Raised (outside the scene lock) after a texture's compressed payload was dropped.</summary>
        public event Action<Guid>? TexturePayloadReleased;

        public long TexturePayloadsReleased => Interlocked.Read(ref _texturePayloadsReleased);

        public long TexturePayloadBytesReleased => Interlocked.Read(ref _texturePayloadBytesReleased);

        public long TextureReloadsRequested => Interlocked.Read(ref _textureReloadsRequested);

        /// <summary>
        /// Marks a texture id as one the texture service can load again by id (a world texture, not an
        /// avatar bake, generated bump map or composite). Only these lose their payload after upload.
        /// </summary>
        public void MarkTextureReloadable(Guid textureId)
        {
            lock (_gate)
            {
                if (_reloadableTextureIds.Count > 262144)
                {
                    _reloadableTextureIds.Clear();
                }

                _reloadableTextureIds.Add(textureId);
            }
        }

        /// <summary>
        /// Drops the compressed payload of a texture the renderer has just uploaded. On an integrated GPU
        /// the GPU copy is system memory too, so keeping both doubled the texture footprint (926 MB next to
        /// 857 MB in Lusk). The record, its dimensions and its pick mask stay.
        /// </summary>
        public bool ReleaseTexturePayload(Guid textureId)
        {
            long bytes;
            lock (_gate)
            {
                if (ReleaseUploadedTexturePayloads == false
                    || _reloadableTextureIds.Contains(textureId) == false
                    || _textures.TryGetValue(textureId, out var texture) == false
                    || texture.Compressed is not { IsReleased: false } compressed
                    || texture.Rgba.Length != 0
                    || IsTerrainPbrTextureLocked(textureId))
                {
                    return false;
                }

                bytes = compressed.ReleaseLevels();
                _textureBytes -= bytes;
                _textureReloadRequests.Remove(textureId);
            }

            Interlocked.Increment(ref _texturePayloadsReleased);
            Interlocked.Add(ref _texturePayloadBytesReleased, bytes);
            TexturePayloadReleased?.Invoke(textureId);
            return true;
        }

        /// <summary>
        /// The renderer needs a released payload again (GPU eviction, a lower GPU dimension limit, a new GL
        /// context). The view model drains these and loads the texture through the service.
        /// </summary>
        public void RequestTextureReload(Guid textureId)
        {
            lock (_gate)
            {
                if (_reloadableTextureIds.Contains(textureId) == true && _textureReloadRequests.Add(textureId) == true)
                {
                    Interlocked.Increment(ref _textureReloadsRequested);
                }
            }
        }

        public bool HasTextureReloadRequests
        {
            get
            {
                lock (_gate)
                {
                    return _textureReloadRequests.Count > 0;
                }
            }
        }

        /// <summary>Moves the pending reload requests into <paramref name="destination"/>.</summary>
        public void DrainTextureReloadRequests(List<Guid> destination)
        {
            lock (_gate)
            {
                destination.AddRange(_textureReloadRequests);
                _textureReloadRequests.Clear();
            }
        }

        /// <summary>
        /// True when the scene holds this texture with its payload released, which means the renderer has
        /// uploaded it: asking the texture service for it again would only reload what is on the GPU.
        /// </summary>
        public bool IsTextureUploaded(Guid textureId)
        {
            lock (_gate)
            {
                return _textures.TryGetValue(textureId, out var texture) == true
                    && texture.Compressed is { IsReleased: true };
            }
        }

        /// <summary>Promotes a resident texture to retained (a prioritized request for a texture already uploaded).</summary>
        public void RetainTexture(Guid textureId)
        {
            lock (_gate)
            {
                if (_textures.TryGetValue(textureId, out var texture) == true && texture.Retain == false)
                {
                    _textures[textureId] = texture with { Retain = true };
                }
            }
        }

        public bool ReleaseTexturePixels(Guid textureId)
        {
            lock (_gate)
            {
                if (_textures.TryGetValue(textureId, out var texture) == false
                    || texture.Compressed is null
                    || texture.Rgba.Length == 0
                    || IsTerrainPbrTextureLocked(textureId))
                {
                    return false;
                }

                _textureBytes -= texture.RetainedByteCount;
                var released = texture with
                {
                    Rgba = [],
                    MipLevels = null,
                };
                _textures[textureId] = released;
                _textureBytes += released.RetainedByteCount;
                _snapshotContentVersion++;
                Interlocked.Increment(ref _releasedTexturePixels);
                return true;
            }
        }

        /// <summary>
        /// Drops the pixels of every texture that can be loaded again, for a 3D view that has been out of sight for long and
        /// has no graphics context left. Records with a compressed chain stay, so the renderer asks for each one it draws
        /// (<see cref="RequestTextureReload"/>); the others go, and the missing-texture pass finds them. Only while nothing
        /// uploads. Returns how many, and their bytes.
        /// </summary>
        public (int Count, long Bytes) ReleaseUnseenTextures()
        {
            var ids = new List<Guid>();
            long bytes = 0;
            lock (_gate)
            {
                foreach (var (textureId, texture) in _textures)
                {
                    if (texture.RetainedByteCount > 0
                        && texture.Compressed is not { IsReleased: true }
                        && _reloadableTextureIds.Contains(textureId)
                        && IsTerrainPbrTextureLocked(textureId) == false)
                    {
                        ids.Add(textureId);
                    }
                }

                foreach (var textureId in ids)
                {
                    var texture = _textures[textureId];
                    var held = texture.RetainedByteCount;
                    if (texture.Compressed is { } compressed)
                    {
                        // Decided while the pixels are there
                        _ = texture.IsAlphaMask;
                        compressed.ReleaseLevels();
                        var released = texture with { Rgba = [], MipLevels = null };
                        _textures[textureId] = released;
                        held -= released.RetainedByteCount;
                    }
                    else
                    {
                        RemoveTextureLocked(textureId);
                        _textures.Remove(textureId);
                    }

                    _textureBytes -= held;
                    bytes += held;
                    _textureReloadRequests.Remove(textureId);
                    _textureInactiveSince.Remove(textureId);
                }

                if (ids.Count > 0)
                {
                    _textureRevision++;
                    _textureRevisionChanges++;
                    _snapshotContentVersion++;
                    // The old map holds the pixels
                    _snapshotTexturesCache = null;
                }
            }

            foreach (var textureId in ids)
            {
                TexturePayloadReleased?.Invoke(textureId);
            }

            return (ids.Count, bytes);
        }

        /// <summary>
        /// True when the scene keeps this texture's RGBA after apply (terrain PBR textures feed the CPU atlas), so
        /// its load must not be upload-only.
        /// </summary>
        public bool NeedsTexturePixels(Guid textureId)
        {
            lock (_gate)
            {
                return IsTerrainPbrTextureLocked(textureId);
            }
        }

        private bool IsTerrainPbrTextureLocked(Guid textureId)
        {
            foreach (var material in _terrainMaterial.PbrMaterials)
            {
                if (material is not null
                    && (material.TextureId == textureId
                        || material.NormalTextureId == textureId
                        || material.PbrMetallicRoughnessTextureId == textureId
                        || material.PbrEmissiveTextureId == textureId
                        || material.OcclusionTextureId == textureId))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>True while the scene contains prims whose geometry depends on the flexible-path simulation.</summary>
        public bool HasFlexibleObjects
        {
            get
            {
                lock (_gate)
                {
                    return _flexibleObjectCount > 0;
                }
            }
        }

        /// <summary>
        /// True while a worn linkset animates outside the avatar skeleton (flexible or glTF-animated).
        /// Those objects render from the dynamic prim mesh, so the viewport must keep it alive even
        /// when the region has no loose flexible or moving prims.
        /// </summary>
        public bool HasAnimatedWornObjects
        {
            get
            {
                lock (_gate)
                {
                    return _animatedWornObjectCount > 0;
                }
            }
        }

        /// <summary>
        /// How often an avatar went from the loading cloud to its body or back. Its own revision stays the same then, because its
        /// geometry did not change, so whoever draws it has to look here as well.
        /// </summary>
        public long AvatarCloudChanges => Interlocked.Read(ref _avatarCloudChanges);

        /// <summary>The number of avatar objects in the scene, including the self avatar.</summary>
        public int AvatarCount
        {
            get
            {
                lock (_gate)
                {
                    return _avatarCount;
                }
            }
        }

        /// <summary>True while any prim moves or keeps changing its look, and so renders from the dynamic mesh.</summary>
        public bool HasObjectsApart
        {
            get
            {
                lock (_gate)
                {
                    return _movingObjectIds.Count > 0 || _restyledObjectIds.Count > 0;
                }
            }
        }

        /// <summary>Diagnostics: objects a script keeps changing the look of, and updates of objects apart that spared a static build.</summary>
        public (int Restyled, long Updates) ApartObjects
        {
            get
            {
                lock (_gate)
                {
                    return (_restyledObjectIds.Count, _apartUpdates);
                }
            }
        }

        /// <summary>
        /// The lights of the objects drawn apart as they are now. The static build leaves them out: it would keep a lamp's
        /// light where the lamp was, and a script that makes one flicker does not cause a build.
        /// </summary>
        public void CaptureApartLights(List<WorldPointLight> points, List<WorldSpotLight> spots, IReadOnlySet<Guid>? hiddenObjects)
        {
            lock (_gate)
            {
                foreach (var id in _movingObjectIds)
                {
                    Add(id);
                }

                foreach (var id in _restyledObjectIds)
                {
                    if (_movingObjectIds.Contains(id) == false)
                    {
                        Add(id);
                    }
                }
            }

            void Add(Guid id)
            {
                if (_objects.TryGetValue(id, out var worldObject)
                    && worldObject.Light is not null
                    && hiddenObjects?.Contains(id) != true
                    && TryResolveWorldTransformLocked(worldObject, null, out var transform))
                {
                    WorldMeshBuilder.AddLight(worldObject, Matrix4x4.CreateScale(worldObject.Scale) * transform, points, spots);
                }
            }
        }

        /// <summary>True while any prim has received a transform-only update and renders from the dynamic mesh.</summary>
        public bool HasMovingObjects
        {
            get
            {
                lock (_gate)
                {
                    return _movingObjectIds.Count > 0;
                }
            }
        }

        private IReadOnlySet<Guid>? _cardAvatars;

        /// <summary>
        /// Lite mode: the avatars the renderer currently draws as impostor cards, or null when lite mode is off.
        /// Published by the viewport as a new set whenever the membership changes (never mutated afterwards) and
        /// read by the animation tick, which poses those avatars at the card re-bake cadence instead of every tick.
        /// </summary>
        public IReadOnlySet<Guid>? CardAvatars
        {
            get => Volatile.Read(ref _cardAvatars);
            set => Volatile.Write(ref _cardAvatars, value);
        }

        private IReadOnlySet<Guid>? _dressedAvatars;

        /// <summary>
        /// In a crowd: the own avatar and the nearest ones, whose worn things are loaded; null when that is everyone.
        /// Replaced as a whole when it changes. The others are drawn as stand-in figures.
        /// </summary>
        public IReadOnlySet<Guid>? DressedAvatars
        {
            get => Volatile.Read(ref _dressedAvatars);
            set => Volatile.Write(ref _dressedAvatars, value);
        }

        /// <summary>
        /// One-lock snapshot of the dynamic-scene flags the renderer reads several times per frame;
        /// taking them separately contends on the scene gate inside measured render stages.
        /// </summary>
        public (bool HasMovingObjects, bool HasObjectsApart, bool HasFlexibleObjects, bool HasAnimatedWornObjects) CaptureDynamicFlags()
        {
            lock (_gate)
            {
                return (_movingObjectIds.Count > 0, _movingObjectIds.Count > 0 || _restyledObjectIds.Count > 0, _flexibleObjectCount > 0, _animatedWornObjectCount > 0);
            }
        }

        public bool TryGetObject(Guid id, out WorldSceneObject? worldObject)
        {
            lock (_gate)
            {
                return _objects.TryGetValue(id, out worldObject);
            }
        }

        /// <summary>
        /// Current world render transform for an object, resolved from the live scene. Moving prims draw with this
        /// matrix each frame instead of a transform baked into the dynamic mesh.
        /// </summary>
        public bool TryGetRenderTransform(Guid objectId, out Matrix4x4 transform)
        {
            lock (_gate)
            {
                if (_objects.TryGetValue(objectId, out var worldObject) == false)
                {
                    transform = Matrix4x4.Identity;
                    return false;
                }

                transform = Matrix4x4.CreateScale(worldObject.Scale)
                    * ResolveRigidRenderTransformLocked(worldObject);
                return true;
            }
        }

        private Matrix4x4 ResolveRigidRenderTransformLocked(WorldSceneObject worldObject)
        {
            if (_rigidRenderTransformCacheObjectsVersion != _objectsVersion
                || _rigidRenderTransformCacheTransformVersion != _objectTransformVersion)
            {
                _rigidRenderTransformCache.Clear();
                _rigidRenderTransformCacheObjectsVersion = _objectsVersion;
                _rigidRenderTransformCacheTransformVersion = _objectTransformVersion;
            }

            if (_rigidRenderTransformCache.TryGetValue(worldObject.Id, out var cached) == true)
            {
                return cached;
            }

            var local = Matrix4x4.CreateFromQuaternion(worldObject.Rotation)
                * Matrix4x4.CreateTranslation(worldObject.Position);
            var parentLocalId = worldObject.ParentLocalId;
            for (var depth = 0; parentLocalId != 0 && depth < 64; depth++)
            {
                if (_objectIdsByLocalId.TryGetValue(parentLocalId, out var parentId) == false
                    || _objects.TryGetValue(parentId, out var parent) == false)
                {
                    break;
                }

                local *= Matrix4x4.CreateFromQuaternion(parent.Rotation)
                    * Matrix4x4.CreateTranslation(parent.Position);
                parentLocalId = parent.ParentLocalId;
            }

            _rigidRenderTransformCache[worldObject.Id] = local;
            return local;
        }

        // LLViewerObject motion interpolation constants (llviewerobject.cpp:129-143).
        // LLViewerObject::applyAngularVelocity: omega.magVecSquared() > 0.00001f.
        internal const float SpinThresholdSquared = 0.00001f;

        /// <summary>
        /// Per-object llTargetOmega state (LLViewerObject::mPreviousRotation / mAngularVelocityRot):
        /// the last simulator rotation and the spin accumulated on top of it since then.
        /// </summary>
        private readonly record struct SpinState(Quaternion ServerRotation, Quaternion Accumulated);

        private readonly Dictionary<Guid, SpinState> _spinStates = [];

        /// <summary>
        /// Ports the rotation branch of LLViewerObject::processUpdateMessage (llviewerobject.cpp
        /// ~2350): a non-physical object whose update repeats the previous simulator rotation keeps the
        /// client-side llTargetOmega spin (new_rot * mAngularVelocityRot); a new simulator rotation, or
        /// an omega change on a physical object, resets it. A re-add of the presented pose (the
        /// incoming rotation equals the stored, already-spun one) leaves the state untouched.
        /// Caller holds the lock.
        /// </summary>
        private WorldSceneObject ApplyAccumulatedSpinLocked(WorldSceneObject? existing, WorldSceneObject incoming)
        {
            if (existing is null
                || _spinStates.TryGetValue(incoming.Id, out var spin) == false
                || incoming.Rotation == existing.Rotation)
            {
                return incoming;
            }

            if (incoming.Rotation != spin.ServerRotation)
            {
                // A new simulator rotation: resetRot().
                _spinStates.Remove(incoming.Id);
                return incoming;
            }

            if (incoming.AngularVelocity != existing.AngularVelocity
                && (incoming.Flags & LibFopSLop.Client.ObjectFlags.Physics) != 0)
            {
                _spinStates.Remove(incoming.Id);
                return incoming;
            }

            // LL new_rot * mAngularVelocityRot applies new_rot first; Multiply(a, b) applies b first.
            return incoming with
            {
                Rotation = Quaternion.Normalize(Quaternion.Multiply(spin.Accumulated, incoming.Rotation)),
            };
        }

        private const float MotionPhysicsTimestep = 1f / 45f;
        private const double MotionPhaseOutSeconds = 2.0;
        private const double MotionStopSeconds = 3.0;

        /// <summary>
        /// Viewer-side dead reckoning for moving prims, porting LLViewerObject::idleUpdate ->
        /// applyAngularVelocity + interpolateLinearMotion: terse updates carry velocity, acceleration and
        /// angular velocity, and the renderer predicts each root's transform every frame until the next
        /// update. Prediction tapers between 2 s and 3 s without an update, matching the official
        /// phase-out. Selected roots are skipped like the official <c>!isSelected()</c> gate. Scene
        /// revisions are deliberately untouched: moving roots are already on the dynamic mesh, whose
        /// model transforms are resolved per draw.
        /// </summary>
        public int AdvanceMovingObjectMotion(
            float deltaSeconds,
            Func<Guid, bool>? isSelected = null,
            long? nowTimestamp = null,
            bool holdSpin = false)
        {
            if (float.IsFinite(deltaSeconds) == false || deltaSeconds <= 0f)
            {
                return 0;
            }

            var stepSeconds = Math.Clamp(deltaSeconds, 0f, 0.1f);
            if (stepSeconds <= 0f)
            {
                return 0;
            }

            var now = nowTimestamp ?? Stopwatch.GetTimestamp();
            var advanced = 0;
            var avatarMotion = false;
            var worldSpaceDynamicMotion = false;
            lock (_gate)
            {
                if (_movingObjectIds.Count == 0)
                {
                    return 0;
                }

                foreach (var movingId in _movingObjectIds)
                {
                    if (_objects.TryGetValue(movingId, out var worldObject) == false
                        || worldObject.IsMoving == false
                        || worldObject.Shape == WorldPrimitiveShape.Avatar
                        || (isSelected is not null && isSelected(movingId)))
                    {
                        continue;
                    }

                    // Linked children store linkset-local positions, so their linear motion is
                    // composed through the root and must not be integrated here. Angular velocity is
                    // a local rotation and is safe for children and attachments (the official applies
                    // it before its attachment early-out).
                    var linearRoot = worldObject.ParentLocalId == 0 && worldObject.AttachmentPoint == 0;
                    var velocity = worldObject.Velocity;
                    var acceleration = worldObject.Acceleration;
                    var angularVelocity = worldObject.AngularVelocity;
                    // applyAngularVelocity spins only above 0.00001 squared magnitude, so the
                    // quantisation noise of a zero omega (about 1e-3 rad/s per axis) stays still.
                    var spins = holdSpin == false && angularVelocity.LengthSquared() > SpinThresholdSquared;
                    if (linearRoot == false && spins == false)
                    {
                        continue;
                    }

                    if (velocity.LengthSquared() < 0.00000001f
                        && acceleration.LengthSquared() < 0.00000001f
                        && spins == false)
                    {
                        continue;
                    }

                    // Linear prediction needs a recent update and is phased out; angular velocity
                    // (llTargetOmega) keeps spinning without further simulator packets, exactly like
                    // LLViewerObject::applyAngularVelocity running before interpolateLinearMotion.
                    var linearStep = 0f;
                    if (linearRoot && worldObject.MotionTimestamp != 0)
                    {
                        var sinceUpdate = Stopwatch.GetElapsedTime(worldObject.MotionTimestamp, now).TotalSeconds;
                        if (sinceUpdate <= MotionStopSeconds)
                        {
                            var phase = sinceUpdate > MotionPhaseOutSeconds
                                ? (float)Math.Clamp(
                                    (MotionStopSeconds - sinceUpdate) / (MotionStopSeconds - MotionPhaseOutSeconds),
                                    0.0,
                                    1.0)
                                : 1f;
                            linearStep = stepSeconds * phase;
                        }
                    }

                    if (linearStep <= 0f && spins == false)
                    {
                        continue;
                    }

                    var position = worldObject.Position;
                    var nextVelocity = velocity;
                    if (linearStep > 0f)
                    {
                        position += (velocity + (0.5f * (linearStep - MotionPhysicsTimestep) * acceleration)) * linearStep;
                        nextVelocity = velocity + (acceleration * linearStep);
                    }

                    var rotation = worldObject.Rotation;
                    if (spins)
                    {
                        var omega = angularVelocity.Length();
                        var delta = Quaternion.CreateFromAxisAngle(angularVelocity / omega, omega * stepSeconds);
                        // LLViewerObject does new_rot * dQ; System.Numerics Multiply(a, b) applies b
                        // first, so Multiply(delta, rotation) spins the existing pose by the delta.
                        rotation = Quaternion.Normalize(Quaternion.Multiply(delta, rotation));

                        // mAngularVelocityRot *= dQ: remember the spin so an update that repeats the
                        // simulator rotation re-applies it instead of snapping back (S10).
                        if (_spinStates.TryGetValue(movingId, out var spinState) == false)
                        {
                            spinState = new SpinState(worldObject.Rotation, Quaternion.Identity);
                        }

                        _spinStates[movingId] = spinState with
                        {
                            Accumulated = Quaternion.Normalize(Quaternion.Multiply(delta, spinState.Accumulated)),
                        };
                    }

                    // The walk is over the moving-id set, which this write does not touch.
                    _objects[movingId] = worldObject with
                    {
                        Position = position,
                        Rotation = rotation,
                        Velocity = nextVelocity,
                    };
                    _objectsVersion++;
                    advanced++;
                    if (worldSpaceDynamicMotion == false
                        && (IsWorldSpaceDynamic(worldObject) == true
                            || SubtreeHasWorldSpaceDynamicLocked(worldObject.LocalId, 0) == true))
                    {
                        worldSpaceDynamicMotion = true;
                    }

                    if (avatarMotion == false
                        && (IsAvatarOrAttachmentLocked(worldObject) == true
                            || (linearStep > 0f && CarriesSeatedAvatarLocked(worldObject.LocalId, 0) == true)))
                    {
                        avatarMotion = true;
                    }
                }

                if (advanced > 0)
                {
                    _motionRevision++;
                    // Child transforms follow a moving parent even when the child instance is unchanged.
                    _objectTransformVersion++;
                    _motionTransformBumps++;
                    if (avatarMotion == true)
                    {
                        _avatarMotionBumps++;
                    }

                    if (worldSpaceDynamicMotion == true)
                    {
                        _worldSpaceDynamicMotionBumps++;
                    }
                }
            }

            return advanced;
        }

        /// <summary>
        /// Rigid part (rotation/translation chain, no scale) of the current render transform. Moving-prim geometry
        /// already carries the object's scale, so the per-frame model matrix is only this rigid part.
        /// </summary>
        public bool TryGetRigidRenderTransform(Guid objectId, out Matrix4x4 transform)
        {
            lock (_gate)
            {
                if (_objects.TryGetValue(objectId, out var worldObject) == false)
                {
                    transform = Matrix4x4.Identity;
                    return false;
                }

                transform = ResolveRigidRenderTransformLocked(worldObject);
                return true;
            }
        }

        /// <summary>
        /// True when the object belongs to a linkset worn on a HUD point (31–38), walked up the parent index under the
        /// lock (<see cref="WorldAttachmentHierarchy.IsHudAttachment"/> without a captured local-id map). False when
        /// the object or an ancestor has not arrived yet.
        /// </summary>
        public bool IsHudObject(Guid objectId)
        {
            lock (_gate)
            {
                if (_objects.TryGetValue(objectId, out var current) == false)
                {
                    return false;
                }

                for (var depth = 0; depth < 64; depth++)
                {
                    if (current.AttachmentPoint != 0)
                    {
                        return current.AttachmentPoint is >= 31 and <= 38;
                    }

                    if (current.ParentLocalId == 0
                        || _objectIdsByLocalId.TryGetValue(current.ParentLocalId, out var parentId) == false
                        || _objects.TryGetValue(parentId, out current) == false)
                    {
                        return false;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// True when the object itself or one of its linkset ancestors is <paramref name="avatarId"/>.
        /// Asset priority checks run for every streamed object update, so this walks the parent chain
        /// under the scene lock instead of capturing the scene and building a local-id dictionary.
        /// </summary>
        public bool HasAvatarAncestor(Guid objectId, Guid avatarId)
        {
            if (objectId == Guid.Empty || avatarId == Guid.Empty)
            {
                return false;
            }

            lock (_gate)
            {
                if (_objects.TryGetValue(objectId, out var current) == false)
                {
                    return false;
                }

                for (var depth = 0; depth < 64; depth++)
                {
                    if (current.Id == avatarId)
                    {
                        return true;
                    }

                    if (current.ParentLocalId == 0
                        || _objectIdsByLocalId.TryGetValue(current.ParentLocalId, out var parentId) == false
                        || _objects.TryGetValue(parentId, out current) == false)
                    {
                        return false;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// The union of the selected objects' linkset families, with the same result as
        /// <see cref="WorldSelectionGeometry.CollectFamilies"/> over a full capture, but walked through the scene's
        /// parent/child local-id indexes under the lock. A click used to capture and re-index every object
        /// (~15k in a busy region) just to find one linkset.
        /// </summary>
        public Guid[] CollectSelectionFamilies(IEnumerable<Guid> selectedIds)
        {
            ArgumentNullException.ThrowIfNull(selectedIds);
            var family = new SortedSet<Guid>();
            foreach (var id in selectedIds)
            {
                if (id != Guid.Empty)
                {
                    family.Add(id);
                }
            }

            if (family.Count == 0)
            {
                return [];
            }

            var selected = family.ToArray();
            lock (_gate)
            {
                var pending = new Queue<uint>();
                var seen = new HashSet<uint>();
                foreach (var selectedId in selected)
                {
                    if (_objects.TryGetValue(selectedId, out var selectedObject) == false
                        || selectedObject.Shape == WorldPrimitiveShape.Avatar)
                    {
                        continue;
                    }

                    var regionHandle = selectedObject.RegionHandle;
                    var root = selectedObject;
                    var visited = new HashSet<uint> { root.LocalId };
                    for (var depth = 0; depth < 64; depth++)
                    {
                        if (root.ParentLocalId == 0
                            || visited.Add(root.ParentLocalId) == false
                            || TryGetObjectInRegionLocked(regionHandle, root.ParentLocalId, out var parent) == false
                            || parent.Shape == WorldPrimitiveShape.Avatar)
                        {
                            break;
                        }

                        root = parent;
                    }

                    family.Add(root.Id);
                    pending.Clear();
                    seen.Clear();
                    pending.Enqueue(root.LocalId);
                    seen.Add(root.LocalId);
                    while (pending.Count > 0)
                    {
                        if (_childIdsByParentLocalId.TryGetValue(pending.Dequeue(), out var childIds) == false)
                        {
                            continue;
                        }

                        foreach (var childId in childIds)
                        {
                            if (_objects.TryGetValue(childId, out var child) == false || child.RegionHandle != regionHandle)
                            {
                                continue;
                            }

                            family.Add(child.Id);
                            if (child.LocalId != 0 && seen.Add(child.LocalId) == true)
                            {
                                pending.Enqueue(child.LocalId);
                            }
                        }
                    }
                }
            }

            return family.ToArray();
        }

        /// <summary>
        /// The linkset holding <paramref name="memberId"/> for Select Next/Previous Part: the root first, then its
        /// child prims in link order (LLToolsSelectNextPartFace walks getRootEdit()'s child list with the root
        /// pushed in front; sitting avatars are skipped there, so they are left out here). Empty for avatars and
        /// unknown ids.
        /// </summary>
        public Guid[] CollectLinksetInOrder(Guid memberId)
        {
            var members = CollectLinksetByLocalId(memberId);
            return members.Length > 2 && LinkSorter is { } sorter ? [members[0], .. sorter(members[0], members[1..])] : members;
        }

        /// <summary>Puts the children of a root, given by rising local id, in link order (<c>ObjectsClient.SortByLink</c>).</summary>
        public Func<Guid, IReadOnlyList<Guid>, IReadOnlyList<Guid>>? LinkSorter { get; set; }

        private Guid[] CollectLinksetByLocalId(Guid memberId)
        {
            lock (_gate)
            {
                if (_objects.TryGetValue(memberId, out var member) == false || member.Shape == WorldPrimitiveShape.Avatar)
                {
                    return [];
                }

                var regionHandle = member.RegionHandle;
                var root = member;
                var visited = new HashSet<uint> { root.LocalId };
                for (var depth = 0; depth < 64; depth++)
                {
                    if (root.ParentLocalId == 0
                        || visited.Add(root.ParentLocalId) == false
                        || TryGetObjectInRegionLocked(regionHandle, root.ParentLocalId, out var parent) == false
                        || parent.Shape == WorldPrimitiveShape.Avatar)
                    {
                        break;
                    }

                    root = parent;
                }

                if (root.LocalId == 0 || _childIdsByParentLocalId.TryGetValue(root.LocalId, out var childIds) == false)
                {
                    return [root.Id];
                }

                var children = new List<WorldSceneObject>(childIds.Count);
                foreach (var childId in childIds)
                {
                    if (_objects.TryGetValue(childId, out var child)
                        && child.RegionHandle == regionHandle
                        && child.Shape != WorldPrimitiveShape.Avatar)
                    {
                        children.Add(child);
                    }
                }

                children.Sort(static (left, right) => left.SimulatorLocalId.CompareTo(right.SimulatorLocalId));
                var ordered = new Guid[children.Count + 1];
                ordered[0] = root.Id;
                for (var index = 0; index < children.Count; index++)
                {
                    ordered[index + 1] = children[index].Id;
                }

                return ordered;
            }
        }

        /// <summary>
        /// The object with this local id in this region. The local-id index holds one object per id, so a
        /// neighbouring region's prim with the same id falls back to a scan (rare).
        /// </summary>
        private bool TryGetObjectInRegionLocked(ulong regionHandle, uint localId, out WorldSceneObject worldObject)
        {
            if (_objectIdsByLocalId.TryGetValue(localId, out var id)
                && _objects.TryGetValue(id, out worldObject!)
                && worldObject.RegionHandle == regionHandle)
            {
                return true;
            }

            foreach (var candidate in _objects.Values)
            {
                if (candidate.LocalId == localId && candidate.RegionHandle == regionHandle)
                {
                    worldObject = candidate;
                    return true;
                }
            }

            worldObject = null!;
            return false;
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
                    var materials = ComposeMeshMaterials(geometry.Materials, worldObject.FaceMaterials);
                    if (ReferenceEquals(materials, existing.FaceMaterials) == false
                        && existing.FaceMaterials.Count == materials.Count
                        && existing.FaceMaterials.SequenceEqual(materials))
                    {
                        // The composed value did not change; keep the stored array so an identical
                        // update stays a no-op instead of registering a material-list change.
                        materials = existing.FaceMaterials;
                    }

                    worldObject = worldObject with
                    {
                        Geometry = geometry,
                        GeometryLod = existing.GeometryLod,
                        FaceMaterials = materials,
                    };
                }

                if (existing is not null
                    && ReferenceEquals(existing.FaceMaterials, worldObject.FaceMaterials) == false
                    && existing.FaceMaterials.SequenceEqual(worldObject.FaceMaterials))
                {
                    // Decoded again with the same result. The stored list stays: with another instance an unchanged object
                    // counts as changed below, and its cell's next build tessellates it again.
                    worldObject = worldObject with { FaceMaterials = existing.FaceMaterials };
                }

                worldObject = ApplyAccumulatedSpinLocked(existing, worldObject);
                if (existing is { VolatileAttachment: true } && worldObject.VolatileAttachment == false)
                {
                    // Object updates are built from the wire without scene state; keep the prim on the dynamic mesh.
                    worldObject = worldObject with { VolatileAttachment = true };
                }

                if (existing is { IsRestyled: true } && worldObject.IsRestyled == false)
                {
                    worldObject = worldObject with { IsRestyled = true, MovingSinceRevision = existing.MovingSinceRevision };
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

                // Prims that receive a transform-only update join the dynamic mesh. Their later motion is then
                // baked by the small dynamic rebuild instead of invalidating the whole static region mesh.
                // MotionTimestamp records when the transform last changed, so a prim that has been still for
                // a while can be baked back into a merged world-space batch instead of holding a per-object
                // draw call forever (many scripted regions move a prim once and leave IsMoving latched).
                if (existing?.IsMoving == true)
                {
                    var transformChanged = existing.Position != worldObject.Position
                        || existing.Rotation != worldObject.Rotation
                        || existing.Scale != worldObject.Scale;
                    worldObject = worldObject with
                    {
                        IsMoving = true,
                        MovingSinceRevision = existing.MovingSinceRevision,
                        MotionTimestamp = transformChanged ? Stopwatch.GetTimestamp() : existing.MotionTimestamp,
                    };
                }
                else if (existing is null && IsParentChainMovingLocked(worldObject))
                {
                    // A prim rezzed under an already-moving linkset must move with it.
                    worldObject = worldObject with
                    {
                        IsMoving = true,
                        MovingSinceRevision = _revision + 1,
                        MotionTimestamp = Stopwatch.GetTimestamp(),
                    };
                }

                var movingOnlyUpdate = existing is not null
                    && IsAvatarOrAttachmentLocked(existing) == false
                    && IsMotionOnlyUpdate(existing, worldObject);
                var becameMoving = false;
                if (movingOnlyUpdate == true && existing!.IsMoving == false)
                {
                    worldObject = worldObject with
                    {
                        IsMoving = true,
                        // One whose look keeps changing left the static mesh long ago.
                        MovingSinceRevision = existing.IsRestyled ? existing.MovingSinceRevision : _revision + 1,
                        MotionTimestamp = Stopwatch.GetTimestamp(),
                    };
                    becameMoving = true;
                    MarkDescendantsMovingLocked(worldObject, _revision + 1);
                }

                // Worn attachments and avatars are rebuilt into the avatar overlay, not the static
                // region mesh. Their updates must not advance the static revision or every animation
                // tick would rebuild the entire region mesh for geometry that it does not contain.
                // Motion alone does not rebuild the overlay either: the renderer places avatars and
                // their attachments from the per-tick skin frame and the per-frame presented roots.
                var avatarOnlyUpdate = existing is not null && IsAvatarOverlayUpdate(existing, worldObject);
                if (existing is not null && avatarOnlyUpdate == false && movingOnlyUpdate == false)
                {
                    TryMarkRestyledLocked(existing, ref worldObject);
                }

                if (worldObject.IsRestyled)
                {
                    _restyledObjectIds.Add(worldObject.Id);
                }

                UpdateFlexibleObjectCountLocked(existing, worldObject);
                UpdateAvatarCountLocked(existing, worldObject);
                // Set down elsewhere along with some other change; a change of place alone has made it a moving prim above
                var placedElsewhere = existing is not null
                    && worldObject.IsMoving != true
                    && (existing.Position != worldObject.Position
                        || existing.Rotation != worldObject.Rotation
                        || existing.Scale != worldObject.Scale);
                if (placedElsewhere && avatarOnlyUpdate == false)
                {
                    // The cells its children stand in now, which nobody can tell once the object has been replaced
                    MarkChildStaticCellsLocked(existing!.LocalId, resolveCurrent: true, markFallback: false);
                }

                TrackParentLocked(existing, worldObject);
                _objects[worldObject.Id] = worldObject;
                // Every way of arriving moving (latched from the existing object, rezzed under a moving linkset,
                // already moving when new, or a motion-only update) joins the set AdvanceMovingObjectMotion walks.
                if (worldObject.IsMoving == true)
                {
                    _movingObjectIds.Add(worldObject.Id);
                }
                else if (existing?.IsMoving == true)
                {
                    _movingObjectIds.Remove(worldObject.Id);
                }
                _objectsVersion++;
                _objectIdsByLocalId[worldObject.LocalId] = worldObject.Id;
                if (avatarOnlyUpdate)
                {
                    var placementChanged = existing!.Position != worldObject.Position
                        || existing.Rotation != worldObject.Rotation
                        || existing.Scale != worldObject.Scale
                        || existing.LocalId != worldObject.LocalId
                        || existing.ParentLocalId != worldObject.ParentLocalId;
                    if (IsMotionOnlyUpdate(existing, worldObject) == false)
                    {
                        if (AvatarOverlayGeometryChange(existing, worldObject) is { } changedField)
                        {
                            if (IsDynamicWornLocked(existing) == true && IsDynamicWornLocked(worldObject) == true)
                            {
                                // Drawn by the dynamic prim mesh, which rebuilds on the scene revision; the owner's
                                // overlay fragment does not contain it.
                                _dynamicWornUpdates++;
                                _revision++;
                                _revisionFromObjects++;
                            }
                            else
                            {
                                CollectionsMarshal.GetValueRefOrAddDefault(_avatarGeometryUpdateFields, changedField, out _)++;
                                _lastAvatarGeometryUpdateByField[changedField] = (existing, worldObject);
                                TryMarkVolatileAttachmentLocked(ref worldObject, changedField);
                                BumpAvatarGeometryLocked(ResolveAvatarOwnerLocked(worldObject), AvatarGeometryBumpCause.Update, changedField, worldObject.Id);
                            }
                        }
                        else
                        {
                            // The cached overlay fragment's geometry/materials are unchanged. A
                            // cloud/body visibility flip still advances the global overlay version
                            // so the builder swaps cloud for body (while the per-avatar revision
                            // stays stable so the retained bind-pose fragment is reused when the
                            // cloud clears); updates to fields only read by snapshots/UI (flags,
                            // click action, hover text, owner metadata) only advance the snapshot
                            // revision and never invalidate a heavy outfit's fragment.
                            if (existing.AppearanceLoaded != worldObject.AppearanceLoaded)
                            {
                                Interlocked.Increment(ref _avatarCloudChanges);
                                _avatarGeometryVersion++;
                                _avatarVersionChanges++;
                                _avatarVersionChangesFromUpdates++;
                            }

                            _revision++;
                            _revisionFromObjects++;
                        }

                        if (placementChanged == true)
                        {
                            _objectTransformVersion++;
                        }
                    }
                    else
                    {
                        // The renderer places avatars from per-frame roots, so this update does not
                        // bump the static/avatar revisions, but snapshots still contain the new transform.
                        _objectTransformVersion++;
                    }
                }
                else if (movingOnlyUpdate == true && becameMoving == false)
                {
                    // Transform-only updates to a dynamic prim are consumed by the dynamic mesh build;
                    // they do not change the static geometry, but snapshots carry the new transform.
                    _objectTransformVersion++;
                }
                else if (existing is not null
                    && IsOutsideStaticMesh(existing, worldObject)
                    && IsLookOnlyChange(existing, worldObject, ignorePlacement: existing.IsMoving && worldObject.IsMoving))
                {
                    // The light of those drawn apart is read as it is (CaptureApartLights).
                    _apartUpdates++;
                    _revision++;
                    _revisionFromObjects++;
                    if (existing.Position != worldObject.Position || existing.Rotation != worldObject.Rotation || existing.Scale != worldObject.Scale)
                    {
                        _objectTransformVersion++;
                    }
                }
                else if (existing is not null
                    && IsAvatarOrAttachmentLocked(worldObject) == false
                    && StaticGeometryUnchanged(existing, worldObject) == true)
                {
                    // Hover text, flags, click action and similar fields are read from snapshots by
                    // the UI, hover-text, pick and click passes; the static region mesh ignores them.
                    // Updating them must not bump the static revision or invalidate a cell (a busy
                    // region's hover-text updates otherwise keep the static builder rebuilding).
                    _revision++;
                    _revisionFromObjects++;
                }
                else
                {
                    _revision++;
                    _revisionFromObjects++;
                    if (existing is null
                        || existing.Position != worldObject.Position
                        || existing.Rotation != worldObject.Rotation
                        || existing.Scale != worldObject.Scale
                        || existing.LocalId != worldObject.LocalId
                        || existing.ParentLocalId != worldObject.ParentLocalId)
                    {
                        // Child world transforms are resolved through their parent chain even when the
                        // child object instance is unchanged; version placement edits so cached child
                        // positions (texture demand) invalidate when any ancestor moves or reparents.
                        _objectTransformVersion++;
                    }

                    if (IsAvatarOrAttachmentLocked(worldObject) == false)
                    {
                        _staticRevision++;
                    }

                    if (existing is not null)
                    {
                        // Diagnostics only: keep the pair and format the difference when /status asks.
                        _lastStaticUpdate = (existing, worldObject);
                    }
                    else if (IsAvatarOrAttachmentLocked(worldObject) == true)
                    {
                        BumpAvatarGeometryLocked(ResolveAvatarOwnerLocked(worldObject), AvatarGeometryBumpCause.Update);
                    }

                    if (IsAvatarOrAttachmentLocked(worldObject) == false)
                    {
                        MarkObjectStaticCellsLocked(
                            existing?.Position,
                            worldObject,
                            parentChanged: existing is not null && existing.ParentLocalId != worldObject.ParentLocalId);
                        if (existing is null
                            || placedElsewhere
                            || existing.LocalId != worldObject.LocalId)
                        {
                            // Children can stream before their parent; they were hidden as
                            // orphans, and their now-resolved cells need a rebuild (findOrphans).
                            // With a parent set down elsewhere they come along: these are the cells they are in now.
                            MarkChildStaticCellsLocked(
                                worldObject.LocalId,
                                resolveCurrent: true,
                                markFallback: false);
                        }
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
                    _avatarVersionChangesFromUpdates,
                    _avatarVersionChangesFromRemovals,
                    _avatarVersionChangesFromGeometry,
                    _avatarVersionChangesFromMaterials,
                    _avatarVersionChangesFromBulk,
                    _staticCellEpochBumps,
                    _staticCellUnresolvedChildMarks,
                    _staticCellMarks,
                    _lastStaticUpdate is { } lastStaticUpdate
                        ? DescribeDifference(lastStaticUpdate.Existing, lastStaticUpdate.Updated)
                        : string.Empty)
                {
                    AvatarGeometryUpdateFields = new Dictionary<string, long>(_avatarGeometryUpdateFields, StringComparer.Ordinal),
                    VolatileAttachmentsMarked = _volatileAttachmentsMarked,
                    DynamicWornUpdates = _dynamicWornUpdates,
                    TopAvatarBumps = _avatarBumps
                        .OrderByDescending(pair => pair.Value.Count)
                        .Take(8)
                        .Select(pair => $"{pair.Key}: {pair.Value.Count} (update {pair.Value.Updates}, geometry {pair.Value.Geometry}, materials {pair.Value.Materials}) last {pair.Value.LastField} {pair.Value.LastObject}")
                        .ToArray(),
                    LastAvatarGeometryUpdateDetail = string.Join(
                        " | ",
                        _lastAvatarGeometryUpdateByField.Select(pair => $"{pair.Key}: {DescribeOverlayChange(pair.Key, pair.Value.Existing, pair.Value.Updated)}")),
                };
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
        /// True when the update would only change the object's transform or simulator motion, as seen
        /// against the currently stored scene object. Stream update handling uses this to skip queueing
        /// geometry and texture work for terse movement updates.
        /// </summary>
        public bool IsMotionOnlyUpdate(Guid objectId, WorldSceneObject updated)
        {
            ArgumentNullException.ThrowIfNull(updated);
            lock (_gate)
            {
                if (_objects.TryGetValue(objectId, out var existing) == false)
                {
                    return false;
                }

                if (existing.IsRestyled)
                {
                    updated = updated with { IsRestyled = true, MovingSinceRevision = existing.MovingSinceRevision };
                }

                if (existing.IsMoving == true)
                {
                    // Updates from the simulator do not carry the scene's dynamic-path bookkeeping.
                    updated = updated with
                    {
                        IsMoving = true,
                        MovingSinceRevision = existing.MovingSinceRevision,
                    };
                }

                return IsMotionOnlyUpdate(existing, updated);
            }
        }

        /// <summary>
        /// True when the update cannot change anything the static region mesh consumes: prim
        /// geometry, transform, linkset placement, materials, LOD inputs, dynamic-mesh membership
        /// or the particle/light/probe metadata collected during partitioning. Ignored fields
        /// (hover text and colour, flags, click action, appearance state, motion bookkeeping) are
        /// read from snapshots by the overlay/UI passes.
        /// </summary>
        private static bool StaticGeometryUnchanged(WorldSceneObject existing, WorldSceneObject updated)
        {
            if (existing.Position != updated.Position
                || existing.Rotation != updated.Rotation
                || existing.Scale != updated.Scale
                || existing.Color != updated.Color
                || existing.Shape != updated.Shape
                || existing.Variant != updated.Variant
                || existing.LocalId != updated.LocalId
                || existing.ParentLocalId != updated.ParentLocalId
                || existing.AttachmentPoint != updated.AttachmentPoint
                || existing.GeometryAssetId != updated.GeometryAssetId
                || existing.GeometryType != updated.GeometryType
                || existing.SculptType != updated.SculptType
                // Not GeometryLod: asking for another level keeps the shape on screen until the new one arrives, and only
                // the arrival changes the mesh. Counting the request too built the cell twice for every step.
                || ReferenceEquals(existing.Geometry, updated.Geometry) == false
                || existing.Parameters != updated.Parameters
                || existing.Particles != updated.Particles
                || existing.Light != updated.Light
                || existing.LightImage != updated.LightImage
                || existing.ReflectionProbe != updated.ReflectionProbe
                || existing.Flexible != updated.Flexible
                || existing.Avatar != updated.Avatar
                || existing.AvatarGeometry != updated.AvatarGeometry
                || existing.OwnerId != updated.OwnerId
                || existing.RegionHandle != updated.RegionHandle
                || existing.IsMoving != updated.IsMoving
                || existing.IsRestyled != updated.IsRestyled)
            {
                return false;
            }

            if (ReferenceEquals(existing.FaceMaterials, updated.FaceMaterials) == false
                && existing.FaceMaterials.SequenceEqual(updated.FaceMaterials) == false)
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// Whether two states of an object differ at most in what a script changes to make it blink, flicker or pulse:
        /// colours and textures, its light, its size and the parameters of its shape.
        /// </summary>
        private static bool IsLookOnlyChange(WorldSceneObject existing, WorldSceneObject updated, bool ignorePlacement)
        {
            return (ignorePlacement || (existing.Position == updated.Position && existing.Rotation == updated.Rotation))
                && existing.Shape == updated.Shape
                && existing.Variant == updated.Variant
                && existing.LocalId == updated.LocalId
                && existing.ParentLocalId == updated.ParentLocalId
                && existing.AttachmentPoint == updated.AttachmentPoint
                && existing.GeometryAssetId == updated.GeometryAssetId
                && existing.GeometryType == updated.GeometryType
                && existing.SculptType == updated.SculptType
                && ReferenceEquals(existing.Geometry, updated.Geometry)
                && existing.Particles == updated.Particles
                && existing.ReflectionProbe == updated.ReflectionProbe
                && existing.Flexible == updated.Flexible
                && existing.OwnerId == updated.OwnerId
                && existing.RegionHandle == updated.RegionHandle
                && existing.IsMoving == updated.IsMoving
                && existing.IsRestyled == updated.IsRestyled;
        }

        /// <summary>Whether the static mesh had nothing of the object before a change and has nothing of it after.</summary>
        private static bool IsOutsideStaticMesh(WorldSceneObject existing, WorldSceneObject updated)
        {
            return (existing.IsApart && updated.IsApart)
                // A flexible prim is not in it either, but its light is.
                || (WorldVolumeMeshBuilder.IsFlexible(existing)
                    && WorldVolumeMeshBuilder.IsFlexible(updated)
                    && existing.Light == updated.Light
                    && existing.LightImage == updated.LightImage);
        }

        // A mesh finer than this is dear to build again with each change of the dynamic mesh.
        private const int MaximumRestyledVertices = 5_000;

        // Long enough for the signs that change every ten seconds: a few of them together keep the static build as busy as one that blinks.
        private static readonly long RestyleWindowTicks = Stopwatch.Frequency * 45;

        /// <summary>
        /// Counts a change of look and, at the fourth within 45 s, marks the object <see cref="WorldSceneObject.IsRestyled"/>.
        /// In London City some ten signs and lamps had the static mesh of the whole surroundings built again every two seconds.
        /// Worn prims have a rule like it (<see cref="TryMarkVolatileAttachmentLocked"/>).
        /// </summary>
        private void TryMarkRestyledLocked(WorldSceneObject existing, ref WorldSceneObject worldObject)
        {
            if (existing.IsApart
                || worldObject.IsApart
                || worldObject.Shape is WorldPrimitiveShape.Avatar or WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass
                || WorldVolumeMeshBuilder.IsFlexible(worldObject)
                || worldObject.Geometry is { GltfAnimation: not null } or { Skin: not null }
                || worldObject.Geometry?.Positions.Length > MaximumRestyledVertices
                || IsLookOnlyChange(existing, worldObject, ignorePlacement: false) == false
                || StaticGeometryUnchanged(existing, worldObject)
                || IsAvatarOrAttachmentLocked(worldObject))
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (_restyleBursts.Count >= MaximumWornUpdateBursts)
            {
                _restyleBursts.Clear();
            }

            ref var burst = ref CollectionsMarshal.GetValueRefOrAddDefault(_restyleBursts, worldObject.Id, out var exists);
            if (exists == false || now - burst.WindowStart > RestyleWindowTicks)
            {
                burst = (now, 1);
                return;
            }

            if (++burst.Count < VolatileAttachmentUpdates)
            {
                return;
            }

            _restyleBursts.Remove(worldObject.Id);
            worldObject = worldObject with { IsRestyled = true, MovingSinceRevision = _revision + 1 };
        }

        /// <summary>
        /// True when an avatar/worn-object update changes fields the cached bind-pose overlay fragment
        /// depends on. Transform/motion, cloud visibility, flags, click action, hover text and owner
        /// metadata do not change the fragment geometry or materials.
        /// </summary>
        /// <summary>A worn (non-avatar) object drawn by the dynamic prim mesh instead of its owner's overlay.</summary>
        private static bool IsDynamicWornLocked(WorldSceneObject worldObject)
        {
            return worldObject.Shape != WorldPrimitiveShape.Avatar && WorldAttachmentHierarchy.IsDynamicAttachment(worldObject);
        }

        /// <summary>
        /// Counts a script-animatable change to a worn prim and, at the fourth within 10 s, marks it
        /// <see cref="WorldSceneObject.VolatileAttachment"/> so later changes rebuild only the dynamic mesh. London City
        /// rebuilt and re-uploaded whole outfits ~4 times a second for scripted colour/glow/cut animations. Outfit
        /// loading (geometry and asset fields) is not counted; rigged meshes and HUDs stay where they are.
        /// Upstream rebuilds just the changed drawable (`LLVOVolume::setTEColor` REBUILD_COLOR, llvovolume.cpp:2350).
        /// </summary>
        private void TryMarkVolatileAttachmentLocked(ref WorldSceneObject worldObject, string changedField)
        {
            if (worldObject.VolatileAttachment == true
                || worldObject.Shape == WorldPrimitiveShape.Avatar
                || changedField is not ("faceMaterials" or "parameters" or "color" or "scale" or "particles"
                    or "light" or "lightImage" or "reflectionProbe" or "flexible"))
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (_wornUpdateBursts.Count >= MaximumWornUpdateBursts)
            {
                _wornUpdateBursts.Clear();
            }

            ref var burst = ref CollectionsMarshal.GetValueRefOrAddDefault(_wornUpdateBursts, worldObject.Id, out var exists);
            if (exists == false || now - burst.WindowStart > VolatileAttachmentWindowTicks)
            {
                burst = (now, 1);
                return;
            }

            if (++burst.Count < VolatileAttachmentUpdates)
            {
                return;
            }

            _wornUpdateBursts.Remove(worldObject.Id);
            var attachmentPoint = WornAttachmentPointLocked(worldObject);
            if (attachmentPoint == 0
                || attachmentPoint is >= 31 and <= 38
                || WorldAttachmentHierarchy.IsRiggedMesh(worldObject) == true)
            {
                return;
            }

            var unmarked = worldObject;
            worldObject = worldObject with { VolatileAttachment = true };
            _objects[worldObject.Id] = worldObject;
            UpdateFlexibleObjectCountLocked(unmarked, worldObject);
            _volatileAttachmentsMarked++;
        }

        /// <summary>The attachment point of the worn linkset root above this object, or 0 when it is not worn.</summary>
        private byte WornAttachmentPointLocked(WorldSceneObject worldObject)
        {
            var current = worldObject;
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.AttachmentPoint != 0)
                {
                    return current.AttachmentPoint;
                }

                if (current.ParentLocalId == 0
                    || _objectIdsByLocalId.TryGetValue(current.ParentLocalId, out var parentId) == false
                    || _objects.TryGetValue(parentId, out current) == false
                    || current.Shape == WorldPrimitiveShape.Avatar)
                {
                    return 0;
                }
            }

            return 0;
        }

        /// <summary>
        /// Advances the owner's overlay revision for a worn object's geometry/material change, or only the scene
        /// revision when the dynamic prim mesh draws the object before and after.
        /// </summary>
        private void BumpWornGeometryLocked(WorldSceneObject previous, WorldSceneObject updated, AvatarGeometryBumpCause cause)
        {
            if (IsDynamicWornLocked(previous) == true && IsDynamicWornLocked(updated) == true)
            {
                _dynamicWornUpdates++;
                _revision++;
                return;
            }

            BumpAvatarGeometryLocked(ResolveAvatarOwnerLocked(updated), cause, cause == AvatarGeometryBumpCause.Geometry ? "wornGeometry" : "wornMaterials", updated.Id);
        }

        /// <summary>The first field whose change invalidates the owner's overlay fragment, or null.</summary>
        private static string? AvatarOverlayGeometryChange(WorldSceneObject existing, WorldSceneObject updated)
        {
            if (existing.Scale != updated.Scale) return "scale";
            if (existing.Shape != updated.Shape) return "shape";
            if (existing.Color != updated.Color) return "color";
            if (existing.Variant != updated.Variant) return "variant";
            if (existing.LocalId != updated.LocalId) return "localId";
            if (existing.ParentLocalId != updated.ParentLocalId) return "parentLocalId";
            if (existing.Parameters != updated.Parameters) return "parameters";
            if (existing.Particles != updated.Particles) return "particles";
            if (existing.Light != updated.Light) return "light";
            if (existing.ReflectionProbe != updated.ReflectionProbe) return "reflectionProbe";
            if (existing.LightImage != updated.LightImage) return "lightImage";
            if (existing.GeometryAssetId != updated.GeometryAssetId) return "geometryAssetId";
            if (existing.GeometryType != updated.GeometryType) return "geometryType";
            if (existing.SculptType != updated.SculptType) return "sculptType";
            // GeometryLod alone is not compared: a LOD request stores the wanted LOD but keeps the resident
            // geometry on screen until the new asset lands (QueueRenderGeometry), and the overlay draws Geometry,
            // so only the arrival (the reference check below) changes the fragment. Counting the request too
            // rebuilt and re-uploaded the owner's overlay twice per LOD switch (~35/s at London City).
            if (ReferenceEquals(existing.Geometry, updated.Geometry) == false) return "geometry";
            if (existing.Avatar != updated.Avatar) return "avatar";
            if (ReferenceEquals(existing.AvatarGeometry, updated.AvatarGeometry) == false) return "avatarGeometry";
            if (existing.Flexible != updated.Flexible) return "flexible";
            if (existing.AttachmentPoint != updated.AttachmentPoint) return "attachmentPoint";
            if (existing.OwnerId != updated.OwnerId) return "ownerId";
            if (existing.RegionHandle != updated.RegionHandle) return "regionHandle";
            if (ReferenceEquals(existing.FaceMaterials, updated.FaceMaterials) == false
                && existing.FaceMaterials.SequenceEqual(updated.FaceMaterials) == false)
            {
                return "faceMaterials";
            }

            return null;
        }

        /// <summary>
        /// True when only the transform or simulator motion changed. Rigid attachments are composed from their position and
        /// rotation every animation tick, and avatar roots every frame, so these never need a new overlay.
        /// </summary>
        private static bool IsMotionOnlyUpdate(WorldSceneObject existing, WorldSceneObject updated)
        {
            // The simulator path re-decodes face materials on every update, so two equal lists have
            // different array references. Compare the lists by value instead of letting record equality
            // treat them as a material change and keep the prim out of the moving path.
            var materials = existing.FaceMaterials;
            var existingComparable = existing with
            {
                Position = updated.Position,
                Rotation = updated.Rotation,
                Velocity = updated.Velocity,
                Acceleration = updated.Acceleration,
                MotionTimestamp = updated.MotionTimestamp,
                IsMoving = updated.IsMoving,
                FaceMaterials = materials,
            };
            return existingComparable == (updated with { FaceMaterials = materials })
                && materials.SequenceEqual(updated.FaceMaterials);
        }

        /// <summary>
        /// Maintains the dynamic-prim counts used to schedule the dedicated flexible mesh. Caller holds the lock.
        /// Worn flexible and glTF-animated objects are tracked separately because they keep the dynamic
        /// mesh alive in regions with no loose dynamic prims.
        /// </summary>
        private void UpdateFlexibleObjectCountLocked(WorldSceneObject? existing, WorldSceneObject? updated)
        {
            var wasFlexible = existing is not null && WorldVolumeMeshBuilder.IsFlexible(existing);
            var isFlexible = updated is not null && WorldVolumeMeshBuilder.IsFlexible(updated);
            if (wasFlexible != isFlexible)
            {
                _flexibleObjectCount += isFlexible ? 1 : -1;
            }

            var wasAnimatedWorn = IsAnimatedWorn(existing);
            var isAnimatedWorn = IsAnimatedWorn(updated);
            if (wasAnimatedWorn != isAnimatedWorn)
            {
                _animatedWornObjectCount += isAnimatedWorn ? 1 : -1;
            }

            static bool IsAnimatedWorn(WorldSceneObject? worldObject)
            {
                return worldObject is not null
                    && (worldObject.VolatileAttachment == true
                        || (worldObject.AttachmentPoint != 0
                            && (WorldVolumeMeshBuilder.IsFlexible(worldObject) || worldObject.Geometry?.GltfAnimation is not null)));
            }
        }

        /// <summary>Maintains the avatar count used for crowd complexity limits. Caller holds the lock.</summary>
        private void UpdateAvatarCountLocked(WorldSceneObject? existing, WorldSceneObject? updated)
        {
            var wasAvatar = existing?.Shape == WorldPrimitiveShape.Avatar;
            var isAvatar = updated?.Shape == WorldPrimitiveShape.Avatar;
            if (wasAvatar != isAvatar)
            {
                _avatarCount += isAvatar ? 1 : -1;
                if (isAvatar == true)
                {
                    _avatarIds.Add(updated!.Id);
                }
                else
                {
                    _avatarIds.Remove(existing!.Id);
                }
            }
        }

        /// <summary>True when any ancestor prim already renders from the dynamic mesh. Caller holds the lock.</summary>
        private bool IsParentChainMovingLocked(WorldSceneObject worldObject)
        {
            var parentLocalId = worldObject.ParentLocalId;
            for (var depth = 0; parentLocalId != 0 && depth < 64; depth++)
            {
                if (_objectIdsByLocalId.TryGetValue(parentLocalId, out var parentId) == false
                    || _objects.TryGetValue(parentId, out var parent) == false)
                {
                    return false;
                }

                if (parent.IsMoving == true)
                {
                    return true;
                }

                parentLocalId = parent.ParentLocalId;
            }

            return false;
        }

        /// <summary>
        /// Marks every child prim of a moving linkset dynamic, so children that do not receive their own terse
        /// updates still follow the simulated root. Caller holds the lock.
        /// </summary>
        private void MarkDescendantsMovingLocked(WorldSceneObject movingRoot, long movingSinceRevision)
        {
            // Walk the parent → children index (a linkset is a handful of prims) instead of scanning every
            // object in the scene with a parent-chain walk each time a prim starts moving.
            List<Guid>? descendants = null;
            CollectMovingDescendantsLocked(movingRoot.LocalId, movingRoot.Id, ref descendants, 0);
            if (descendants is null)
            {
                return;
            }

            foreach (var descendantId in descendants)
            {
                var descendant = _objects[descendantId];
                _objects[descendantId] = descendant with
                {
                    IsMoving = true,
                    MovingSinceRevision = movingSinceRevision,
                };
                _objectsVersion++;
                _movingObjectIds.Add(descendantId);
            }
        }

        /// <summary>
        /// Prims the dynamic build bakes in world space from the snapshot instead of drawing with a live
        /// per-frame model transform: flexible prims, rigged meshes (animesh) and glTF-animated meshes.
        /// </summary>
        private static bool IsWorldSpaceDynamic(WorldSceneObject worldObject)
        {
            return WorldVolumeMeshBuilder.IsFlexible(worldObject)
                || worldObject.Geometry?.Skin is not null
                || worldObject.Geometry?.GltfAnimation is not null;
        }

        /// <summary>True when a prim linked below <paramref name="parentLocalId"/> is world-space dynamic. Caller holds the lock.</summary>
        private bool SubtreeHasWorldSpaceDynamicLocked(uint parentLocalId, int depth)
        {
            if (parentLocalId == 0
                || depth >= 8
                || _childIdsByParentLocalId.TryGetValue(parentLocalId, out var childIds) == false)
            {
                return false;
            }

            foreach (var childId in childIds)
            {
                if (_objects.TryGetValue(childId, out var child) == false)
                {
                    continue;
                }

                if (IsWorldSpaceDynamic(child) == true
                    || (child.LocalId != parentLocalId && SubtreeHasWorldSpaceDynamicLocked(child.LocalId, depth + 1) == true))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>True when an avatar sits on this prim or on any prim linked below it. Caller holds the lock.</summary>
        private bool CarriesSeatedAvatarLocked(uint parentLocalId, int depth)
        {
            if (parentLocalId == 0
                || depth >= 8
                || _childIdsByParentLocalId.TryGetValue(parentLocalId, out var childIds) == false)
            {
                return false;
            }

            foreach (var childId in childIds)
            {
                if (_objects.TryGetValue(childId, out var child) == false)
                {
                    continue;
                }

                if (child.Shape == WorldPrimitiveShape.Avatar
                    || (child.LocalId != parentLocalId && CarriesSeatedAvatarLocked(child.LocalId, depth + 1) == true))
                {
                    return true;
                }
            }

            return false;
        }

        private void CollectMovingDescendantsLocked(uint parentLocalId, Guid rootId, ref List<Guid>? descendants, int depth)
        {
            if (depth >= 64 || _childIdsByParentLocalId.TryGetValue(parentLocalId, out var childIds) == false)
            {
                return;
            }

            foreach (var childId in childIds)
            {
                if (childId == rootId || _objects.TryGetValue(childId, out var child) == false)
                {
                    continue;
                }

                if (child.IsMoving == false && (descendants is null || descendants.Contains(childId) == false))
                {
                    (descendants ??= []).Add(childId);
                }

                if (child.LocalId != 0 && child.LocalId != parentLocalId)
                {
                    CollectMovingDescendantsLocked(child.LocalId, rootId, ref descendants, depth + 1);
                }
            }
        }

        /// <summary>
        /// Marks the cell containing a region-space position as changed. Caller holds the lock.
        /// </summary>
        private void MarkStaticCellLocked(Vector3 position)
        {
            if (float.IsFinite(position.X) == false || float.IsFinite(position.Y) == false)
            {
                MarkAllStaticCellsLocked();
                return;
            }

            _staticCellSerials[StaticCellIndex(position)] = ++_staticCellSerial;
            _staticCellMarks++;
        }

        /// <summary>
        /// Diagnostics: invalidates every static cell so the next build re-tessellates and re-uploads them all,
        /// giving upload/stall measurements a repeatable workload.
        /// </summary>
        public void InvalidateAllStaticCells()
        {
            lock (_gate)
            {
                MarkAllStaticCellsLocked();
                _staticRevision++;
                _revision++;
            }
        }

        /// <summary>Invalidates every cached static cell. Caller holds the lock.</summary>
        private void MarkAllStaticCellsLocked()
        {
            _staticCellEpoch++;
            _staticCellEpochBumps++;
            Array.Fill(_staticCellSerials, 0);
        }

        /// <summary>
        /// Resolves a prim's region-space world origin through the linkset parent chain. Child prims
        /// store linkset-local transforms, so their cell cannot be read from <see cref="WorldSceneObject.Position"/>
        /// directly; the composition matches <c>SecondLifeCoordinates.ResolveRigidTransform</c>.
        /// Caller holds the lock. Returns false when an ancestor has not streamed yet (or the chain cycles).
        /// </summary>
        private bool TryResolveWorldPositionLocked(
            WorldSceneObject worldObject,
            Vector3? localPositionOverride,
            out Vector3 worldPosition)
        {
            var resolved = TryResolveWorldTransformLocked(worldObject, localPositionOverride, out var transform);
            worldPosition = transform.Translation;
            return resolved;
        }

        /// <summary>The same with the rotation, without the object's own scale; the default when it cannot be told.</summary>
        private bool TryResolveWorldTransformLocked(WorldSceneObject worldObject, Vector3? localPositionOverride, out Matrix4x4 transform)
        {
            var current = worldObject;
            transform = Matrix4x4.CreateFromQuaternion(current.Rotation)
                * Matrix4x4.CreateTranslation(localPositionOverride ?? current.Position);
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.ParentLocalId == 0)
                {
                    return true;
                }

                if (_objectIdsByLocalId.TryGetValue(current.ParentLocalId, out var parentId) == false
                    || _objects.TryGetValue(parentId, out var parent) == false)
                {
                    transform = default;
                    return false;
                }

                transform *= Matrix4x4.CreateFromQuaternion(parent.Rotation)
                    * Matrix4x4.CreateTranslation(parent.Position);
                current = parent;
            }

            transform = default;
            return false;
        }

        /// <summary>An object's mesh or materials arrived or changed. Caller holds the lock and has advanced the revision.</summary>
        private void NoteObjectBuiltDifferentlyLocked(WorldSceneObject current)
        {
            if (current.IsApart)
            {
                _apartUpdates++;
                return;
            }

            _staticRevision++;
            MarkObjectStaticCellsLocked(current.Position, current);
        }

        /// <summary>
        /// Marks the static cells affected by an object add, update or removal. A linked child's
        /// linkset-local transform is resolved through its ancestors so a child edit only rebuilds the
        /// cells that actually held its old and new geometry. When an ancestor has not streamed yet the
        /// prim is an orphan that no build draws, so nothing is marked; the parent's own add/remove
        /// invalidates the descendant subtree (<see cref="MarkChildStaticCellsLocked"/>), so the
        /// resolved position is rebuilt once the chain completes.
        /// Reparenting keeps the clear-everything fallback. Caller holds the lock.
        /// </summary>
        private void MarkObjectStaticCellsLocked(Vector3? oldPosition, WorldSceneObject updated, bool parentChanged = false)
        {
            if (parentChanged == true)
            {
                MarkAllStaticCellsLocked();
                return;
            }

            if (updated.ParentLocalId != 0)
            {
                if (TryResolveWorldPositionLocked(updated, oldPosition, out var oldWorldPosition)
                    && TryResolveWorldPositionLocked(updated, null, out var newWorldPosition))
                {
                    MarkStaticCellLocked(oldWorldPosition);
                    MarkStaticCellLocked(newWorldPosition);
                    return;
                }

                // Parent chain incomplete: the builders hide orphans (WorldSnapshotIndex.IsOrphan,
                // LLViewerObjectList::orphanize), so no cell holds this prim. The parent's add
                // marks the subtree's resolved cells when it arrives.
                _staticCellUnresolvedChildMarks++;
                return;
            }

            if (oldPosition is { } oldValue)
            {
                MarkStaticCellLocked(oldValue);
            }
            MarkStaticCellLocked(updated.Position);
        }

        /// <summary>
        /// Invalidates the static cells of every descendant of <paramref name="parentLocalId"/> after the
        /// parent is added, removed or changes linkset structure. Descendants store linkset-local
        /// transforms, so they can appear in a different cell than their parent; marking both the cell
        /// resolved through the current chain and the linkset-local fallback cell covers the geometry
        /// that was cached before and after the change. Caller holds the lock.
        /// </summary>
        private void MarkChildStaticCellsLocked(
            uint parentLocalId,
            bool resolveCurrent,
            bool markFallback,
            int depth = 0)
        {
            if (depth >= 64
                || _childIdsByParentLocalId.TryGetValue(parentLocalId, out var childIds) == false)
            {
                return;
            }

            foreach (var childId in childIds)
            {
                if (_objects.TryGetValue(childId, out var child) == false
                    || IsAvatarOrAttachmentLocked(child) == true)
                {
                    continue;
                }

                if (markFallback == true)
                {
                    MarkStaticCellLocked(child.Position);
                }

                if (resolveCurrent == true
                    && TryResolveWorldPositionLocked(child, null, out var worldPosition))
                {
                    MarkStaticCellLocked(worldPosition);
                }

                MarkChildStaticCellsLocked(child.LocalId, resolveCurrent, markFallback, depth + 1);
            }
        }

        private bool IsAvatarOrAttachmentLocked(WorldSceneObject worldObject)
        {            if (worldObject.Shape == WorldPrimitiveShape.Avatar || worldObject.AttachmentPoint != 0)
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
        /// <summary>Diagnostics: the sub-values behind an overlay-invalidating field change (reflection, `/status` only).</summary>
        private static string DescribeOverlayChange(string field, WorldSceneObject existing, WorldSceneObject updated)
        {
            static string Properties(object? before, object? after)
            {
                if (before is null || after is null)
                {
                    return before is null ? "null->set" : "set->null";
                }

                var changed = new List<string>();
                foreach (var property in before.GetType().GetProperties())
                {
                    if (property.GetIndexParameters().Length > 0)
                    {
                        continue;
                    }

                    var a = property.GetValue(before);
                    var b = property.GetValue(after);
                    if (Equals(a, b) == false)
                    {
                        changed.Add($"{property.Name}={a}->{b}");
                    }
                }

                return string.Join(",", changed);
            }

            var id = $"{existing.Id} pt{updated.AttachmentPoint}";
            switch (field)
            {
                case "geometryLod":
                    return $"{id} lod {existing.GeometryLod}->{updated.GeometryLod} sameGeometry={ReferenceEquals(existing.Geometry, updated.Geometry)}";
                case "parameters":
                    return $"{id} {Properties(existing.Parameters, updated.Parameters)}";
                case "particles":
                    return $"{id} {Properties(existing.Particles, updated.Particles)}";
                case "faceMaterials":
                    if (existing.FaceMaterials.Count != updated.FaceMaterials.Count)
                    {
                        return $"{id} faces {existing.FaceMaterials.Count}->{updated.FaceMaterials.Count}";
                    }

                    for (var face = 0; face < existing.FaceMaterials.Count; face++)
                    {
                        if (existing.FaceMaterials[face] != updated.FaceMaterials[face])
                        {
                            return $"{id} face {face} {Properties(existing.FaceMaterials[face], updated.FaceMaterials[face])}";
                        }
                    }

                    return $"{id} equal";
                default:
                    return $"{id} {DescribeDifference(existing, updated)}";
            }
        }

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
                if (_objects.TryGetValue(id, out var removed) == false)
                {
                    return false;
                }

                if (IsAvatarOrAttachmentLocked(removed) == false)
                {
                    // Descendants were cached at cells resolved through this parent; mark those before
                    // the parent disappears and the chain falls back to linkset-local transforms.
                    MarkChildStaticCellsLocked(removed.LocalId, resolveCurrent: true, markFallback: false);
                }

                _objects.Remove(id);
                _spinStates.Remove(id);
                _objectsVersion++;

                if (_objectIdsByLocalId.TryGetValue(removed.LocalId, out var mappedId) == true && mappedId == id)
                {
                    _objectIdsByLocalId.Remove(removed.LocalId);
                }

                RemoveChildLocked(removed.ParentLocalId, id);
                // The parent->children index is keyed by the children's own ParentLocalId, so it stays
                // while they remain: the orphaned descendants are hidden by the builders, and when the
                // parent streams back its add re-marks their cells and the avatar forest reaches them
                // again. Dropping the list here lost attachments and tore moving linksets apart (S2).

                if (WorldVolumeMeshBuilder.IsFlexible(removed))
                {
                    _flexibleObjectCount = Math.Max(0, _flexibleObjectCount - 1);
                }
                if (removed.VolatileAttachment == true
                    || (removed.AttachmentPoint != 0
                        && (WorldVolumeMeshBuilder.IsFlexible(removed) || removed.Geometry?.GltfAnimation is not null)))
                {
                    _animatedWornObjectCount = Math.Max(0, _animatedWornObjectCount - 1);
                }

                _wornUpdateBursts.Remove(id);
                if (removed.Shape == WorldPrimitiveShape.Avatar)
                {
                    _avatarCount = Math.Max(0, _avatarCount - 1);
                    _avatarIds.Remove(id);
                }
                _movingObjectIds.Remove(id);
                _restyledObjectIds.Remove(id);
                _restyleBursts.Remove(id);

                if (IsAvatarOrAttachmentLocked(removed) == false)
                {
                    MarkObjectStaticCellsLocked(removed.Position, removed);
                }

                _removes++;
                _avatarGeometry.Remove(id);
                _avatarAttachmentTransforms.Remove(id);
                _avatarAttachmentSkins.Remove(id);
                if (IsAvatarOrAttachmentLocked(removed) == true)
                {
                    // AR9: only avatars and worn objects are in the avatar overlay. Every in-world prim kill
                    // (temp-rez, derez, leaving the interest list) used to bump here with no owner, which advanced
                    // the epoch and cleared every cached avatar fragment (live Bonifacio: ~7 times a minute).
                    BumpAvatarGeometryLocked(ResolveAvatarOwnerLocked(removed), AvatarGeometryBumpCause.Removal);
                }

                _revision++;
                _revisionFromRemovals++;
                _objectTransformVersion++;
                if (IsAvatarOrAttachmentLocked(removed) == false)
                {
                    _staticRevision++;
                }
                return true;
            }
        }

        /// <summary>
        /// Replaces one avatar's skinned geometry without advancing the object revision. The viewport builds
        /// avatars into a separate overlay mesh, so animation frames never rebuild the region's static mesh.
        /// </summary>
        public void SetAvatarGeometry(Guid avatarId, WorldAvatarGeometry geometry, string cause = "bodyGeometry")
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
                BumpAvatarGeometryLocked(avatarId, AvatarGeometryBumpCause.Geometry, cause, avatarId);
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
                _objectsVersion++;
                _objectTransformVersion++;
                // The renderer places avatars from per-frame roots, so moving one never rebuilds the overlay.
            }
        }

        /// <summary>
        /// Sets one avatar's rendered hover offset without advancing the object revision. The body
        /// and every root-derived placement (overlay, name tag head, impostor card) move; the
        /// simulator position and picking stay put, like LLVOAvatar's hover offset.
        /// </summary>
        public void SetAvatarHoverHeight(Guid avatarId, float hoverHeight)
        {
            if (avatarId == Guid.Empty)
            {
                return;
            }

            hoverHeight = Math.Clamp(hoverHeight, -3f, 3f);
            lock (_gate)
            {
                if (_objects.TryGetValue(avatarId, out var current) == false
                    || current.AvatarHoverHeight == hoverHeight)
                {
                    return;
                }

                _objects[avatarId] = current with
                {
                    AvatarHoverHeight = hoverHeight,
                    // The skin-frame motion predictor only adopts a new root position when its
                    // version (the motion timestamp) changes, so a hover jump must present as a
                    // fresh sample; otherwise the avatar stays grounded until its next sim update.
                    MotionTimestamp = Stopwatch.GetTimestamp(),
                };
                _objectsVersion++;
                _objectTransformVersion++;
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
        /// Diagnostics only: forces the avatar overlays to rebuild so temporary avatar-debug filters take effect.
        /// </summary>
        public void DebugBumpAvatarGeometry()
        {
            lock (_gate)
            {
                BumpAllAvatarGeometryLocked(AvatarGeometryBumpCause.Bulk);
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
        /// Per-avatar overlay revisions plus an epoch that changes on bulk operations (clear, replace,
        /// generation change). The remote avatar builder reuses a cached fragment whose revision matches,
        /// so one avatar's appearance change rebuilds only that avatar's bind-pose geometry.
        /// </summary>
        public WorldAvatarRevisionSet CaptureAvatarRevisions()
        {
            lock (_gate)
            {
                return new WorldAvatarRevisionSet(
                    _avatarRevisionEpoch,
                    new Dictionary<Guid, long>(_avatarRevisions));
            }
        }

        /// <summary>
        /// Cheap single-avatar revision read for the self-overlay scheduler. The global
        /// AvatarGeometryVersion also moves when any peer updates, which used to rebuild the
        /// self-only overlay (and re-upload it) on every remote appearance/LOD change.
        /// </summary>
        public bool TryGetAvatarRevision(Guid avatarId, out long epoch, out long revision)
        {
            lock (_gate)
            {
                epoch = _avatarRevisionEpoch;
                return _avatarRevisions.TryGetValue(avatarId, out revision);
            }
        }

        private enum AvatarGeometryBumpCause
        {
            Update,
            Removal,
            Geometry,
            Materials,
            Bulk,
        }

        private void BumpAvatarGeometryLocked(Guid avatarId, AvatarGeometryBumpCause cause, string? field = null, Guid objectId = default)
        {
            _avatarGeometryVersion++;
            _avatarVersionChanges++;
            if (avatarId != Guid.Empty)
            {
                if (_avatarBumps.Count >= 1024 && _avatarBumps.ContainsKey(avatarId) == false)
                {
                    _avatarBumps.Clear();
                }

                ref var bumps = ref CollectionsMarshal.GetValueRefOrAddDefault(_avatarBumps, avatarId, out _);
                bumps ??= new AvatarBumpStats();
                bumps.Count++;
                switch (cause)
                {
                    case AvatarGeometryBumpCause.Update:
                        bumps.Updates++;
                        break;
                    case AvatarGeometryBumpCause.Geometry:
                        bumps.Geometry++;
                        break;
                    case AvatarGeometryBumpCause.Materials:
                        bumps.Materials++;
                        break;
                }

                if (field is not null)
                {
                    bumps.LastField = field;
                    bumps.LastObject = objectId;
                }
            }

            switch (cause)
            {
                case AvatarGeometryBumpCause.Update:
                    _avatarVersionChangesFromUpdates++;
                    break;
                case AvatarGeometryBumpCause.Removal:
                    _avatarVersionChangesFromRemovals++;
                    break;
                case AvatarGeometryBumpCause.Geometry:
                    _avatarVersionChangesFromGeometry++;
                    break;
                case AvatarGeometryBumpCause.Materials:
                    _avatarVersionChangesFromMaterials++;
                    break;
                default:
                    _avatarVersionChangesFromBulk++;
                    break;
            }

            if (avatarId == Guid.Empty)
            {
                // A worn object whose avatar is not known (its avatar left first, or a linkset is still arriving)
                // is in no avatar's fragment: worn lists are resolved through the same parent chain at build time,
                // and the arrival that completes a chain bumps the owning avatar. Advancing the epoch here cleared
                // every cached fragment in the crowd for nothing; the version above still wakes the overlay gates.
                return;
            }

            _avatarRevisions[avatarId] = ++_avatarRevisionSequence;
        }

        private void BumpAllAvatarGeometryLocked(AvatarGeometryBumpCause cause)
        {
            _avatarRevisions.Clear();
            _avatarRevisionEpoch++;
            _avatarGeometryVersion++;
            _avatarVersionChanges++;
            switch (cause)
            {
                case AvatarGeometryBumpCause.Update:
                    _avatarVersionChangesFromUpdates++;
                    break;
                case AvatarGeometryBumpCause.Removal:
                    _avatarVersionChangesFromRemovals++;
                    break;
                case AvatarGeometryBumpCause.Geometry:
                    _avatarVersionChangesFromGeometry++;
                    break;
                case AvatarGeometryBumpCause.Materials:
                    _avatarVersionChangesFromMaterials++;
                    break;
                default:
                    _avatarVersionChangesFromBulk++;
                    break;
            }
        }

        /// <summary>The avatar whose overlay contains this object: itself for an avatar, else its linkset owner.</summary>
        private Guid ResolveAvatarOwnerLocked(WorldSceneObject worldObject)
        {
            if (worldObject.Shape == WorldPrimitiveShape.Avatar)
            {
                return worldObject.Id;
            }

            var current = worldObject;
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.ParentLocalId == 0
                    || _objectIdsByLocalId.TryGetValue(current.ParentLocalId, out var parentId) == false
                    || _objects.TryGetValue(parentId, out current) == false)
                {
                    return Guid.Empty;
                }

                if (current.Shape == WorldPrimitiveShape.Avatar)
                {
                    return current.Id;
                }
            }

            return Guid.Empty;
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
                var changed = HasSameTransforms(_avatarAttachmentTransforms, transforms) == false;
                var localChanged = localTransforms is not null && HasSameTransforms(_avatarAttachmentLocalTransforms, localTransforms) == false;
                if (changed)
                {
                    _avatarAttachmentTransforms = new Dictionary<Guid, Matrix4x4>(transforms);
                }

                if (localChanged)
                {
                    _avatarAttachmentLocalTransforms = new Dictionary<Guid, Matrix4x4>(localTransforms!);
                }

                if (changed || localChanged)
                {
                    // World transforms change with every step and local transforms with every animation tick; the renderer
                    // reads both from the skin frame, so neither needs a new overlay.
                    _attachmentStateVersion++;
                }
            }
        }

        /// <summary>
        /// The same without a copy: the scene keeps the dictionaries themselves until the next call, and lets go of those it had.
        /// The caller must not write to them meanwhile; the scene may take removed objects out of <paramref name="transforms"/>.
        /// </summary>
        public void PublishAvatarAttachmentTransforms(
            Dictionary<Guid, Matrix4x4> transforms,
            Dictionary<Guid, Matrix4x4> localTransforms,
            bool changed)
        {
            ArgumentNullException.ThrowIfNull(transforms);
            ArgumentNullException.ThrowIfNull(localTransforms);
            lock (_gate)
            {
                changed |= _avatarAttachmentTransforms.Count != transforms.Count || _avatarAttachmentLocalTransforms.Count != localTransforms.Count;
                _avatarAttachmentTransforms = transforms;
                _avatarAttachmentLocalTransforms = localTransforms;
                if (changed)
                {
                    _attachmentStateVersion++;
                }
            }
        }

        private static bool HasSameTransforms(Dictionary<Guid, Matrix4x4> held, IReadOnlyDictionary<Guid, Matrix4x4> given)
        {
            if (held.Count != given.Count)
            {
                return false;
            }

            foreach (var pair in given)
            {
                if (held.TryGetValue(pair.Key, out var current) == false || current != pair.Value)
                {
                    return false;
                }
            }

            return true;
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
                var unchanged = _avatarAttachmentSkins.Count == skins.Count;
                if (unchanged == true)
                {
                    foreach (var pair in skins)
                    {
                        if (_avatarAttachmentSkins.TryGetValue(pair.Key, out var current) == false
                            || current.AsSpan().SequenceEqual(pair.Value) == false)
                        {
                            unchanged = false;
                            break;
                        }
                    }
                }

                if (unchanged == true)
                {
                    return;
                }

                _avatarAttachmentSkins.Clear();
                foreach (var pair in skins)
                {
                    _avatarAttachmentSkins[pair.Key] = pair.Value;
                }

                _attachmentStateVersion++;
            }
        }

        /// <summary>
        /// Coordinates publication of the animation skin frame with the renderer's consumption of
        /// avatar-local attachment transforms. The animation tick reuses two local-transform
        /// dictionaries, so the renderer must finish reading one frame's dictionary before a later
        /// tick writes into the buffer that frame used; holding this lock while capturing and
        /// advancing the palette makes that handshake explicit without locking the whole tick.
        /// </summary>
        public object AvatarSkinFrameLock { get; } = new();

        /// <summary>Appearance-editor slider thumbnails waiting for a pose or a draw.</summary>
        public WorldAppearanceHintQueue AppearanceHints { get; } = new();

        /// <summary>
        /// Publishes one animation tick of avatar placement. The renderer reads it every frame without copying the scene, so
        /// animation and movement never rebuild avatar geometry.
        /// </summary>
        public void SetAvatarSkinFrame(WorldAvatarSkinFrame frame)
        {
            ArgumentNullException.ThrowIfNull(frame);
            lock (AvatarSkinFrameLock)
            {
                Volatile.Write(ref _avatarSkinFrame, frame);
            }
        }

        public WorldAvatarSkinFrame CaptureAvatarSkinFrame()
        {
            lock (AvatarSkinFrameLock)
            {
                return Volatile.Read(ref _avatarSkinFrame);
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

                var materials = ComposeMeshMaterials(geometry.Materials, current.FaceMaterials);
                if (ReferenceEquals(materials, current.FaceMaterials) == false
                    && current.FaceMaterials.Count == materials.Count
                    && current.FaceMaterials.SequenceEqual(materials))
                {
                    materials = current.FaceMaterials;
                }
                if (ReferenceEquals(current.Geometry, geometry) && ReferenceEquals(current.FaceMaterials, materials))
                {
                    return false;
                }
                var withGeometry = current with { Geometry = geometry, FaceMaterials = materials };
                _objects[objectId] = withGeometry;
                _objectsVersion++;
                _revision++;
                if (IsAvatarOrAttachmentLocked(current) == true)
                {
                    UpdateFlexibleObjectCountLocked(current, withGeometry);
                    BumpWornGeometryLocked(current, withGeometry, AvatarGeometryBumpCause.Geometry);
                }
                else
                {
                    NoteObjectBuiltDifferentlyLocked(current);
                }

                return true;
            }
        }

        /// <summary>
        /// The viewer's default white texture id. A prim face that was never textured still carries this
        /// id in its TextureEntry, so it is not a diffuse texture override for a mesh face.
        /// </summary>
        private static readonly Guid s_defaultTextureId = new("89556747-24cb-43ed-920b-47caed15465f");

        /// <summary>
        /// Composes a prim's TextureEntry face materials over a mesh asset's material definitions instead
        /// of replacing one list with the other. The mesh asset supplies the material definition (normal,
        /// specular, PBR, emissive and occlusion maps plus the glTF texture conventions); a TextureEntry
        /// face overlays only the diffuse state it explicitly carries: a real texture, colour/alpha,
        /// fullbright, glow, shiny, bump, planar mapping or legacy material. Face counts may differ: the
        /// result has one material per mesh material, overlapping indices are composed, remaining mesh
        /// materials are kept, and TextureEntry faces beyond the mesh's material slots have no geometry
        /// to apply to. When the TextureEntry carries no meaningful face data (all defaults/empty), the
        /// mesh materials are returned unchanged.
        /// </summary>
        public static IReadOnlyList<WorldSurfaceMaterial> ComposeMeshMaterials(
            IReadOnlyList<WorldSurfaceMaterial> meshMaterials,
            IReadOnlyList<WorldSurfaceMaterial> textureEntryMaterials)
        {
            ArgumentNullException.ThrowIfNull(meshMaterials);
            ArgumentNullException.ThrowIfNull(textureEntryMaterials);

            if (meshMaterials.Count == 0)
            {
                return textureEntryMaterials;
            }
            if (textureEntryMaterials.Count == 0)
            {
                return meshMaterials;
            }

            var overlap = Math.Min(meshMaterials.Count, textureEntryMaterials.Count);
            var anyOverrides = false;
            for (var index = 0; index < overlap; index++)
            {
                if (HasTextureEntryOverrides(textureEntryMaterials[index]) == true)
                {
                    anyOverrides = true;
                    break;
                }
            }
            if (anyOverrides == false)
            {
                return meshMaterials;
            }

            var composed = new WorldSurfaceMaterial[meshMaterials.Count];
            for (var index = 0; index < meshMaterials.Count; index++)
            {
                composed[index] = index < overlap && HasTextureEntryOverrides(textureEntryMaterials[index]) == true
                    ? ComposeMeshMaterial(meshMaterials[index], textureEntryMaterials[index])
                    : meshMaterials[index];
            }

            WorldSurfaceMaterialInterner.InternInPlace(composed);

            return Array.AsReadOnly(composed);
        }

        /// <summary>
        /// True when a TextureEntry-decoded face carries state that should override a mesh face. Default
        /// values (white colour, opaque alpha, no texture or the default texture, no flags) are ignored so
        /// an unmodified face leaves the mesh material untouched.
        /// </summary>
        private static bool HasTextureEntryOverrides(WorldSurfaceMaterial material)
        {
            return HasTextureEntryTexture(material.TextureId)
                || material.Color != Vector4.One
                || material.Fullbright
                || material.Glow != 0
                || material.Shiny != 0
                || material.Bump != 0
                || material.LegacyMaterialId != Guid.Empty
                || material.PlanarMapping
                || material.AlphaMode != WorldAlphaMode.Opaque
                || IsMaterialDefinition(material)
                || material.NormalTextureId != Guid.Empty
                || material.SpecularTextureId != Guid.Empty
                || material.SpecularStrength != 0
                || material.SpecularColor != Vector3.One
                || material.PbrMetallicRoughnessTextureId != Guid.Empty
                || material.PbrEmissiveTextureId != Guid.Empty
                || material.OcclusionTextureId != Guid.Empty
                || material.EmissiveColor != Vector3.Zero
                || material.DoubleSided
                || material.IsUnlit;
        }

        private static bool HasTextureEntryTexture(Guid textureId)
        {
            return textureId != Guid.Empty && textureId != s_defaultTextureId;
        }

        /// <summary>
        /// A material definition (an applied glTF/PBR render material rather than a legacy face entry)
        /// carries its own texture conventions and factors, so those are safe to take while composing.
        /// </summary>
        private static bool IsMaterialDefinition(WorldSurfaceMaterial material)
        {
            return material.PbrMaterialId != Guid.Empty || material.ColorFactorsAreLinear;
        }

        private static WorldSurfaceMaterial ComposeMeshMaterial(
            WorldSurfaceMaterial mesh,
            WorldSurfaceMaterial textureEntry)
        {
            var result = mesh;
            var materialDefinition = IsMaterialDefinition(textureEntry);

            if (HasTextureEntryTexture(textureEntry.TextureId) == true)
            {
                result = result with
                {
                    TextureId = textureEntry.TextureId,
                    TextureScale = textureEntry.TextureScale,
                    TextureOffset = textureEntry.TextureOffset,
                    TextureRotation = textureEntry.TextureRotation,
                    TextureAnimation = textureEntry.TextureAnimation ?? result.TextureAnimation,
                };

                if (materialDefinition == true)
                {
                    // The override carries its own glTF texture conventions.
                    result = result with
                    {
                        TextureCoordinateSet = textureEntry.TextureCoordinateSet,
                        UsesCenteredTextureTransform = textureEntry.UsesCenteredTextureTransform,
                        FlipTextureV = textureEntry.FlipTextureV,
                        FlipTextureInputV = textureEntry.FlipTextureInputV,
                        AutoDetectAlpha = textureEntry.AutoDetectAlpha,
                    };
                }
                else
                {
                    // A legacy face texture uses the centred TextureEntry transform over the mesh's own
                    // UV map. The mesh UV origin (and therefore the V-flip flags) does not change.
                    result = result with
                    {
                        TextureCoordinateSet = 0,
                        UsesCenteredTextureTransform = true,
                        AutoDetectAlpha = true,
                    };
                }
            }

            var rgbOverride = textureEntry.Color.X != 1f
                || textureEntry.Color.Y != 1f
                || textureEntry.Color.Z != 1f;
            var alphaOverride = textureEntry.Color.W != 1f;
            if (rgbOverride == true || alphaOverride == true)
            {
                var color = mesh.Color;
                if (rgbOverride == true)
                {
                    color = new Vector4(textureEntry.Color.X, textureEntry.Color.Y, textureEntry.Color.Z, color.W);
                    // TextureEntry colours are legacy (non-linear) factors, unlike glTF factors.
                    result = result with { ColorFactorsAreLinear = textureEntry.ColorFactorsAreLinear };
                }
                if (alphaOverride == true)
                {
                    color = new Vector4(color.X, color.Y, color.Z, textureEntry.Color.W);
                }

                result = result with { Color = color };
            }
            if (alphaOverride == true)
            {
                result = result with
                {
                    AlphaMode = textureEntry.AlphaMode == WorldAlphaMode.Opaque
                        ? WorldAlphaMode.Blend
                        : textureEntry.AlphaMode,
                    AlphaCutoff = textureEntry.AlphaMode == WorldAlphaMode.Opaque
                        ? result.AlphaCutoff
                        : textureEntry.AlphaCutoff,
                };
            }
            else if (materialDefinition == true && textureEntry.AlphaMode != WorldAlphaMode.Opaque)
            {
                result = result with
                {
                    AlphaMode = textureEntry.AlphaMode,
                    AlphaCutoff = textureEntry.AlphaCutoff,
                };
            }

            if (textureEntry.Fullbright == true)
            {
                result = result with { Fullbright = true };
            }
            if (textureEntry.Glow != 0)
            {
                result = result with { Glow = textureEntry.Glow };
            }
            if (textureEntry.Shiny != 0)
            {
                result = result with { Shiny = textureEntry.Shiny };
            }
            if (textureEntry.Bump != 0)
            {
                result = result with { Bump = textureEntry.Bump };
            }
            if (textureEntry.LegacyMaterialId != Guid.Empty)
            {
                result = result with { LegacyMaterialId = textureEntry.LegacyMaterialId };
            }
            if (textureEntry.PlanarMapping == true)
            {
                result = result with { PlanarMapping = true };
            }

            // Explicit override maps and factors replace the matching mesh definition fields; fields the
            // TextureEntry does not carry keep the mesh's normal/specular/PBR/emissive/occlusion data.
            if (textureEntry.NormalTextureId != Guid.Empty)
            {
                result = result with
                {
                    NormalTextureId = textureEntry.NormalTextureId,
                    NormalTextureTransform = textureEntry.NormalTextureTransform,
                    NormalTextureCoordinateSet = textureEntry.NormalTextureCoordinateSet,
                    NormalScale = textureEntry.NormalScale,
                };
            }
            if (textureEntry.SpecularTextureId != Guid.Empty)
            {
                result = result with { SpecularTextureId = textureEntry.SpecularTextureId };
            }
            if (textureEntry.SpecularColor != Vector3.One)
            {
                result = result with { SpecularColor = textureEntry.SpecularColor };
            }
            if (textureEntry.SpecularStrength != 0)
            {
                result = result with { SpecularStrength = textureEntry.SpecularStrength };
            }
            if (textureEntry.PbrMetallicRoughnessTextureId != Guid.Empty)
            {
                result = result with
                {
                    PbrMetallicRoughnessTextureId = textureEntry.PbrMetallicRoughnessTextureId,
                    PbrMetallicRoughnessTextureTransform = textureEntry.PbrMetallicRoughnessTextureTransform,
                    PbrMetallicRoughnessTextureCoordinateSet = textureEntry.PbrMetallicRoughnessTextureCoordinateSet,
                };
            }
            if (materialDefinition == true || textureEntry.PbrMetallicRoughnessTextureId != Guid.Empty)
            {
                result = result with
                {
                    Metallic = textureEntry.Metallic,
                    Roughness = textureEntry.Roughness,
                };
            }
            if (textureEntry.PbrEmissiveTextureId != Guid.Empty)
            {
                result = result with
                {
                    PbrEmissiveTextureId = textureEntry.PbrEmissiveTextureId,
                    PbrEmissiveTextureTransform = textureEntry.PbrEmissiveTextureTransform,
                    PbrEmissiveTextureCoordinateSet = textureEntry.PbrEmissiveTextureCoordinateSet,
                };
            }
            if (textureEntry.EmissiveColor != Vector3.Zero || materialDefinition == true)
            {
                result = result with { EmissiveColor = textureEntry.EmissiveColor };
            }
            if (textureEntry.OcclusionTextureId != Guid.Empty)
            {
                result = result with
                {
                    OcclusionTextureId = textureEntry.OcclusionTextureId,
                    OcclusionTextureTransform = textureEntry.OcclusionTextureTransform,
                    OcclusionTextureCoordinateSet = textureEntry.OcclusionTextureCoordinateSet,
                    OcclusionStrength = textureEntry.OcclusionStrength,
                };
            }
            if (textureEntry.PbrMaterialId != Guid.Empty)
            {
                result = result with { PbrMaterialId = textureEntry.PbrMaterialId };
            }
            if (textureEntry.DoubleSided == true)
            {
                result = result with { DoubleSided = true };
            }
            else if (materialDefinition == true)
            {
                result = result with { DoubleSided = textureEntry.DoubleSided };
            }
            if (textureEntry.IsUnlit == true)
            {
                result = result with { IsUnlit = true };
            }
            else if (materialDefinition == true)
            {
                result = result with { IsUnlit = textureEntry.IsUnlit };
            }

            return result;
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
                _terrainRevision++;
                _revision++;
                _staticRevision++;
                _revisionFromTerrain++;
            }
        }

        /// <summary>The agent's region's ground, without a snapshot of the whole scene.</summary>
        public WorldTerrainMaterial TerrainMaterial
        {
            get
            {
                lock (_gate)
                {
                    return _terrainMaterial;
                }
            }
        }

        /// <summary>True while the decoded texture is held.</summary>
        public bool ContainsTexture(Guid textureId)
        {
            lock (_gate)
            {
                return _textures.ContainsKey(textureId);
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
                _terrainRevision++;
                _revision++;
                _staticRevision++;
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

        /// <summary>
        /// Records one connected region's wind lattice. Particles sample the lattice of the region that
        /// owns their emitter; the agent region's entry also becomes the flexible-prim field through
        /// <see cref="SetWind"/>. Wind only drives per-frame simulation, so geometry is not invalidated.
        /// </summary>
        public void SetRegionWind(ulong regionHandle, WorldWindField wind)
        {
            ArgumentNullException.ThrowIfNull(wind);
            if (regionHandle == 0)
            {
                return;
            }

            lock (_gate)
            {
                _regionWinds[regionHandle] = wind;
                _regionWindRevision++;
            }
        }

        /// <summary>Removes a closed region's wind lattice; unknown handles are ignored.</summary>
        public void RemoveRegionWind(ulong regionHandle)
        {
            lock (_gate)
            {
                if (_regionWinds.Remove(regionHandle))
                {
                    _regionWindRevision++;
                }
            }
        }

        /// <summary>
        /// Marks static reflection-probe cubemaps stale. The viewer resets its reflection maps when the
        /// sky/water environment changes (LLEnvironment::setEnvironment / DayTransition::animate,
        /// llenvironment.cpp:1240,2859-2869); the renderer recaptures the probes' six faces once after
        /// the change settles. Probe capture is a viewport concern, so no geometry revision changes.
        /// </summary>
        public void MarkProbesStale()
        {
            lock (_gate)
            {
                _probeRevision++;
            }
        }

        /// <summary>Monotonic counter the viewport includes in its probe-capture key.</summary>
        public long GetProbeRevision()
        {
            lock (_gate)
            {
                return _probeRevision;
            }
        }

        /// <summary>
        /// The per-region wind lattices for particles, cached until a region's field changes. Wind
        /// only drives per-frame simulation, so this does not invalidate built geometry.
        /// </summary>
        public IReadOnlyDictionary<ulong, WorldWindField> GetRegionWinds()
        {
            lock (_gate)
            {
                if (_regionWindsSnapshot is null || _regionWindsSnapshotRevision != _regionWindRevision)
                {
                    _regionWindsSnapshot = new Dictionary<ulong, WorldWindField>(_regionWinds);
                    _regionWindsSnapshotRevision = _regionWindRevision;
                }

                return _regionWindsSnapshot;
            }
        }

        /// <summary>The agent region's water height, or null before its handshake or when it has no water.</summary>
        public float? WaterHeight
        {
            get
            {
                lock (_gate)
                {
                    return _waterHeight;
                }
            }
        }

        /// <summary>
        /// Replaces the per-region terrain materials used for neighbour patches. Patches carry the handle of
        /// the simulator that sent them; a region without an entry uses <see cref="SetTerrainMaterial"/>'s
        /// default (the agent region's material).
        /// </summary>
        public void SetTerrainMaterials(IReadOnlyDictionary<ulong, WorldTerrainMaterial> materials)
        {
            ArgumentNullException.ThrowIfNull(materials);
            lock (_gate)
            {
                if (_terrainMaterialsByRegion.Count == materials.Count
                    && materials.All(pair => _terrainMaterialsByRegion.TryGetValue(pair.Key, out var current)
                        && ReferenceEquals(current, pair.Value)) == true)
                {
                    return;
                }

                _terrainMaterialsByRegion.Clear();
                foreach (var pair in materials)
                {
                    _terrainMaterialsByRegion[pair.Key] = pair.Value;
                }

                _terrainRevision++;
                _revision++;
                _staticRevision++;
                _revisionFromTerrain++;
            }
        }

        /// <summary>
        /// Replaces the connected regions' water bodies. Each body is a region-aligned 256 m rectangle at
        /// that simulator's water height; the agent region's height stays in <see cref="SetWaterHeight"/>
        /// for hole water, underwater tests and the water shading uniforms.
        /// </summary>
        public void SetWaterBodies(IReadOnlyList<WorldWaterBody> waterBodies)
        {
            ArgumentNullException.ThrowIfNull(waterBodies);
            lock (_gate)
            {
                if (_waterBodies.Count == waterBodies.Count && _waterBodies.SequenceEqual(waterBodies) == true)
                {
                    return;
                }

                _waterBodies.Clear();
                _waterBodies.AddRange(waterBodies);
                _terrainRevision++;
                _revision++;
                _staticRevision++;
                _revisionFromWater++;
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
                _terrainRevision++;
                _revision++;
                _staticRevision++;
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
                    TouchTextureLocked(textureId);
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
                _activeTextureVersion++;
                if (textureIds is not null && _inactiveEvictedTextures.Count > 0)
                {
                    _inactiveEvictedScratch.Clear();
                    foreach (var textureId in _inactiveEvictedTextures)
                    {
                        if (textureIds.Contains(textureId) == true)
                        {
                            _inactiveEvictedScratch.Add(textureId);
                        }
                    }

                    foreach (var textureId in _inactiveEvictedScratch)
                    {
                        _inactiveEvictedTextures.Remove(textureId);
                        if (_textures.ContainsKey(textureId) == false && _textureReloadRequests.Add(textureId) == true)
                        {
                            _inactiveEvictedReactivated++;
                        }
                    }
                }

                if (textureIds is not null && _deferredTextureIds.Count > 0)
                {
                    // Walk the smaller side: a region defers thousands of ids, a lite frame references hundreds.
                    _inactiveEvictedScratch.Clear();
                    if (_deferredTextureIds.Count <= textureIds.Count)
                    {
                        foreach (var textureId in _deferredTextureIds)
                        {
                            if (textureIds.Contains(textureId) == true)
                            {
                                _inactiveEvictedScratch.Add(textureId);
                            }
                        }
                    }
                    else
                    {
                        foreach (var textureId in textureIds)
                        {
                            if (_deferredTextureIds.Contains(textureId) == true)
                            {
                                _inactiveEvictedScratch.Add(textureId);
                            }
                        }
                    }

                    foreach (var textureId in _inactiveEvictedScratch)
                    {
                        _deferredTextureIds.Remove(textureId);
                        if (_textures.ContainsKey(textureId) == false && _textureReloadRequests.Add(textureId) == true)
                        {
                            _deferredTexturesActivated++;
                        }
                    }

                    _inactiveEvictedScratch.Clear();
                }
            }
        }

        /// <summary>
        /// True when the renderer drew a mesh referencing this texture in its last main pass. The
        /// missing-texture scan uses this to avoid re-requesting textures for off-screen objects that
        /// the cache deliberately evicted; reloading those is what turned a busy region into an
        /// evict/re-decode loop.
        /// </summary>
        public bool IsTextureActive(Guid textureId)
        {
            lock (_gate)
            {
                return _activeTextureIds?.Contains(textureId) == true;
            }
        }

        /// <summary>Fills <paramref name="missing"/> with the textures the last main pass drew something with that the scene does not hold.</summary>
        public void CollectMissingActiveTextures(HashSet<Guid> missing)
        {
            ArgumentNullException.ThrowIfNull(missing);
            missing.Clear();
            lock (_gate)
            {
                if (_activeTextureIds is null)
                {
                    return;
                }

                foreach (var textureId in _activeTextureIds)
                {
                    if (textureId != Guid.Empty && _textures.ContainsKey(textureId) == false)
                    {
                        missing.Add(textureId);
                    }
                }
            }
        }

        private bool ApplyTextureCore(long? generation, WorldTextureAsset texture)
        {
            ArgumentNullException.ThrowIfNull(texture);

            // Settle the 1-bit alpha verdict outside the lock (a no-op when the decode worker already
            // read it); the release below drops the RGBA it is computed from.
            _ = texture.IsAlphaMask;
            _ = texture.IsNearlyAlphaMask;
            var isAlphaMask = WorldAlphaCutout.DrawsAsMask(texture);
            // Same for the pick mask kept after the RGBA release (cached on the asset, usually built already
            // by the decode worker).
            var builtPickAlphaMask = texture.Compressed is not null && texture.Rgba.Length > 0
                ? texture.PickAlphaMaskOrBuild()
                : null;

            lock (_gate)
            {
                if (generation.HasValue == true && _generation != generation.Value)
                {
                    return false;
                }

                _inactiveEvictedTextures.Remove(texture.Id);
                _deferredTextureIds.Remove(texture.Id);
                var previousHadAlpha = false;
                var previousWasAlphaMask = false;
                if (_textures.TryGetValue(texture.Id, out var previous) == true)
                {
                    if (ReferenceEquals(previous, texture) || IsSameTextureVersion(previous, texture) == true)
                    {
                        // A textured object update can have several load tasks waiting on the same
                        // shareable download task; prioritize callers receive a fresh `with { Retain = true }`
                        // record. Treating those copies (and a stripped previous entry whose BC payload
                        // and original asset are the same) as new content bumped TextureRevision,
                        // re-released pixels and kicked off a static rebuild per arrival. Keep the
                        // existing resident version and only remember the retain promotion.
                        if (previous.Retain == false && texture.Retain == true)
                        {
                            _textures[texture.Id] = previous with { Retain = true };
                        }
                        TouchTextureLocked(texture.Id);
                        return false;
                    }

                    if (texture.Preview == true
                        && previous.Preview == false
                        && (long)previous.Width * previous.Height >= (long)texture.Width * texture.Height)
                    {
                        // A progressive preview must never replace the whole texture the scene already
                        // shows: a re-request after a cache trim would otherwise blur a sharp surface
                        // until the refinement arrives again.
                        _texturePreviewDowngradesIgnored++;
                        TouchTextureLocked(texture.Id);
                        return false;
                    }

                    if (previous.Retain && !texture.Retain)
                    {
                        texture = texture with { Retain = true };
                    }
                    previousHadAlpha = previous.HasAlpha;
                    previousWasAlphaMask = WorldAlphaCutout.DrawsAsMask(previous);
                    _textureBytes -= previous.RetainedByteCount;
                    if (ReferenceEquals(previous.Compressed, texture.Compressed) == false)
                    {
                        NoteOrphanedChainLocked(texture.Id, previous.Compressed);
                    }
                }

                // A mask verdict change moves faces between the blend and alpha-tested passes, so it
                // invalidates assembled cells exactly like a HasAlpha change.
                if (previousHadAlpha != texture.HasAlpha || previousWasAlphaMask != isAlphaMask)
                {
                    _textureAlphaRevision++;
                    if (texture.HasAlpha)
                    {
                        LogAlphaArrivalLocked(texture.Id);
                    }
                }

                if (texture.Compressed is { } appliedCompressed
                    && WorldTextureCompressionSupport.CanUpload(appliedCompressed.Format)
                    && texture.Rgba.Length > 0
                    && IsTerrainPbrTextureLocked(texture.Id) == false)
                {
                    // glCompressedTexImage2D uploads the BC payload directly. Keep a packed 1-bit
                    // pick mask (the official texture alpha pick test) and drop the RGBA/mips at apply
                    // time rather than after the upload queue drains: a busy region can hold hundreds
                    // of decoded textures that are referenced by built cells but not yet uploaded,
                    // and each one pinned megabytes of LOH.
                    var pickAlphaMask = texture.HasAlpha ? builtPickAlphaMask : texture.PickAlphaMask;
                    texture = texture with
                    {
                        Rgba = [],
                        MipLevels = null,
                        PickAlphaMask = pickAlphaMask,
                    };
                    Interlocked.Increment(ref _releasedTexturePixels);
                }

                _textures[texture.Id] = texture;
                TouchTextureLocked(texture.Id);
                _textureBytes += texture.RetainedByteCount;
                while ((_textures.Count > MaximumTextureCount || _textureBytes > MaximumTextureBytes)
                    && _evictionBlockedActiveVersion != _activeTextureVersion)
                {
                    // Only evict textures no active mesh references. Evicting an active texture made the
                    // renderer's missing-texture sweep re-request and re-decode it immediately: a busy
                    // region whose active set is larger than the byte budget spent all its time in an
                    // evict/reload loop (hundreds of MB/s of decode churn and a multi-GB GC heap).
                    // When every resident texture is active the cache stays over budget until some of
                    // them go out of view; that is bounded by the active set, not by session length.
                    var candidate = Guid.Empty;
                    var node = _textureLru.First;
                    while (node is not null)
                    {
                        var next = node.Next;
                        var textureId = node.Value;
                        if (_textures.TryGetValue(textureId, out var resident) == false)
                        {
                            _textureLru.Remove(node);
                            _textureLruNodes.Remove(textureId);
                            node = next;
                            continue;
                        }

                        if (resident.Retain == false && _activeTextureIds?.Contains(textureId) != true)
                        {
                            candidate = textureId;
                            break;
                        }

                        node = next;
                    }

                    if (candidate == Guid.Empty)
                    {
                        // Every resident texture is active or retained. Rescanning the whole LRU on every
                        // later arrival found nothing either (a busy region applies hundreds per second), so
                        // wait for the renderer's next active set.
                        _evictionBlockedActiveVersion = _activeTextureVersion;
                        break;
                    }

                    RemoveTextureLocked(candidate);
                    NoteInactiveEvictionLocked(candidate);
                    if (_textures.Remove(candidate, out var removed) == true)
                    {
                        _textureBytes -= removed.RetainedByteCount;
                        NoteOrphanedChainLocked(candidate, removed.Compressed);
                        if (removed.HasAlpha == true)
                        {
                            _textureAlphaRevision++;
                        }
                    }
                }

                // Texture arrivals are coalesced separately; they change materials but not geometry.
                _textureRevision++;
                _textureRevisionChanges++;
                LogTextureArrivalLocked(texture.Id);
                LibFopSLop.Avalonia.Services.TextureLoadTrace.Applied(texture.Id);
                return true;
            }
        }

        /// <summary>
        /// True when <paramref name="incoming"/> carries the same decoded payload as the resident
        /// texture, including the common service-copy case (`with { Retain = true }`) and re-applying
        /// the original asset over an entry whose RGBA/mips were released after BC compression.
        /// </summary>
        private static bool IsSameTextureVersion(WorldTextureAsset previous, WorldTextureAsset incoming)
        {
            if (previous.Width != incoming.Width
                || previous.Height != incoming.Height
                || previous.HasAlpha != incoming.HasAlpha
                || ReferenceEquals(previous.Compressed, incoming.Compressed) == false)
            {
                return false;
            }

            if (previous.Rgba.Length == 0 && previous.Compressed is not null)
            {
                // ApplyTexture released the CPU pixels because the BC payload is resident; the
                // original asset (which still carries RGBA/mips) is the same version of that payload.
                return true;
            }

            return ReferenceEquals(previous.Rgba, incoming.Rgba)
                && ReferenceEquals(previous.MipLevels, incoming.MipLevels)
                && ReferenceEquals(previous.PickAlphaMask, incoming.PickAlphaMask);
        }

        /// <summary>
        /// Memory-budget trim: evicts least-recently-used textures that are neither retained (avatar
        /// bakes, prioritized loads) nor drawn by the renderer's last main pass until
        /// <see cref="TextureBytes"/> is at or below <paramref name="targetBytes"/>. Drawn textures are
        /// never evicted (the missing-texture sweep would re-request them at once, the old evict/reload
        /// loop). Nothing is evicted before the renderer has reported its active set. Returns the bytes
        /// released.
        /// </summary>
        public long TrimInactiveTextures(long targetBytes, long timestamp = 0, double minimumInactiveSeconds = 0)
        {
            lock (_gate)
            {
                if (_activeTextureIds is null || _textureBytes <= targetBytes)
                {
                    return 0;
                }

                var graceTicks = (long)(Math.Max(0, minimumInactiveSeconds) * Stopwatch.Frequency);

                long released = 0;
                var evicted = 0;
                var alphaChanged = false;
                var node = _textureLru.First;
                while (node is not null && _textureBytes > targetBytes)
                {
                    var next = node.Next;
                    var textureId = node.Value;
                    if (_textures.TryGetValue(textureId, out var resident) == false)
                    {
                        _textureLru.Remove(node);
                        _textureLruNodes.Remove(textureId);
                    }
                    else if (resident.Retain == false
                        && _activeTextureIds.Contains(textureId) == false
                        // A released payload frees nothing here, and evicting the record would make the
                        // next sighting reload a texture the GPU may still hold.
                        && resident.Compressed is not { IsReleased: true }
                        && IsPastTrimGraceLocked(textureId, timestamp, graceTicks) == true)
                    {
                        _textureLru.Remove(node);
                        _textureLruNodes.Remove(textureId);
                        _textures.Remove(textureId);
                        _textureInactiveSince.Remove(textureId);
                        NoteInactiveEvictionLocked(textureId);
                        NoteOrphanedChainLocked(textureId, resident.Compressed);
                        _textureBytes -= resident.RetainedByteCount;
                        released += resident.RetainedByteCount;
                        evicted++;
                        alphaChanged |= resident.HasAlpha;
                    }

                    node = next;
                }

                if (evicted > 0)
                {
                    _textureRevision++;
                    _textureRevisionChanges++;
                    if (alphaChanged == true)
                    {
                        _textureAlphaRevision++;
                    }
                }

                return released;
            }
        }

        /// <summary>
        /// Seconds a texture must have been held undrawn before a Critical memory trim may drop it. Every texture
        /// arrives undrawn: its mesh still has to be rebuilt with it and uploaded before a frame lists it as
        /// active, so without the grace a process above its budget could drop an arrival on the next 4 s trim and
        /// load it again when its mesh was drawn. (Measured live with the grace, budget below the process floor:
        /// 258 MB trimmed in four minutes and only 22 textures came back, so nearly all of that volume is demand
        /// for surfaces that are never drawn, not this race.)
        /// </summary>
        internal const double CriticalTrimGraceSeconds = 6.0;

        // True once the texture has been seen undrawn for the grace; the first sighting starts its clock, which
        // is the one the idle inactive eviction uses (and clears when the texture is drawn).
        private bool IsPastTrimGraceLocked(Guid textureId, long timestamp, long graceTicks)
        {
            if (graceTicks <= 0)
            {
                return true;
            }

            ref var since = ref CollectionsMarshal.GetValueRefOrAddDefault(_textureInactiveSince, textureId, out var seen);
            if (seen == false)
            {
                since = timestamp;
                return false;
            }

            return timestamp - since >= graceTicks;
        }

        /// <summary>
        /// The renderer deleted these textures from the GPU. A record whose payload was released after upload
        /// now holds nothing usable (no pixels, no GPU copy), so drop it unless the last frame drew it or it is
        /// retained; the next sighting loads it again through the texture service and the disk cache. Without
        /// this the released records grew without bound across teleports. Returns the number dropped.
        /// </summary>
        public int ForgetEvictedTextures(IEnumerable<Guid> textureIds)
        {
            lock (_gate)
            {
                var dropped = 0;
                var alphaChanged = false;
                foreach (var textureId in textureIds)
                {
                    if (_textures.TryGetValue(textureId, out var resident) == false
                        || resident.Retain == true
                        || resident.Compressed is not { IsReleased: true }
                        || _activeTextureIds?.Contains(textureId) == true)
                    {
                        continue;
                    }

                    _textures.Remove(textureId);
                    NoteInactiveEvictionLocked(textureId);
                    if (_textureLruNodes.Remove(textureId, out var node) == true)
                    {
                        _textureLru.Remove(node);
                    }

                    _textureBytes -= resident.RetainedByteCount;
                    alphaChanged |= resident.HasAlpha;
                    dropped++;
                }

                if (dropped > 0)
                {
                    _textureRevision++;
                    _textureRevisionChanges++;
                    if (alphaChanged == true)
                    {
                        _textureAlphaRevision++;
                    }

                    _releasedTextureRecordsDropped += dropped;
                }

                return dropped;
            }
        }

        private long _releasedTextureRecordsDropped;

        /// <summary>
        /// Lock-free read of the counter that advances only when a texture's alpha state changes (an arrival
        /// with alpha, or a mask verdict change); most arrivals are opaque and leave it alone.
        /// </summary>
        /// <summary>Textures are told apart into masks and blends by another rule now: every material is resolved again.</summary>
        public void NoteAlphaRuleChanged()
        {
            lock (_gate)
            {
                _textureRevision++;
                _textureAlphaRevision++;
                _textureRevisionChanges++;
                InvalidateTextureArrivalCursorsLocked();
            }

            InvalidateAllStaticCells();
        }

        public long CurrentTextureAlphaRevision => Volatile.Read(ref _textureAlphaRevision);

        /// <summary>The live <see cref="WorldSceneSnapshot.FrameOrigin"/>: the sum of every TranslateAll offset.</summary>
        public Vector3 CurrentFrameOrigin
        {
            get
            {
                lock (_gate)
                {
                    return _frameOrigin;
                }
            }
        }

        // Ids of textures that arrived with alpha (or changed mask verdict), in arrival order, for the renderer's
        // in-place batch alpha refresh. _alphaArrivalBase is the cursor value of the first logged entry.
        // Every applied texture, for the renderer's upload refill (CollectTextureArrivals): it checks only what arrived
        // instead of resolving every active texture each frame.
        private const int MaximumTextureArrivalLog = 8192;
        private readonly List<Guid> _textureArrivalLog = [];
        private long _textureArrivalBase;

        private void LogTextureArrivalLocked(Guid id)
        {
            if (_textureArrivalLog.Count >= MaximumTextureArrivalLog)
            {
                var drop = MaximumTextureArrivalLog / 2;
                _textureArrivalLog.RemoveRange(0, drop);
                _textureArrivalBase += drop;
            }

            _textureArrivalLog.Add(id);
        }

        /// <summary>A scene clear: outstanding cursors become invalid, so their owners re-check everything.</summary>
        private void InvalidateTextureArrivalCursorsLocked()
        {
            _textureArrivalBase += _textureArrivalLog.Count + 1;
            _textureArrivalLog.Clear();
        }

        /// <summary>
        /// Adds the ids of textures applied since <paramref name="cursor"/> and returns the new cursor. A negative
        /// cursor returns the current end without adding anything; -1 means entries after the cursor were trimmed or
        /// the scene was cleared, so the caller must re-check everything.
        /// </summary>
        public long CollectTextureArrivals(long cursor, HashSet<Guid> into)
        {
            lock (_gate)
            {
                var end = _textureArrivalBase + _textureArrivalLog.Count;
                if (cursor < _textureArrivalBase)
                {
                    return cursor < 0 ? end : -1;
                }

                for (var index = (int)(cursor - _textureArrivalBase); index < _textureArrivalLog.Count; index++)
                {
                    into.Add(_textureArrivalLog[index]);
                }

                return end;
            }
        }

        private const int MaximumAlphaArrivalLog = 4096;
        private readonly List<Guid> _alphaArrivalLog = [];
        private long _alphaArrivalBase;

        private void LogAlphaArrivalLocked(Guid id)
        {
            if (_alphaArrivalLog.Count >= MaximumAlphaArrivalLog)
            {
                var drop = MaximumAlphaArrivalLog / 2;
                _alphaArrivalLog.RemoveRange(0, drop);
                _alphaArrivalBase += drop;
            }

            _alphaArrivalLog.Add(id);
        }

        /// <summary>
        /// Adds the ids of textures that arrived with alpha since <paramref name="cursor"/> and returns the new
        /// cursor. Returns -1 (and adds nothing) when entries after the cursor were already trimmed, in which case
        /// the caller must re-check everything.
        /// </summary>
        public long CollectAlphaArrivals(long cursor, HashSet<Guid> into)
        {
            lock (_gate)
            {
                var end = _alphaArrivalBase + _alphaArrivalLog.Count;
                if (cursor < _alphaArrivalBase)
                {
                    return cursor < 0 ? end : -1;
                }

                for (var index = (int)(cursor - _alphaArrivalBase); index < _alphaArrivalLog.Count; index++)
                {
                    into.Add(_alphaArrivalLog[index]);
                }

                return end;
            }
        }
        private long _activeTextureVersion;
        private long _evictionBlockedActiveVersion = -1;

        /// <summary>Released-payload records dropped after the GPU evicted their texture.</summary>
        public long ReleasedTextureRecordsDropped => Interlocked.Read(ref _releasedTextureRecordsDropped);

        /// <summary>
        /// False keeps an idle-evicted texture's compressed chain alive for whoever else holds the asset
        /// (env <c>LIBFOPSLOP_EVICTED_TEXTURE_CHAINS=keep</c>, for A/B runs).
        /// </summary>
        public bool ReleaseEvictedTextureChains { get; set; } =
            Environment.GetEnvironmentVariable("LIBFOPSLOP_EVICTED_TEXTURE_CHAINS") != "keep";

        // Idle inactive eviction: when each held, reloadable, undrawn texture was first seen undrawn (Stopwatch ticks).
        private readonly Dictionary<Guid, long> _textureInactiveSince = new();
        private readonly List<Guid> _idleInactiveScratch = [];
        private long _idleInactiveTexturesEvicted;
        private long _idleInactiveTextureBytesEvicted;

        /// <summary>Textures dropped by <see cref="EvictIdleInactiveTextures"/>.</summary>
        public long IdleInactiveTexturesEvicted => Interlocked.Read(ref _idleInactiveTexturesEvicted);

        /// <summary>Bytes released by <see cref="EvictIdleInactiveTextures"/>.</summary>
        public long IdleInactiveTextureBytesEvicted => Interlocked.Read(ref _idleInactiveTextureBytesEvicted);

        /// <summary>
        /// Drops the held payload of every reloadable texture that no active mesh has referenced for
        /// <paramref name="idleSeconds"/> (official parity: <c>LLViewerTextureList::updateImageDecodePriority</c>
        /// destroys a texture's saved raw image after 20 s without a reference, llviewertexturelist.cpp:1039).
        /// Texture demand loads anything on screen-sized objects, including avatars drawn as impostor cards and
        /// culled linksets, and those payloads were never uploaded, so they never hit the post-upload release
        /// (London City: ~220 MB). The record is evicted like a budget trim: the inactive-evicted gate keeps object
        /// updates from reloading it until an active mesh references it, then <see cref="SetActiveTextureIds"/>
        /// queues a reload from the disk cache. The alpha revision is not advanced: no assembled cell draws an
        /// inactive texture, and its return re-applies the alpha verdict. Called every few seconds; returns the
        /// bytes released.
        /// <para>
        /// The compressed chain is dropped in place as well. Removing the record alone released nothing while
        /// anything else still held the asset: every built mesh keeps the texture map of the snapshot it was
        /// built from, and the texture service keeps its completed result (London City lite, two traverses:
        /// 262 MB of compressed chains alive against the 63 MB the scene counted, 156 MB of it reachable only
        /// through meshes' old maps). The caller is the render thread, the only reader that uploads a chain,
        /// so no upload sees it half released; <see cref="TexturePayloadReleased"/> lets the service drop its copy.
        /// </para>
        /// </summary>
        public long EvictIdleInactiveTextures(long timestamp, double idleSeconds)
        {
            List<Guid>? chainsReleased = null;
            long result;
            lock (_gate)
            {
                result = EvictIdleInactiveTexturesLocked(timestamp, idleSeconds, ref chainsReleased);
                ReleaseOrphanedChainsLocked(ref chainsReleased);
            }

            if (chainsReleased is not null)
            {
                var handler = TexturePayloadReleased;
                foreach (var textureId in chainsReleased)
                {
                    handler?.Invoke(textureId);
                }
            }

            return result;
        }

        // Compressed chains whose record left the scene (memory trim, store limit) or was replaced by another version. A
        // built mesh still holds them through its snapshot's texture map. Weak: a chain nobody else holds just goes.
        private readonly List<(Guid Id, WeakReference<WorldCompressedTexture> Chain)> _orphanedChains = [];
        private long _orphanedChainsReleased;
        private long _orphanedChainBytesReleased;

        /// <summary>Chains of dropped or replaced records released in place, and their bytes.</summary>
        public (long Count, long Bytes) OrphanedChainsReleased =>
            (Interlocked.Read(ref _orphanedChainsReleased), Interlocked.Read(ref _orphanedChainBytesReleased));

        /// <summary>
        /// Remembers a chain to release. The memory trim runs on a timer thread, where an upload could be reading it, so the
        /// render thread does it (<see cref="EvictIdleInactiveTextures"/>). Caller holds <see cref="_gate"/>.
        /// </summary>
        private void NoteOrphanedChainLocked(Guid textureId, WorldCompressedTexture? chain)
        {
            if (ReleaseEvictedTextureChains == false
                || chain is null or { IsReleased: true }
                || _reloadableTextureIds.Contains(textureId) == false)
            {
                return;
            }

            _orphanedChains.Add((textureId, new WeakReference<WorldCompressedTexture>(chain)));
        }

        /// <summary>
        /// Releases the noted chains. One that is in the scene again is dropped from the list; one whose texture is drawn
        /// without a scene record waits, because the renderer uploads it from the mesh's map.
        /// </summary>
        private void ReleaseOrphanedChainsLocked(ref List<Guid>? chainsReleased)
        {
            var kept = 0;
            for (var index = 0; index < _orphanedChains.Count; index++)
            {
                var entry = _orphanedChains[index];
                if (entry.Chain.TryGetTarget(out var chain) == false || chain.IsReleased == true)
                {
                    continue;
                }

                var held = _textures.TryGetValue(entry.Id, out var current);
                if (held == true && ReferenceEquals(current!.Compressed, chain) == true)
                {
                    continue;
                }

                if (IsTerrainPbrTextureLocked(entry.Id) == true
                    || (held == false && _activeTextureIds?.Contains(entry.Id) == true))
                {
                    _orphanedChains[kept++] = entry;
                    continue;
                }

                _orphanedChainBytesReleased += chain.ReleaseLevels();
                _orphanedChainsReleased++;
                (chainsReleased ??= []).Add(entry.Id);
            }

            _orphanedChains.RemoveRange(kept, _orphanedChains.Count - kept);
        }

        private long _idleInactiveChainsReleased;
        private long _idleInactiveChainBytesReleased;

        /// <summary>Compressed chains <see cref="EvictIdleInactiveTextures"/> dropped in place, and their bytes.</summary>
        public (long Count, long Bytes) IdleInactiveChainsReleased =>
            (Interlocked.Read(ref _idleInactiveChainsReleased), Interlocked.Read(ref _idleInactiveChainBytesReleased));

        private long EvictIdleInactiveTexturesLocked(long timestamp, double idleSeconds, ref List<Guid>? chainsReleased)
        {
            {
                var active = _activeTextureIds;
                if (active is null || idleSeconds <= 0)
                {
                    return 0;
                }

                var scratch = _idleInactiveScratch;
                scratch.Clear();
                foreach (var pair in _textureInactiveSince)
                {
                    if (active.Contains(pair.Key) == true || _textures.ContainsKey(pair.Key) == false)
                    {
                        scratch.Add(pair.Key);
                    }
                }

                foreach (var textureId in scratch)
                {
                    _textureInactiveSince.Remove(textureId);
                }

                scratch.Clear();
                var idleTicks = (long)(idleSeconds * Stopwatch.Frequency);
                foreach (var pair in _textures)
                {
                    var texture = pair.Value;
                    if (texture.Retain == true
                        || texture.RetainedByteCount == 0
                        || texture.Compressed is { IsReleased: true }
                        || active.Contains(pair.Key) == true
                        || _reloadableTextureIds.Contains(pair.Key) == false
                        || IsTerrainPbrTextureLocked(pair.Key) == true)
                    {
                        continue;
                    }

                    if (_textureInactiveSince.TryGetValue(pair.Key, out var since) == false)
                    {
                        _textureInactiveSince[pair.Key] = timestamp;
                    }
                    else if (timestamp - since >= idleTicks)
                    {
                        scratch.Add(pair.Key);
                    }
                }

                long released = 0;
                foreach (var textureId in scratch)
                {
                    var texture = _textures[textureId];
                    _textures.Remove(textureId);
                    _textureInactiveSince.Remove(textureId);
                    NoteInactiveEvictionLocked(textureId);
                    if (_textureLruNodes.Remove(textureId, out var node) == true)
                    {
                        _textureLru.Remove(node);
                    }

                    _textureBytes -= texture.RetainedByteCount;
                    released += texture.RetainedByteCount;
                    if (ReleaseEvictedTextureChains == true && texture.Compressed is { IsReleased: false } compressed)
                    {
                        _idleInactiveChainBytesReleased += compressed.ReleaseLevels();
                        _idleInactiveChainsReleased++;
                        (chainsReleased ??= []).Add(textureId);
                    }
                }

                if (scratch.Count > 0)
                {
                    // Snapshots and the demand scan key on this; the static build reuses every cell by serial.
                    _textureRevision++;
                    _textureRevisionChanges++;
                    _idleInactiveTexturesEvicted += scratch.Count;
                    _idleInactiveTextureBytesEvicted += released;
                }

                scratch.Clear();
                return released;
            }
        }

        /// <summary>Texture records currently held (resident payloads and released records).</summary>
        public int TextureRecordCount
        {
            get
            {
                lock (_gate)
                {
                    return _textures.Count;
                }
            }
        }

        /// <summary>Marks a texture as most recently used. Caller holds <see cref="_gate"/>.</summary>
        private void TouchTextureLocked(Guid textureId)
        {
            if (_textureLruNodes.TryGetValue(textureId, out var node) == true)
            {
                _textureLru.Remove(node);
                _textureLru.AddLast(node);
                return;
            }

            _textureLruNodes[textureId] = _textureLru.AddLast(textureId);
        }

        /// <summary>Removes a texture from the usage list. Caller holds <see cref="_gate"/>.</summary>
        private void RemoveTextureLocked(Guid textureId)
        {
            if (_textureLruNodes.Remove(textureId, out var node) == true)
            {
                _textureLru.Remove(node);
            }
        }

        /// <summary>
        /// Drops one uploaded texture so the next demand/missing-texture pass re-requests and re-uploads
        /// it (LLVOAvatar::reloadAvatar's restart_texture_fetch). Meshes keep referencing the id.
        /// </summary>
        public bool ForgetTexture(Guid textureId)
        {
            lock (_gate)
            {
                RemoveTextureLocked(textureId);
                if (_textures.Remove(textureId, out var removed) == false)
                {
                    return false;
                }

                _textureBytes -= removed.RetainedByteCount;
                _textureRevision++;
                if (removed.HasAlpha == true)
                {
                    _textureAlphaRevision++;
                }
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

                WorldSurfaceMaterial.FillGaps(materials);
                var withOverrides = current with { FaceMaterials = Array.AsReadOnly(materials) };
                _objects[objectId] = withOverrides;
                _objectsVersion++;
                if (IsAvatarOrAttachmentLocked(current))
                {
                    BumpWornGeometryLocked(current, withOverrides, AvatarGeometryBumpCause.Materials);
                }
                else
                {
                    _revision++;
                    _revisionFromFaceMaterials++;
                    NoteObjectBuiltDifferentlyLocked(current);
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

                if (current.FaceMaterials.SequenceEqual(materials))
                {
                    // Repeated asset resolutions can re-apply the same material values (for example a
                    // cached GLTF/legacy material fetched again during an update burst). Treat equal
                    // values as a no-op so they do not bump the static or avatar geometry revision.
                    return false;
                }

                var withMaterials = current with { FaceMaterials = materials };
                _objects[objectId] = withMaterials;
                _objectsVersion++;
                if (IsAvatarOrAttachmentLocked(current))
                {
                    BumpWornGeometryLocked(current, withMaterials, AvatarGeometryBumpCause.Materials);
                }
                else
                {
                    _revision++;
                    _revisionFromFaceMaterials++;
                    NoteObjectBuiltDifferentlyLocked(current);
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
                _spinStates.Clear();
                _objectsVersion++;
                _objectIdsByLocalId.Clear();
                _childIdsByParentLocalId.Clear();
                _flexibleObjectCount = 0;
                _avatarCount = 0;
                _avatarIds.Clear();
                _movingObjectIds.Clear();
                _restyledObjectIds.Clear();
                _restyleBursts.Clear();
                foreach (var worldObject in objects)
                {
                    // MovingSinceRevision is expressed in the source scene's revision timeline. Objects replaced from
                    // a captured scene (the offline fixture) can carry a revision this scene has never reached, which
                    // would keep them out of the dynamic build forever. Replacing a scene makes every moving object
                    // "moving since before" any revision this scene will publish.
                    var stored = worldObject.IsApart
                        ? worldObject with { MovingSinceRevision = 0 }
                        : worldObject;
                    _objects[stored.Id] = stored;
                    _objectsVersion++;
                    _objectIdsByLocalId[stored.LocalId] = stored.Id;
                    AddChildLocked(stored.ParentLocalId, stored.Id);
                    if (WorldVolumeMeshBuilder.IsFlexible(stored))
                    {
                        _flexibleObjectCount++;
                    }
                    if (stored.Shape == WorldPrimitiveShape.Avatar)
                    {
                        _avatarCount++;
                        _avatarIds.Add(stored.Id);
                    }
                    if (stored.IsMoving == true)
                    {
                        _movingObjectIds.Add(stored.Id);
                    }
                    if (stored.IsRestyled)
                    {
                        _restyledObjectIds.Add(stored.Id);
                    }
                }

                MarkAllStaticCellsLocked();
                _revision++;
                _staticRevision++;
                _revisionFromReplace++;
                _objectTransformVersion++;
            }
        }

        /// <summary>
        /// Shifts every unparented object and every terrain patch by a Second Life region-space offset.
        /// A region crossing re-bases the already-streamed world into the new region's frame this way
        /// instead of clearing it: a simulator does not resend terrain it already delivered to the agent
        /// as a child, so clearing on entry left the border world empty until something re-streamed it.
        /// Linked children store linkset-local positions and follow their translated roots.
        /// </summary>
        public void TranslateAll(Vector3 offset)
        {
            if (offset == Vector3.Zero)
            {
                return;
            }

            lock (_gate)
            {
                MarkAllStaticCellsLocked();
                _frameOrigin += offset;
                var roots = new List<Guid>(_objects.Count);
                foreach (var pair in _objects)
                {
                    if (pair.Value.ParentLocalId == 0)
                    {
                        roots.Add(pair.Key);
                    }
                }

                foreach (var id in roots)
                {
                    var worldObject = _objects[id];
                    _objects[id] = worldObject with { Position = worldObject.Position + offset };
                    _objectsVersion++;
                }

                if (_terrain.Count > 0)
                {
                    var shifted = new Dictionary<(int X, int Y), WorldTerrainPatch>(_terrain.Count);
                    foreach (var patch in _terrain.Values)
                    {
                        var size = Math.Max(1, patch.Size);
                        var shiftedPatch = patch with
                        {
                            PatchX = patch.PatchX + (int)MathF.Round(offset.X / size),
                            PatchY = patch.PatchY + (int)MathF.Round(offset.Y / size),
                        };
                        shifted[(shiftedPatch.PatchX, shiftedPatch.PatchY)] = shiftedPatch;
                    }

                    _terrain.Clear();
                    foreach (var pair in shifted)
                    {
                        _terrain[pair.Key] = pair.Value;
                    }

                    _terrainRevision++;
                    _revisionFromTerrain++;
                }

                _revision++;
                _staticRevision++;
                _revisionFromReplace++;
                _objectTransformVersion++;
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                MarkAllStaticCellsLocked();
                _objects.Clear();
                _spinStates.Clear();
                _objectsVersion++;
                _objectIdsByLocalId.Clear();
                _childIdsByParentLocalId.Clear();
                _flexibleObjectCount = 0;
                _avatarCount = 0;
                _avatarIds.Clear();
                _movingObjectIds.Clear();
                _restyledObjectIds.Clear();
                _restyleBursts.Clear();
                _terrain.Clear();
                _waterBodies.Clear();
                _terrainMaterialsByRegion.Clear();
                _textures.Clear();
                _textureLru.Clear();
                _textureLruNodes.Clear();
                _avatarGeometry.Clear();
                // New ones: the renderer may be reading those that were published
                _avatarAttachmentTransforms = [];
                _avatarAttachmentLocalTransforms = [];
                _avatarAttachmentSkins.Clear();
                Volatile.Write(ref _avatarSkinFrame, WorldAvatarSkinFrame.Empty);
                BumpAllAvatarGeometryLocked(AvatarGeometryBumpCause.Bulk);
                _textureBytes = 0;
                _terrainMaterial = WorldTerrainMaterial.Default;
                _waterHeight = null;
                _wind = WorldWindField.Default;
                _regionWinds.Clear();
                _regionWindsSnapshot = null;
                _regionWindRevision++;
                _probeRevision++;
                _generation++;
                _terrainRevision++;
                _revision++;
                _staticRevision++;
                _revisionFromClear++;
                _textureRevision++;
                _textureAlphaRevision++;
                _textureRevisionChanges++;
                InvalidateTextureArrivalCursorsLocked();
                // Without a view nobody asks for the next one, and these would keep the whole old scene
                _cachedStaticSnapshot = null;
                _hasCachedStatic = false;
                _cachedFullSnapshot = null;
                _hasCachedFull = false;
                _snapshotObjectsCache = null;
            }
        }

        /// <summary>
        /// Clears the scene for a region transition but keeps the local avatar and its worn linksets until the new
        /// region resends them. A crossing arrives as a blank region, and without this the avatar renders without its
        /// clothing from the moment the old region's objects are dropped until InitializeOutfit rezzes the COF
        /// attachments in the new region. The preserved objects are moved into a local-id range the new region cannot
        /// allocate, so its own local-id mappings never collide with them; the first update that carries the same
        /// object id replaces the preserved copy.
        /// </summary>
        public void ClearPreservingSelfAvatar(Guid selfAvatarId)
        {
            lock (_gate)
            {
                var preservedObjects = new List<WorldSceneObject>();
                WorldAvatarGeometry? preservedAvatarGeometry = null;
                if (selfAvatarId != Guid.Empty && _objects.Count > 0)
                {
                    var objectsByLocalId = new Dictionary<uint, WorldSceneObject>(_objects.Count);
                    foreach (var worldObject in _objects.Values)
                    {
                        objectsByLocalId[worldObject.LocalId] = worldObject;
                    }

                    foreach (var worldObject in _objects.Values)
                    {
                        if (worldObject.Id == selfAvatarId
                            || (WorldAttachmentHierarchy.TryFindAvatarAncestor(worldObject, objectsByLocalId, out var avatar)
                                && avatar.Id == selfAvatarId))
                        {
                            preservedObjects.Add(worldObject);
                        }
                    }

                    _avatarGeometry.TryGetValue(selfAvatarId, out preservedAvatarGeometry);
                }

                var preservedAttachmentTransforms = new Dictionary<Guid, Matrix4x4>();
                var preservedAttachmentLocalTransforms = new Dictionary<Guid, Matrix4x4>();
                var preservedAttachmentSkins = new Dictionary<Guid, Matrix4x4[]>();
                var preservedTextureIds = new HashSet<Guid>();
                foreach (var worldObject in preservedObjects)
                {
                    if (_avatarAttachmentTransforms.TryGetValue(worldObject.Id, out var attachmentTransform))
                    {
                        preservedAttachmentTransforms[worldObject.Id] = attachmentTransform;
                    }
                    if (_avatarAttachmentLocalTransforms.TryGetValue(worldObject.Id, out var attachmentLocalTransform))
                    {
                        preservedAttachmentLocalTransforms[worldObject.Id] = attachmentLocalTransform;
                    }
                    if (_avatarAttachmentSkins.TryGetValue(worldObject.Id, out var attachmentSkins))
                    {
                        preservedAttachmentSkins[worldObject.Id] = attachmentSkins;
                    }

                    CollectTextureIds(worldObject.FaceMaterials, preservedTextureIds);
                    if (worldObject.Geometry is { } geometry)
                    {
                        CollectTextureIds(geometry.Materials, preservedTextureIds);
                    }
                    if (worldObject.LightImage is { } lightImage)
                    {
                        AddTextureId(lightImage.TextureId, preservedTextureIds);
                    }
                    if (worldObject.Particles is { } particles)
                    {
                        AddTextureId(particles.TextureId, preservedTextureIds);
                    }
                }

                var preservedTextures = new List<WorldTextureAsset>(preservedTextureIds.Count);
                foreach (var textureId in preservedTextureIds)
                {
                    if (_textures.TryGetValue(textureId, out var texture))
                    {
                        preservedTextures.Add(texture);
                    }
                }

                Clear();

                if (preservedObjects.Count > 0)
                {
                    // Move the preserved subtree above the range region local ids use (they arrive as 32-bit
                    // simulator indices) so new-region objects cannot steal their mappings.
                    var remappedLocalIds = new Dictionary<uint, uint>(preservedObjects.Count);
                    var nextLocalId = uint.MaxValue;
                    foreach (var worldObject in preservedObjects)
                    {
                        remappedLocalIds[worldObject.LocalId] = nextLocalId--;
                    }

                    foreach (var worldObject in preservedObjects)
                    {
                        var preserved = worldObject with
                        {
                            SimulatorLocalId = worldObject.SimulatorLocalId,
                            LocalId = remappedLocalIds[worldObject.LocalId],
                            ParentLocalId = worldObject.ParentLocalId != 0
                                && remappedLocalIds.TryGetValue(worldObject.ParentLocalId, out var parentLocalId)
                                ? parentLocalId
                                : worldObject.ParentLocalId,
                        };
                        _objects[preserved.Id] = preserved;
                        _objectsVersion++;
                        _objectIdsByLocalId[preserved.LocalId] = preserved.Id;
                        AddChildLocked(preserved.ParentLocalId, preserved.Id);
                        if (WorldVolumeMeshBuilder.IsFlexible(preserved))
                        {
                            _flexibleObjectCount++;
                        }
                        if (preserved.Shape == WorldPrimitiveShape.Avatar)
                        {
                            _avatarCount++;
                            _avatarIds.Add(preserved.Id);
                        }
                        if (preserved.IsMoving == true)
                        {
                            _movingObjectIds.Add(preserved.Id);
                        }
                        if (preserved.IsRestyled)
                        {
                            _restyledObjectIds.Add(preserved.Id);
                        }
                    }

                    if (preservedAvatarGeometry is not null)
                    {
                        _avatarGeometry[selfAvatarId] = preservedAvatarGeometry;
                    }

                    foreach (var pair in preservedAttachmentTransforms)
                    {
                        _avatarAttachmentTransforms[pair.Key] = pair.Value;
                    }
                    foreach (var pair in preservedAttachmentLocalTransforms)
                    {
                        _avatarAttachmentLocalTransforms[pair.Key] = pair.Value;
                    }
                    foreach (var pair in preservedAttachmentSkins)
                    {
                        _avatarAttachmentSkins[pair.Key] = pair.Value;
                    }

                    foreach (var texture in preservedTextures)
                    {
                        _textures[texture.Id] = texture;
                        TouchTextureLocked(texture.Id);
                        _textureBytes += texture.RetainedByteCount;
                    }

                    MarkAllStaticCellsLocked();
                    BumpAllAvatarGeometryLocked(AvatarGeometryBumpCause.Bulk);
                    _revision++;
                    _staticRevision++;
                }
            }
        }

        private static void CollectTextureIds(
            IReadOnlyList<WorldSurfaceMaterial> materials,
            HashSet<Guid> textureIds)
        {
            foreach (var material in materials)
            {
                AddTextureId(material.TextureId, textureIds);
                AddTextureId(material.NormalTextureId, textureIds);
                AddTextureId(material.SpecularTextureId, textureIds);
                AddTextureId(material.PbrMetallicRoughnessTextureId, textureIds);
                AddTextureId(material.PbrEmissiveTextureId, textureIds);
                AddTextureId(material.OcclusionTextureId, textureIds);
            }
        }

        private static void AddTextureId(Guid textureId, HashSet<Guid> textureIds)
        {
            if (textureId != Guid.Empty)
            {
                textureIds.Add(textureId);
            }
        }

        /// <summary>
        /// Diagnostics: copies the texture cache without capturing objects, terrain or attachment state.
        /// Used by <c>GET /textures</c> so an agent can inspect residency, demand and preview state.
        /// </summary>
        public WorldTextureAsset[] CaptureTextureAssets()
        {
            lock (_gate)
            {
                return _textures.Values.ToArray();
            }
        }

        public WorldSceneSnapshot Capture(bool includeAttachmentState = true)
        {
            lock (_gate)
            {
                var key = CaptureKeyLocked();
                if (includeAttachmentState == true)
                {
                    var fullKey = (key, _attachmentStateVersion);
                    if (_hasCachedFull == true && _cachedFullKey.Equals(fullKey) == true)
                    {
                        return _cachedFullSnapshot!;
                    }

                    if (_hasCachedStatic == false || _cachedStaticKey.Equals(key) == false)
                    {
                        _cachedStaticSnapshot = CreateSnapshotLocked(includeAttachmentState: false);
                        _cachedStaticKey = key;
                        _cachedStaticTimestamp = Stopwatch.GetTimestamp();
                        _cachedStaticAvatarMotionBumps = _avatarMotionBumps;
                        _cachedStaticWorldSpaceDynamicMotionBumps = _worldSpaceDynamicMotionBumps;
                        _hasCachedStatic = true;
                    }

                    // Attachment transforms change every animation tick while objects, terrain and textures
                    // usually do not; a full capture can share the expensive base collections and copy only
                    // the attachment dictionaries.
                    var full = BuildFullSnapshotLocked(_cachedStaticSnapshot!);
                    _cachedFullSnapshot = full;
                    _cachedFullKey = fullKey;
                    _hasCachedFull = true;
                    return full;
                }

                if (_hasCachedStatic == true && _cachedStaticKey.Equals(key) == true)
                {
                    return _cachedStaticSnapshot!;
                }

                var snapshot = CreateSnapshotLocked(includeAttachmentState: false);
                _cachedStaticSnapshot = snapshot;
                _cachedStaticKey = key;
                _cachedStaticTimestamp = Stopwatch.GetTimestamp();
                _cachedStaticAvatarMotionBumps = _avatarMotionBumps;
                _cachedStaticWorldSpaceDynamicMotionBumps = _worldSpaceDynamicMotionBumps;
                _hasCachedStatic = true;
                return snapshot;
            }
        }

        /// <summary>
        /// Capture for the dynamic (flexible/moving/animesh) mesh build. It shares the cached static
        /// collections and copies only the attachment-local transforms the dynamic builder can read
        /// (worn flexible/glTF/animesh attachments) instead of the full 1.3k-entry world+local maps
        /// (~250 KB per flexible rebuild at 6 Hz). Missing entries fall back to the object transform
        /// through <see cref="WorldAttachmentHierarchy.ResolveAvatarLocalTransform"/>.
        /// </summary>
        private bool HasAnimeshChildLocked(WorldSceneObject root, IReadOnlyDictionary<Guid, Matrix4x4[]> animeshPalettes)
        {
            if (root.LocalId == 0 || _childIdsByParentLocalId.TryGetValue(root.LocalId, out var childIds) == false)
            {
                return false;
            }

            foreach (var childId in childIds)
            {
                if (animeshPalettes.ContainsKey(childId) == true)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Appends the linkset whose root is <paramref name="rootId"/>: the root, then its children in the same region.
        /// Second Life linksets are flat, so the children are the root's direct children. No allocation.
        /// </summary>
        public void CollectLinksetMembers(Guid rootId, List<WorldSceneObject> into)
        {
            ArgumentNullException.ThrowIfNull(into);
            lock (_gate)
            {
                if (_objects.TryGetValue(rootId, out var root) == false || root.Shape == WorldPrimitiveShape.Avatar)
                {
                    return;
                }

                into.Add(root);
                if (root.LocalId == 0 || _childIdsByParentLocalId.TryGetValue(root.LocalId, out var childIds) == false)
                {
                    return;
                }

                foreach (var childId in childIds)
                {
                    if (_objects.TryGetValue(childId, out var child)
                        && child.RegionHandle == root.RegionHandle
                        && child.Shape != WorldPrimitiveShape.Avatar)
                    {
                        into.Add(child);
                    }
                }
            }
        }

        public WorldSceneSnapshot CaptureDynamicBuild(IReadOnlyDictionary<Guid, Matrix4x4[]>? animeshPalettes = null)
        {
            lock (_gate)
            {
                var key = CaptureKeyLocked();
                WorldSceneSnapshot basis;
                if (_hasCachedStatic == true && _cachedStaticKey.Equals(key) == true)
                {
                    basis = _cachedStaticSnapshot!;
                }
                else if (CanReuseBasisForMotionLocked(key, requireStillAvatars: false) == true)
                {
                    // Only dead-reckoned poses moved since the cached basis. Moving geometry is model-space and
                    // its transform is resolved from the live scene per draw, so the dynamic build can keep the
                    // basis briefly instead of copying the whole object array (and rebuilding every shared
                    // snapshot index) on each flexible rebuild while any prim is moving.
                    basis = _cachedStaticSnapshot!;
                    _dynamicBasisReuses++;
                }
                else
                {
                    basis = CreateSnapshotLocked(includeAttachmentState: false);
                    _cachedStaticSnapshot = basis;
                    _cachedStaticKey = key;
                    _cachedStaticTimestamp = Stopwatch.GetTimestamp();
                    _cachedStaticAvatarMotionBumps = _avatarMotionBumps;
                    _cachedStaticWorldSpaceDynamicMotionBumps = _worldSpaceDynamicMotionBumps;
                    _hasCachedStatic = true;
                }

                var localTransforms = new Dictionary<Guid, Matrix4x4>();
                if (_avatarAttachmentLocalTransforms.Count > 0)
                {
                    foreach (var pair in _avatarAttachmentLocalTransforms)
                    {
                        if (_objects.TryGetValue(pair.Key, out var worldObject) == false)
                        {
                            continue;
                        }

                        if (WorldAttachmentHierarchy.IsDynamicAttachment(worldObject) == true
                            || (animeshPalettes is { Count: > 0 }
                                && (animeshPalettes.ContainsKey(pair.Key) == true || HasAnimeshChildLocked(worldObject, animeshPalettes) == true)))
                        {
                            // An unrigged worn animesh root still places its rigged children.
                            localTransforms[pair.Key] = pair.Value;
                        }
                    }
                }

                return new WorldSceneSnapshot(
                    basis.Revision,
                    basis.Generation,
                    basis.Objects,
                    basis.Terrain,
                    basis.Textures,
                    basis.TerrainMaterial)
                {
                    WaterHeight = basis.WaterHeight,
                    WaterBodies = basis.WaterBodies,
                    TerrainMaterials = basis.TerrainMaterials,
                    Wind = basis.Wind,
                    AvatarAttachmentTransforms = WorldSceneSnapshot.EmptyTransforms,
                    AvatarAttachmentLocalTransforms = localTransforms,
                    AvatarAttachmentSkins = WorldSceneSnapshot.EmptySkins,
                    TextureRevision = basis.TextureRevision,
                    TextureAlphaRevision = basis.TextureAlphaRevision,
                    AvatarPoses = _avatarSkinFrame.Poses,
                    AvatarPoseLock = AvatarSkinFrameLock,
                    StaticCellSerials = basis.StaticCellSerials,
                    StaticCellEpoch = basis.StaticCellEpoch,
                    FrameOrigin = basis.FrameOrigin,
                    TerrainRevision = basis.TerrainRevision,
                };
            }
        }

        /// <summary>
        /// Capture for the avatar overlay builders (self and remote). They read object records, textures,
        /// rigged skin palettes and published poses, but never the per-attachment world/local transform maps;
        /// skipping those copies avoids reallocating two 1.3k-entry dictionaries on every overlay rebuild.
        /// </summary>
        public WorldSceneSnapshot CaptureAvatarOverlay()
        {
            lock (_gate)
            {
                var key = CaptureKeyLocked();
                WorldSceneSnapshot basis;
                if (_hasCachedStatic == true && _cachedStaticKey.Equals(key) == true)
                {
                    basis = _cachedStaticSnapshot!;
                }
                else if (CanReuseBasisForMotionLocked(key, requireStillAvatars: true) == true)
                {
                    // In-world movers advanced, but nothing worn or carrying a seated avatar did, so the overlay
                    // builders would read identical records from a fresh copy.
                    basis = _cachedStaticSnapshot!;
                    _overlayBasisReuses++;
                }
                else
                {
                    basis = CreateSnapshotLocked(includeAttachmentState: false);
                    _cachedStaticSnapshot = basis;
                    _cachedStaticKey = key;
                    _cachedStaticTimestamp = Stopwatch.GetTimestamp();
                    _cachedStaticAvatarMotionBumps = _avatarMotionBumps;
                    _cachedStaticWorldSpaceDynamicMotionBumps = _worldSpaceDynamicMotionBumps;
                    _hasCachedStatic = true;
                }

                return new WorldSceneSnapshot(
                    basis.Revision,
                    basis.Generation,
                    basis.Objects,
                    basis.Terrain,
                    basis.Textures,
                    basis.TerrainMaterial)
                {
                    WaterHeight = basis.WaterHeight,
                    WaterBodies = basis.WaterBodies,
                    TerrainMaterials = basis.TerrainMaterials,
                    Wind = basis.Wind,
                    AvatarAttachmentTransforms = WorldSceneSnapshot.EmptyTransforms,
                    AvatarAttachmentLocalTransforms = WorldSceneSnapshot.EmptyTransforms,
                    AvatarAttachmentSkins = _avatarAttachmentSkins.Count == 0
                        ? WorldSceneSnapshot.EmptySkins
                        : _avatarAttachmentSkins.ToDictionary(pair => pair.Key, pair => pair.Value),
                    TextureRevision = basis.TextureRevision,
                    TextureAlphaRevision = basis.TextureAlphaRevision,
                    AvatarPoses = _avatarSkinFrame.Poses,
                    AvatarPoseLock = AvatarSkinFrameLock,
                    StaticCellSerials = basis.StaticCellSerials,
                    StaticCellEpoch = basis.StaticCellEpoch,
                    FrameOrigin = basis.FrameOrigin,
                    TerrainRevision = basis.TerrainRevision,
                };
            }
        }

        /// <summary>
        /// Capture only the self avatar and its HUD attachment subtrees for the screen-space HUD
        /// builder. The full Capture() copies every object, texture and avatar skin and was allocating
        /// ~0.5 MB per HUD rebuild in a busy region; the builder only needs these objects.
        /// </summary>
        // Diagnostics: time waiting for the scene lock and holding it in CaptureHud (meshBuilds.hud).
        internal static long HudCaptureWaitTicks;
        internal static long HudCaptureHoldTicks;

        /// <summary>
        /// The avatar's attachment linksets, one tree per attachment root, walked down the child index (no region-wide
        /// scan), plus the decoded textures their faces reference. The complexity notifiers use it at most every few
        /// seconds; null when the avatar is not in the scene.
        /// </summary>
        public WorldAttachmentCapture? CaptureAttachmentTrees(Guid avatarId)
        {
            lock (_gate)
            {
                if (_objects.TryGetValue(avatarId, out var avatar) == false
                    || avatar.Shape != WorldPrimitiveShape.Avatar)
                {
                    return null;
                }

                var trees = new List<WorldAttachmentTree>();
                var textures = new Dictionary<Guid, WorldTextureAsset>();
                if (avatar.LocalId == 0 || _childIdsByParentLocalId.TryGetValue(avatar.LocalId, out var attachmentIds) == false)
                {
                    return new WorldAttachmentCapture(avatar, trees, textures);
                }

                var pending = new Stack<(WorldSceneObject Object, int Depth)>();
                foreach (var attachmentId in attachmentIds)
                {
                    if (_objects.TryGetValue(attachmentId, out var root) == false || root.Shape == WorldPrimitiveShape.Avatar)
                    {
                        continue;
                    }

                    var parts = new List<WorldSceneObject>();
                    pending.Push((root, 1));
                    while (pending.Count > 0)
                    {
                        var (part, depth) = pending.Pop();
                        parts.Add(part);
                        foreach (var material in part.FaceMaterials)
                        {
                            AddCapturedTextureLocked(textures, material.TextureId);
                            AddCapturedTextureLocked(textures, material.NormalTextureId);
                            AddCapturedTextureLocked(textures, material.SpecularTextureId);
                            AddCapturedTextureLocked(textures, material.PbrMetallicRoughnessTextureId);
                            AddCapturedTextureLocked(textures, material.PbrEmissiveTextureId);
                            AddCapturedTextureLocked(textures, material.OcclusionTextureId);
                        }

                        if (depth >= 16
                            || part.LocalId == 0
                            || _childIdsByParentLocalId.TryGetValue(part.LocalId, out var childIds) == false)
                        {
                            continue;
                        }

                        foreach (var childId in childIds)
                        {
                            if (_objects.TryGetValue(childId, out var child) == true && child.Shape != WorldPrimitiveShape.Avatar)
                            {
                                pending.Push((child, depth + 1));
                            }
                        }
                    }

                    trees.Add(new WorldAttachmentTree(root, parts));
                }

                return new WorldAttachmentCapture(avatar, trees, textures);
            }
        }

        private void AddCapturedTextureLocked(Dictionary<Guid, WorldTextureAsset> textures, Guid textureId)
        {
            if (textureId != Guid.Empty
                && textures.ContainsKey(textureId) == false
                && _textures.TryGetValue(textureId, out var texture) == true)
            {
                textures[textureId] = texture;
            }
        }

        public WorldSceneSnapshot? CaptureHud(Guid selfAvatarId)
        {
            var waitStart = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                var holdStart = Stopwatch.GetTimestamp();
                HudCaptureWaitTicks += holdStart - waitStart;
                try
                {
                    return CaptureHudLocked(selfAvatarId);
                }
                finally
                {
                    HudCaptureHoldTicks += Stopwatch.GetTimestamp() - holdStart;
                }
            }
        }

        private WorldSceneSnapshot? CaptureHudLocked(Guid selfAvatarId)
        {
            {
                if (_objects.TryGetValue(selfAvatarId, out var avatar) == false
                    || avatar.Shape != WorldPrimitiveShape.Avatar)
                {
                    return null;
                }

                // Walk down from the avatar's HUD attachment roots through the child index instead of walking every
                // region object up its parent chain (~5 ms under the scene lock at 4 Hz in a 15k-object region).
                // Same membership: a descendant within 16 levels of an attachment on a HUD point.
                var included = new HashSet<Guid> { avatar.Id };
                // Walk order (avatar, then attachment roots before their children) replaces the region object order;
                // a second pass over every object only to restore that arbitrary order cost ~1.6 ms in cache misses.
                var objects = new List<WorldSceneObject> { avatar };
                if (_childIdsByParentLocalId.TryGetValue(avatar.LocalId, out var attachmentIds) == true)
                {
                    var pending = new Queue<(WorldSceneObject Object, int Depth)>();
                    foreach (var attachmentId in attachmentIds)
                    {
                        if (_objects.TryGetValue(attachmentId, out var attachment) == true
                            && attachment.Shape != WorldPrimitiveShape.Avatar
                            && WorldHudLayout.IsHudPoint(attachment.AttachmentPoint)
                            && included.Add(attachment.Id) == true)
                        {
                            objects.Add(attachment);
                            pending.Enqueue((attachment, 1));
                        }
                    }

                    while (pending.Count > 0)
                    {
                        var (parent, depth) = pending.Dequeue();
                        if (depth >= 16
                            || parent.LocalId == 0
                            || _childIdsByParentLocalId.TryGetValue(parent.LocalId, out var childIds) == false)
                        {
                            continue;
                        }

                        foreach (var childId in childIds)
                        {
                            if (_objects.TryGetValue(childId, out var child) == true
                                && child.Shape != WorldPrimitiveShape.Avatar
                                && included.Add(child.Id) == true)
                            {
                                objects.Add(child);
                                pending.Enqueue((child, depth + 1));
                            }
                        }
                    }
                }

                if (included.Count <= 1)
                {
                    // No HUD attachments: an avatar-only snapshot makes the builder return null.
                    return new WorldSceneSnapshot(
                        _revision,
                        _generation,
                        [avatar],
                        Array.Empty<WorldTerrainPatch>(),
                        EmptyTextures,
                        _terrainMaterial)
                    {
                        TextureRevision = _textureRevision,
                        TextureAlphaRevision = _textureAlphaRevision,
                        AvatarPoses = _avatarSkinFrame.Poses,
                        AvatarPoseLock = AvatarSkinFrameLock,
                    };
                }

                IReadOnlyDictionary<Guid, Matrix4x4[]> skins = WorldSceneSnapshot.EmptySkins;
                if (_avatarAttachmentSkins.Count > 0)
                {
                    var filteredSkins = new Dictionary<Guid, Matrix4x4[]>();
                    foreach (var pair in _avatarAttachmentSkins)
                    {
                        if (included.Contains(pair.Key) == true)
                        {
                            filteredSkins[pair.Key] = pair.Value;
                        }
                    }

                    skins = filteredSkins;
                }

                return new WorldSceneSnapshot(
                    _revision,
                    _generation,
                    objects,
                    Array.Empty<WorldTerrainPatch>(),
                    EmptyTextures,
                    _terrainMaterial)
                {
                    WaterHeight = _waterHeight,
                    Wind = _wind,
                    // The HUD builder resolves attachment placement from the object transforms and only
                    // reads AvatarAttachmentSkins/AvatarPoses for skinned HUD meshes; copying the full
                    // 1.3k-entry attachment transform maps for every HUD rebuild was ~230 KB per rebuild.
                    AvatarAttachmentTransforms = WorldSceneSnapshot.EmptyTransforms,
                    AvatarAttachmentLocalTransforms = WorldSceneSnapshot.EmptyTransforms,
                    AvatarAttachmentSkins = skins,
                    TextureRevision = _textureRevision,
                    TextureAlphaRevision = _textureAlphaRevision,
                    AvatarPoses = _avatarSkinFrame.Poses,
                    AvatarPoseLock = AvatarSkinFrameLock,
                };
            }
        }

        private static readonly IReadOnlyDictionary<Guid, WorldTextureAsset> EmptyTextures =
            new Dictionary<Guid, WorldTextureAsset>();

        // How long a dynamic build may reuse a basis whose only difference is interpolated motion; bounds
        // how stale moving objects' build-time positions (LOD distance, batch bounds) can get.
        private const double DynamicBasisMotionToleranceSeconds = 0.5;

        public long DynamicBasisReuses => Interlocked.Read(ref _dynamicBasisReuses);

        public long OverlayBasisReuses => Interlocked.Read(ref _overlayBasisReuses);

        private long _overlayBasisReuses;

        /// <summary>
        /// The cached basis differs from the live scene only by interpolated motion, is recent enough, and
        /// (when asked) no motion since then touched attachments or seated-avatar carriers.
        /// </summary>
        private bool CanReuseBasisForMotionLocked(SnapshotBaseKey key, bool requireStillAvatars)
        {
            return _hasCachedStatic == true
                && (requireStillAvatars == false || _cachedStaticAvatarMotionBumps == _avatarMotionBumps)
                // The avatar overlay never draws region flexible/animesh prims; only the dynamic build
                // bakes them in world space.
                && (requireStillAvatars == true || _cachedStaticWorldSpaceDynamicMotionBumps == _worldSpaceDynamicMotionBumps)
                && WithoutMotion(_cachedStaticKey).Equals(WithoutMotion(key)) == true
                && Stopwatch.GetElapsedTime(_cachedStaticTimestamp).TotalSeconds < DynamicBasisMotionToleranceSeconds;
        }

        private static SnapshotBaseKey WithoutMotion(SnapshotBaseKey key) => key with
        {
            MotionRevision = 0,
            MotionTransformBumps = 0,
            ObjectTransformVersion = key.ObjectTransformVersion - key.MotionTransformBumps,
        };

        private SnapshotBaseKey CaptureKeyLocked()
        {
            return new SnapshotBaseKey(
                _revision,
                _generation,
                _textureRevision,
                _terrainRevision,
                _staticCellEpoch,
                _avatarGeometryVersion,
                _objectTransformVersion,
                _snapshotContentVersion,
                _motionRevision,
                _motionTransformBumps,
                _waterHeight,
                _wind,
                _terrainMaterial);
        }

        private Dictionary<Guid, WorldTextureAsset>? _snapshotTexturesCache;
        private long _snapshotTexturesRevision = -1;

        /// <summary>
        /// Snapshot texture maps only need a fresh copy when a texture actually arrives or leaves;
        /// object/avatar/terrain revisions otherwise reused the same immutable dictionary instead of
        /// re-copying ~3k entries (~150 KB on the LOH) on every snapshot.
        /// </summary>
        /// <summary>
        /// Snapshot object/terrain arrays only depend on their own collections; texture arrivals,
        /// avatar geometry revisions and water/wind changes reuse the same immutable arrays instead
        /// of re-scanning and re-copying 15k object references (~120 KB LOH) on every snapshot.
        /// </summary>
        private WorldSceneObject[] SnapshotObjectsLocked()
        {
            if (_snapshotObjectsCache is null || _snapshotObjectsVersion != _objectsVersion)
            {
                _snapshotObjectsCache = _objects.Values.ToArray();
                _snapshotObjectsVersion = _objectsVersion;
            }

            return _snapshotObjectsCache;
        }

        private WorldTerrainPatch[] SnapshotTerrainLocked()
        {
            if (_snapshotTerrainCache is null || _snapshotTerrainRevision != _terrainRevision)
            {
                _snapshotTerrainCache = _terrain.Values.ToArray();
                _snapshotTerrainRevision = _terrainRevision;
            }

            return _snapshotTerrainCache;
        }

        private Dictionary<Guid, WorldTextureAsset> SnapshotTexturesLocked()
        {
            if (_snapshotTexturesCache is null || _snapshotTexturesRevision != _textureRevision)
            {
                _snapshotTexturesCache = new Dictionary<Guid, WorldTextureAsset>(_textures);
                _snapshotTexturesRevision = _textureRevision;
            }

            return _snapshotTexturesCache;
        }

        private WorldSceneSnapshot CreateSnapshotLocked(bool includeAttachmentState)
        {
            return new WorldSceneSnapshot(
                _revision,
                _generation,
                SnapshotObjectsLocked(),
                SnapshotTerrainLocked(),
                SnapshotTexturesLocked(),
                _terrainMaterial)
            {
                WaterHeight = _waterHeight,
                WaterBodies = _waterBodies.ToArray(),
                TerrainMaterials = new Dictionary<ulong, WorldTerrainMaterial>(_terrainMaterialsByRegion),
                Wind = _wind,
                AvatarAttachmentTransforms = includeAttachmentState
                    ? new Dictionary<Guid, Matrix4x4>(_avatarAttachmentTransforms)
                    : WorldSceneSnapshot.EmptyTransforms,
                AvatarAttachmentLocalTransforms = includeAttachmentState
                    ? new Dictionary<Guid, Matrix4x4>(_avatarAttachmentLocalTransforms)
                    : WorldSceneSnapshot.EmptyTransforms,
                AvatarAttachmentSkins = includeAttachmentState
                    ? _avatarAttachmentSkins.ToDictionary(pair => pair.Key, pair => pair.Value)
                    : WorldSceneSnapshot.EmptySkins,
                TextureRevision = _textureRevision,
                TextureAlphaRevision = _textureAlphaRevision,
                AvatarPoses = _avatarSkinFrame.Poses,
                AvatarPoseLock = AvatarSkinFrameLock,
                StaticCellSerials = (long[])_staticCellSerials.Clone(),
                StaticCellEpoch = _staticCellEpoch,
                FrameOrigin = _frameOrigin,
                TerrainRevision = _terrainRevision,
            };
        }

        private WorldSceneSnapshot BuildFullSnapshotLocked(WorldSceneSnapshot basis)
        {
            return new WorldSceneSnapshot(
                basis.Revision,
                basis.Generation,
                basis.Objects,
                basis.Terrain,
                basis.Textures,
                basis.TerrainMaterial)
            {
                WaterHeight = basis.WaterHeight,
                WaterBodies = _waterBodies.ToArray(),
                TerrainMaterials = new Dictionary<ulong, WorldTerrainMaterial>(_terrainMaterialsByRegion),
                Wind = basis.Wind,
                AvatarAttachmentTransforms = new Dictionary<Guid, Matrix4x4>(_avatarAttachmentTransforms),
                AvatarAttachmentLocalTransforms = new Dictionary<Guid, Matrix4x4>(_avatarAttachmentLocalTransforms),
                AvatarAttachmentSkins = _avatarAttachmentSkins.ToDictionary(pair => pair.Key, pair => pair.Value),
                TextureRevision = basis.TextureRevision,
                TextureAlphaRevision = basis.TextureAlphaRevision,
                AvatarPoses = basis.AvatarPoses,
                AvatarPoseLock = basis.AvatarPoseLock,
                StaticCellSerials = basis.StaticCellSerials,
                StaticCellEpoch = basis.StaticCellEpoch,
                FrameOrigin = basis.FrameOrigin,
                TerrainRevision = basis.TerrainRevision,
            };
        }

        private void TrackParentLocked(WorldSceneObject? existing, WorldSceneObject worldObject)
        {
            if (existing is not null && existing.ParentLocalId != worldObject.ParentLocalId)
            {
                RemoveChildLocked(existing.ParentLocalId, worldObject.Id);
            }

            if (worldObject.ParentLocalId != 0
                && (existing is null || existing.ParentLocalId != worldObject.ParentLocalId))
            {
                AddChildLocked(worldObject.ParentLocalId, worldObject.Id);
            }

            // A local-id change does not move the children list: it is keyed by the ids the children
            // declare as their ParentLocalId, and they re-key themselves when their own updates name
            // the new id. Moving it would overwrite a list that early children already started under
            // the new id and leave children still naming the old id unreachable (S2).
        }

        private void AddChildLocked(uint parentLocalId, Guid childId)
        {
            if (parentLocalId == 0)
            {
                return;
            }

            if (_childIdsByParentLocalId.TryGetValue(parentLocalId, out var children) == false)
            {
                children = [];
                _childIdsByParentLocalId[parentLocalId] = children;
            }

            children.Add(childId);
        }

        private void RemoveChildLocked(uint parentLocalId, Guid childId)
        {
            if (parentLocalId == 0
                || _childIdsByParentLocalId.TryGetValue(parentLocalId, out var children) == false)
            {
                return;
            }

            children.Remove(childId);
            if (children.Count == 0)
            {
                _childIdsByParentLocalId.Remove(parentLocalId);
            }
        }

        /// <summary>
        /// Objects that carry hover text (avatars excluded), plus every ancestor of them keyed by local id so the
        /// caller can walk parent chains (HUD and wearer tests) without a full scene snapshot.
        /// </summary>
        public void CollectHoverTextObjects(List<WorldSceneObject> withText, Dictionary<uint, WorldSceneObject> ancestorsByLocalId)
        {
            ArgumentNullException.ThrowIfNull(withText);
            ArgumentNullException.ThrowIfNull(ancestorsByLocalId);
            withText.Clear();
            ancestorsByLocalId.Clear();
            lock (_gate)
            {
                foreach (var worldObject in _objects.Values)
                {
                    if (worldObject.HoverText is not { Length: > 0 } || worldObject.Shape == WorldPrimitiveShape.Avatar)
                    {
                        continue;
                    }

                    withText.Add(worldObject);
                    var current = worldObject;
                    for (var depth = 0; depth < 64 && current.ParentLocalId != 0; depth++)
                    {
                        if (ancestorsByLocalId.ContainsKey(current.ParentLocalId)
                            || _objectIdsByLocalId.TryGetValue(current.ParentLocalId, out var parentId) == false
                            || _objects.TryGetValue(parentId, out var parent) == false)
                        {
                            break;
                        }

                        ancestorsByLocalId[current.ParentLocalId] = parent;
                        current = parent;
                    }
                }
            }
        }

        /// <summary>
        /// Shallow snapshot of avatar roots and every object parented below them. The animation tick only needs
        /// avatars, their worn linksets and nested attachment children, so walking the incrementally maintained
        /// parent index avoids copying every region object at 30 Hz in crowded regions. The destination and the
        /// scratch set/stack are reused by the caller.
        /// </summary>
        /// <param name="avatarIndices">Where in the destination the avatars are.</param>
        public long CaptureAvatarForest(List<WorldSceneObject> destination, List<int>? avatarIndices = null) =>
            CaptureAvatarForest(destination, avatarIndices, out _);

        /// <summary>
        /// As above; <paramref name="changed"/> is false when <paramref name="destination"/> already held the same list, in which at
        /// most the avatars themselves are other records (they moved).
        /// </summary>
        public long CaptureAvatarForest(List<WorldSceneObject> destination, List<int>? avatarIndices, out bool changed)
        {
            ArgumentNullException.ThrowIfNull(destination);
            lock (_gate)
            {
                var count = 0;
                var isSame = true;
                avatarIndices?.Clear();
                _avatarForestVisited.Clear();
                _avatarForestStack.Clear();
                foreach (var avatarId in _avatarIds)
                {
                    if (_objects.TryGetValue(avatarId, out var worldObject) == false
                        || _avatarForestVisited.Add(worldObject.Id) == false)
                    {
                        continue;
                    }

                    avatarIndices?.Add(count);
                    Put(worldObject, isAvatar: true);
                    _avatarForestStack.Push(worldObject.LocalId);
                    while (_avatarForestStack.Count > 0)
                    {
                        var parentLocalId = _avatarForestStack.Pop();
                        if (_childIdsByParentLocalId.TryGetValue(parentLocalId, out var childIds) == false)
                        {
                            continue;
                        }

                        foreach (var childId in childIds)
                        {
                            if (_avatarForestVisited.Add(childId) == false
                                || _objects.TryGetValue(childId, out var child) == false)
                            {
                                continue;
                            }

                            Put(child, isAvatar: false);
                            _avatarForestStack.Push(child.LocalId);
                        }
                    }
                }

                changed = isSame == false || count != destination.Count;
                if (count < destination.Count)
                {
                    destination.RemoveRange(count, destination.Count - count);
                }

                return _generation;

                void Put(WorldSceneObject item, bool isAvatar)
                {
                    if (count == destination.Count)
                    {
                        destination.Add(item);
                        isSame = false;
                    }
                    else if (ReferenceEquals(destination[count], item) == false)
                    {
                        isSame &= isAvatar && destination[count].Id == item.Id && destination[count].LocalId == item.LocalId;
                        destination[count] = item;
                    }

                    count++;
                }
            }
        }

        /// <summary>
        /// Brings the avatars themselves up to date in a list from <see cref="CaptureAvatarForest"/> and leaves what they wear as it
        /// was then. False when the list is of another <paramref name="generation"/> or somebody came or left: capture it again.
        /// </summary>
        public bool TryRefreshForestAvatars(List<WorldSceneObject> forest, List<int> avatarIndices, long generation)
        {
            ArgumentNullException.ThrowIfNull(forest);
            ArgumentNullException.ThrowIfNull(avatarIndices);
            lock (_gate)
            {
                if (_generation != generation || avatarIndices.Count != _avatarIds.Count)
                {
                    return false;
                }

                foreach (var index in avatarIndices)
                {
                    var known = forest[index];
                    if (_avatarIds.Contains(known.Id) == false
                        || _objects.TryGetValue(known.Id, out var current) == false
                        || current.LocalId != known.LocalId)
                    {
                        return false;
                    }

                    forest[index] = current;
                }

                return true;
            }
        }

        /// <summary>
        /// Shallow snapshot of the avatar root objects only, in the same order <see cref="CaptureAvatarForest"/>
        /// visits them. Per-frame consumers that need current avatar records but not their attachments use
        /// this instead of walking every worn linkset under the scene lock.
        /// </summary>
        public void CaptureAvatarRoots(List<WorldSceneObject> destination)
        {
            ArgumentNullException.ThrowIfNull(destination);
            lock (_gate)
            {
                destination.Clear();
                foreach (var avatarId in _avatarIds)
                {
                    if (_objects.TryGetValue(avatarId, out var worldObject) == true)
                    {
                        destination.Add(worldObject);
                    }
                }
            }
        }

        /// <summary>
        /// Objects whose geometry (sculpt map or mesh) is one of <paramref name="assetIds"/>. A full walk, meant for rare
        /// events such as a local sculpt file changing (LT2b), never per frame.
        /// </summary>
        public void CollectObjectsWithGeometry(IReadOnlySet<Guid> assetIds, List<WorldSceneObject> destination)
        {
            ArgumentNullException.ThrowIfNull(assetIds);
            ArgumentNullException.ThrowIfNull(destination);
            destination.Clear();
            if (assetIds.Count == 0)
            {
                return;
            }

            lock (_gate)
            {
                foreach (var worldObject in _objects.Values)
                {
                    if (worldObject.GeometryAssetId != Guid.Empty && assetIds.Contains(worldObject.GeometryAssetId))
                    {
                        destination.Add(worldObject);
                    }
                }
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

    public readonly record struct WorldCameraPose(Vector3 Eye, Vector3 Focus)
    {
        /// <summary>
        /// Camera up axis in Second Life region space; (0,0,1) unless the camera is rolled (Shift+Q/E).
        /// The renderer converts it with the same rotation as the eye and focus.
        /// </summary>
        public Vector3 Up { get; init; } = new(0f, 0f, 1f);
    }

    /// <summary>
    /// The official region-restart shake (<c>llfloaterregionrestarting.cpp:draw</c>): every 0.025 s one pan key is set
    /// for one frame in the order left, up, right, down, so the camera returns home after each cycle. Up/down use the
    /// magnitude and left/right a quarter of it; it starts at 1.5 and decays quadratically to 0 over 1.8 s. A pan key
    /// moves the camera PAN_RATE (5 m/s) times the frame time; the frame time here is a fixed 1/60 s so the shake does
    /// not grow at low frame rates (the official amplitude scales with 1/FPS).
    /// </summary>
    public static class WorldCameraShake
    {
        public const double IntervalSeconds = 0.025;
        public const double DurationSeconds = 1.8;
        private const float InitialMagnitude = 1.5f;
        private const float HorizontalBias = 0.25f;
        private const float PanMetresPerKeyFrame = 5f / 60f;

        /// <summary>Offset along the camera's left and up axes at <paramref name="elapsedSeconds"/> since the start.</summary>
        public static bool TryOffset(double elapsedSeconds, out float left, out float up)
        {
            left = 0f;
            up = 0f;
            if (double.IsFinite(elapsedSeconds) == false || elapsedSeconds < 0 || elapsedSeconds >= DurationSeconds)
            {
                return false;
            }

            var steps = (int)(elapsedSeconds / IntervalSeconds);
            if (steps == 0)
            {
                return true;
            }

            var last = steps - 1;
            var iteration = last / 4;
            var remaining = (DurationSeconds - iteration * 4 * IntervalSeconds) / DurationSeconds;
            var magnitude = InitialMagnitude * (float)(remaining * remaining);
            var horizontal = magnitude * HorizontalBias * PanMetresPerKeyFrame;
            var vertical = magnitude * PanMetresPerKeyFrame;
            switch (last % 4)
            {
                case 0:
                    left = horizontal;
                    break;
                case 1:
                    left = horizontal;
                    up = vertical;
                    break;
                case 2:
                    up = vertical;
                    break;
            }

            return true;
        }
    }

    /// <summary>Official camera view presets (<c>app_settings/camera/{Rear,Front,Side}.xml</c>).</summary>
    public enum WorldCameraPreset
    {
        Rear = 0,
        Front = 1,
        Side = 2,
    }

    /// <summary>
    /// Each preset's CameraOffsetRearView and FocusOffsetRearView (agent frame), pre-split into the focus offset, the
    /// unit horizontal direction of camera-minus-focus, its elevation and its length, so the per-frame pose has no
    /// trigonometry beyond the orbit itself. Rear's direction is exactly (-1, 0), so its pose is unchanged.
    /// </summary>
    public static class WorldCameraPresets
    {
        public readonly record struct PresetShape(Vector3 Camera, Vector3 Focus, Vector2 Direction, float Elevation, float Length);

        // LLAgentCamera::mThirdPersonHeadOffset (llagentcamera.cpp:149): the camera offset is measured from one metre
        // above the avatar root, while the focus offset is from the root itself (calcCameraPositionTargetGlobal :1854,
        // :1994). Leaving it out put the rear camera 0.25 m below its focus, looking up at the avatar.
        // Declared before s_shapes: static initializers run in textual order.
        internal static readonly Vector3 ThirdPersonHeadOffset = new(0f, 0f, 1f);


        private static readonly PresetShape[] s_shapes =
        [
            Create(new Vector3(-3f, 0f, 0.75f), new Vector3(1f, 0f, 1f)),
            Create(new Vector3(2.2f, 0f, 0f), Vector3.Zero),
            Create(new Vector3(-1f, 0.7f, 0.5f), new Vector3(1.5f, 0.7f, 1f)),
        ];

        public static ref readonly PresetShape Shape(WorldCameraPreset preset)
        {
            var index = (int)preset;
            return ref s_shapes[(uint)index < (uint)s_shapes.Length ? index : 0];
        }

        public static PresetShape Create(Vector3 camera, Vector3 focus)
        {
            var local = camera + ThirdPersonHeadOffset - focus;
            var horizontal = MathF.Sqrt(local.X * local.X + local.Y * local.Y);
            var direction = horizontal > 1e-6f ? new Vector2(local.X / horizontal, local.Y / horizontal) : new Vector2(-1f, 0f);
            return new PresetShape(camera, focus, direction, MathF.Atan2(local.Z, horizontal), local.Length());
        }
    }

    public sealed class WorldCamera
    {
        private const float RearViewHorizontalOffset = 3f;
        private const float RearViewVerticalOffset = 0.75f;
        // LLAgentCamera's MIN_ZOOM_FRACTION/MAX_ZOOM_FRACTION clamp the third-person follow distance to
        // 0.25x..8x the default rear-view offset.
        private const float RearViewMinimumFraction = 0.25f;
        private const float RearViewMaximumFraction = 8f;
        // The official focus distance caps at min(496 m, draw distance - 1 m, region width - 16 m). The
        // 240 m region cap applies even with an unlimited draw distance.
        private const float MaximumFocusDistance = 240f;
        private const float MinimumFocusDistance = 0.02f;
        // APPEARANCE_MIN_ZOOM / APPEARANCE_MAX_ZOOM: focused zoom range while customizing (llagentcamera.cpp:94-95, 999, 1061-1063).
        private const float AppearanceMinimumZoom = 0.39f;
        private const float AppearanceMaximumZoom = 8f;
        private bool _customizeZoom;

        /// <summary>
        /// Appearance editing (CAMERA_MODE_CUSTOMIZE_AVATAR): focused zoom stays within 0.39-8 m of the focus, like the
        /// official cameraZoomIn/handleScrollWheel clamps. Cleared when the editor closes.
        /// </summary>
        public bool CustomizeZoomLimits
        {
            get
            {
                lock (_gate)
                {
                    return _customizeZoom;
                }
            }
            set
            {
                lock (_gate)
                {
                    _customizeZoom = value;
                }
            }
        }

        private float? _rlvDistanceMin;
        private float? _rlvDistanceMax;
        private float? _rlvFieldOfViewMin;
        private float? _rlvFieldOfViewMax;
        private float? _rlvOriginDistanceMin;
        private float? _rlvOriginDistanceMax;
        private RlvCameraOffsets _rlvOffsets;
        private bool _rlvFocusLocked;
        private bool _rlvSkipDistanceLimits;
        private float _rlvSavedFieldOfView = DefaultFieldOfView;

        /// <summary>
        /// RLV camera limits (<c>@setcam_avdistmin/max</c>, <c>@setcam_fovmin/max</c>, <c>@setcam_unlock</c>). The eye is
        /// kept within the distance limits of the avatar's head in third person, sit and follow views
        /// (LLAgentCamera::calcCameraPositionTargetGlobal); the field of view is held inside its limits, the user's own
        /// angle coming back when the last limit goes (RlvBehaviourSetCamFovHandler); a focus lock returns the camera to
        /// the avatar and refuses focusing anything else.
        /// </summary>
        public void SetRlvLimits(WorldCameraRlvLimits limits)
        {
            lock (_gate)
            {
                var hadFieldOfViewLimit = _rlvFieldOfViewMin is not null || _rlvFieldOfViewMax is not null;
                var hasFieldOfViewLimit = limits.FieldOfViewMin is not null || limits.FieldOfViewMax is not null;
                if (hadFieldOfViewLimit == false && hasFieldOfViewLimit)
                {
                    _rlvSavedFieldOfView = _fieldOfView;
                }
                else if (hadFieldOfViewLimit && hasFieldOfViewLimit == false)
                {
                    _fieldOfView = _rlvSavedFieldOfView;
                }

                _rlvDistanceMin = PositiveOrNull(limits.DistanceMin);
                _rlvDistanceMax = PositiveOrNull(limits.DistanceMax);
                _rlvFieldOfViewMin = PositiveOrNull(limits.FieldOfViewMin);
                _rlvFieldOfViewMax = PositiveOrNull(limits.FieldOfViewMax);
                _fieldOfView = ClampRlvFieldOfView(_fieldOfView);
                _rlvOriginDistanceMin = PositiveOrNull(limits.OriginDistanceMin);
                _rlvOriginDistanceMax = PositiveOrNull(limits.OriginDistanceMax);
                if (_rlvOffsets.IsEmpty != limits.Offsets.IsEmpty)
                {
                    // Entering or leaving the scripted view is a preset switch, which goes back to the avatar
                    ResetView();
                }

                _rlvOffsets = limits.Offsets;

                var focusLockArrived = limits.FocusLocked && _rlvFocusLocked == false;
                _rlvFocusLocked = limits.FocusLocked;
                if (focusLockArrived)
                {
                    // handle_reset_view when @setcam_unlock arrives.
                    ResetView();
                }
            }
        }

        public WorldCameraRlvLimits RlvLimits
        {
            get
            {
                lock (_gate)
                {
                    return new WorldCameraRlvLimits(_rlvDistanceMin, _rlvDistanceMax, _rlvFieldOfViewMin, _rlvFieldOfViewMax, _rlvFocusLocked)
                    {
                        OriginDistanceMin = _rlvOriginDistanceMin,
                        OriginDistanceMax = _rlvOriginDistanceMax,
                        Offsets = _rlvOffsets,
                    };
                }
            }
        }

        /// <summary>The eye's distance from the avatar's head, for <c>@getcam_avdist</c>.</summary>
        public float AvatarDistance()
        {
            lock (_gate)
            {
                return RlvReferenceDistance(CapturePoseCore());
            }
        }

        private static float? PositiveOrNull(float? value) =>
            value is { } number && float.IsFinite(number) && number >= 0f ? number : null;

        private float ClampRlvFieldOfView(float radians)
        {
            if (_rlvFieldOfViewMax is { } maximum && radians > maximum)
            {
                radians = maximum;
            }

            if (_rlvFieldOfViewMin is { } minimum && radians < minimum)
            {
                radians = minimum;
            }

            return ClampFieldOfView(radians);
        }

        private Vector3 RlvReferencePoint() => _position + new Vector3(0f, 0f, _mouselookEyeHeight);

        private float RlvReferenceDistance(WorldCameraPose pose) => Vector3.Distance(pose.Eye, RlvReferencePoint());

        private WorldCameraPose CaptureTargetPoseUnclamped()
        {
            _rlvSkipDistanceLimits = true;
            try
            {
                return CaptureTargetPose();
            }
            finally
            {
                _rlvSkipDistanceLimits = false;
            }
        }

        /// <summary>LLAgentCamera::clampCameraPosition against the avatar's head.</summary>
        private WorldCameraPose ApplyRlvDistanceLimits(WorldCameraPose pose)
        {
            if (_rlvSkipDistanceLimits)
            {
                return pose;
            }

            // Limits from the default camera position stand in for the ones from the avatar, unless those pin the
            // distance to one value (LLAgentCamera::calcCameraPositionTargetGlobal).
            var pinned = _rlvDistanceMin is not null && _rlvDistanceMin == _rlvDistanceMax;
            if (pinned == false && (_rlvOriginDistanceMin is not null || _rlvOriginDistanceMax is not null))
            {
                var home = CalculateViewPose((_position, _heading, 0f, s_defaultPitch, s_defaultDistance), CurrentShape()).Eye;
                return ClampEye(pose, home, _rlvOriginDistanceMin, _rlvOriginDistanceMax);
            }

            return ClampEye(pose, RlvReferencePoint(), _rlvDistanceMin, _rlvDistanceMax);
        }

        private WorldCameraPose ClampEye(WorldCameraPose pose, Vector3 reference, float? least, float? most)
        {
            var offset = pose.Eye - reference;
            var distance = offset.Length();
            float target;
            if (most is { } maximum && distance > maximum)
            {
                target = maximum;
            }
            else if (least is { } minimum && distance < minimum)
            {
                target = minimum;
            }
            else
            {
                return pose;
            }

            if (distance < 0.0001f)
            {
                // The eye sits on the reference point: push it back behind the avatar.
                var heading = new Vector3(_heading.X, _heading.Y, 0f);
                offset = heading.LengthSquared() < 0.0001f ? -Vector3.UnitX : -Vector3.Normalize(heading);
                distance = 1f;
            }

            return pose with { Eye = reference + offset * (target / distance) };
        }

        private float FocusedZoomMinimum => _customizeZoom ? AppearanceMinimumZoom : MinimumFocusDistance;

        private float FocusedZoomMaximum => _customizeZoom ? AppearanceMaximumZoom : MaximumFocusDistance;
        // cameraOrbitOver/clamp: keep the orbit elevation just inside the poles (89 degrees).
        private const float MaximumOrbitPitch = 1.5533431f;
        private const float SmoothingHalfLife = 0.04f;
        private long _shakeStartTimestamp;
        private WorldCameraPreset _preset;
        private static readonly float s_defaultPitch = MathF.Atan2(RearViewVerticalOffset, RearViewHorizontalOffset);
        private static readonly float s_defaultDistance = MathF.Sqrt(RearViewHorizontalOffset * RearViewHorizontalOffset + RearViewVerticalOffset * RearViewVerticalOffset);
        private static readonly float s_rearViewMinimumDistance = s_defaultDistance * RearViewMinimumFraction;
        private static readonly float s_rearViewMaximumDistance = s_defaultDistance * RearViewMaximumFraction;

        /// <summary>
        /// DEFAULT_FIELD_OF_VIEW (llcamera.h): the vertical field of view the viewer starts with and
        /// restores with View.ZoomDefault.
        /// </summary>
        public const float DefaultFieldOfView = MathF.PI / 3f;

        /// <summary>MIN_FIELD_OF_VIEW (llcamera.h), five degrees of vertical field of view.</summary>
        public const float MinimumFieldOfView = 5f * MathF.PI / 180f;

        /// <summary>MAX_FIELD_OF_VIEW (llcamera.h), 175 degrees of vertical field of view.</summary>
        public const float MaximumFieldOfView = 175f * MathF.PI / 180f;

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

        // LLAgentCamera::startCameraAnimation (llagentcamera.cpp:2622-2629, 1415-1452): a focus change, framing, return
        // to the avatar or view reset glides eye and focus from where they were to the new target over ZoomTime
        // (0.4 s) with a smoothstep, instead of snapping. Negative when idle.
        internal const float TransitionSeconds = 0.4f;
        private float _transitionElapsed = -1f;
        private WorldCameraPose _transitionStart;
        private Vector4? _constraintPlane;

        // FC1 scripted follow camera (CAMERA_MODE_FOLLOW) and SC1 sit camera.
        private readonly WorldFollowCam _followCam = new();
        private WorldFollowCamParams? _followParams;
        private bool _following;
        private Quaternion _subjectRotation = Quaternion.Identity;
        private Vector3 _frameOffset;
        private WorldCameraPose? _sitCamera;
        private float _roll;
        private bool _mouselook;
        private bool _flycam;
        private Vector3 _flycamEye;
        private float _flycamYaw;
        private float _flycamPitch;
        private bool _flycamOrbitEngaged;
        private float _flycamSpeedFactor = 1f;
        private bool _flycamAllowRoll;
        private float _unrollElapsed = -1f;
        private float _unrollStart;
        private Vector3 _flycamOrbitFocus;

        /// <summary>LLFlycam's default orbit focal distance when the forward ray hits nothing (llagentcamera.cpp:3319).</summary>
        public const float FlycamOrbitDefaultFocalDistance = 20f;

        /// <summary>LLFlycam's orbit trace length (llagentcamera.cpp:3320).</summary>
        public const float FlycamOrbitMaximumTraceDistance = 512f;
        private float _focusHeightOffset;
        private float _cameraHeightOffset;
        private float _fieldOfView = DefaultFieldOfView;
        private float _flycamFieldOfView = DefaultFieldOfView;

        // LLAgentCamera CAMERA_MODE_MOUSELOOK: the eye sits at the avatar's animated eye joint, measured above the
        // avatar root (about pelvis height; llagentcamera.cpp:1862-1898, llvoavatar.cpp:5100-5119). The viewport
        // feeds the posed value; 0.7 m is roughly a default shape's eye above its pelvis.
        private const float DefaultMouselookEyeHeight = 0.7f;
        private float _mouselookEyeHeight = DefaultMouselookEyeHeight;

        /// <summary>
        /// Height of the first-person eye above the avatar root, in Second Life metres. Fed from the
        /// animated head by the renderer; clamped to a plausible head range.
        /// </summary>
        public float MouselookEyeHeight
        {
            get
            {
                lock (_gate)
                {
                    return _mouselookEyeHeight;
                }
            }
            set
            {
                lock (_gate)
                {
                    _mouselookEyeHeight = float.IsFinite(value) ? Math.Clamp(value, -1f, 4f) : DefaultMouselookEyeHeight;
                }
            }
        }

        /// <summary>
        /// First-person (mouselook) camera: the eye sits at the avatar's head and looks along the heading
        /// (including pitch) instead of orbiting behind it. Leaving mouselook snaps the third-person view.
        /// </summary>
        public bool Mouselook
        {
            get
            {
                lock (_gate)
                {
                    return _mouselook;
                }
            }
            set
            {
                lock (_gate)
                {
                    if (_mouselook == value)
                    {
                        return;
                    }

                    StopPathCore();
                    _mouselook = value;
                    _focus = null;
                    _hasSmoothedOffset = false;
                }
            }
        }

        /// <summary>
        /// How far before the neck the first person eye is, in metres. Not zero while the own body is drawn, which is seen from
        /// inside otherwise (llagentcamera.cpp:1570-1574 puts the head 0.08 + 0.1 m forward).
        /// </summary>
        public float MouselookEyeForward { get; set; }

        private float _pixelsPerRadian;

        /// <summary>
        /// LLDrawable::sCurPixelAngle: the output height in pixels over the effective vertical field of view, published
        /// by the viewport every frame (0 until the first frame). Avatar LOD sizes avatars on screen with it.
        /// </summary>
        public float PixelsPerRadian
        {
            get => Volatile.Read(ref _pixelsPerRadian);
            set => Volatile.Write(ref _pixelsPerRadian, value);
        }

        /// <summary>
        /// The main camera's vertical field of view in radians (LLViewerCamera::mView). View.ZoomIn,
        /// View.ZoomOut and View.ZoomDefault change it through <see cref="ZoomFieldOfView"/> and
        /// <see cref="ResetFieldOfView"/>; the default is 60 degrees.
        /// </summary>
        public float FieldOfView
        {
            get
            {
                lock (_gate)
                {
                    return _fieldOfView;
                }
            }
            set
            {
                lock (_gate)
                {
                    _fieldOfView = ClampRlvFieldOfView(ClampFieldOfView(value));
                }
            }
        }

        /// <summary>
        /// The free-fly camera's vertical field of view (LLFlycam::mView). The official flycam keeps
        /// its own view angle, changed by the scroll wheel and applied while the flycam is active.
        /// </summary>
        public float FlycamFieldOfView
        {
            get
            {
                lock (_gate)
                {
                    return _flycamFieldOfView;
                }
            }
            set
            {
                lock (_gate)
                {
                    _flycamFieldOfView = ClampFieldOfView(value);
                }
            }
        }

        /// <summary>
        /// The vertical field of view the renderer should use right now. The flycam applies its own
        /// view angle while it owns the camera (llagentcamera.cpp:3225,3405); everything else uses the
        /// main camera's field of view.
        /// </summary>
        public float CaptureFieldOfView()
        {
            lock (_gate)
            {
                return ClampRlvFieldOfView(_flycam ? _flycamFieldOfView : _fieldOfView);
            }
        }

        /// <summary>
        /// The user's own choice of view angle: under an RLV limit it is what comes back when the limit goes.
        /// </summary>
        public void SetUsualFieldOfView(float radians)
        {
            lock (_gate)
            {
                _rlvSavedFieldOfView = ClampFieldOfView(radians);
                _fieldOfView = ClampRlvFieldOfView(_rlvSavedFieldOfView);
            }
        }

        /// <summary>Clamps a field of view to the official 5..175 degree range (llcamera.h:51-52).</summary>
        public static float ClampFieldOfView(float radians)
        {
            return float.IsFinite(radians) == false
                ? DefaultFieldOfView
                : Math.Clamp(radians, MinimumFieldOfView, MaximumFieldOfView);
        }

        /// <summary>
        /// The effective vertical field of view for a viewport aspect ratio. LLCamera::getMinView and
        /// getMaxView additionally bound the vertical angle so a narrow window cannot go below
        /// five degrees horizontally and a wide one cannot exceed 175 degrees horizontally
        /// (llcamera.cpp:80-94).
        /// </summary>
        public static float FieldOfViewForAspect(float radians, float aspectRatio)
        {
            var fieldOfView = ClampFieldOfView(radians);
            if (float.IsFinite(aspectRatio) == false || aspectRatio <= 0f)
            {
                return fieldOfView;
            }

            var minimum = aspectRatio > 1f
                ? MinimumFieldOfView
                : MinimumFieldOfView / aspectRatio;
            var maximum = aspectRatio > 1f
                ? MaximumFieldOfView / aspectRatio
                : MaximumFieldOfView;
            // A view narrower than 1:35, such as a hidden one, would ask for more than the widest angle
            return Math.Clamp(fieldOfView, MathF.Min(minimum, maximum), maximum);
        }

        /// <summary>
        /// View.ZoomIn/ZoomOut (LLZoomer, llviewermenu.cpp:10031-10046): multiplies the main camera's
        /// field of view. The official handler also stores the clamped angle as the new default.
        /// </summary>
        public void ZoomFieldOfView(float multiplier)
        {
            if (float.IsFinite(multiplier) == false || multiplier <= 0f)
            {
                return;
            }

            lock (_gate)
            {
                _fieldOfView = ClampRlvFieldOfView(ClampFieldOfView(_fieldOfView * multiplier));
            }
        }

        /// <summary>View.ZoomDefault: restores the 60 degree field of view.</summary>
        public void ResetFieldOfView()
        {
            lock (_gate)
            {
                _fieldOfView = ClampRlvFieldOfView(DefaultFieldOfView);
            }
        }

        /// <summary>
        /// The flycam's scroll-wheel zoom (llagentcamera.cpp:2165-2180): each notch scales its view
        /// angle by 0.9 in the scroll-up (zoom-in) direction.
        /// </summary>
        public void ZoomFlycamFieldOfView(float multiplier)
        {
            if (float.IsFinite(multiplier) == false || multiplier <= 0f)
            {
                return;
            }

            lock (_gate)
            {
                _flycamFieldOfView = ClampFieldOfView(_flycamFieldOfView * multiplier);
            }
        }

        private Vector3 FlycamForward()
        {
            var cosPitch = MathF.Cos(_flycamPitch);
            return new Vector3(cosPitch * MathF.Cos(_flycamYaw), cosPitch * MathF.Sin(_flycamYaw), MathF.Sin(_flycamPitch));
        }

        /// <summary>True while the free-fly camera owns the view (the viewer's LLFlycam).</summary>
        public bool Flycam
        {
            get
            {
                lock (_gate)
                {
                    return _flycam;
                }
            }
        }

        /// <summary>
        /// Enters the free-fly camera at the current view; mouselook and object focus are released and the
        /// avatar keeps its own position, so it stays visible from the free camera.
        /// </summary>
        public void EnterFlycam()
        {
            lock (_gate)
            {
                // The free camera takes over where a path has brought it
                _path = null;
                if (_flycam)
                {
                    return;
                }

                var pose = CapturePoseCore();
                _flycamEye = pose.Eye;
                var forward = pose.Focus - pose.Eye;
                forward = forward.LengthSquared() < 0.000001f ? Vector3.UnitX : Vector3.Normalize(forward);
                _flycamYaw = MathF.Atan2(forward.Y, forward.X);
                _flycamPitch = MathF.Asin(Math.Clamp(forward.Z, -1f, 1f));
                _flycam = true;
                _mouselook = false;
                _focus = null;
                _hasSmoothedOffset = false;
            }
        }

        private CameraPath? _path;
        private (double X, double Y) _pathOrigin;
        private double _pathSeconds;
        private bool _pathLeavesFlycam;
        private float _pathFieldOfView;

        /// <summary>Raised on the thread that advances the camera when a path came to its end by itself.</summary>
        public event Action? PathEnded;

        /// <summary>How far along its path the camera is, or null while it is not on one.</summary>
        public (double Seconds, double Duration)? PathProgress
        {
            get
            {
                lock (_gate)
                {
                    return _path is { } path ? (path.IsLoop ? _pathSeconds % path.Duration : _pathSeconds, path.Duration) : null;
                }
            }
        }

        /// <summary>
        /// Takes the camera along a path, in place of the free camera or the one behind the avatar.
        /// <paramref name="origin"/> is where the scene's region is on the grid.
        /// </summary>
        public void StartPath(CameraPath path, (double X, double Y) origin)
        {
            lock (_gate)
            {
                StopPathCore();
                _pathLeavesFlycam = _flycam == false;
                _pathFieldOfView = _flycamFieldOfView;
                _path = path;
                _pathOrigin = origin;
                _pathSeconds = 0;
                _flycam = true;
                _flycamOrbitEngaged = false;
                _mouselook = false;
                _transitionElapsed = -1f;
                FollowPath(0);
            }
        }

        /// <summary>Gives the camera back to whoever had it.</summary>
        public void StopPath()
        {
            lock (_gate)
            {
                StopPathCore();
            }
        }

        private void StopPathCore()
        {
            if (_path is null)
            {
                return;
            }

            _path = null;
            _flycamFieldOfView = _pathFieldOfView;
            _hasSmoothedOffset = false;
            if (_pathLeavesFlycam)
            {
                _flycam = false;
            }
        }

        /// <summary>True when the path ended with this step.</summary>
        private bool FollowPath(float deltaSeconds)
        {
            if (_path is not { } path)
            {
                return false;
            }

            _pathSeconds += deltaSeconds;
            if (path.IsOver(_pathSeconds))
            {
                StopPathCore();
                return true;
            }

            var place = path.At(_pathSeconds);
            _flycamEye = new Vector3((float)(place.X - _pathOrigin.X), (float)(place.Y - _pathOrigin.Y), (float)place.Z);
            _flycamYaw = (float)place.Yaw;
            _flycamPitch = (float)place.Pitch;
            _flycamFieldOfView = (float)place.FieldOfView;
            return false;
        }

        /// <summary>True while the flycam orbits a fixed focal point (LLFlycam::isOrbitEngaged).</summary>
        public bool FlycamOrbitEngaged
        {
            get
            {
                lock (_gate)
                {
                    return _flycamOrbitEngaged;
                }
            }
        }

        /// <summary>The fixed orbit focal point in region coordinates, or null when orbit is off.</summary>
        public Vector3? FlycamOrbitFocus
        {
            get
            {
                lock (_gate)
                {
                    return _flycamOrbitEngaged ? _flycamOrbitFocus : null;
                }
            }
        }

        /// <summary>
        /// LLFlycam::setOrbitEngaged (llflycam.cpp:100-112): on the rising edge the focal point is fixed
        /// <paramref name="focalDistance"/> metres along the current forward axis and stays put while orbit is held.
        /// </summary>
        public void SetFlycamOrbit(bool engaged, float focalDistance)
        {
            lock (_gate)
            {
                if (_flycam == false)
                {
                    _flycamOrbitEngaged = false;
                    return;
                }

                if (engaged && _flycamOrbitEngaged == false)
                {
                    var distance = float.IsFinite(focalDistance) && focalDistance > 0f ? focalDistance : FlycamOrbitDefaultFocalDistance;
                    _flycamOrbitFocus = _flycamEye + FlycamForward() * distance;
                }

                _flycamOrbitEngaged = engaged;
            }
        }

        /// <summary>LLFlycam::setSpeedFactor: scales flycam translation, yaw, pitch and roll rates, clamped to [0.5, 2].</summary>
        public float FlycamSpeedFactor
        {
            get
            {
                lock (_gate)
                {
                    return _flycamSpeedFactor;
                }
            }

            set
            {
                lock (_gate)
                {
                    _flycamSpeedFactor = float.IsFinite(value) ? Math.Clamp(value, 0.5f, 2f) : 1f;
                }
            }
        }

        /// <summary>LLFlycam mAllowRoll (Game Control "Allow Roll"): without it the analog roll channel is ignored.</summary>
        public bool FlycamAllowRoll
        {
            get
            {
                lock (_gate)
                {
                    return _flycamAllowRoll;
                }
            }

            set
            {
                lock (_gate)
                {
                    _flycamAllowRoll = value;
                }
            }
        }

        /// <summary>True while an Unroll lerp is running.</summary>
        public bool IsUnrolling
        {
            get
            {
                lock (_gate)
                {
                    return _unrollElapsed >= 0f;
                }
            }
        }

        /// <summary>
        /// FLYCAM_ACTION_UNROLL (llagentcamera.cpp:3270-3300): levels the roll over FLYCAM_UNROLL_DURATION (1 s) keeping
        /// the position and forward axis; a no-op while roll is disallowed or already level.
        /// </summary>
        public void StartUnroll()
        {
            lock (_gate)
            {
                if (_flycamAllowRoll == false || _roll == 0)
                {
                    return;
                }

                _unrollStart = _roll;
                _unrollElapsed = 0f;
            }
        }

        /// <summary>Leaves the free-fly camera; third person resumes on the next pose.</summary>
        public void ExitFlycam()
        {
            lock (_gate)
            {
                StopPathCore();
                if (_flycam == false)
                {
                    return;
                }

                _flycam = false;
                _flycamOrbitEngaged = false;
                _hasSmoothedOffset = false;
            }
        }

        /// <summary>Pointer-look deltas in free-fly mode (NOMINAL_MOUSE_SENSITIVITY, lazily unlocked).</summary>
        public void FlycamLook(float deltaX, float deltaY)
        {
            if (float.IsFinite(deltaX) == false || float.IsFinite(deltaY) == false)
            {
                return;
            }

            lock (_gate)
            {
                if (_flycam == false || _path is not null)
                {
                    return;
                }

                const float RadiansPerPixel = 0.0025f;
                _flycamYaw = MathF.IEEERemainder(_flycamYaw - deltaX * RadiansPerPixel, MathF.Tau);
                // Inverted pitch, like mouselook: pointer-down (positive deltaY) looks up.
                _flycamPitch = Math.Clamp(_flycamPitch + deltaY * RadiansPerPixel, -MaximumOrbitPitch, MaximumOrbitPitch);
            }
        }

        /// <summary>Integrates the held free-fly keys for one frame; see the analog overload.</summary>
        public void ApplyFlycamInput(WorldFlycamInput input, float deltaSeconds) => ApplyFlycamInput(input, default, deltaSeconds);

        /// <summary>
        /// Integrates one free-fly frame (LLAgentCamera::updateFlycam + LLFlycam::integrate, llflycam.cpp): each channel is
        /// the held keys plus the analog axes, clamped to [-1, 1]; translation is 10 m/s per channel in the camera frame
        /// (not normalized, so diagonals are faster, as upstream); yaw 0.9 and pitch 0.75 rad/s scaled by view / 60 degrees;
        /// zoom sweeps the 5-175 degree range in 5 s; the frame time is capped at 0.2 s.
        /// </summary>
        public void ApplyFlycamInput(WorldFlycamInput input, in WorldFlycamAxes analog, float deltaSeconds)
        {
            if (float.IsFinite(deltaSeconds) == false || deltaSeconds <= 0 || (input == WorldFlycamInput.None && analog.IsZero))
            {
                return;
            }

            static float Channel(WorldFlycamInput input, WorldFlycamInput positive, WorldFlycamInput negative, float analog) =>
                Math.Clamp(((input & positive) != 0 ? 1f : 0f) - ((input & negative) != 0 ? 1f : 0f) + (float.IsFinite(analog) ? analog : 0f), -1f, 1f);

            deltaSeconds = MathF.Min(deltaSeconds, 0.2f);
            var dolly = Channel(input, WorldFlycamInput.Forward, WorldFlycamInput.Backward, analog.Dolly);
            var truck = Channel(input, WorldFlycamInput.Left, WorldFlycamInput.Right, analog.Truck);
            var boom = Channel(input, WorldFlycamInput.Up, WorldFlycamInput.Down, analog.Boom);
            var yaw = Channel(input, WorldFlycamInput.YawLeft, WorldFlycamInput.YawRight, analog.Pan);
            var pitch = Channel(input, WorldFlycamInput.PitchUp, WorldFlycamInput.PitchDown, analog.Tilt);
            var zoom = Math.Clamp(float.IsFinite(analog.Zoom) ? analog.Zoom : 0f, -1f, 1f);
            var roll = Math.Clamp(float.IsFinite(analog.Roll) ? analog.Roll : 0f, -1f, 1f);
            lock (_gate)
            {
                if (_flycam == false || _path is not null)
                {
                    return;
                }

                // Flycam input has no effect until an Unroll lerp completes (LLFlycam::integrate).
                if (_unrollElapsed >= 0f)
                {
                    return;
                }

                var speed = _flycamSpeedFactor;

                // Orbit (llagentcamera.cpp:3354-3367): Truck adds into yaw (both negated, "determined empirically" upstream)
                // and Dolly becomes the radial rate, a fraction of the focal distance per second.
                var radialRate = 0f;
                if (_flycamOrbitEngaged)
                {
                    yaw = Math.Clamp(yaw - truck, -1f, 1f);
                    radialRate = -dolly;
                    truck = 0f;
                    dolly = 0f;
                }

                const float MaximumSpeed = 10f;
                const float YawRate = 0.9f;
                const float PitchRate = 0.75f;
                const float RollRate = 0.9f;
                const float FullZoomPeriod = 5f;
                var viewScale = _flycamFieldOfView / DefaultFieldOfView;
                if (yaw != 0)
                {
                    _flycamYaw = MathF.IEEERemainder(_flycamYaw + yaw * YawRate * speed * viewScale * deltaSeconds, MathF.Tau);
                }

                if (pitch != 0)
                {
                    _flycamPitch = Math.Clamp(_flycamPitch + pitch * PitchRate * speed * viewScale * deltaSeconds, -MaximumOrbitPitch, MaximumOrbitPitch);
                }

                if (roll != 0 && _flycamAllowRoll)
                {
                    // ROLL_RATE_FACTOR 0.9 rad/s at full deflection (llflycam.cpp:77-82), applied as the view roll.
                    _roll = MathF.IEEERemainder(_roll + roll * RollRate * speed * deltaSeconds, MathF.Tau);
                }

                if (zoom != 0)
                {
                    _flycamFieldOfView = ClampFieldOfView(
                        _flycamFieldOfView - deltaSeconds * zoom * (MaximumFieldOfView - MinimumFieldOfView) / FullZoomPeriod);
                }

                if (_flycamOrbitEngaged)
                {
                    // LLFlycam::integrate (llflycam.cpp:241-256): re-derive the eye from the rotated forward axis so the
                    // camera stays the (radially scaled) distance from the fixed focal point, facing it.
                    const float MinimumOrbitDistance = 0.1f;
                    var distance = MathF.Max(
                        Vector3.Distance(_flycamEye, _flycamOrbitFocus) * (1f + deltaSeconds * radialRate),
                        MinimumOrbitDistance);
                    _flycamEye = _flycamOrbitFocus - FlycamForward() * distance;
                }

                if (dolly != 0 || truck != 0 || boom != 0)
                {
                    var forward = FlycamForward();
                    var right = Vector3.Cross(forward, Vector3.UnitZ);
                    right = right.LengthSquared() < 0.000001f ? Vector3.UnitY : Vector3.Normalize(right);
                    var up = Vector3.Normalize(Vector3.Cross(right, forward));
                    var translation = (forward * dolly - right * truck + up * boom) * (MaximumSpeed * speed * deltaSeconds);
                    _flycamEye += translation;
                    if (_flycamOrbitEngaged)
                    {
                        // Boom drags the focal point along so the next frame measures the same radius (:266-273).
                        _flycamOrbitFocus += translation;
                    }
                }
            }
        }

        /// <summary>
        /// The simulator's camera-collision half-plane in region coordinates (xyz normal, w distance), or null
        /// when clear. Matches LLAgentCamera::mCameraCollidePlane; the follow and focus cameras pull the eye
        /// back inside it like llagentcamera.cpp:1940-1979.
        /// </summary>
        public Vector4? ConstraintPlane
        {
            get
            {
                lock (_gate)
                {
                    return _constraintPlane;
                }
            }
            set
            {
                lock (_gate)
                {
                    _constraintPlane = value;
                }
            }
        }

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

        public void Update(Vector3 position, Vector3 heading) =>
            Update(position, heading, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.Atan2(heading.Y, heading.X)), Vector3.Zero, null);

        /// <summary>
        /// Per-frame subject update. <paramref name="subjectRotation"/> is what the follow camera trails (the agent frame
        /// standing, the avatar's render rotation seated; llagentcamera.cpp:1368), <paramref name="frameOffset"/> moves
        /// region coordinates into the render frame, and <paramref name="sitCamera"/> is the resolved sit-target camera
        /// (SC1) or null.
        /// </summary>
        public void Update(Vector3 position, Vector3 heading, Quaternion subjectRotation, Vector3 frameOffset, WorldCameraPose? sitCamera)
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
                    _transitionElapsed = -1f;
                    // A crossing re-bases the render frame and a teleport moves the subject: keep the follow camera's
                    // geometry relative to the subject instead of dragging it across.
                    _followCam.Shift(position - _position);
                }
                _position = position;
                _heading = Vector3.Normalize(heading);
                if (float.IsFinite(subjectRotation.X) && float.IsFinite(subjectRotation.W) && subjectRotation.LengthSquared() > 0.5f)
                {
                    _subjectRotation = Quaternion.Normalize(subjectRotation);
                }

                _frameOffset = frameOffset;
                _sitCamera = sitCamera;
            }
        }

        /// <summary>
        /// The active scripted camera's parameters (LLFollowCamMgr::getActiveFollowCamParams), or null when no source is
        /// active. The camera enters follow mode from third person with focus on the avatar and leaves it, gliding back,
        /// when the parameters go away (llagentcamera.cpp:1265-1270,1394-1397).
        /// </summary>
        public WorldFollowCamParams? ScriptedFollow
        {
            get
            {
                lock (_gate)
                {
                    return _followParams;
                }
            }
            set
            {
                lock (_gate)
                {
                    _followParams = value;
                    if (value is null && _following)
                    {
                        var current = CapturePoseCore();
                        _following = false;
                        StartTransition(current);
                    }
                }
            }
        }

        /// <summary>Diagnostics: follow mode, the follow distance after user zoom, and whether a sit camera applies.</summary>
        public (bool Following, float Distance, bool SitCamera) CaptureFollowState()
        {
            lock (_gate)
            {
                return (_following, _followCam.SimulatedDistance, _sitCamera is not null && _focus is null && _following == false);
            }
        }

        /// <summary>True when a wheel zoom-in hit the follow camera's minimum distance (the viewer then enters mouselook).</summary>
        public bool FollowZoomedToMinimum
        {
            get
            {
                lock (_gate)
                {
                    return _following && _followCam.ZoomedToMinimumDistance;
                }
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
            (Vector3 Position, Vector3 Heading, float OrbitYaw, float OrbitPitch, float Distance) camera,
            WorldCameraPreset preset = WorldCameraPreset.Rear)
        {
            return CalculateViewPose(camera, WorldCameraPresets.Shape(preset));
        }

        /// <summary>The preset's shape, with the offsets RLV scripts have set in place of its own.</summary>
        private WorldCameraPresets.PresetShape CurrentShape()
        {
            var shape = _ownShape ?? WorldCameraPresets.Shape(_preset);
            // The resident's own view already has the distance it was saved with
            var scale = _rlvOffsets.EyeScale ?? (_ownShape is null ? _followDistanceScale : 1f);
            return _rlvOffsets.IsEmpty && scale == 1f
                ? shape
                : WorldCameraPresets.Create((_rlvOffsets.Eye ?? shape.Camera) * scale, _rlvOffsets.Focus ?? shape.Focus);
        }

        private float _followDistanceScale = 1f;

        /// <summary>CameraOffsetScale: lengthens the preset's camera offset (llagentcamera.cpp:1920).</summary>
        public float FollowDistanceScale
        {
            get
            {
                lock (_gate)
                {
                    return _followDistanceScale;
                }
            }
            set
            {
                lock (_gate)
                {
                    _followDistanceScale = float.IsFinite(value) ? Math.Clamp(value, 0.5f, 3f) : 1f;
                }
            }
        }

        public static WorldCameraPose CalculateViewPose(
            (Vector3 Position, Vector3 Heading, float OrbitYaw, float OrbitPitch, float Distance) camera,
            in WorldCameraPresets.PresetShape shape)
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

            // The preset's FocusOffsetRearView/CameraOffsetRearView are in the agent frame (x forward, y left, z up).
            // Orbit yaw/pitch and the zoom distance act relative to the preset's own camera direction and length.
            var left = new Vector3(-heading.Y, heading.X, 0f);
            var focus = camera.Position + heading * shape.Focus.X + left * shape.Focus.Y + Vector3.UnitZ * shape.Focus.Z;
            var orbitRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, camera.OrbitYaw);
            var viewHeading = Vector3.Transform(heading, orbitRotation);
            var viewLeft = new Vector3(-viewHeading.Y, viewHeading.X, 0f);
            var horizontal = viewHeading * shape.Direction.X + viewLeft * shape.Direction.Y;
            var elevation = shape.Elevation + camera.OrbitPitch - s_defaultPitch;
            // Scripts can put the eye on its focus; a view needs some distance between them.
            var radius = MathF.Max(shape.Length * camera.Distance / s_defaultDistance, MinimumFocusDistance);
            var offset = horizontal * (MathF.Cos(elevation) * radius) + Vector3.UnitZ * (MathF.Sin(elevation) * radius);
            var eye = focus + offset;
            return new WorldCameraPose(eye, focus);
        }

        /// <summary>How far the eye and the focus of an own view may be from the avatar.</summary>
        public const float OwnViewReach = 40f;

        private WorldCameraPresets.PresetShape? _ownShape;

        /// <summary>
        /// Follows the avatar from the resident's own eye and focus offsets instead of the preset's, or from the preset's
        /// again for null. Starts it without orbit or zoom.
        /// </summary>
        public void SetOwnView((Vector3 Eye, Vector3 Focus)? offsets)
        {
            lock (_gate)
            {
                _ownShape = offsets is { } own ? WorldCameraPresets.Create(own.Eye, own.Focus) : null;
                ResetFollowView();
            }
        }

        /// <summary>
        /// The offsets that make the present view the one the camera follows with; null when it is not a view of the
        /// avatar (mouselook, the free camera, a scripted or seat camera) or is too far off.
        /// </summary>
        public (Vector3 Eye, Vector3 Focus)? MeasureOwnView()
        {
            lock (_gate)
            {
                if (_mouselook || _flycam || (_focus is null && (_following || _sitCamera is not null)))
                {
                    return null;
                }

                var pose = CaptureTargetPose();
                var heading = new Vector2(_heading.X, _heading.Y);
                heading = heading.LengthSquared() < 0.0001f ? Vector2.UnitX : Vector2.Normalize(heading);
                var eye = ToAgentFrame(pose.Eye - _position, heading) - WorldCameraPresets.ThirdPersonHeadOffset;
                var focus = ToAgentFrame(pose.Focus - _position, heading);
                return eye.Length() <= OwnViewReach && focus.Length() <= OwnViewReach ? (eye, focus) : null;
            }
        }

        private static Vector3 ToAgentFrame(Vector3 offset, Vector2 heading)
        {
            return new Vector3(offset.X * heading.X + offset.Y * heading.Y, offset.Y * heading.X - offset.X * heading.Y, offset.Z);
        }

        private void ResetFollowView()
        {
            _focus = null;
            _focusHeightOffset = 0;
            _cameraHeightOffset = 0;
            _orbitYaw = 0;
            _orbitPitch = s_defaultPitch;
            _distance = s_defaultDistance;
        }

        /// <summary>
        /// The camera view preset (official Rear/Front/Side, <c>app_settings/camera/*.xml</c>). Changing it resets the
        /// orbit and zoom like the official preset switch.
        /// </summary>
        public WorldCameraPreset Preset
        {
            get
            {
                lock (_gate)
                {
                    return _preset;
                }
            }
            set
            {
                lock (_gate)
                {
                    if (_preset == value)
                    {
                        return;
                    }

                    _preset = value;
                    _focus = null;
                    _orbitYaw = 0;
                    _orbitPitch = s_defaultPitch;
                    _distance = s_defaultDistance;
                }
            }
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

            var pathEnded = false;
            lock (_gate)
            {
                pathEnded = FollowPath(deltaSeconds);
                if (_transitionElapsed >= 0f)
                {
                    _transitionElapsed += deltaSeconds;
                    if (_transitionElapsed >= TransitionSeconds)
                    {
                        _transitionElapsed = -1f;
                    }
                }

                if (_unrollElapsed >= 0f)
                {
                    const float UnrollSeconds = 1f;
                    _unrollElapsed += deltaSeconds;
                    var t = MathF.Min(_unrollElapsed / UnrollSeconds, 1f);
                    _roll = _unrollStart * (1f - t * t * (3f - 2f * t));
                    if (t >= 1f)
                    {
                        _roll = 0f;
                        _unrollElapsed = -1f;
                    }
                }

                StepFollowCamera(deltaSeconds);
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

            if (pathEnded)
            {
                PathEnded?.Invoke();
            }
        }

        /// <summary>The alt-camera focus point (region metres), or null while the camera is focused on the avatar.</summary>
        public Vector3? FocusPoint
        {
            get
            {
                lock (_gate)
                {
                    return _focus;
                }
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
                if (_rlvFocusLocked)
                {
                    return;
                }

                var pose = CapturePoseCore();
                var offset = pose.Eye - position;
                var length = offset.Length();
                if (length < 0.0001f)
                {
                    return;
                }

                // A pick very close to the eye is a valid pivot; the official viewer clamps the focus
                // distance instead of rejecting the click (llagentcamera.cpp min zoom 0.02/0.15/0.5).
                if (length < MinimumFocusDistance)
                {
                    offset *= MinimumFocusDistance / length;
                }

                StartTransition(pose);
                _focus = position;
                _focusOffset = offset;
                _smoothedOffset = offset;
                _hasSmoothedOffset = true;
            }
        }

        /// <summary>
        /// final_click_action's Zoom: focuses the given point and places the eye at <paramref name="distance"/>
        /// along the current view direction, keeping the viewpoint orientation while framing the object
        /// (LLToolPie's CLICK_ACTION_ZOOM sets the camera position and focus from the object's bounding box).
        /// </summary>
        public void FrameAt(Vector3 position, float distance)
        {
            if (IsFinite(position) == false || float.IsFinite(distance) == false || distance <= 0f)
            {
                return;
            }

            lock (_gate)
            {
                if (_rlvFocusLocked)
                {
                    return;
                }

                var pose = CapturePoseCore();
                var offset = pose.Eye - position;
                var length = offset.Length();
                var direction = length < 0.0001f ? Vector3.UnitX : offset / length;
                var clamped = Math.Clamp(distance, MinimumFocusDistance, MaximumFocusDistance);
                StartTransition(pose);
                _focus = position;
                _focusOffset = direction * clamped;
                _smoothedOffset = _focusOffset;
                _hasSmoothedOffset = true;
            }
        }

        /// <summary>
        /// Moves a focused camera's focus (and the eye with it) by a delta while keeping the orbit offset.
        /// The official viewer tracks a focused object's motion (mTrackFocusObject); the viewport feeds it
        /// the object's per-frame movement here so an Alt-focused avatar stays centred while it walks.
        /// </summary>
        public void TranslateFocus(Vector3 delta)
        {
            if (IsFinite(delta) == false)
            {
                return;
            }

            lock (_gate)
            {
                if (_focus is { } focus)
                {
                    _focus = focus + delta;
                }
            }
        }

        /// <summary>
        /// Diagnostics: places the eye and focus directly instead of deriving them from the avatar pose,
        /// orbit angles and smoothing. Region coordinates, the same space <see cref="CapturePose"/> uses.
        /// A later focus/orbit/zoom input still works from the new offset.
        /// </summary>
        /// <summary>
        /// setCameraPosAndFocusGlobal with an animated transition (llagentcamera.cpp:2765): glides from the current pose to
        /// the given eye and focus, region coordinates. Used by the appearance customize camera.
        /// </summary>
        public void AnimateTo(Vector3 eye, Vector3 focus)
        {
            if (IsFinite(eye) == false || IsFinite(focus) == false)
            {
                return;
            }

            var offset = eye - focus;
            if (offset.LengthSquared() < 0.0001f)
            {
                return;
            }

            lock (_gate)
            {
                if (_rlvFocusLocked)
                {
                    return;
                }

                StartTransition(CapturePoseCore());
                _focus = focus;
                _focusOffset = offset;
                _smoothedOffset = offset;
                _hasSmoothedOffset = true;
            }
        }

        public void SetPose(Vector3 eye, Vector3 focus)
        {
            if (IsFinite(eye) == false || IsFinite(focus) == false)
            {
                return;
            }

            var offset = eye - focus;
            if (offset.LengthSquared() < 0.0001f)
            {
                return;
            }

            lock (_gate)
            {
                if (_rlvFocusLocked)
                {
                    return;
                }

                _focus = focus;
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
                if (_rlvFocusLocked)
                {
                    return;
                }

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

        /// <summary>
        /// Scales the eye-to-focus distance by 0.99^amount, the official camera tool's Alt-drag zoom
        /// (lltoolfocus.cpp cameraZoomIn(pow(0.99, dy))). Positive amounts (dragging down) zoom in.
        /// </summary>
        public void Dolly(float logarithmicDistance)
        {
            if (float.IsFinite(logarithmicDistance) == false)
            {
                return;
            }

            lock (_gate)
            {
                ApplyZoomFactor(MathF.Pow(0.99f, logarithmicDistance));
            }
        }

        /// <summary>
        /// Wheel zoom in the official third-person amount: each notch scales the distance by 2^0.25
        /// (llagentcamera.cpp scrollCamera, pow(sqrt(sqrt(2)), clicks)). A positive notch is one wheel
        /// click up, which zooms in. Returns true when the wheel was turned in while the camera was
        /// already at its minimum distance, which enters mouselook like llagentcamera.cpp:1021-1025.
        /// </summary>
        public bool WheelZoom(float notches)
        {
            if (float.IsFinite(notches) == false)
            {
                return false;
            }

            lock (_gate)
            {
                if (_following && _focus is null)
                {
                    // LLAgentCamera::handleScrollWheel in follow mode (llagentcamera.cpp:2212-2224): the follow camera
                    // zooms by tenths of its distance unless its position is locked, and zooming in past its minimum
                    // switches to mouselook. Clicks there are positive away from the subject.
                    if (_followCam.PositionLocked)
                    {
                        return false;
                    }

                    _followCam.Zoom(-notches);
                    return notches > 0 && _followCam.ZoomedToMinimumDistance;
                }

                var zoomIn = notches > 0;
                var atMinimum = _focus is null && _distance <= s_rearViewMinimumDistance + 0.0001f;
                ApplyZoomFactor(MathF.Pow(2f, -0.25f * notches));
                return zoomIn && atMinimum;
            }
        }

        private void ApplyZoomFactor(float factor)
        {
            if (_rlvDistanceMin is not null || _rlvDistanceMax is not null)
            {
                // At an RLV distance limit, zooming further past it is refused so the stored zoom does not run away
                // behind the clamped eye (LLAgentCamera::allowFocusOffsetChange).
                var before = RlvReferenceDistance(CaptureTargetPoseUnclamped());
                var savedDistance = _distance;
                var savedOffset = _focusOffset;
                ApplyZoomFactorCore(factor);
                var after = RlvReferenceDistance(CaptureTargetPoseUnclamped());
                if ((_rlvDistanceMax is { } maximum && after > maximum && after > before)
                    || (_rlvDistanceMin is { } minimum && after < minimum && after < before))
                {
                    _distance = savedDistance;
                    _focusOffset = savedOffset;
                }

                return;
            }

            ApplyZoomFactorCore(factor);
        }

        private void ApplyZoomFactorCore(float factor)
        {
            if (_focus is not null)
            {
                var radius = _focusOffset.Length();
                if (radius <= 0.0001f)
                {
                    return;
                }

                var target = Math.Clamp(radius * factor, FocusedZoomMinimum, FocusedZoomMaximum);
                _focusOffset *= target / radius;
                return;
            }

            _distance = Math.Clamp(_distance * factor, s_rearViewMinimumDistance, s_rearViewMaximumDistance);
        }

        private WorldCameraPose CaptureTargetPose()
        {
            WorldCameraPose target;
            if (_flycam)
            {
                // Free camera: the eye and orientation are independent of the avatar (LLFlycam).
                target = new WorldCameraPose(_flycamEye, _flycamEye + FlycamForward());
            }
            else if (_mouselook)
            {
                // First person: eye at the animated head, looking along the avatar heading (yaw and pitch).
                var heading = _heading.LengthSquared() < 0.0001f ? Vector3.UnitX : Vector3.Normalize(_heading);
                var eye = _position + new Vector3(0f, 0f, _mouselookEyeHeight);
                if (MouselookEyeForward > 0 && new Vector2(heading.X, heading.Y) is var ahead && ahead.LengthSquared() > 0.0001f)
                {
                    eye += new Vector3(Vector2.Normalize(ahead) * MouselookEyeForward, 0f);
                }

                target = new WorldCameraPose(eye, eye + heading);
            }
            else if (_following && _focus is null)
            {
                // CAMERA_MODE_FOLLOW with focus on the avatar: the scripted camera's simulated eye and focus
                // (llagentcamera.cpp:1705-1707,1858-1860); no collide plane or wheel height tweaks apply.
                target = _followCam.Pose(_position, _subjectRotation);
            }
            else if (_focus is null && _sitCamera is { } sitCamera)
            {
                // Sit target camera (llSetCameraEyeOffset/AtOffset) relative to the sat-on prim (llagentcamera.cpp:1752-1759,1905-1916).
                target = sitCamera;
            }
            else
            {
                target = _focus is { } focus
                    ? new WorldCameraPose(focus + _focusOffset, focus)
                    : CalculateViewPose((_position, _heading, _orbitYaw, _orbitPitch, _distance), CurrentShape());
                if (_focus is null && (_focusHeightOffset != 0 || _cameraHeightOffset != 0))
                {
                    // Shift+wheel raises the focus point and Ctrl+wheel raises the camera, the viewer's
                    // FocusOffsetRearView/CameraOffsetRearView z tweaks (llagentcamera.cpp:2190-2202).
                    var focusShift = new Vector3(0f, 0f, _focusHeightOffset);
                    target = target with
                    {
                        Focus = target.Focus + focusShift,
                        Eye = target.Eye + focusShift + new Vector3(0f, 0f, _cameraHeightOffset),
                    };
                }

                if (_constraintPlane is { } plane)
                {
                    target = ApplyConstraintPlane(target, plane);
                }
            }

            if (_flycam == false && _mouselook == false)
            {
                target = ApplyRlvDistanceLimits(target);
            }

            return ApplyRoll(target);
        }

        /// <summary>Rotates the camera up axis around the view direction for the official camera roll.</summary>
        private WorldCameraPose ApplyRoll(WorldCameraPose pose)
        {
            if (_roll == 0)
            {
                return pose;
            }

            var forward = pose.Focus - pose.Eye;
            var length = forward.Length();
            if (length < 0.0001f)
            {
                return pose;
            }

            forward /= length;
            return pose with { Up = Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromAxisAngle(forward, _roll)) };
        }

        /// <summary>Adds to the camera roll angle (Shift+Q/E, 45 degrees per second while held).</summary>
        public void Roll(float delta)
        {
            if (float.IsFinite(delta) == false)
            {
                return;
            }

            lock (_gate)
            {
                _roll = MathF.IEEERemainder(_roll + delta, MathF.Tau);
            }
        }

        /// <summary>Resets the camera roll to zero (Ctrl+Shift+Q/E).</summary>
        public void ResetRoll()
        {
            lock (_gate)
            {
                _roll = 0;
            }
        }

        /// <summary>The current camera roll in radians, for diagnostics.</summary>
        public float RollAngle
        {
            get
            {
                lock (_gate)
                {
                    return _roll;
                }
            }
        }

        /// <summary>The Shift+wheel focus height offset in metres, for diagnostics.</summary>
        public float FocusHeightOffset
        {
            get
            {
                lock (_gate)
                {
                    return _focusHeightOffset;
                }
            }
        }

        /// <summary>The Ctrl+wheel camera height offset in metres, for diagnostics.</summary>
        public float CameraHeightOffset
        {
            get
            {
                lock (_gate)
                {
                    return _cameraHeightOffset;
                }
            }
        }

        /// <summary>
        /// Shift+wheel vertical tweak: raises or lowers the third-person focus point by the given metres
        /// (the viewer's FocusOffsetRearView z, 0.1 m per wheel click). No effect on a focused object or
        /// while in mouselook.
        /// </summary>
        public void AdjustFocusHeight(float meters)
        {
            if (float.IsFinite(meters) == false)
            {
                return;
            }

            lock (_gate)
            {
                _focusHeightOffset = Math.Clamp(_focusHeightOffset + meters, -50f, 50f);
            }
        }

        /// <summary>
        /// Ctrl+wheel vertical tweak: raises or lowers the third-person camera relative to the focus
        /// (the viewer's CameraOffsetRearView z, 0.1 m per wheel click).
        /// </summary>
        public void AdjustCameraHeight(float meters)
        {
            if (float.IsFinite(meters) == false)
            {
                return;
            }

            lock (_gate)
            {
                _cameraHeightOffset = Math.Clamp(_cameraHeightOffset + meters, -50f, 50f);
            }
        }

        /// <summary>
        /// LLAgentCamera::updateCamera's camera-collision clamp (llagentcamera.cpp:1940-1979): when the eye
        /// would cross the simulator's half-plane, shorten the focus-to-eye offset so it stays outside by
        /// CAMERA_COLLIDE_EPSILON, never closer than MIN_CAMERA_DISTANCE.
        /// </summary>
        private static WorldCameraPose ApplyConstraintPlane(WorldCameraPose pose, Vector4 plane)
        {
            const float CollideEpsilon = 0.1f;
            const float MinimumCameraDistance = 0.1f;
            var normal = new Vector3(plane.X, plane.Y, plane.Z);
            var offset = pose.Eye - pose.Focus;
            var length = offset.Length();
            if (length < 0.0001f || normal.LengthSquared() < 0.000001f)
            {
                return pose;
            }

            var offsetDot = Vector3.Dot(offset, normal);
            if (MathF.Abs(offsetDot) < 0.001f)
            {
                offsetDot = 0.001f;
            }

            var positionDot = Vector3.Dot(pose.Focus, normal);
            var distance = length;
            if (positionDot > plane.W)
            {
                // The focus is outside the half-plane; a camera on the other side is pulled to the surface.
                if (positionDot + offsetDot < plane.W)
                {
                    distance *= (positionDot - plane.W - CollideEpsilon) / -offsetDot;
                }
            }
            else if (positionDot + offsetDot > plane.W)
            {
                distance *= (plane.W - positionDot - CollideEpsilon) / offsetDot;
            }

            distance = MathF.Max(distance, MinimumCameraDistance);
            return new WorldCameraPose(pose.Focus + offset * (distance / length), pose.Focus);
        }

        private WorldCameraPose CapturePoseCore()
        {
            var target = CaptureTargetPose();
            // The follow camera carries its own lag, so it skips the third-person offset smoothing. A path is smooth already.
            var pose = _hasSmoothedOffset && _path is null && (_following == false || _focus is not null)
                ? new WorldCameraPose(target.Focus + _smoothedOffset, target.Focus)
                : target;
            if (_transitionElapsed >= 0f)
            {
                // llsmoothstep(0, 1, time / duration) on a linear lerp of both points.
                var t = Math.Clamp(_transitionElapsed / TransitionSeconds, 0f, 1f);
                var smooth = t * t * (3f - (2f * t));
                pose = new WorldCameraPose(
                    Vector3.Lerp(_transitionStart.Eye, pose.Eye, smooth),
                    Vector3.Lerp(_transitionStart.Focus, pose.Focus, smooth));
            }

            if (_shakeStartTimestamp == 0)
            {
                return pose;
            }

            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(_shakeStartTimestamp).TotalSeconds;
            if (WorldCameraShake.TryOffset(elapsed, out var left, out var up) == false)
            {
                _shakeStartTimestamp = 0;
                return pose;
            }

            if (left == 0f && up == 0f)
            {
                return pose;
            }

            // Pan eye and focus together along the camera's left and up axes (cameraPanLeft/cameraPanUp).
            var forward = pose.Focus - pose.Eye;
            var leftAxis = Vector3.Cross(Vector3.UnitZ, forward);
            if (leftAxis.LengthSquared() < 1e-8f)
            {
                leftAxis = Vector3.UnitY;
            }

            leftAxis = Vector3.Normalize(leftAxis);
            var upAxis = Vector3.Normalize(Vector3.Cross(forward, leftAxis));
            var offset = leftAxis * left + upAxis * up;
            return pose with { Eye = pose.Eye + offset, Focus = pose.Focus + offset };
        }

        /// <summary>
        /// Starts (or restarts) the region-restart camera shake (<c>LLFloaterRegionRestarting::draw</c>). The offset is
        /// applied when the pose is captured, so the stored camera state never drifts.
        /// </summary>
        public void StartShake()
        {
            lock (_gate)
            {
                _shakeStartTimestamp = Math.Max(1, System.Diagnostics.Stopwatch.GetTimestamp());
            }
        }

        public bool IsShaking
        {
            get
            {
                lock (_gate)
                {
                    return _shakeStartTimestamp != 0
                        && System.Diagnostics.Stopwatch.GetElapsedTime(_shakeStartTimestamp).TotalSeconds < WorldCameraShake.DurationSeconds;
                }
            }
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
                    var pitch = Math.Clamp(MathF.Asin(Math.Clamp(_focusOffset.Z / radius, -1, 1)) + pitchDelta, -MaximumOrbitPitch, MaximumOrbitPitch);
                    _focusOffset = new Vector3(MathF.Cos(yaw) * MathF.Cos(pitch), MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch)) * radius;
                    return;
                }

                _orbitYaw = MathF.IEEERemainder(_orbitYaw + yawDelta, MathF.Tau);
                _orbitPitch = Math.Clamp(_orbitPitch + pitchDelta, -0.15f, 1.2f);
            }
        }

        /// <summary>
        /// Applies the held keyboard camera controls for one frame at the official rates
        /// (llagentcamera.cpp:1301-1351): orbit and pitch 90 degrees/s, pan 5 m/s, and the dolly zoom
        /// moves at the focus distance per second (expressed here through the Dolly log curve).
        /// </summary>
        public void ApplyCameraInput(WorldCameraInput input, float deltaSeconds)
        {
            if (float.IsFinite(deltaSeconds) == false || deltaSeconds <= 0 || input == WorldCameraInput.None)
            {
                return;
            }

            const float OrbitRate = MathF.PI / 2f;
            const float PanRate = 5f;
            const float ZoomRate = 100f;
            var yaw = ((input & WorldCameraInput.OrbitRight) != 0 ? 1f : 0f)
                - ((input & WorldCameraInput.OrbitLeft) != 0 ? 1f : 0f);
            var pitch = ((input & WorldCameraInput.OrbitUp) != 0 ? 1f : 0f)
                - ((input & WorldCameraInput.OrbitDown) != 0 ? 1f : 0f);
            if (yaw != 0 || pitch != 0)
            {
                Orbit(yaw * OrbitRate * deltaSeconds, pitch * OrbitRate * deltaSeconds);
            }

            var zoom = ((input & WorldCameraInput.ZoomIn) != 0 ? 1f : 0f)
                - ((input & WorldCameraInput.ZoomOut) != 0 ? 1f : 0f);
            if (zoom != 0)
            {
                Dolly(zoom * ZoomRate * deltaSeconds);
            }

            var panRight = ((input & WorldCameraInput.PanRight) != 0 ? 1f : 0f)
                - ((input & WorldCameraInput.PanLeft) != 0 ? 1f : 0f);
            var panUp = ((input & WorldCameraInput.PanUp) != 0 ? 1f : 0f)
                - ((input & WorldCameraInput.PanDown) != 0 ? 1f : 0f);
            if (panRight != 0 || panUp != 0)
            {
                Pan(panRight * PanRate * deltaSeconds, panUp * PanRate * deltaSeconds);
            }

            var roll = ((input & WorldCameraInput.RollRight) != 0 ? 1f : 0f)
                - ((input & WorldCameraInput.RollLeft) != 0 ? 1f : 0f);
            if (roll != 0)
            {
                Roll(roll * (MathF.PI / 4f) * deltaSeconds);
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
                    ApplyZoomFactor(MathF.Pow(0.88f, amount));
                    return;
                }

                if (_following)
                {
                    // The wheel zooms the follow camera unless its position is locked (llagentcamera.cpp:2212-2224);
                    // a positive amount here zooms in, the opposite of LLFollowCam::zoom's clicks.
                    if (_followCam.PositionLocked == false)
                    {
                        _followCam.Zoom(-amount);
                    }

                    return;
                }

                ApplyZoomFactor(MathF.Pow(0.88f, amount));
            }
        }

        public void FollowAvatar()
        {
            lock (_gate)
            {
                if (_focus is not null)
                {
                    StartTransition(CapturePoseCore());
                }

                _focus = null;
                _orbitYaw = 0;
                _orbitPitch = s_defaultPitch;
            }
        }

        public void ResetView()
        {
            lock (_gate)
            {
                StartTransition(CapturePoseCore());
                _focus = null;
                _orbitYaw = 0;
                _orbitPitch = s_defaultPitch;
                _distance = s_defaultDistance;
            }
        }

        /// <summary>True while a focus/reset transition is gliding (diagnostics, and keeps frames coming).</summary>
        public bool IsTransitioning
        {
            get
            {
                lock (_gate)
                {
                    return _transitionElapsed >= 0f;
                }
            }
        }

        /// <summary>
        /// Called under _gate once per frame. Enters follow mode from third person with focus on the avatar while
        /// parameters are active (changeCameraToFollow bangs the follow camera in at the current view), leaves it for
        /// mouselook or the free camera, and steps it with the subject (llagentcamera.cpp:1265-1270,1360-1392). The step
        /// continues while the camera is focused elsewhere, so returning to the avatar resumes where it left off.
        /// </summary>
        private void StepFollowCamera(float deltaSeconds)
        {
            if (_followParams is not { } parameters || _mouselook || _flycam)
            {
                _following = false;
                return;
            }

            if (_following == false)
            {
                if (_focus is not null)
                {
                    return;
                }

                var current = CapturePoseCore();
                _followCam.Reset(current.Eye, current.Focus, _position, _subjectRotation);
                _following = true;
            }

            _followCam.CopyParams(parameters, _frameOffset);
            _followCam.SetSubject(_position, _subjectRotation);
            _followCam.Update(deltaSeconds);
        }

        // Called under _gate with the pose currently on screen, before the target changes.
        private void StartTransition(WorldCameraPose current)
        {
            if (_flycam || _mouselook || IsFinite(current.Eye) == false || IsFinite(current.Focus) == false)
            {
                return;
            }

            _transitionStart = current;
            _transitionElapsed = 0f;
        }

        private static bool IsFinite(Vector3 value)
        {
            return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
        }
    }
}
