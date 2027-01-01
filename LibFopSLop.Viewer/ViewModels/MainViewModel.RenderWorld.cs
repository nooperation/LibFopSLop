using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Debug view of one object's animesh playback, for the /animesh diagnostics rows.</summary>
    public sealed record AnimeshPlaybackDebug(
        int SignaledAnimations,
        int LoadedAnimations,
        int LoadingAnimations,
        int MissingAnimations,
        long PaletteUpdates,
        int RiggedMembers,
        Vector3 ConstraintTranslation,
        float ConstraintScale);

    /// <summary>
    /// State machine for an animated object's signaled animation map. The simulator re-sends an
    /// animation with a larger sequence id when it restarts, and LLVOAvatar::processAnimationStateChanges
    /// treats a different sequence as "start motion" even when the id was already playing
    /// (llvoavatar.cpp:6263-6283). Each animation's clock starts when its asset is available, as
    /// LLKeyframeMotion is created then, not when the signal arrived.
    /// </summary>
    internal static class AnimeshPlaybackState
    {
        /// <summary>
        /// Applies a signaled id→sequence map. Returns true only when an animation started or stopped
        /// (the skinned object set changed), which bumps the palette revision; a mere sequence restart
        /// changes the pose but not which objects are drawn, and the dynamic mesh already samples the
        /// palettes at its own rebuild cadence. An animation whose sequence changed restarts only if
        /// its asset is already loaded; a new one is timed from <see cref="MarkLoaded"/>.
        /// </summary>
        public static bool Apply(
            Dictionary<Guid, int> sequences,
            Dictionary<Guid, long> started,
            Dictionary<Guid, SecondLifeAnimation> loaded,
            IReadOnlyDictionary<Guid, int> signaled,
            long now)
        {
            var setChanged = false;
            foreach (var animationId in sequences.Keys.Where(id => signaled.ContainsKey(id) == false).ToArray())
            {
                sequences.Remove(animationId);
                started.Remove(animationId);
                loaded.Remove(animationId);
                setChanged = true;
            }

            foreach (var (animationId, sequence) in signaled)
            {
                var isNew = sequences.TryGetValue(animationId, out var previous) == false;
                if (isNew == false && previous == sequence)
                {
                    continue;
                }

                sequences[animationId] = sequence;
                if (isNew == false && loaded.ContainsKey(animationId) == true)
                {
                    started[animationId] = now;
                }

                setChanged |= isNew;
            }

            return setChanged;
        }

        /// <summary>
        /// Records an animation asset that finished loading. It is dropped when the object stopped
        /// signaling the animation while the download was in flight; otherwise its clock starts now
        /// and the next palette build samples it.
        /// </summary>
        public static void MarkLoaded(
            Dictionary<Guid, int> sequences,
            Dictionary<Guid, long> started,
            Dictionary<Guid, SecondLifeAnimation> loaded,
            Guid animationId,
            SecondLifeAnimation animation,
            long now)
        {
            if (sequences.ContainsKey(animationId) == false)
            {
                return;
            }

            loaded[animationId] = animation;
            started[animationId] = now;
        }
    }

    public sealed partial class MainViewModel
    {
        /// <summary>Ultra-lite: a finer mesh level of up to so many compressed bytes replaces a coarser one. LIBFOPSLOP_FINER_MESH_BYTES, 0 for none.</summary>
        private static readonly int s_ultraLiteFinerMeshBytes =
            int.TryParse(Environment.GetEnvironmentVariable("LIBFOPSLOP_FINER_MESH_BYTES"), out var finerMeshBytes) ? finerMeshBytes : 8192;

        private readonly WorldGeometryAssetService _worldGeometryAssets = new(new MeshBlockDiskCache(), new SculptMapDiskCache());
        private readonly Dictionary<Guid, WornGeometryRetryState> _wornGeometryRetries = [];
        private long _lastWornGeometrySweepTimestamp;
        private long _wornGeometryRetriesIssued;
        private readonly record struct WornGeometryRetryState(int Attempts, long NextTimestamp);
        // Last inputs of the projected-LOD / texture-demand scan; identical inputs skip the scan.
        private bool _hasRenderObjectLodScan;
        private long _renderObjectLodRevision;
        private long _renderObjectLodGeneration;
        private long _renderObjectLodAvatarVersion;
        private long _renderObjectLodTextureRevision;
        private long _renderObjectLodTransformVersion;
        private bool _renderObjectLodHasCameraForward;
        private Vector3 _renderObjectLodCameraPosition;
        private Vector3 _renderObjectLodCameraForward;
        // The scan is sliced across a 100 ms timer so it never blocks the world tick for its full
        // 30–45 ms; this is the in-flight pass state.
        private bool _renderObjectLodScanRequested;
        private bool _renderObjectLodScanActive;
        private WorldSceneSnapshot? _renderObjectLodScanScene;
        private readonly Dictionary<uint, WorldSceneObject> _renderObjectLodScanObjects = [];
        private int _renderObjectLodScanCursor;
        // Per-thread scratch set: an instance-level set raced when the UI event pump and a background
        // texture-demand caller queued textures at the same time, corrupting the HashSet (live crash:
        // "Operations that change non-concurrent collections must have exclusive access").
        [ThreadStatic]
        private static HashSet<Guid>? t_queuedTextureScratch;
        // Resolved world positions for texture demand, keyed by object id and reused while the same
        // scene object instance remains. Linked prims resolve their parent chain every pass otherwise.
        private readonly Dictionary<Guid, TextureDemandPosition> _textureDemandPositions = [];
        private long _textureDemandPositionsGeneration = -1;
        // Whether the lists above were made without the maps lite shading does not read
        private bool _textureDemandWithoutMaps;
        private readonly record struct TextureDemandPosition(
            WorldSceneObject WorldObject,
            Vector3 Position,
            float Radius,
            bool PositionFromPose,
            long TransformVersion,
            Guid[] Textures,
            float[]? TextureFactors);
        private readonly HashSet<Guid> _textureDemandTextureSet = [];
        private readonly List<Guid> _textureDemandTextureList = [];
        private readonly List<float> _textureDemandFactorList = [];
        private Vector3 _renderObjectLodScanCameraPosition;
        private Vector3 _renderObjectLodScanCameraForward;
        private bool _renderObjectLodScanHasCameraForward;
        private long _renderObjectLodScanMeshTicks;
        private long _renderObjectLodScanDemandTicks;
        private long _renderObjectLodScanTransformVersion;
        private readonly WorldTextureAssetService _worldTextureAssets = new(new DecodedTextureDiskCache(ResolveDecodedTextureCacheDirectory()));

        /// <summary>Diagnostics: the decoded world texture cache (its CacheBytes/UpgradedBytes feed /memory).</summary>
        public WorldTextureAssetService WorldTextureAssets => _worldTextureAssets;

        internal SecondLifeSelfWearableService SelfWearables => _selfWearables;

        /// <summary>Diagnostics: the decoded mesh cache.</summary>
        public WorldGeometryAssetService WorldGeometryAssets => _worldGeometryAssets;

        /// <summary>Diagnostics: the decoded animation cache.</summary>
        public WorldAnimationAssetService WorldAnimations => _worldAnimations;

        /// <summary>Allows cold-cache benchmarks to isolate decoded texture data without deleting the user's cache.</summary>
        private static string ResolveDecodedTextureCacheDirectory()
        {
            return Environment.GetEnvironmentVariable("LIBFOPSLOP_DECODED_TEXTURE_CACHE_DIR") is { Length: > 0 } directory
                ? directory
                : ViewerPaths.RootDirectory;
        }
        private readonly WorldMaterialAssetService _worldMaterialAssets = new();
        private readonly WorldPbrMaterialAssetService _worldPbrMaterialAssets = new();
        private readonly WorldAnimationAssetService _worldAnimations = new();
        private readonly SecondLifeSelfWearableService _selfWearables = new(new WorldTextureAssetService());
        private readonly Dictionary<Guid, IReadOnlyList<WorldSurfaceMaterial>> _avatarAppearanceMaterials = new();
        // Demand of the last completed LOD/demand pass, and the map the running pass fills. They swap when a
        // pass completes, so diagnostics never read a half-built pass (it was cleared at each pass start and
        // reported most textures as "unknown" while the ~1 s of slices ran).
        private Dictionary<Guid, int> _textureDemand = [];
        private Dictionary<Guid, int> _textureDemandBuilding = [];
        private HashSet<Guid> _hudTexturesBuilding = [];
        // Supplied by the window from the viewport: per-texture projected radius of geometry actually
        // submitted last frame (rebuilt once a second). When a texture is present the demand pass uses
        // this instead of the object-level radius estimate.
        internal Func<IReadOnlyDictionary<Guid, float>?>? DrawnTextureRadiiProvider { get; set; }
        private int _textureDemandDrawn;
        private readonly Dictionary<Guid, IReadOnlyDictionary<int, WorldSurfaceMaterial>> _avatarCompositionMaterials = new();
        private readonly Dictionary<Guid, int> _avatarAppearanceCompositionVersions = [];
        private int? _selfCofVersion;
        // The local agent's hover height; the self appearance and AgentPreferences events update it.
        private float _selfHoverHeight;
        // The last dead-reckoned self position (without hover); the tick re-publishes it with the
        // current hover/seat state so a hover change applies without another movement event.
        private Vector3? _selfPresentedBasePosition;
        private readonly Dictionary<string, int> _selfCompositionTextureFaces = new(StringComparer.Ordinal)
        {
            ["head"] = SecondLifeAvatarGeometryBuilder.HeadMaterialFace,
            ["upper_body"] = SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace,
            ["lower_body"] = SecondLifeAvatarGeometryBuilder.LowerBodyMaterialFace,
            ["eyes"] = SecondLifeAvatarGeometryBuilder.EyesMaterialFace,
            ["skirt"] = SecondLifeAvatarGeometryBuilder.SkirtMaterialFace,
            ["hair"] = SecondLifeAvatarGeometryBuilder.HairMaterialFace,
        };
        private readonly Dictionary<Guid, WorldAvatarProportions> _avatarAppearanceProportions = new();
        private readonly Dictionary<Guid, byte[]> _avatarAppearanceParameters = new();
        // Last computed getHasMissingParts state, so appearance updates refresh the name tag's
        // "Loading" line only when the avatar actually enters or leaves the cloud.
        private readonly Dictionary<Guid, bool> _avatarCloudState = new();
        // Diagnostics override: forces the loading cloud or a loaded body for one avatar so the
        // state is testable offline and against live content.
        private readonly Dictionary<Guid, bool> _avatarCloudOverrides = new();
        // Avatars whose essential bakes have finished downloading at least once; a later texture
        // eviction must not send an already-visible avatar back to the cloud.
        private readonly HashSet<Guid> _avatarTexturesEverLoaded = new();
        // When an avatar with defined bake ids first waited on their downloads, for the official
        // MAX_TEXTURE_WAIT_TIME_SEC cap (llvoavatar.cpp:8647-8697).
        private readonly Dictionary<Guid, long> _avatarCloudFirstSeen = new();
        private long _lastCloudRefreshTimestamp;
        private const float CloudTextureWaitSeconds = 60f;
        private bool _cloudParticleTextureApplied;

        // The last AvatarAppearance bytes per avatar. The simulator does not resend an appearance, so an
        // avatar whose decoded state was dropped (it left the scene and came back, crossed a border, or
        // its appearance arrived before its scene entry) is rebuilt from these instead of staying a cloud.
        private readonly Dictionary<Guid, AvatarRawAppearance> _avatarRawAppearance = new();
        private long _avatarRawAppearanceEpoch;

        // Per-avatar appearance state is kept until the avatar has been out of the scene this long
        // (official avatars keep their appearance while their object lives; the scene entry of a
        // neighbour-region avatar can lag the AvatarAppearance message by seconds).
        private const double AvatarStateRetentionSeconds = 60;
        private readonly Dictionary<Guid, long> _avatarAbsentSince = new();
        private long _lastAvatarPruneTimestamp;

        // LLVOAvatar::mRuthTimer: a peer that stays a cloud re-requests its appearance with the
        // avatartexturesrequest GenericMessage, after 60 s without visual parameters
        // (processAvatarAppearance) or 120 s still loading (updateRuthTimer).
        private const double RuthNoParametersSeconds = 60;
        private const double RuthLoadingSeconds = 120;
        private readonly Dictionary<Guid, long> _avatarRuthTimers = new();
        private long _avatarRuthRequests;
        private long _avatarEarlyAppearanceRequests;
        private long _avatarAppearanceRestores;
        private long _avatarFirstPoseBypasses;

        private sealed record AvatarRawAppearance(byte[] TextureEntry, byte[] VisualParameters, bool ArrivedBeforeAvatar);

        // Seated peers and the simulator seat they sit on, followed by FollowSeatedAvatarsCore.
        private readonly Dictionary<Guid, AvatarSeat> _avatarSeats = new();

        private readonly record struct AvatarSeat(ulong RegionHandle, uint SimulatorParentLocalId);

        // The object controller replaces these byte arrays only when an update carries new values and
        // otherwise reuses the previous instance, so reference equality is a safe "unchanged" test.
        // Terse movement updates dominate a region flood; re-decoding their unchanged TextureEntry was
        // a large share of the per-update UI-thread cost.
        private readonly Dictionary<Guid, RenderMaterialCacheEntry> _renderMaterialCache = [];
        private long _inactiveTextureLoadsSkipped;

        /// <summary>Each peer's last rigged LOD, the hysteresis anchor for <see cref="SelectRenderMeshLod"/>.</summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _peerRiggedLods = new();

        /// <summary>The mesh LOD (0 lowest - 3 highest) last chosen for this peer's worn meshes, or null before any (AR3).</summary>
        public int? PeerMeshLod(Guid avatarId) => _peerRiggedLods.TryGetValue(avatarId, out var lod) ? lod : null;
        private long _materialDecodes;
        private long _materialCacheHits;
        private long _materialSharedHits;

        /// <summary>Entries at which <see cref="_sharedFaceMaterials"/> starts over.</summary>
        private const int MaximumSharedFaceMaterials = 16384;

        /// <summary>
        /// Decoded face materials by the bytes they were decoded from. A texture entry without object properties
        /// decodes to 45 faces, and builders copy prims: the same bytes arrive on many objects of a region, and
        /// again on the same object each time it re-enters the interest list (its cached row is a new array).
        /// Only decodes that depend on nothing else are kept: no PBR render material, no override and no legacy
        /// material still loading. Interface thread only, like <see cref="_renderMaterialCache"/>.
        /// </summary>
        private readonly Dictionary<FaceMaterialContentKey, IReadOnlyList<WorldSurfaceMaterial>> _sharedFaceMaterials = [];

        internal readonly struct FaceMaterialContentKey : IEquatable<FaceMaterialContentKey>
        {
            private readonly byte[] _textureEntry;
            private readonly byte[]? _textureAnimation;
            private readonly int _propertyFaceCount;
            private readonly Vector4 _fallbackColor;
            private readonly int _hash;

            public FaceMaterialContentKey(byte[] textureEntry, byte[]? textureAnimation, int propertyFaceCount, Vector4 fallbackColor)
            {
                _textureEntry = textureEntry;
                // Only a 16-byte block is an animation to the decoder.
                _textureAnimation = textureAnimation is { Length: 16 } ? textureAnimation : null;
                _propertyFaceCount = propertyFaceCount;
                _fallbackColor = fallbackColor;
                var hash = new HashCode();
                hash.AddBytes(textureEntry);
                if (_textureAnimation is not null)
                {
                    hash.AddBytes(_textureAnimation);
                }

                hash.Add(propertyFaceCount);
                hash.Add(fallbackColor);
                _hash = hash.ToHashCode();
            }

            public bool Equals(FaceMaterialContentKey other)
            {
                return _hash == other._hash
                    && _propertyFaceCount == other._propertyFaceCount
                    && _fallbackColor == other._fallbackColor
                    && _textureEntry.AsSpan().SequenceEqual(other._textureEntry)
                    && (_textureAnimation is null
                        ? other._textureAnimation is null
                        : other._textureAnimation is not null && _textureAnimation.AsSpan().SequenceEqual(other._textureAnimation));
            }

            public override bool Equals(object? obj) => obj is FaceMaterialContentKey other && Equals(other);

            public override int GetHashCode() => _hash;
        }

        private sealed record RenderMaterialCacheEntry(
            byte[]? TextureEntry,
            byte[]? TextureAnimation,
            int PropertyFaceCount,
            ObjectMaterialOverrideEvent? Override,
            Vector4 FallbackColor,
            IReadOnlyList<WorldSurfaceMaterial> Materials)
        {
            /// <summary>A face references a legacy material whose request had not finished at decode.</summary>
            public bool LegacyPending { get; init; }
        }

        /// <summary>
        /// Self-avatar parameters from the locally worn items (LLWearable::writeToAvatar). The appearance
        /// message is the region's record; the client's own wearables are authoritative for self.
        /// </summary>
        private readonly Dictionary<Guid, IReadOnlyDictionary<int, float>> _avatarWearableWeights = new();
        private readonly Dictionary<Guid, WorldAvatarGeometry> _avatarAppearanceGeometry = new();

        /// <summary>The worn-mesh joint overrides the current skinned body in <see cref="_avatarAppearanceGeometry"/> was posed with.</summary>
        private readonly Dictionary<Guid, SecondLifeAvatarGeometryOptions> _avatarAppearanceOptions = new();
        private readonly Dictionary<Guid, AvatarAnimationPlayback> _avatarAnimationPlaybacks = new();
        private readonly Dictionary<Guid, IReadOnlyList<AvatarAnimationSignal>> _avatarAnimationSignals = new();
        private readonly Dictionary<Guid, int> _avatarAnimationRequestSequences = new();
        private readonly Dictionary<Guid, IReadOnlyList<AvatarAnimationSignal>> _avatarAnimationPending = new();
        // The sex each avatar's last animation request remapped walk/run/sit for (SecondLifeMotionRemap).
        private readonly Dictionary<Guid, bool> _avatarAnimationRemapFemale = new();
        // LLWalkAdjustMotion per avatar; read by the parallel prepass only through AvatarParallelWork.WalkSpeed.
        private readonly Dictionary<Guid, SecondLifeWalkAdjustState> _avatarWalkAdjust = new();
        // LLVOAvatar::sInstances for updateTimeStep: the previous tick's avatar count.
        private int _avatarWalkAdjustInstances;
        private int _walkAdjustAnkleLeft = -2;
        private readonly Dictionary<Guid, float> _avatarPixelAreas = new();
        private readonly Dictionary<Guid, SecondLifeFlyAdjustState> _avatarFlyAdjust = new();
        // Avatar angular velocity from object updates (LLVOAvatar::getCharacterAngularVelocity); kept off the scene object
        // so the renderer does not dead-reckon avatar root rotation from it.
        private readonly Dictionary<Guid, Vector3> _avatarAngularVelocities = new();
        private volatile bool _idleMotionsEnabled = true;
        private int _idleTorsoIndex = -1;
        private int _idlePelvisIndex = -1;
        private int _idleWristRightIndex = -1;
        private readonly Dictionary<Guid, SecondLifeTargetingState> _avatarTargeting = new();
        // LLKeyframeStandMotion foot planting (SecondLifeStandMotion) and the simulator foot planes it grounds against,
        // stored in the scene frame (distance shifted by the region offset).
        private readonly Dictionary<Guid, SecondLifeStandState> _avatarStand = new();
        private readonly Dictionary<Guid, Vector4> _avatarFootPlanes = new();
        private readonly Dictionary<Guid, SecondLifeFallState> _avatarFall = new();
        private volatile bool _standMotionEnabled = true;
        private int _standHipLeftIndex = -1;
        private int _standKneeLeftIndex = -1;
        private int _standAnkleLeftIndex = -1;
        private int _standHipRightIndex = -1;
        private int _standKneeRightIndex = -1;
        private int _standAnkleRightIndex = -1;
        private int _idleChestIndex = -1;
        private int[] _breathePriorities = [];
        private int _walkAdjustAnkleRight = -2;
        private readonly Dictionary<Guid, long> _avatarAnimationNextAttempt = new();
        private readonly Dictionary<Guid, AvatarLocomotion> _avatarLocomotion = new();
        // Per-object animation playback for animesh (ObjectAnimation). Palettes are rebuilt each tick
        // and published as an immutable snapshot the viewport's dynamic mesh build can read off-thread.
        private sealed class AnimeshObjectPlayback
        {
            // Signaled id→sequence map, plus the render clock when each animation's current sequence
            // began and the loaded assets. Per-animation clocks are required: the simulator restarts
            // individual animations and their assets arrive independently.
            public Dictionary<Guid, int> Sequences { get; } = [];
            public Dictionary<Guid, long> Started { get; } = [];
            public Dictionary<Guid, SecondLifeAnimation> Animations { get; } = [];
            public HashSet<Guid> Loading { get; } = [];
            // Assets the downloader reported unavailable; not retried every tick.
            public HashSet<Guid> Missing { get; } = [];

            // Last palette update: rigged linkset members and the applied position/scale limits.
            public int RiggedMembers { get; set; }
            public Vector3 ConstraintTranslation { get; set; }
            public float ConstraintScale { get; set; } = 1f;

            // The control avatar's joint position overrides from every rigged mesh of the linkset
            // (LLVOAvatar::rebuildAttachmentOverrides on an LLControlAvatar adds the root volume and
            // addAttachmentOverridesForObject recurses into its children, llvoavatar.cpp:6698-6708, 6878-6886).
            // Rebuilt only when a member's mesh asset or decoded skin changes.
            private (Guid MeshId, WorldMeshSkin Skin)[] _overrideMeshes = [];
            private SecondLifeJointOverrides? _jointOverrides;

            /// <summary>LLVOAvatar::resetSkeleton on the control avatar: the joint overrides are rebuilt on the next update.</summary>
            public void ResetJointOverrides()
            {
                _jointOverrides = null;
                _overrideMeshes = [];
            }

            public SecondLifeJointOverrides JointOverridesFor(List<WorldSceneObject> rigged)
            {
                var same = _jointOverrides is not null && _overrideMeshes.Length == rigged.Count;
                for (var index = 0; same && index < rigged.Count; index++)
                {
                    same = _overrideMeshes[index].MeshId == rigged[index].GeometryAssetId
                        && ReferenceEquals(_overrideMeshes[index].Skin, rigged[index].Geometry!.Skin);
                }

                if (same == false)
                {
                    var meshes = new (Guid MeshId, WorldMeshSkin Skin)[rigged.Count];
                    for (var index = 0; index < rigged.Count; index++)
                    {
                        meshes[index] = (rigged[index].GeometryAssetId, rigged[index].Geometry!.Skin!);
                    }

                    _jointOverrides = SecondLifeJointOverrides.Build(SecondLifeAvatarGeometryBuilder.Definition, meshes);
                    _overrideMeshes = meshes;
                }

                return _jointOverrides!;
            }
        }

        private static readonly IReadOnlyDictionary<Guid, Matrix4x4[]> s_emptyAnimeshPalettes =
            new Dictionary<Guid, Matrix4x4[]>();
        private readonly Dictionary<Guid, AnimeshObjectPlayback> _animeshPlaybacks = new();
        private volatile IReadOnlyDictionary<Guid, Matrix4x4[]> _animeshPalettes = s_emptyAnimeshPalettes;
        private long _animeshPaletteRevision;

        /// <summary>The current per-object animesh skinning palettes (an immutable snapshot).</summary>
        public IReadOnlyDictionary<Guid, Matrix4x4[]> AnimeshPalettes => _animeshPalettes;

        /// <summary>Increments when the set of animated mesh objects changes, so the mesh rebuilds.</summary>
        public long AnimeshPaletteRevision => Interlocked.Read(ref _animeshPaletteRevision);
        /// <summary>The last blended animation sample posed for each avatar, for live diagnostics.</summary>
        private readonly Dictionary<Guid, SecondLifeAnimationSample> _avatarBlendedSamples = new();
        /// <summary>The last fully composed skeleton pose per avatar (animation + point-at), for /skeleton.</summary>
        private readonly Dictionary<Guid, SecondLifeSkeletonPose> _avatarSkeletonPoses = new();
        /// <summary>Matrix-only pose copies published to the renderer/overlay builders each tick.</summary>
        private readonly Dictionary<Guid, SecondLifeSkeletonPose> _avatarPublishedPoses = new();
        /// <summary>Reusable full pose buffers for the 30 Hz tick (Primary plus a lazy alternate for rebuilds).</summary>
        private readonly Dictionary<Guid, AvatarPoseBuffers> _avatarPoseBuffers = new();

        private sealed class AvatarPoseBuffers
        {
            public SecondLifeSkeletonPose Primary { get; } = SecondLifeAvatarGeometryBuilder.CreateDefaultPose();

            public SecondLifeSkeletonPose Alternate { get; private set; } = null!;

            public SecondLifeSkeletonPose Other(SecondLifeSkeletonPose current)
            {
                if (ReferenceEquals(current, Primary) == false)
                {
                    return Primary;
                }

                return Alternate ??= SecondLifeAvatarGeometryBuilder.CreateDefaultPose();
            }

            private SecondLifeSkeletonPose? _publishedPrimary;
            private SecondLifeSkeletonPose? _publishedAlternate;
            private int _publishedIndex = 1;

            /// <summary>
            /// Alternates two matrix-only published pose buffers; readers synchronize on the scene's
            /// AvatarSkinFrameLock while reading WorldMatrices, and the tick copies under that lock.
            /// </summary>
            public SecondLifeSkeletonPose NextPublishedPose(int boneCount)
            {
                var next = _publishedIndex == 0 ? 1 : 0;
                _publishedIndex = next;
                if (next == 0)
                {
                    if (_publishedPrimary is null || _publishedPrimary.WorldMatrices.Length != boneCount)
                    {
                        _publishedPrimary = SecondLifeSkeletonPose.CreatePublishedBuffer(boneCount);
                    }

                    return _publishedPrimary;
                }

                if (_publishedAlternate is null || _publishedAlternate.WorldMatrices.Length != boneCount)
                {
                    _publishedAlternate = SecondLifeSkeletonPose.CreatePublishedBuffer(boneCount);
                }

                return _publishedAlternate;
            }

            private SecondLifeAnimationSample? _overrideSample;

            /// <summary>
            /// Reusable sample for look-at/point-at/constraint rebuilds when no animation sample was
            /// blended (blank animation array): all rotations are cleared before applying overrides.
            /// Caller holds _avatarSampleLock.
            /// </summary>
            public SecondLifeAnimationSample RentOverrideSample(int boneCount)
            {
                if (_overrideSample is null || _overrideSample.Rotations.Length != boneCount)
                {
                    _overrideSample = new SecondLifeAnimationSample(
                        new Quaternion?[boneCount],
                        Array.Empty<Vector3?>());
                }
                else
                {
                    Array.Clear(_overrideSample.Rotations, 0, _overrideSample.Rotations.Length);
                }

                return _overrideSample;
            }
        }

        private AvatarPoseBuffers GetAvatarPoseBuffers(Guid avatarId)
        {
            if (_avatarPoseBuffers.TryGetValue(avatarId, out var buffers) == false)
            {
                buffers = new AvatarPoseBuffers();
                _avatarPoseBuffers[avatarId] = buffers;
            }

            return buffers;
        }
        // LLKeyframeMotion joint-constraint state per (avatar, animation, constraint index). The solver
        // keeps a pelvis-space position history between ticks for the intermediate-joint smoothing.
        private readonly Dictionary<(Guid AvatarId, Guid AnimationId, int Index), SecondLifeConstraintRuntime> _avatarConstraintStates = new();
        /// <summary>The worn-mesh joint overrides last applied to each posed avatar, for live diagnostics.</summary>
        private readonly Dictionary<Guid, SecondLifeJointOverrides> _avatarJointOverrides = new();
        // Signature of the worn rigged-mesh inputs the overrides were built from. The overrides depend
        // only on those skins and the static skeleton definition, so an unchanged signature reuses the
        // previous instance instead of rebuilding two arrays and a dictionary 30 times a second.
        private readonly Dictionary<Guid, (ulong Signature, long ForestCapture)> _avatarJointOverrideSignatures = new();
        private readonly Dictionary<Guid, SecondLifeAvatarPhysicsController> _avatarPhysics = new();
        private readonly Dictionary<Guid, Matrix4x4[]> _avatarBodyPalettes = [];
        private readonly HashSet<Guid> _avatarPhysicsGeometryPending = [];
        // System avatar mesh LOD (SecondLifeAvatarLod): the bucket each avatar last resolved to, and avatars whose
        // body must be rebuilt at a new bucket. Read and written under _avatarStateLock.
        private readonly Dictionary<Guid, int> _avatarLodBuckets = [];
        private readonly HashSet<Guid> _avatarLodGeometryPending = [];
        private int _avatarLodVisibleCount;
        private long _avatarLodChanges;
        private volatile bool _avatarLodEnabled = true;

        /// <summary>Diagnostics: false pins every avatar to full-detail meshes (bucket 0); the tick rebuilds the bodies.</summary>
        public void SetAvatarLodEnabled(bool enabled)
        {
            _avatarLodEnabled = enabled;
        }
        private const int MaximumAvatarLodRequestsPerTick = 8;
        // The Hand Pose last baked into each avatar's body geometry (LLKeyframeMotion's "Hand Pose"
        // data; LLHandMotion defaults to relaxed). Hands are visual-param morphs, so a pose change
        // rebuilds the body from the cached appearance.
        private readonly Dictionary<Guid, uint> _avatarHandPoses = new();
        private readonly Dictionary<Guid, AvatarHandPoseBlend> _avatarHandPoseBlends = new();
        private const uint DefaultHandPose = 1; // LLHandMotion::HAND_POSE_RELAXED
        // Blinks and hand poses are tiny head/hand morphs. Rebuilding a full body mesh for them
        // rebuilds and re-skins the peer's entire overlay fragment; beyond this radius they are
        // sub-pixel, so keep the last built morph for distant peers (the self avatar always updates).
        private const float MorphGeometryUpdateDistanceSquared = 16f * 16f;

        /// <summary>The camera is behind a head when it is more than 120 degrees off the way the head faces.</summary>
        private const float FaceBehindCosine = -0.5f;

        /// <summary>
        /// Whether the camera can be on the side an avatar's face is on. Eyelids and lips are not seen from behind, and
        /// every step of their morphs builds the avatar's whole piece of the overlay again: about once a second for one's
        /// own avatar, which the camera follows from behind.
        /// <para>
        /// The head faces the way the body does, or somewhere between that and what the avatar looks at
        /// (<paramref name="lookDirection"/>, against the avatar's root; LLHeadRotMotion turns it no more than 72 degrees,
        /// llheadrotmotion.cpp:46). A camera more than 120 degrees off both is more than 120 degrees off the head.
        /// </para>
        /// </summary>
        internal static bool IsFaceTowards(Vector3 avatarPosition, Quaternion avatarRotation, Vector3 cameraPosition, Vector3? lookDirection = null)
        {
            var rotation = avatarRotation.LengthSquared() < 0.000001f ? Quaternion.Identity : Quaternion.Normalize(avatarRotation);
            var local = Vector3.Transform(cameraPosition - avatarPosition, Quaternion.Conjugate(rotation));
            var toCamera = new Vector2(local.X, local.Y);
            // From straight above or below, and in mouselook: no side to tell
            if (toCamera.LengthSquared() < 0.25f)
            {
                return true;
            }

            toCamera = Vector2.Normalize(toCamera);
            // The avatar faces along its own X
            if (toCamera.X > FaceBehindCosine)
            {
                return true;
            }

            if (lookDirection is not { } look)
            {
                return false;
            }

            var looking = new Vector2(look.X, look.Y);
            return looking.LengthSquared() < 0.0001f || Vector2.Dot(toCamera, Vector2.Normalize(looking)) > FaceBehindCosine;
        }

        /// <summary>
        /// An in-progress hand pose cross-fade (LLHandMotion blends morph weights over
        /// HAND_MORPH_BLEND_TIME, 0.2 s). The body is rebuilt at several steps through the fade because
        /// the Hands_* morphs are baked into the geometry.
        /// </summary>
        private sealed class AvatarHandPoseBlend
        {
            public uint From;
            public uint To;
            public long Started;
            public long LastBuild;
        }

        // Hands_* visual param ids from avatar_lad.xml, indexed by LLHandMotion::eHandPose
        // (0 spread, 1 relaxed, 2 point, 3 fist, 4-6 left variants, 7-9 right variants,
        // 10 salute_right, 11 typing, 12 peace_right, 13 palm_right).
        private static readonly int[] HandPoseParameters =
            [0, 101, 102, 103, 666, 667, 668, 669, 670, 671, 766, 672, 791, 792];

        // LLHeadRotMotion eye blink timing (llheadrotmotion.cpp:60-64): 0.015 s per eye movement,
        // the right eye 5 ms behind the left, and a 0.03 s closed hold.
        private const int BlinkLeftParameter = 58;
        private const int BlinkRightParameter = 59;
        private const float BlinkCloseTime = 0.015f;
        private const float BlinkHoldTime = 0.03f;
        private const float BlinkEyeDelta = 0.005f;

        // Render-regression captures run against LIBFOPSLOP_WORLD_FIXTURE=1. Blinks follow a wall-clock
        // random schedule, so hold the eyes open in fixture mode to keep captures byte-stable.
        private static readonly bool BlinksEnabled =
            string.Equals(Environment.GetEnvironmentVariable("LIBFOPSLOP_WORLD_FIXTURE"), "1", StringComparison.Ordinal) == false;

        /// <summary>An avatar's random blink schedule and the weights last baked into its head morphs.</summary>
        private sealed class AvatarBlinkState
        {
            public long NextBlinkTimestamp;
            public long StartTimestamp;
            public float AppliedLeft;
            public float AppliedRight;
            public long LastBuildTimestamp;
        }

        private readonly Dictionary<Guid, AvatarBlinkState> _avatarBlinks = new();

        /// <summary>An avatar's lip sync: when its current speech began and the Ooh/Aah weights last baked.</summary>
        private sealed class AvatarLipSyncState
        {
            public bool Speaking;
            public long StartTimestamp;
            public float AppliedOoh;
            public float AppliedAah;
        }

        private readonly Dictionary<Guid, AvatarLipSyncState> _avatarLipSync = new();

        /// <summary>LipSyncEnabled, read by the animation tick (which may run off the UI thread).</summary>
        private volatile bool _lipSyncEnabled = true;

        // Diagnostics: head rebuilds that carried lip weights, and the largest Ooh/Aah baked (x1000).
        private long _lipSyncBuilds;
        private int _lipSyncPeakMilli;
        private readonly Dictionary<Guid, long> _avatarGeometryRequestTimestamps = [];
        private readonly Dictionary<Guid, (Vector3 Position, long Timestamp)> _avatarMotionSamples = new();
        private readonly Dictionary<Guid, AvatarAttachmentFrame> _avatarAttachmentFrames = [];
        // Reused by the 30 Hz animation tick so a crowded region does not allocate two lookup
        // structures plus one list per avatar on every tick.
        private readonly Dictionary<uint, WorldSceneObject> _animationObjectsByLocalId = [];

        // Simulator local ids are unique per region only; the scene holds several regions at once.
        private readonly WorldSceneLocalIds _sceneLocalIds = new();

        internal WorldSceneLocalIds SceneLocalIds => _sceneLocalIds;
        private readonly Dictionary<Guid, List<WorldSceneObject>> _animationWornObjectsByAvatar = [];
        private readonly List<WorldSceneObject> _animationObjectBuffer = [];
        // The avatars in it: their places and, in the same order, themselves
        private readonly List<int> _animationAvatarIndices = [];
        private readonly List<WorldSceneObject> _animationAvatars = [];
        // Counts captures of the buffer; the worker's groups by wearer hold while it has not changed
        private long _avatarForestCapture;
        private long _groupedForestCapture = -1;
        private readonly List<(Guid AvatarId, float DistanceSquared)> _animationRemoteAvatars = [];
        private readonly HashSet<Guid> _animationFullRemoteAvatars = [];
        // These are cleared at the start of each tick. The local-transform dictionary is reused
        // through a two-buffer handshake with the renderer (AvatarSkinFrameLock); avatar roots and
        // skin dictionaries stay per-tick because the published WorldAvatarSkinFrame retains them.
        private readonly List<(Guid AvatarId, AvatarAttachmentFrame Frame)> _attachmentFrames = [];
        private readonly AvatarTransformTable[] _attachmentTables = [new(local: false), new(local: false)];
        private readonly AvatarTransformTable[] _attachmentLocalTables = [new(local: true), new(local: true)];
        private int _attachmentTablePublished;
        private long _attachmentFramesPublished;
        private long _attachmentFramesCopied;
        private readonly HashSet<Guid> _animationActiveAvatars = [];
        private readonly List<(SecondLifeAnimationSample Sample, int[] Priorities, float Weight)> _animationSamples = [];
        // Sample buffers are reused across avatars within a tick; per-avatar blended output buffers
        // live in _avatarBlendedSamples and are mutated under _avatarSampleLock so diagnostics can
        // take a consistent copy.
        private readonly object _avatarSampleLock = new();
        private readonly List<SecondLifeAnimationSample> _animationSampleBufferPool = [];
        private int _animationSampleBufferUsed;
        private readonly List<(int Index, Quaternion Rotation)> _avatarConstraintPending = [];
        private readonly HashSet<int> _avatarConstraintPendingJoints = [];
        private readonly Dictionary<int, float> _animationPhysicsWeightsScratch = [];
        private readonly List<(SecondLifeAnimationSample Sample, int[] Priorities, float Weight)> _animeshSamples = new(4);
        private SecondLifeAnimationSample? _animeshBlendedScratch;
        private readonly List<WorldSceneObject> _animeshRigged = new(8);
        private List<Guid>? _animeshDeparted;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _animatedMeshRoots = new();
        private SecondLifeSkeletonPose? _animeshPoseScratch;
        private readonly List<Guid> _animationPruneScratch = [];
        private readonly List<Guid> _avatarPruneScratch = [];
        // The dynamic mesh rebuilds at ~8-10 Hz while the animation timer runs at 30 Hz; sampling
        // animesh poses/palettes at 15 Hz keeps them fresher than every rebuild without paying the
        // full 30 Hz pose+palette allocation cost.
        private const double AnimeshPaletteUpdateSeconds = 1.0 / 15.0;
        private long _lastAnimeshPaletteUpdateTimestamp;
        private long _animeshPaletteUpdates;
        private long _lastAnimeshPaletteUpdateRevision = -1;
        private readonly Dictionary<Guid, long> _textureRetryTimestamps = [];
        private readonly HashSet<Guid> _missingTextures = [];
        private readonly List<Guid> _missingTexturesInDemand = [];
        private int _missingTextureScanCursor;
        private long _missingTextureScanGeneration = -1;
        private long _avatarAnimationTickCounter;
        private long _animationPrepMilliseconds;
        private long _animationAvatarMilliseconds;
        private int _animationJellySkipped;
        private int _animationCardSkipped;

        /// <summary>Lite mode: carded avatars are posed on one animation tick in this many.</summary>
        private const int LiteCardAnimationStride = 8;

        /// <summary>Lite mode poses animesh at this multiple of the usual palette interval.</summary>
        private const double LiteAnimeshCadence = 2.0;

        private bool _liteAvatarMorphs;
        private long _animationLiteMorphSkips;

        /// <summary>
        /// Lite mode skips the cosmetic body morphs unless this is set (diagnostics A/B): avatar physics (the
        /// spring-driven chest, belly and seat morphs), eye blinks, lip sync and hand-pose fades. Each of them
        /// re-tessellates the avatar's body and rebuilds its whole overlay fragment, attachments included, several
        /// times a second for a change of a few pixels. Bodies keep the relaxed hands and open eyes they load with.
        /// </summary>
        public bool LiteAvatarMorphs
        {
            get => _liteAvatarMorphs;
            set => _liteAvatarMorphs = value;
        }

        private bool _liteDeferTextures = Environment.GetEnvironmentVariable("LIBFOPSLOP_LITE_DEFER_TEXTURES") != "0";
        private bool _liteDemandDecode = Environment.GetEnvironmentVariable("LIBFOPSLOP_LITE_DEMAND_DECODE") != "0";
        private long _liteDemandDecodeStarts;
        private long _liteDemandDecodeUnknown;
        private long _liteDemandDecodeHeld;
        private readonly Dictionary<Guid, long> _liteDemandWaiting = [];

        /// <summary>
        /// The waiting ids that were reloads of a record the scene already held (its payload released after the
        /// upload) when they were held back, as opposed to first loads of a deferred texture.
        /// </summary>
        private readonly HashSet<Guid> _liteDemandWaitingReloads = [];
        private int _liteDemandWaitingCount;
        private float _liteTextureDemandScale = ParseLiteTextureDemandScale(
            Environment.GetEnvironmentVariable("LIBFOPSLOP_LITE_TEXTURE_SCALE"));
        private float _textureDemandObjectScale = 1f;
        private float _textureDemandDrawnScale = 1f;

        /// <summary>
        /// Longest a deferred texture waits for the demand scan to size it before it starts at the cap. The scan
        /// runs in 4 ms slices and needs several seconds per pass while a region loads (88 of 362 starts timed out
        /// at 2.5 s in a cold session); the decoders are saturated then anyway, so the wait costs nothing.
        /// </summary>
        private const double LiteDemandWaitSeconds = 5.0;

        /// <summary>
        /// Lite mode asks for half the texture resolution per screen pixel. The demand buckets give a surface
        /// 2.2 to 8.7 texels per rendered pixel across its projected diameter (512 px from a 118 px diameter,
        /// 256 px from 29 px, at the 736 px reference focal length); at 0.5 that is 1.1 to 4.3. In lite Bonifacio
        /// the on-screen textures asking for 512 px fell from 147 to 116 and the demanded pixels by 13%, with
        /// cold-cache captures at 0.5 and 1 indistinguishable.
        /// </summary>
        public const float DefaultLiteTextureDemandScale = 0.5f;

        /// <summary>The main view's focal length over the demand reference (<c>WorldViewport.TextureDemandFocalScale</c>).</summary>
        internal Func<float>? TextureDemandFocalScaleProvider { get; set; }

        /// <summary>
        /// Lite mode's factor on the projected size a texture's demand bucket is chosen from (0.125 to 1; 1 = the
        /// usual buckets). <c>LIBFOPSLOP_LITE_TEXTURE_SCALE</c>, <c>liteMode textureScale=</c>.
        /// </summary>
        public float LiteTextureDemandScale
        {
            get => _liteTextureDemandScale;
            set => _liteTextureDemandScale = float.IsFinite(value) ? Math.Clamp(value, 0.125f, 1f) : DefaultLiteTextureDemandScale;
        }

        internal static float ParseLiteTextureDemandScale(string? value)
        {
            return float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var scale) == true
                && float.IsFinite(scale) == true
                ? Math.Clamp(scale, 0.125f, 1f)
                : DefaultLiteTextureDemandScale;
        }

        /// <summary>
        /// Factors on the projected radius (radius / distance) before it picks a demand bucket: one for the
        /// object-level estimate and one for the size the viewport drew. Outside lite both are 1. In lite both
        /// carry <paramref name="liteScale"/>, and the object-level estimate, which is all a texture has before
        /// its first draw, is also put in rendered pixels (<paramref name="focalScale"/>, the main view's focal
        /// length over the reference); the drawn size already is.
        /// </summary>
        internal static (float Object, float Drawn) SelectTextureDemandScales(bool lite, float liteScale, float focalScale)
        {
            if (lite == false)
            {
                return (1f, 1f);
            }

            var focal = float.IsFinite(focalScale) && focalScale > 0f ? Math.Clamp(focalScale, 0.25f, 4f) : 1f;
            return (liteScale * focal, liteScale);
        }

        // Texture load requests by the path that queued them (loadTimeline.textureLoadSources): which requester
        // keeps the texture service busy is otherwise invisible, since every path ends in the same call.
        private long _textureQueuedFacePrioritized;
        private long _textureQueuedFace;
        private long _textureQueuedParticleLight;
        private long _textureQueuedLegacyMaps;
        private long _textureQueuedTerrain;
        private long _textureQueuedRepair;
        private long _textureQueuedReload;

        /// <summary>
        /// Lite mode starts a deferred texture's load at its demand bucket (<see cref="LiteFirstDecodePriority"/>),
        /// so the first decode has the size the surface needs. Without it a load that finds a free slot starts at
        /// priority 0 and decodes at the tier cap, and deferral leaves the queue short enough that nearly every
        /// load does. Cleared for A/B (<c>LIBFOPSLOP_LITE_DEMAND_DECODE=0</c>, <c>liteMode demandDecode=</c>).
        /// </summary>
        public bool LiteDemandDecode
        {
            get => _liteDemandDecode;
            set => _liteDemandDecode = value;
        }

        /// <summary>
        /// Lite mode loads a face texture only once a built mesh references it
        /// (<see cref="WorldScene.DeferTextureUntilReferenced"/>), unless this is cleared (diagnostics A/B). Clearing
        /// it, or leaving lite mode, queues everything that was held back.
        /// </summary>
        public bool LiteDeferTextures
        {
            get => _liteDeferTextures;
            set
            {
                _liteDeferTextures = value;
                if (value == false)
                {
                    RenderScene.ReleaseDeferredTextures();
                }
            }
        }

        private bool _liteDeferGeometry = Environment.GetEnvironmentVariable("LIBFOPSLOP_LITE_DEFER_GEOMETRY") != "0";
        private readonly HashSet<Guid> _liteDeferredGeometry = [];
        private long _liteGeometryDeferred;
        private long _liteGeometryActivated;
        private long _liteGeometryLodSkips;
        private long _meshLodRaises;
        private long _meshLodDrops;

        /// <summary>How far past the draw distance lite mode loads mesh and sculpt geometry: twice the static build margin.</summary>
        internal const float LiteGeometryMargin = 32f;

        /// <summary>
        /// Lite mode loads the mesh or sculpt geometry of a world object only once the object is within the draw
        /// distance plus <see cref="LiteGeometryMargin"/> of the camera, and asks for another mesh LOD only inside
        /// that range. Outside lite every object of the region and its neighbours is fetched and decoded on
        /// arrival and again at every LOD step the moving camera causes, drawn or not: a login plus one 100 m
        /// camera move in a busy city ran 21,500 mesh decodes through the one background slot, with texture decodes
        /// and static cell builds queued behind them for up to 9 and 22 s. Avatars, attachments and HUDs are not
        /// deferred. <c>LIBFOPSLOP_LITE_DEFER_GEOMETRY=0</c>, <c>liteMode deferGeometry=false</c>; turning it off, or
        /// leaving lite mode, queues everything that was held back.
        /// </summary>
        public bool LiteDeferGeometry
        {
            get => _liteDeferGeometry;
            set
            {
                _liteDeferGeometry = value;
                if (value == false)
                {
                    ReleaseLiteDeferredGeometry();
                }
            }
        }

        /// <summary>True when an object's nearest point is beyond the range lite mode loads geometry for.</summary>
        internal static bool IsBeyondLiteGeometryRange(float distance, float radius, float drawDistance)
        {
            return float.IsFinite(distance) == true
                && distance - MathF.Max(0f, radius) > MathF.Max(0f, drawDistance) + LiteGeometryMargin;
        }

        /// <summary>
        /// Lite mode's detail scan passes over what is out of range (<see cref="WorldFarObjectSleep"/>), unless this is
        /// cleared (<c>liteMode farSleep=false</c>, for a comparison).
        /// </summary>
        public bool LiteFarObjectSleep
        {
            get => _liteFarObjectSleep;
            set => _liteFarObjectSleep = value;
        }

        private bool _liteFarObjectSleep = true;
        private bool _renderObjectLodScanSleeps;
        private readonly WorldFarObjectSleep _farObjectSleep = new();

        private bool LiteGeometryDeferralActive =>
            _liteDeferGeometry == true && _settings.WorldLiteMode == true && _settings.WorldHudOnly == false;

        /// <summary>
        /// True for a world object (no avatar, attachment or HUD in its parent chain, and the chain complete) whose
        /// nearest point is out of lite's geometry range.
        /// </summary>
        private bool ShouldDeferLiteGeometry(WorldSceneObject worldObject)
        {
            if (LiteGeometryDeferralActive == false || IsWorldPlacedObject(worldObject) == false)
            {
                return false;
            }

            var position = Vector3.Transform(Vector3.Zero, ResolveSceneObjectTransform(worldObject));
            var distance = Vector3.Distance(RenderCamera.CapturePose().Eye, position);
            var radius = worldObject.Scale.Length() * 0.5f;
            return IsBeyondLiteGeometryRange(distance, radius, EffectiveWorldDrawDistance)
                && WorldSkyline.Includes(distance, radius) == false;
        }

        /// <summary>True when the object and every parent up to its root are in the scene and none is an avatar or worn.</summary>
        private bool IsWorldPlacedObject(WorldSceneObject worldObject)
        {
            var current = worldObject;
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.AttachmentPoint != 0 || current.Shape == WorldPrimitiveShape.Avatar)
                {
                    return false;
                }

                if (current.ParentLocalId == 0)
                {
                    return true;
                }

                if (RenderScene.TryGetObjectByLocalId(current.ParentLocalId, out var parent) == false || parent is null)
                {
                    // The parent has not arrived: where the object is, and whether it is worn, is not known yet.
                    return false;
                }

                current = parent;
            }

            return false;
        }

        /// <summary>Queues the geometry of every object lite mode held back (the mode or the deferral was turned off).</summary>
        internal void ReleaseLiteDeferredGeometry()
        {
            Guid[] ids;
            lock (_liteDeferredGeometry)
            {
                ids = [.. _liteDeferredGeometry];
                _liteDeferredGeometry.Clear();
            }

            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            foreach (var id in ids)
            {
                if (RenderScene.TryGetObject(id, out var worldObject) == true && worldObject is not null)
                {
                    QueueRenderGeometry(client, worldObject, force: true);
                }
            }
        }

        private long _animationPublishMilliseconds;
        private long _animationPrepAllocatedBytes;
        private long _animationAvatarAllocatedBytes;
        private long _animationPublishAllocatedBytes;
        private long _animationSamplesAllocatedBytes;
        private long _animationPoseAllocatedBytes;
        private long _animationAttachmentAllocatedBytes;
        private long _animationPhysicsAllocatedBytes;
        private long _animationAnimeshAllocatedBytes;
        // Region-entry load milestones; -1 means the milestone has not been observed for the current region.
        private long _loadTimelineStartedTimestamp;
        private double _loadFirstTerrainMilliseconds = -1;
        private double _loadFirstObjectMilliseconds = -1;
        private double _loadHundredObjectsMilliseconds = -1;
        private double _loadFirstTextureMilliseconds = -1;
        private double _loadFirstTextureDecodeMilliseconds = -1;
        private double _loadFirstTextureUploadMilliseconds = -1;
        private int _loadPeakObjects;
        private readonly LoadMilestoneTracker _loadMilestones = new();
        private readonly WorldSelfAvatarMotion _selfAvatarMotion = new();
        private long _selfAvatarMotionTimestamp;
        private readonly HashSet<Guid> _avatarAnimationInFlight = [];
        private static readonly IReadOnlyDictionary<Guid, Matrix4x4> s_emptyAttachmentTransforms = new Dictionary<Guid, Matrix4x4>();
        private static readonly IReadOnlyDictionary<Guid, Matrix4x4[]> s_emptyAttachmentSkins = new Dictionary<Guid, Matrix4x4[]>();
        private static readonly IReadOnlyDictionary<Guid, SecondLifeSkeletonPose> s_emptyPoses = new Dictionary<Guid, SecondLifeSkeletonPose>();
        private static readonly IReadOnlyDictionary<int, float> s_emptyPhysicsWeights = new Dictionary<int, float>();
        private volatile bool _attachmentBonesEnabled = true;
        private volatile bool _physicsTestEnabled;
        private bool _selfAvatarGeometryBuildInFlight;
        private bool _remoteAvatarGeometryBuildInFlight;
        private long _selfAvatarGeometryUpdates;
        private long _remoteAvatarGeometryUpdates;
        private long _avatarSkinFrameVersion;

        // Dedicated animation worker mailbox: the UI timer only captures the avatar forest and
        // signals this worker; the heavy posing/skinning/publish work runs off the UI thread.
        // All shared avatar animation state is guarded by _avatarStateLock (the worker holds it
        // for the tick; UI events and diagnostics take it for their own mutations/reads).
        private readonly object _avatarStateLock = new();
        private readonly AutoResetEvent _avatarTickSignal = new(false);
        private Thread? _avatarTickThread;
        private int _avatarTickBusy;
        private volatile bool _avatarTickShutdown;
        private long _avatarSessionEpoch;
        private long _avatarTickRequestEpoch;
        private long _avatarTickRequestGeneration;
        private Guid _avatarTickRequestSelfId;
        private WorldCameraPose _avatarTickRequestCameraPose;
        private float _avatarTickRequestPixelsPerRadian;
        private bool _avatarTickRequestMouselook;
        private long _animationPumpMilliseconds;
        private long _animationPumpAllocatedBytes;
        private long _animationDroppedTicks;

        // Animation-state events that arrived while the animation worker held _avatarStateLock for its tick. Only
        // the latest set per avatar matters; the UI thread used to block on the lock for the whole tick (about 5%
        // of its time while a crowded region streamed in).
        private readonly Lock _deferredAnimationGate = new();
        private readonly Dictionary<Guid, AvatarAnimationStateEvent> _deferredAnimationStates = [];
        private readonly List<AvatarAnimationStateEvent> _deferredAnimationScratch = [];
        private readonly Queue<Action> _deferredAvatarStateActions = new();
        private long _animationStatesDeferred;

        // Per-thread scratch for the parallel avatar prepass (animation sampling + base pose build).
        // Shared state dictionaries stay owned by the serial tick phase under _avatarStateLock;
        // parallel tasks only read immutable inputs and write their own pose/sample buffers.
        private sealed class AvatarSampleScratch
        {
            public AvatarSampleScratch(int boneCount)
            {
                BoneCount = boneCount;
                Blended = new SecondLifeAnimationSample(
                    new Quaternion?[boneCount],
                    new Vector3?[boneCount]);
            }

            public int BoneCount { get; }

            public List<(SecondLifeAnimationSample Sample, int[] Priorities, float Weight)> Samples { get; } = new(4);

            private readonly List<SecondLifeAnimationSample> _buffers = new(4);

            private int _used;

            public SecondLifeAnimationSample Blended { get; }

            public void Reset()
            {
                Samples.Clear();
                _used = 0;
            }

            public SecondLifeAnimationSample Rent(int boneCount)
            {
                if (_used >= _buffers.Count)
                {
                    _buffers.Add(new SecondLifeAnimationSample(
                        new Quaternion?[boneCount],
                        new Vector3?[boneCount]));
                }

                return _buffers[_used++];
            }
        }

        [ThreadStatic]
        private static AvatarSampleScratch? t_avatarSampleScratch;

        private struct AvatarParallelWork
        {
            public Guid AvatarId;
            public WorldSceneObject Avatar;
            public byte[] Parameters;
            public IReadOnlyDictionary<int, float>? PhysicsWeights;
            public IReadOnlyDictionary<int, float>? WearableWeights;
            public SecondLifeJointOverrides JointOverrides;
            public AvatarPoseBuffers PoseBuffers;
            public AvatarAnimationPlayback? Playback;
            public float WalkSpeed;
            public IdleMotionFlags IdleMotions;
            public double IdleSeconds;
            public float FlyRoll;
            public Quaternion TargetingRotation;
            public SecondLifeStandState? Stand;
            public SecondLifeFallState? Fall;
            public SecondLifeAnimationSample? Blended;
            public uint ActiveHandPose;
            public int HandPosePriority;
            public bool Completed;
        }

        private readonly Dictionary<Guid, int> _animationParallelLookup = [];
        private AvatarParallelWork[] _animationParallelWork = [];

        // Dedicated helper threads for the per-avatar parallel prepass. They park on Monitor and are
        // woken only when a tick has eligible avatars, so the prepass never depends on thread-pool
        // availability (which is saturated by texture/geometry decode during region entry).
        private readonly object _avatarParallelGate = new();
        private Thread[] _avatarParallelHelpers = [];
        private int _avatarParallelDegree = 1;
        private long _avatarParallelGeneration;
        private int _avatarParallelNextIndex;
        private int _avatarParallelCompleted;
        private int _avatarParallelCount;
        private SecondLifeSkeleton? _avatarParallelSkeleton;
        private long _avatarParallelNow;
        private bool _avatarParallelStop;
        private volatile bool _avatarParallelPosingEnabled = true;

        /// <summary>Diagnostics A/B switch for the per-avatar parallel pose prepass.</summary>
        public bool AvatarParallelPosingEnabled
        {
            get => _avatarParallelPosingEnabled;
            set => _avatarParallelPosingEnabled = value;
        }

        // Waking the helpers and waiting for them costs about as much as posing two avatars
        private const int MinimumParallelPoses = 4;

        private void RunAvatarParallelItems(int count, SecondLifeSkeleton skeleton, long now)
        {
            long generation;
            lock (_avatarParallelGate)
            {
                _avatarParallelCount = count;
                _avatarParallelNextIndex = 0;
                _avatarParallelCompleted = 0;
                _avatarParallelSkeleton = skeleton;
                _avatarParallelNow = now;
                generation = ++_avatarParallelGeneration;
                Monitor.PulseAll(_avatarParallelGate);
            }

            ProcessAvatarParallelItems(generation);

            lock (_avatarParallelGate)
            {
                while (_avatarParallelCompleted < _avatarParallelCount)
                {
                    Monitor.Wait(_avatarParallelGate);
                }

                _avatarParallelSkeleton = null;
            }
        }

        private void ProcessAvatarParallelItems(long generation)
        {
            while (true)
            {
                int index;
                lock (_avatarParallelGate)
                {
                    if (_avatarParallelStop == true || _avatarParallelGeneration != generation)
                    {
                        return;
                    }

                    if (_avatarParallelNextIndex >= _avatarParallelCount)
                    {
                        return;
                    }

                    index = _avatarParallelNextIndex++;
                }

                try
                {
                    ProcessAvatarParallelWorkItem(index);
                }
                catch (Exception exception)
                {
                    DiagnosticsHub.Record("avatar-animation", "Avatar parallel pose prepass failed.", new
                    {
                        type = exception.GetType().Name,
                        message = exception.Message,
                    });
                }

                lock (_avatarParallelGate)
                {
                    _avatarParallelCompleted++;
                    if (_avatarParallelCompleted >= _avatarParallelCount)
                    {
                        Monitor.PulseAll(_avatarParallelGate);
                    }
                }
            }
        }

        private void ProcessAvatarParallelWorkItem(int index)
        {
            var work = _animationParallelWork[index];
            if (work.Completed == true)
            {
                return;
            }

            try
            {
                var skeleton = _avatarParallelSkeleton!;
                var now = _avatarParallelNow;
                var boneCount = skeleton.Bones.Count;
                var scratch = t_avatarSampleScratch;
                if (scratch is null || scratch.BoneCount != boneCount)
                {
                    scratch = new AvatarSampleScratch(boneCount);
                    t_avatarSampleScratch = scratch;
                }

                scratch.Reset();
                SecondLifeAnimationSample? blended = null;
                var activeHandPose = DefaultHandPose;
                var handPosePriority = int.MinValue;
                var torsoTaken = 0f;
                var pelvisTaken = 0f;
                if (work.Playback is { } playback)
                {
                    if ((work.IdleMotions & IdleMotionFlags.Breathe) != 0)
                    {
                        AddBreatheSample(work.IdleMotions, work.IdleSeconds, scratch.Rent(boneCount), scratch.Samples);
                    }

                    foreach (var entry in playback.Animations)
                    {
                        var elapsed = (float)Stopwatch.GetElapsedTime(entry.StartedTimestamp, now).TotalSeconds;
                        if (entry.Animation.Loop == false
                            && elapsed > entry.Animation.Duration + entry.Animation.EaseOutDuration)
                        {
                            continue;
                        }

                        var weight = EntryBlendWeight(entry, elapsed, work.Fall);
                        if (weight <= 0)
                        {
                            continue;
                        }

                        var animationPriority = entry.Animation.GetMaxPriority(skeleton);
                        if (animationPriority >= handPosePriority)
                        {
                            handPosePriority = animationPriority;
                            activeHandPose = entry.Animation.HandPose;
                        }

                        var animationSample = scratch.Rent(boneCount);
                        entry.Animation.SampleInto(skeleton, ResolveAnimationEntryTime(entry, elapsed, work.WalkSpeed), animationSample);
                        if (WorldAvatarOverlayBuilder.DebugIgnoreAnimationPositions == true)
                        {
                            Array.Clear(animationSample.Positions, 0, animationSample.Positions.Length);
                        }

                        ApplyStandMotionSample(work.Stand, entry, animationSample);
                        ApplyFallMotionSample(work.Fall, entry, elapsed, animationSample);

                        var parallelPriorities = entry.Animation.GetJointPrioritiesCached(skeleton);
                        torsoTaken += TorsoWeightTaken(work.IdleMotions, animationSample, parallelPriorities, weight);
                        pelvisTaken += PelvisWeightTaken(work.IdleMotions, animationSample, parallelPriorities, weight);
                        scratch.Samples.Add((
                            animationSample,
                            parallelPriorities,
                            weight));
                    }

                    if (scratch.Samples.Count > 0)
                    {
                        SecondLifeAnimation.BlendInto(scratch.Samples, scratch.Blended);
                        ApplyBodyNoise(work.IdleMotions, work.IdleSeconds, torsoTaken, scratch.Blended);
                        ApplyFlyRoll(work.IdleMotions, work.FlyRoll, pelvisTaken, scratch.Blended);
                        ApplyTargeting(work.IdleMotions, work.TargetingRotation, torsoTaken, scratch.Blended);
                        var output = GetAvatarBlendedSampleBuffer(work.AvatarId, boneCount);
                        lock (_avatarSampleLock)
                        {
                            Array.Copy(scratch.Blended.Rotations, output.Rotations, boneCount);
                            Array.Copy(scratch.Blended.Positions, output.Positions, boneCount);
                        }

                        blended = output;
                    }
                }

                SecondLifeAvatarGeometryBuilder.BuildPoseDefaultInto(
                    work.PoseBuffers.Primary,
                    work.Parameters,
                    blended,
                    weightOverrides: work.PhysicsWeights,
                    baseWeightOverrides: work.WearableWeights,
                    jointOverrides: work.JointOverrides);
                work.Blended = blended;
                work.ActiveHandPose = activeHandPose;
                work.HandPosePriority = handPosePriority;
                work.Completed = true;
            }
            catch (Exception exception)
            {
                work.Completed = false;
                DiagnosticsHub.Record("avatar-animation", "Avatar parallel pose prepass failed; falling back to serial pose.", new
                {
                    avatarId = work.AvatarId,
                    type = exception.GetType().Name,
                    message = exception.Message,
                });
            }

            _animationParallelWork[index] = work;
        }

        private void AvatarParallelHelperLoop()
        {
            var lastGeneration = 0L;
            while (true)
            {
                long generation;
                lock (_avatarParallelGate)
                {
                    while (_avatarParallelStop == false && _avatarParallelGeneration == lastGeneration)
                    {
                        Monitor.Wait(_avatarParallelGate);
                    }

                    FrameThreadPolicy.ApplyToFrameFeedThread();

                    if (_avatarParallelStop == true)
                    {
                        return;
                    }

                    generation = _avatarParallelGeneration;
                    lastGeneration = generation;
                }

                try
                {
                    ProcessAvatarParallelItems(generation);
                }
                catch (Exception exception)
                {
                    DiagnosticsHub.Record("avatar-animation", "Avatar parallel helper failed.", new
                    {
                        type = exception.GetType().Name,
                        message = exception.Message,
                    });
                }
            }
        }

        private sealed record AvatarGeometryRequest(
            Guid AvatarId,
            byte[] Parameters,
            SecondLifeAvatarGeometryOptions Options,
            IReadOnlyDictionary<int, float>? PhysicsWeights,
            IReadOnlyDictionary<int, float>? WearableWeights,
            WorldAvatarGeometry PreviousGeometry);

        private sealed record AvatarGeometryResult(AvatarGeometryRequest Request, WorldAvatarGeometry? Geometry, Exception? Error);


        private Dictionary<Guid, Matrix4x4> _attachmentFrameScratchTransforms = [];
        private Dictionary<Guid, Matrix4x4> _attachmentFrameScratchLocalTransforms = [];
        private long _attachmentFrameChildRefreshes;
        private long _animationPrepTicksTotal;
        private long _animationAvatarTicksTotal;
        private long _animationPublishTicksTotal;
        private long _animationPosedAvatarsTotal;

        /// <summary>
        /// Merges a skipped avatar's last frame. A worn object that changed, arrived or left since the frame was
        /// built has its linkset's children composed again below the roots' last placement; the roots themselves
        /// wait for the next pose, as they always have.
        /// </summary>
        private void MergeAvatarAttachmentFrame(
            WorldSceneObject avatar,
            Dictionary<Guid, List<WorldSceneObject>> wornObjectsByAvatar,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId)
        {
            if (_avatarAttachmentFrames.TryGetValue(avatar.Id, out var frame) == false)
            {
                return;
            }

            var worn = wornObjectsByAvatar.TryGetValue(avatar.Id, out var wornList) ? wornList : s_noWornObjects;
            if (frame.IsComposedFrom(worn, _groupedForestCapture) == false)
            {
                var roots = _attachmentFrameScratchTransforms;
                var localRoots = _attachmentFrameScratchLocalTransforms;
                roots.Clear();
                localRoots.Clear();
                foreach (var worldObject in worn)
                {
                    if (worldObject.AttachmentPoint == 0 || worldObject.ParentLocalId != avatar.LocalId)
                    {
                        continue;
                    }

                    if (frame.Transforms.TryGetValue(worldObject.Id, out var root) == true)
                    {
                        roots[worldObject.Id] = root;
                    }

                    if (frame.LocalTransforms.TryGetValue(worldObject.Id, out var localRoot) == true)
                    {
                        localRoots[worldObject.Id] = localRoot;
                    }
                }

                frame.ExchangeRoots(ref _attachmentFrameScratchTransforms, ref _attachmentFrameScratchLocalTransforms);
                frame.ComposeChildren(worn, objectsByLocalId, _groupedForestCapture);
                _attachmentFrameChildRefreshes++;
            }

            _attachmentFrames.Add((avatar.Id, frame));
        }

        private enum AvatarLocomotion
        {
            Idle,
            Walk,
            Run,
        }

        private sealed record AvatarAnimationEntry(
            Guid Id,
            SecondLifeAnimation Animation,
            long StartedTimestamp,
            SecondLifeWalkMotionClock? WalkClock = null);

        /// <summary>
        /// The keyframe time to sample: real time since start, except for LLKeyframeWalkMotion ids, whose private clock
        /// runs at the avatar's Walk Speed (SecondLifeWalkAdjust).
        /// </summary>
        private static float ResolveAnimationEntryTime(AvatarAnimationEntry entry, float elapsed, float walkSpeed)
            => entry.WalkClock is { } clock
                ? entry.Animation.ResolveTime(clock.Advance(elapsed, walkSpeed, entry.Animation.Duration))
                : entry.Animation.ResolveTime(elapsed);

        [Flags]
        private enum IdleMotionFlags : byte
        {
            None = 0,
            BodyNoise = 1,
            Breathe = 2,
            FlyAdjust = 4,
            Targeting = 8,
        }

        /// <summary>LLFlyAdjustMotion's priority: HIGHER, additive on the pelvis.</summary>
        private const int FlyAdjustPriority = 3;

        /// <summary>Diagnostics A/B switch for LLBodyNoiseMotion/LLBreatheMotionRot.</summary>
        public void SetIdleMotionsEnabled(bool enabled) => _idleMotionsEnabled = enabled;

        public bool IdleMotionsEnabled => _idleMotionsEnabled;

        /// <summary>LLKeyframeStandMotion foot planting; off restores the stand animation's own leg rotations (A/B).</summary>
        public void SetStandMotionEnabled(bool enabled) => _standMotionEnabled = enabled;

        public bool StandMotionEnabled => _standMotionEnabled;

        /// <summary>
        /// Which idle motions run for an avatar this tick (SecondLifeIdleMotions): body noise for everyone without a
        /// gun-aim signal, breathe for the self avatar outside mouselook; both from 10,000 px (last tick's area).
        /// </summary>
        private IdleMotionFlags GetIdleMotionFlags(Guid avatarId, bool isSelf)
        {
            if (_idleMotionsEnabled == false)
            {
                return IdleMotionFlags.None;
            }

            var flags = _avatarFlyAdjust.TryGetValue(avatarId, out var flyState) == true && flyState.Roll != 0f
                ? IdleMotionFlags.FlyAdjust
                : IdleMotionFlags.None;
            var area = _avatarPixelAreas.GetValueOrDefault(avatarId);
            var gunAim = IsGunAimSignalled(avatarId);
            if (gunAim == true && area >= SecondLifeTargetingMotion.MinimumPixelArea && _avatarTargeting.ContainsKey(avatarId) == true)
            {
                flags |= IdleMotionFlags.Targeting;
            }

            // Mouselook stops the self body noise and breathe (llagentcamera.cpp:2326), not the targeting.
            if (area >= SecondLifeIdleMotions.MinimumPixelArea && (isSelf == false || _avatarTickRequestMouselook == false))
            {
                if (gunAim == false)
                {
                    flags |= IdleMotionFlags.BodyNoise;
                }

                if (isSelf == true)
                {
                    flags |= IdleMotionFlags.Breathe;
                }
            }

            return flags;
        }

        private bool IsGunAimSignalled(Guid avatarId)
        {
            if (_avatarAnimationSignals.TryGetValue(avatarId, out var signals) == false)
            {
                return false;
            }

            for (var index = 0; index < signals.Count; index++)
            {
                if (SecondLifeIdleMotions.IsGunAim(signals[index].Id) == true)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// LLTargetingMotion for one freshly posed avatar: while a gun-aim animation is signalled, measure the torso and
        /// right wrist of the pose just built against the LOOK_AT direction and update the additive torso rotation the
        /// next pose applies. Without a LOOK_AT row the rotation holds, as upstream returns early without LookAtPoint.
        /// </summary>
        private void UpdateAvatarTargeting(WorldSceneObject avatar, SecondLifeSkeletonPose pose, float pixelArea, long now)
        {
            if (_idleMotionsEnabled == false
                || pixelArea < SecondLifeTargetingMotion.MinimumPixelArea
                || IsGunAimSignalled(avatar.Id) == false)
            {
                _avatarTargeting.Remove(avatar.Id);
                return;
            }

            if (_avatarTargeting.TryGetValue(avatar.Id, out var state) == false)
            {
                _avatarTargeting[avatar.Id] = new SecondLifeTargetingState { LastTimestamp = now };
                return;
            }

            var deltaSeconds = (float)Stopwatch.GetElapsedTime(state.LastTimestamp, now).TotalSeconds;
            state.LastTimestamp = now;
            var rotations = pose.WorldRotations;
            if ((uint)_idleTorsoIndex >= (uint)rotations.Length
                || (uint)_idleWristRightIndex >= (uint)rotations.Length
                || TryResolveLookAtDirection(avatar, out var lookAt) == false)
            {
                return;
            }

            state.Rotation = SecondLifeTargetingMotion.Update(
                state.Rotation,
                lookAt,
                Quaternion.CreateFromRotationMatrix(rotations[_idleTorsoIndex]),
                Quaternion.CreateFromRotationMatrix(rotations[_idleWristRightIndex]),
                Quaternion.CreateFromRotationMatrix(pose.LocalRotations[_idleTorsoIndex]),
                deltaSeconds);
        }

        /// <summary>
        /// LLKeyframeFallMotion::onActivate on the main thread: when a standup entry first appears (or restarts), capture
        /// the ground-normal tilt under the avatar and the landing-speed ease-in for the samplers. Null without standup.
        /// </summary>
        private SecondLifeFallState? PrepareFallState(WorldSceneObject avatar, AvatarAnimationPlayback? playback, bool isSelf)
        {
            if (playback is null)
            {
                return null;
            }

            AvatarAnimationEntry? standup = null;
            foreach (var entry in playback.Animations)
            {
                if (entry.Id == SecondLifeFallMotion.StandupId)
                {
                    standup = entry;
                    break;
                }
            }

            if (standup is null)
            {
                _avatarFall.Remove(avatar.Id);
                return null;
            }

            if (_avatarFall.TryGetValue(avatar.Id, out var state) == true && state.StartedTimestamp == standup.StartedTimestamp)
            {
                return state;
            }

            state ??= new SecondLifeFallState();
            _avatarFall[avatar.Id] = state;
            state.StartedTimestamp = standup.StartedTimestamp;
            state.EaseIn = SecondLifeFallMotion.EaseIn(GetCharacterVelocity(avatar, isSelf).Z);

            // getGround at the character position, with the normal brought into the avatar frame.
            var rotation = Quaternion.Normalize(avatar.Rotation);
            var position = avatar.Position;
            var normal = Vector3.UnitZ;
            if (RenderScene.TryGetLandHeight(position.X, position.Y, out var landHeight) == true)
            {
                var footPlane = _avatarFootPlanes.TryGetValue(avatar.Id, out var plane) == true ? plane : Vector4.Zero;
                normal = SecondLifeStandMotion.ResolveGround(
                    position, landHeight, LandNormalAt(position.X, position.Y, landHeight), footPlane).Normal;
            }

            state.GroundRotation = SecondLifeFallMotion.GroundRotation(Vector3.Transform(normal, Quaternion.Conjugate(rotation)));
            return state;
        }

        private static float EntryBlendWeight(AvatarAnimationEntry entry, float elapsed, SecondLifeFallState? fall)
            => fall is not null && entry.Id == SecondLifeFallMotion.StandupId && fall.StartedTimestamp == entry.StartedTimestamp
                ? entry.Animation.GetBlendWeight(elapsed, fall.EaseIn)
                : entry.Animation.GetBlendWeight(elapsed);

        /// <summary>LLKeyframeFallMotion::onUpdate: tilt the standup's pelvis state from the ground normal back to upright.</summary>
        private void ApplyFallMotionSample(SecondLifeFallState? fall, AvatarAnimationEntry entry, float elapsed, SecondLifeAnimationSample sample)
        {
            if (fall is null
                || entry.Id != SecondLifeFallMotion.StandupId
                || fall.StartedTimestamp != entry.StartedTimestamp
                || (uint)_idlePelvisIndex >= (uint)sample.Rotations.Length
                || sample.Rotations[_idlePelvisIndex] is not { } pelvis)
            {
                return;
            }

            sample.Rotations[_idlePelvisIndex] = SecondLifeFallMotion.ApplyToPelvis(
                pelvis,
                fall.GroundRotation,
                SecondLifeFallMotion.SlerpAmount(elapsed, entry.Animation.Duration));
        }

        private SecondLifeStandState? GetStandState(Guid avatarId)
        {
            if (_standMotionEnabled == false)
            {
                _avatarStand.Remove(avatarId);
                return null;
            }

            if (_avatarStand.TryGetValue(avatarId, out var state) == false)
            {
                state = new SecondLifeStandState();
                _avatarStand[avatarId] = state;
            }

            return state;
        }

        /// <summary>
        /// LLKeyframeStandMotion's joint states inside the blend: record the stand motion's keyframe hip/knee/ankle
        /// rotations for the next solve, then replace them with the last solve so priorities and fades blend the
        /// planted legs exactly as upstream blends the motion's own states. Runs on animation workers; it touches only
        /// this avatar's state, which the main thread reads after the prepass joins.
        /// </summary>
        private void ApplyStandMotionSample(SecondLifeStandState? stand, AvatarAnimationEntry entry, SecondLifeAnimationSample sample)
        {
            if (stand is null || stand.KeySampled == true || SecondLifeStandMotion.IsStandMotion(entry.Id) == false)
            {
                return;
            }

            var rotations = sample.Rotations;
            var length = (uint)rotations.Length;
            if ((uint)_standHipLeftIndex >= length || (uint)_standKneeLeftIndex >= length || (uint)_standAnkleLeftIndex >= length
                || (uint)_standHipRightIndex >= length || (uint)_standKneeRightIndex >= length || (uint)_standAnkleRightIndex >= length
                || rotations[_standHipLeftIndex] is not { } hipLeft
                || rotations[_standKneeLeftIndex] is not { } kneeLeft
                || rotations[_standAnkleLeftIndex] is not { } ankleLeft
                || rotations[_standHipRightIndex] is not { } hipRight
                || rotations[_standKneeRightIndex] is not { } kneeRight
                || rotations[_standAnkleRightIndex] is not { } ankleRight)
            {
                // LLKeyframeStandMotion::onInitialize fails without all six leg states.
                return;
            }

            if (stand.StandId != entry.Id || stand.StartedTimestamp != entry.StartedTimestamp)
            {
                // onActivate: a (re)started stand counts frames again and recaptures its base pose.
                stand.StandId = entry.Id;
                stand.StartedTimestamp = entry.StartedTimestamp;
                stand.Frame = 0;
                stand.HasResult = false;
            }

            stand.KeyHipLeft = hipLeft;
            stand.KeyKneeLeft = kneeLeft;
            stand.KeyAnkleLeft = ankleLeft;
            stand.KeyHipRight = hipRight;
            stand.KeyKneeRight = kneeRight;
            stand.KeyAnkleRight = ankleRight;
            stand.KeySampled = true;
            if (stand.HasResult == true)
            {
                rotations[_standHipLeftIndex] = stand.HipLeft;
                rotations[_standKneeLeftIndex] = stand.KneeLeft;
                rotations[_standAnkleLeftIndex] = stand.AnkleLeft;
                rotations[_standHipRightIndex] = stand.HipRight;
                rotations[_standKneeRightIndex] = stand.KneeRight;
                rotations[_standAnkleRightIndex] = stand.AnkleRight;
            }
        }

        /// <summary>
        /// LLKeyframeStandMotion::onUpdate for one freshly posed avatar: skip two frames, capture the hip/knee base pose
        /// on the third, then ground each keyframe ankle (land or foot plane) and solve both legs. The next tick's
        /// sampling substitutes the result into the stand motion's joint states.
        /// </summary>
        private void UpdateAvatarStandMotion(WorldSceneObject avatar, SecondLifeSkeletonPose pose, float pixelArea)
        {
            if (_avatarStand.TryGetValue(avatar.Id, out var stand) == false)
            {
                return;
            }

            if (stand.KeySampled == false)
            {
                // No stand motion played this tick: it deactivated.
                stand.StandId = Guid.Empty;
                stand.StartedTimestamp = 0;
                stand.Frame = 0;
                stand.HasResult = false;
                return;
            }

            stand.KeySampled = false;
            var bones = (uint)pose.WorldPositions.Length;
            if (avatar.ParentLocalId != 0
                || pixelArea < SecondLifeStandMotion.MinimumPixelArea
                || (uint)_idlePelvisIndex >= bones
                || (uint)_standAnkleLeftIndex >= bones
                || (uint)_standAnkleRightIndex >= bones)
            {
                return;
            }

            if (stand.Frame < SecondLifeStandMotion.SetupFrame)
            {
                stand.Frame++;
                return;
            }

            if (stand.Frame == SecondLifeStandMotion.SetupFrame)
            {
                // LLJointSolverRP3::setupJoints: the solve always restarts from this frame's hip and knee.
                stand.HipLeftBase = stand.KeyHipLeft;
                stand.KneeLeftBase = stand.KeyKneeLeft;
                stand.HipRightBase = stand.KeyHipRight;
                stand.KneeRightBase = stand.KeyKneeRight;
                stand.Frame++;
            }

            var pelvisWorld = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(pose.WorldRotations[_idlePelvisIndex]));
            var footPlane = _avatarFootPlanes.TryGetValue(avatar.Id, out var plane) == true ? plane : Vector4.Zero;
            (stand.HipLeft, stand.KneeLeft, stand.AnkleLeft) = SolveStandLeg(
                avatar, pose, pelvisWorld, footPlane,
                _standHipLeftIndex, _standKneeLeftIndex, _standAnkleLeftIndex,
                stand.HipLeftBase, stand.KneeLeftBase, stand.KeyHipLeft, stand.KeyKneeLeft, stand.KeyAnkleLeft,
                SecondLifeStandMotion.LeftBAxis, out stand.LeftDrop);
            (stand.HipRight, stand.KneeRight, stand.AnkleRight) = SolveStandLeg(
                avatar, pose, pelvisWorld, footPlane,
                _standHipRightIndex, _standKneeRightIndex, _standAnkleRightIndex,
                stand.HipRightBase, stand.KneeRightBase, stand.KeyHipRight, stand.KeyKneeRight, stand.KeyAnkleRight,
                SecondLifeStandMotion.RightBAxis, out stand.RightDrop);
            stand.HasResult = true;
        }

        private (Quaternion Hip, Quaternion Knee, Quaternion Ankle) SolveStandLeg(
            WorldSceneObject avatar,
            SecondLifeSkeletonPose pose,
            Quaternion pelvisWorld,
            Vector4 footPlane,
            int hip,
            int knee,
            int ankle,
            Quaternion hipBase,
            Quaternion kneeBase,
            Quaternion keyHip,
            Quaternion keyKnee,
            Quaternion keyAnkle,
            Vector3 bAxis,
            out float drop)
        {
            // The motion's private hip/knee/ankle chain: the posed hip, the joints' (scaled) offsets, keyframe rotations.
            var hipPosition = pose.WorldPositions[hip];
            var kneeOffset = pose.LocalPositions[knee] * pose.LocalScales[hip];
            var ankleOffset = pose.LocalPositions[ankle] * pose.LocalScales[knee];
            var hipWorld = SecondLifeConstraintSolver.ComposeRow(keyHip, pelvisWorld);
            var kneeWorld = SecondLifeConstraintSolver.ComposeRow(keyKnee, hipWorld);
            var ankleLocal = hipPosition + Vector3.Transform(kneeOffset, hipWorld) + Vector3.Transform(ankleOffset, kneeWorld);

            // getGround in the scene frame; outside any region the official returns the segment midpoint (the ankle).
            var rotation = Quaternion.Normalize(avatar.Rotation);
            var origin = avatar.Position + new Vector3(0f, 0f, avatar.AvatarHoverHeight);
            var scene = origin + Vector3.Transform(ankleLocal, rotation);
            var goal = ankleLocal;
            var normal = Vector3.UnitZ;
            if (RenderScene.TryGetLandHeight(scene.X, scene.Y, out var landHeight) == true)
            {
                var (ground, groundNormal) = SecondLifeStandMotion.ResolveGround(
                    scene, landHeight, LandNormalAt(scene.X, scene.Y, landHeight), footPlane);
                var inverse = Quaternion.Conjugate(rotation);
                goal = Vector3.Transform(ground - origin, inverse);
                normal = Vector3.Transform(groundNormal, inverse);
            }
            else
            {
                normal = Vector3.Transform(Vector3.UnitZ, Quaternion.Conjugate(rotation));
            }

            drop = ankleLocal.Z - goal.Z;
            return SecondLifeStandMotion.SolveLeg(
                pelvisWorld, hipPosition, hipBase, kneeBase, kneeOffset, ankleOffset, keyAnkle, goal, normal, bAxis);
        }

        /// <summary>The land normal from central height differences 0.25 m apart (LLWorld::resolveLandNormalGlobal).</summary>
        private Vector3 LandNormalAt(float x, float y, float height)
        {
            const float epsilon = 0.25f;
            var left = RenderScene.TryGetLandHeight(x - epsilon, y, out var leftHeight) ? leftHeight : height;
            var right = RenderScene.TryGetLandHeight(x + epsilon, y, out var rightHeight) ? rightHeight : height;
            var down = RenderScene.TryGetLandHeight(x, y - epsilon, out var downHeight) ? downHeight : height;
            var up = RenderScene.TryGetLandHeight(x, y + epsilon, out var upHeight) ? upHeight : height;
            return Vector3.Normalize(new Vector3(
                -(right - left) / (2f * epsilon),
                -(up - down) / (2f * epsilon),
                1f));
        }

        private Quaternion GetTargetingRotation(Guid avatarId)
            => _avatarTargeting.TryGetValue(avatarId, out var state) == true ? state.Rotation : Quaternion.Identity;

        /// <summary>LLTargetingMotion's additive torso rotation, sharing body noise's leftover-weight rule (they never run together).</summary>
        private void ApplyTargeting(IdleMotionFlags flags, Quaternion rotation, float torsoTaken, SecondLifeAnimationSample blended)
        {
            if ((flags & IdleMotionFlags.Targeting) == 0
                || torsoTaken >= 1f
                || (uint)_idleTorsoIndex >= (uint)blended.Rotations.Length)
            {
                return;
            }

            blended.Rotations[_idleTorsoIndex] = SecondLifeIdleMotions.ApplyAdditive(
                blended.Rotations[_idleTorsoIndex],
                rotation,
                1f - torsoTaken);
        }

        /// <summary>
        /// Motion time for the idle motions: upstream starts them when the avatar is created, so each avatar gets its own
        /// fixed phase (from its id) on one shared clock instead of per-avatar state.
        /// </summary>
        private static double IdleMotionSeconds(Guid avatarId, long now)
            => now / (double)Stopwatch.Frequency + (avatarId.GetHashCode() & 0x3FF) * 1.25;

        /// <summary>LLBreatheMotionRot as a chest-only sample at MEDIUM priority, first in order so newer motions win ties.</summary>
        private void AddBreatheSample(
            IdleMotionFlags flags,
            double seconds,
            SecondLifeAnimationSample buffer,
            List<(SecondLifeAnimationSample Sample, int[] Priorities, float Weight)> samples)
        {
            if ((flags & IdleMotionFlags.Breathe) == 0 || _idleChestIndex < 0 || _idleChestIndex >= buffer.Rotations.Length)
            {
                return;
            }

            Array.Clear(buffer.Rotations);
            Array.Clear(buffer.Positions);
            buffer.Rotations[_idleChestIndex] = SecondLifeIdleMotions.Breathe(seconds);
            samples.Add((buffer, _breathePriorities, 1f));
        }

        /// <summary>The torso weight a HIGH-or-higher normal state claims ahead of the additive body noise.</summary>
        private float TorsoWeightTaken(IdleMotionFlags flags, SecondLifeAnimationSample sample, int[] priorities, float weight)
            => (flags & (IdleMotionFlags.BodyNoise | IdleMotionFlags.Targeting)) != 0
                ? JointWeightTaken(_idleTorsoIndex, SecondLifeIdleMotions.HighPriority, sample, priorities, weight)
                : 0f;

        /// <summary>The pelvis weight a HIGHER-or-higher normal state claims ahead of the additive fly banking.</summary>
        private float PelvisWeightTaken(IdleMotionFlags flags, SecondLifeAnimationSample sample, int[] priorities, float weight)
            => (flags & IdleMotionFlags.FlyAdjust) != 0
                ? JointWeightTaken(_idlePelvisIndex, FlyAdjustPriority, sample, priorities, weight)
                : 0f;

        private static float JointWeightTaken(int bone, int minimumPriority, SecondLifeAnimationSample sample, int[] priorities, float weight)
            => (uint)bone < (uint)priorities.Length
                && priorities[bone] >= minimumPriority
                && sample.Rotations[bone] is not null
                    ? Math.Clamp(weight, 0f, 1f)
                    : 0f;

        /// <summary>LLFlyAdjustMotion: pelvis roll about its own Z (the flight axis once a fly pose pitches it forward).</summary>
        private void ApplyFlyRoll(IdleMotionFlags flags, float roll, float pelvisTaken, SecondLifeAnimationSample blended)
        {
            if ((flags & IdleMotionFlags.FlyAdjust) == 0
                || pelvisTaken >= 1f
                || (uint)_idlePelvisIndex >= (uint)blended.Rotations.Length)
            {
                return;
            }

            blended.Rotations[_idlePelvisIndex] = SecondLifeIdleMotions.ApplyAdditive(
                blended.Rotations[_idlePelvisIndex],
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, roll),
                1f - pelvisTaken);
        }

        private float GetFlyRoll(Guid avatarId)
            => _avatarFlyAdjust.TryGetValue(avatarId, out var state) == true ? state.Roll : 0f;

        private void ApplyBodyNoise(IdleMotionFlags flags, double seconds, float torsoTaken, SecondLifeAnimationSample blended)
        {
            if ((flags & IdleMotionFlags.BodyNoise) == 0
                || torsoTaken >= 1f
                || (uint)_idleTorsoIndex >= (uint)blended.Rotations.Length)
            {
                return;
            }

            blended.Rotations[_idleTorsoIndex] = SecondLifeIdleMotions.ApplyAdditive(
                blended.Rotations[_idleTorsoIndex],
                SecondLifeIdleMotions.BodyNoise(seconds),
                1f - torsoTaken);
        }

        private void EnsureIdleMotionBones(SecondLifeSkeleton skeleton)
        {
            if (_breathePriorities.Length == skeleton.Bones.Count)
            {
                return;
            }

            _idleTorsoIndex = skeleton.IndexOf("mTorso");
            _idlePelvisIndex = skeleton.IndexOf("mPelvis");
            _idleWristRightIndex = skeleton.IndexOf("mWristRight");
            _idleChestIndex = skeleton.IndexOf("mChest");
            _standHipLeftIndex = skeleton.IndexOf("mHipLeft");
            _standKneeLeftIndex = skeleton.IndexOf("mKneeLeft");
            _standAnkleLeftIndex = skeleton.IndexOf("mAnkleLeft");
            _standHipRightIndex = skeleton.IndexOf("mHipRight");
            _standKneeRightIndex = skeleton.IndexOf("mKneeRight");
            _standAnkleRightIndex = skeleton.IndexOf("mAnkleRight");
            var priorities = new int[skeleton.Bones.Count];
            Array.Fill(priorities, int.MinValue);
            if (_idleChestIndex >= 0)
            {
                priorities[_idleChestIndex] = SecondLifeIdleMotions.MediumPriority;
            }

            _breathePriorities = priorities;
        }

        private float GetAvatarWalkSpeed(Guid avatarId)
            => _avatarWalkAdjust.TryGetValue(avatarId, out var state) == true ? state.WalkSpeed : 1f;

        /// <summary>
        /// LLWalkAdjustMotion for one freshly posed avatar: active while a walk/run/turn/crouchwalk is signalled (and, for
        /// others, while updateTimeStep keeps the servo), measuring the ankles of the pose just built. The resulting Walk
        /// Speed drives the walk clocks on the avatar's next pose.
        /// </summary>
        private void UpdateAvatarWalkAdjust(
            WorldSceneObject avatar,
            SecondLifeSkeleton skeleton,
            SecondLifeSkeletonPose pose,
            bool isSelf,
            float pixelArea,
            long now)
        {
            var walkSignalled = false;
            if (_avatarAnimationSignals.TryGetValue(avatar.Id, out var signals) == true)
            {
                for (var index = 0; index < signals.Count; index++)
                {
                    if (SecondLifeWalkAdjust.StartsWalkAdjust(signals[index].Id) == true)
                    {
                        walkSignalled = true;
                        break;
                    }
                }
            }

            UpdateAvatarFlyAdjust(avatar, isSelf, walkSignalled, pixelArea, now);
            var active = walkSignalled == true
                && SecondLifeWalkAdjust.AllowedFor(isSelf, _avatarWalkAdjustInstances, pixelArea) == true;
            if (active == false)
            {
                if (_avatarWalkAdjust.TryGetValue(avatar.Id, out var inactive) == true)
                {
                    SecondLifeWalkAdjust.Deactivate(inactive);
                }

                return;
            }

            if (_walkAdjustAnkleLeft == -2)
            {
                _walkAdjustAnkleLeft = skeleton.IndexOf("mAnkleLeft");
                _walkAdjustAnkleRight = skeleton.IndexOf("mAnkleRight");
            }

            var positions = pose.WorldPositions;
            if ((uint)_walkAdjustAnkleLeft >= (uint)positions.Length || (uint)_walkAdjustAnkleRight >= (uint)positions.Length)
            {
                return;
            }

            var rotation = avatar.Rotation.LengthSquared() < 0.000001f ? Quaternion.Identity : Quaternion.Normalize(avatar.Rotation);
            var left = Vector3.Transform(positions[_walkAdjustAnkleLeft], rotation);
            var right = Vector3.Transform(positions[_walkAdjustAnkleRight], rotation);
            var left2 = new Vector2(left.X, left.Y);
            var right2 = new Vector2(right.X, right.Y);
            if (_avatarWalkAdjust.TryGetValue(avatar.Id, out var state) == false)
            {
                state = new SecondLifeWalkAdjustState();
                _avatarWalkAdjust[avatar.Id] = state;
            }

            if (state.Active == false)
            {
                SecondLifeWalkAdjust.Activate(state, left2, right2);
                state.LastTimestamp = now;
                return;
            }

            var deltaSeconds = (float)Stopwatch.GetElapsedTime(state.LastTimestamp, now).TotalSeconds;
            state.LastTimestamp = now;
            SecondLifeWalkAdjust.Update(state, GetCharacterVelocity(avatar, isSelf), rotation, left2, right2, deltaSeconds);
        }

        /// <summary>
        /// LLVOAvatar::getCharacterVelocity. The self scene object carries no velocity (its presentation is
        /// client-driven, not dead-reckoned), so the self avatar reads the simulator-reported agent velocity.
        /// </summary>
        private Vector3 GetCharacterVelocity(WorldSceneObject avatar, bool isSelf)
        {
            if (isSelf == false)
            {
                return avatar.Velocity;
            }

            try
            {
                return _session.Client?.Avatar.Motion?.Velocity ?? Vector3.Zero;
            }
            catch (InvalidOperationException)
            {
                return Vector3.Zero;
            }
        }

        /// <summary>
        /// LLFlyAdjustMotion: active while in the air, not sitting and no walk animation is signalled
        /// (processAnimationStateChanges, llvoavatar.cpp:6177-6190). In the air is the feet more than 0.25 m above the land
        /// under the avatar (updateCharacter's FOOT_GROUND_COLLISION_TOLERANCE test, without the object ground). The roll
        /// it produces is applied to the pelvis on the avatar's next pose.
        /// </summary>
        private void UpdateAvatarFlyAdjust(WorldSceneObject avatar, bool isSelf, bool walkSignalled, float pixelArea, long now)
        {
            var inAir = walkSignalled == false
                && avatar.ParentLocalId == 0
                && pixelArea >= SecondLifeWalkAdjust.FlyAdjustMinimumPixelArea
                && (RenderScene.TryGetLandHeight(avatar.Position.X, avatar.Position.Y, out var land) == false
                    || avatar.Position.Z - 0.5f * avatar.Scale.Z - land > SecondLifeWalkAdjust.FootGroundTolerance);
            if (inAir == false)
            {
                _avatarFlyAdjust.Remove(avatar.Id);
                return;
            }

            if (_avatarFlyAdjust.TryGetValue(avatar.Id, out var state) == false)
            {
                // onActivate: roll 0.
                _avatarFlyAdjust[avatar.Id] = new SecondLifeFlyAdjustState { LastTimestamp = now };
                return;
            }

            var deltaSeconds = (float)Stopwatch.GetElapsedTime(state.LastTimestamp, now).TotalSeconds;
            state.LastTimestamp = now;
            var speed = GetCharacterVelocity(avatar, isSelf).Length();
            var yawRate = _avatarAngularVelocities.TryGetValue(avatar.Id, out var angular) == true ? angular.Z : 0f;
            state.Roll = SecondLifeWalkAdjust.NextFlyRoll(state.Roll, SecondLifeWalkAdjust.FlyTargetRoll(speed, yawRate), deltaSeconds);
        }

        private sealed record AvatarAnimationPlayback(
            IReadOnlyList<AvatarAnimationEntry> Animations);

        internal object AvatarPlaybackDiagnostics
        {
            get
            {
                lock (_avatarStateLock)
                {
                    return new
                    {
                        selfLocomotion = _selfId == Guid.Empty ? "None" : _avatarLocomotion.GetValueOrDefault(_selfId).ToString(),
                        selfAnimations = _selfId != Guid.Empty && _avatarAnimationPlaybacks.TryGetValue(_selfId, out var playback) == true
                            ? playback.Animations.Select(entry => entry.Id).ToArray()
                            : Array.Empty<Guid>(),
                        // The raw simulator-signaled set, without the locally selected stand/walk/run base that
                        // selfAnimations adds. Comparing the two tells an agent why a pose is playing: the
                        // simulator's locomotion animation (e.g. a server-side fly asset) or our speed heuristic.
                        selfSignals = _selfId != Guid.Empty && _avatarAnimationSignals.TryGetValue(_selfId, out var signals) == true
                            ? signals.Select(signal => signal.Id).ToArray()
                            : Array.Empty<Guid>(),
                        playbacks = _avatarAnimationPlaybacks.Count,
                        inFlight = _avatarAnimationInFlight.Count,
                    };
                }
            }
        }

        /// <summary>
        /// Diagnostics: every avatar's raw signaled animation set and the playback entries chosen from it,
        /// marking which entry is the locally selected stand/walk/run base. Must run on the UI thread.
        /// </summary>
        public object CaptureAnimationDebug()
        {
            lock (_avatarStateLock)
            {
                return CaptureAnimationDebugCore();
            }
        }

        private object CaptureAnimationDebugCore()
        {
            var selfId = _selfId;
            var avatars = new List<object>(_avatarAnimationSignals.Count);
            foreach (var (avatarId, signals) in _avatarAnimationSignals)
            {
                var locomotion = _avatarLocomotion.GetValueOrDefault(avatarId);
                var baseId = SecondLifeMotionRemap.Remap(
                    locomotion switch
                    {
                        AvatarLocomotion.Walk => AnimationsClient.WalkAnimationId,
                        AvatarLocomotion.Run => AnimationsClient.RunAnimationId,
                        _ => AnimationsClient.StandAnimationId,
                    },
                    _avatarAnimationRemapFemale.GetValueOrDefault(avatarId, true));
                var playback = _avatarAnimationPlaybacks.TryGetValue(avatarId, out var entries)
                    ? entries.Animations.Select(entry => new
                    {
                        id = entry.Id,
                        @base = entry.Id == baseId,
                        startedSeconds = Math.Round(Stopwatch.GetElapsedTime(entry.StartedTimestamp).TotalSeconds, 2),
                    }).ToArray()
                    : [];
                avatars.Add(new
                {
                    avatarId,
                    self = avatarId == selfId,
                    locomotion = locomotion.ToString(),
                    signals = signals.Select(signal => new
                    {
                        signal.Id,
                        signal.Sequence,
                        sourceObjectId = signal.SourceObjectId,
                    }).ToArray(),
                    playback,
                    // LLWalkAdjustMotion: the Walk Speed that drives this avatar's keyframe walk clocks.
                    // LLKeyframeStandMotion: the solve's frame counter and how far each foot's ground target sits below
                    // the stand keyframe's ankle (positive = the leg reaches down).
                    stand = _avatarStand.TryGetValue(avatarId, out var stand) == true && stand.StandId != Guid.Empty
                        ? new
                        {
                            standId = stand.StandId,
                            frame = stand.Frame,
                            solved = stand.HasResult,
                            leftDrop = Math.Round(stand.LeftDrop, 4),
                            rightDrop = Math.Round(stand.RightDrop, 4),
                            footPlane = _avatarFootPlanes.TryGetValue(avatarId, out var plane) == true
                                ? new[] { Math.Round(plane.X, 4), Math.Round(plane.Y, 4), Math.Round(plane.Z, 4), Math.Round(plane.W, 3) }
                                : null,
                        }
                        : null,
                    // LLKeyframeFallMotion (standup): the activation ease-in and the ground tilt it rises out of.
                    fall = _avatarFall.TryGetValue(avatarId, out var fall) == true
                        ? new
                        {
                            easeIn = fall.EaseIn,
                            tiltDegrees = Math.Round(2.0 * Math.Acos(Math.Clamp(Math.Abs(fall.GroundRotation.W), 0f, 1f)) * 180.0 / Math.PI, 2),
                        }
                        : null,
                    walkAdjust = _avatarWalkAdjust.TryGetValue(avatarId, out var walkAdjust) == true
                        ? new
                        {
                            active = walkAdjust.Active,
                            walkSpeed = Math.Round(walkAdjust.WalkSpeed, 3),
                            adjustedSpeed = Math.Round(walkAdjust.AdjustedSpeed, 3),
                        }
                        : null,
                    // LLBodyNoiseMotion/LLBreatheMotionRot: which run, and the torso/chest priority each playing
                    // animation claims (torso >= 2 at full weight hides the noise; chest >= 1 hides breathe).
                    idle = new
                    {
                        flags = GetIdleMotionFlags(avatarId, avatarId == selfId).ToString(),
                        pixelArea = Math.Round(_avatarPixelAreas.GetValueOrDefault(avatarId)),
                        flyRoll = _avatarFlyAdjust.TryGetValue(avatarId, out var flyAdjust) == true ? Math.Round(flyAdjust.Roll, 4) : (double?)null,
                        targetingDegrees = _avatarTargeting.TryGetValue(avatarId, out var targeting) == true
                            ? Math.Round(2.0 * Math.Acos(Math.Clamp(Math.Abs(targeting.Rotation.W), 0f, 1f)) * 180.0 / Math.PI, 2)
                            : (double?)null,
                        torsoPriorities = entries?.Animations
                            .Select(entry => (uint)_idleTorsoIndex < (uint)entry.Animation.GetJointPrioritiesCached(SecondLifeAvatarGeometryBuilder.Skeleton).Length
                                ? entry.Animation.GetJointPrioritiesCached(SecondLifeAvatarGeometryBuilder.Skeleton)[_idleTorsoIndex]
                                : int.MinValue)
                            .Where(priority => priority != int.MinValue)
                            .ToArray(),
                        chestPriorities = entries?.Animations
                            .Select(entry => (uint)_idleChestIndex < (uint)entry.Animation.GetJointPrioritiesCached(SecondLifeAvatarGeometryBuilder.Skeleton).Length
                                ? entry.Animation.GetJointPrioritiesCached(SecondLifeAvatarGeometryBuilder.Skeleton)[_idleChestIndex]
                                : int.MinValue)
                            .Where(priority => priority != int.MinValue)
                            .ToArray(),
                    },
                    pending = _avatarAnimationPending.ContainsKey(avatarId),
                    inFlight = _avatarAnimationInFlight.Contains(avatarId),
                    // LLKeyframeMotion joint-constraint chains: the resolved joints, fixed segment
                    // length, reach/ease weight and whether the last tick actually posed the chain.
                    constraints = CaptureAvatarConstraintStates(avatarId),
                    // Incoming POINTAT state: the object the source is pointing at, and whether the
                    // editing-pose solve applied on the last tick (the arm is only posed when the
                    // target object is in the local scene).
                    pointAt = _avatarPointAt.TryGetValue(avatarId, out var pointAt)
                        ? new
                        {
                            targetId = pointAt.TargetId,
                            offset = new[] { pointAt.LocalOffset.X, pointAt.LocalOffset.Y, pointAt.LocalOffset.Z },
                            targetType = pointAt.TargetType,
                            solved = _avatarPointAtSolved.Contains(avatarId),
                            // Why the arm was not posed this tick: target-missing or solve-failed;
                            // absent once solved.
                            status = _avatarPointAtSolved.Contains(avatarId)
                                ? "solved"
                                : _avatarPointAtFailure.GetValueOrDefault(avatarId, "pending"),
                        }
                        : null,
                    // The target hand pose (LLKeyframeMotion/LLHandMotion winner), the completed pose
                    // currently baked into the body, and whether the 0.2 s cross-fade is running.
                    handPose = _avatarHandPoseBlends.TryGetValue(avatarId, out var handPoseBlend)
                        ? handPoseBlend.To
                        : _avatarHandPoses.GetValueOrDefault(avatarId, DefaultHandPose),
                    handPoseApplied = _avatarHandPoses.GetValueOrDefault(avatarId, DefaultHandPose),
                    handPoseBlending = _avatarHandPoseBlends.ContainsKey(avatarId),
                    handPoseName = HandPoseName(
                        _avatarHandPoseBlends.TryGetValue(avatarId, out var namedHandPoseBlend)
                            ? namedHandPoseBlend.To
                            : _avatarHandPoses.GetValueOrDefault(avatarId, DefaultHandPose)),
                    // LLHeadRotMotion's blink morph weights currently baked into the head.
                    blinkLeft = _avatarBlinks.TryGetValue(avatarId, out var blinkState)
                        ? blinkState.AppliedLeft
                        : 0f,
                    blinkRight = _avatarBlinks.TryGetValue(avatarId, out var blinkStateRight)
                        ? blinkStateRight.AppliedRight
                        : 0f,
                });
            }

            return new
            {
                selfId,
                avatarCount = avatars.Count,
                inFlight = _avatarAnimationInFlight.Count,
                // The constraintsEnabled A/B switch, so a capture says whether solver output is live.
                constraintSolving = ConstraintSolvingEnabled,
                avatars,
            };
        }

        /// <summary>Diagnostics: the LLKeyframeMotion constraint chains solved for one avatar.</summary>
        public object[] CaptureAvatarConstraintStates(Guid avatarId)
        {
            lock (_avatarStateLock)
            {
                var skeleton = SecondLifeAvatarGeometryBuilder.Skeleton;
                return _avatarConstraintStates
                    .Where(pair => pair.Key.AvatarId == avatarId)
                    .OrderBy(pair => pair.Key.AnimationId)
                    .ThenBy(pair => pair.Key.Index)
                    .Select(pair => (object)new
                    {
                        animationId = pair.Key.AnimationId,
                        index = pair.Key.Index,
                        initialized = pair.Value.Initialized,
                        active = pair.Value.Active,
                        chainLength = pair.Value.ChainLength,
                        joints = pair.Value.JointIndexes
                            .Where(index => index >= 0 && index < skeleton.Bones.Count)
                            .Select(index => skeleton.Bones[index].Name)
                            .ToArray(),
                        totalLength = Math.Round(pair.Value.TotalLength, 3),
                        weight = Math.Round(pair.Value.Weight, 3),
                        fixupRms = Math.Round(pair.Value.FixupDistanceRms, 4),
                        lastSolveSeconds = pair.Value.LastSolveTimestamp == 0
                            ? (double?)null
                            : Math.Round(Stopwatch.GetElapsedTime(pair.Value.LastSolveTimestamp).TotalSeconds, 2),
                    })
                    .ToArray();
            }
        }

        internal object RenderLoadDiagnostics => new
        {
            elapsedMs = _loadTimelineStartedTimestamp == 0
                ? (double?)null
                : Math.Round(Stopwatch.GetElapsedTime(_loadTimelineStartedTimestamp).TotalMilliseconds, 1),
            firstTerrainMs = NullableMilliseconds(_loadFirstTerrainMilliseconds),
            firstObjectMs = NullableMilliseconds(_loadFirstObjectMilliseconds),
            hundredObjectsMs = NullableMilliseconds(_loadHundredObjectsMilliseconds),
            firstTextureMs = NullableMilliseconds(_loadFirstTextureMilliseconds),
            firstTextureDecodeMs = NullableMilliseconds(_loadFirstTextureDecodeMilliseconds),
            firstTextureUploadMs = NullableMilliseconds(_loadFirstTextureUploadMilliseconds),
            ninetyPercentObjectsMs = NullableMilliseconds(_loadMilestones.NinetyPercentMs),
            peakObjects = _loadPeakObjects,
            texturesPending = _worldTextureAssets.QueuedDownloads,
            texturesDecoded = _worldTextureAssets.CompletedDownloads,
            textureDecodeAllocatedBytes = _worldTextureAssets.DecodedAllocatedBytes,
            textureDecodeImageAllocatedBytes = _worldTextureAssets.DecodeImageAllocatedBytes,
            textureMipAllocatedBytes = _worldTextureAssets.DecodeMipAllocatedBytes,
            texturePixelReloads = _worldTextureAssets.PixelReloads,
            textureCompressAllocatedBytes = _worldTextureAssets.DecodeCompressAllocatedBytes,
            textureMipLastMs = Math.Round(_worldTextureAssets.DecodeMipLastMilliseconds, 2),
            textureCompressLastMs = Math.Round(_worldTextureAssets.DecodeCompressLastMilliseconds, 2),
            jpeg2000DecodeThreads = TextureImageService.DecodeThreads,
            jpeg2000Decodes = _worldTextureAssets.Jpeg2000Decodes,
            coarseStarts = new { world = _worldTextureAssets.CoarseStarts.World, skins = _worldTextureAssets.CoarseStarts.Skins, enabled = _worldTextureAssets.CoarseFirst },
            jpeg2000DecodesBySize = _worldTextureAssets.DescribeDecodesBySize(),
            jpeg2000DecodeTotalMs = Math.Round(_worldTextureAssets.Jpeg2000DecodeTotalMilliseconds, 1),
            texturePreviewDecodeAllocatedBytes = _worldTextureAssets.PreviewDecodeAllocatedBytes,
            textureFullDecodeAllocatedBytes = _worldTextureAssets.FullDecodeAllocatedBytes,
            smallAssetPreviewSkips = _worldTextureAssets.SmallAssetPreviewSkips,
            texturesUploaded = RenderScene.TextureUploadCount,
            textureDemand = _textureDemand.Count,
            textureDemandDrawn = _textureDemandDrawn,
            textureDemandUpgrades = _worldTextureAssets.DemandUpgrades,
            textureReleasedReloads = _worldTextureAssets.ReleasedReloads,
            textureRepeatedLoads = _worldTextureAssets.DescribeRepeatedLoads(12),
            textureInactiveLoadsSkipped = Interlocked.Read(ref _inactiveTextureLoadsSkipped),
            textureInactiveReactivated = RenderScene.InactiveEvictedTexturesReactivated,
            // Lite mode: objects whose geometry load was held back as out of range, those loaded once in range,
            // those still waiting, and scan steps that skipped an out-of-range object.
            geometryLiteDeferred = Interlocked.Read(ref _liteGeometryDeferred),
            geometryLiteActivated = Interlocked.Read(ref _liteGeometryActivated),
            geometryLiteWaiting = LiteDeferredGeometryCount,
            geometryLiteScanSkips = Interlocked.Read(ref _liteGeometryLodSkips),
            // Objects the last detail scan passed over without a look, being far out of range.
            geometryLiteSleeping = _farObjectSleep.Sleeping,
            // Mesh LOD changes the scan asked for: to a more detailed level, and to a coarser one.
            meshLodRaises = Interlocked.Read(ref _meshLodRaises),
            meshLodDrops = Interlocked.Read(ref _meshLodDrops),
            textureLiteDeferred = RenderScene.TexturesDeferred,
            textureLiteDeferredActivated = RenderScene.DeferredTexturesActivated,
            textureLiteDeferredWaiting = RenderScene.DeferredTextureCount,
            textureLiteDemandStarts = Interlocked.Read(ref _liteDemandDecodeStarts),
            textureLiteDemandUnknown = Interlocked.Read(ref _liteDemandDecodeUnknown),
            textureLiteDemandHeld = Interlocked.Read(ref _liteDemandDecodeHeld),
            textureLiteDemandWaiting = Volatile.Read(ref _liteDemandWaitingCount),
            textureLiteDemandScale = _settings.WorldLiteMode == true ? _liteTextureDemandScale : 1f,
            textureLoadSources = new
            {
                facePrioritized = Interlocked.Read(ref _textureQueuedFacePrioritized),
                face = Interlocked.Read(ref _textureQueuedFace),
                particleLight = Interlocked.Read(ref _textureQueuedParticleLight),
                legacyMaps = Interlocked.Read(ref _textureQueuedLegacyMaps),
                terrain = Interlocked.Read(ref _textureQueuedTerrain),
                repair = Interlocked.Read(ref _textureQueuedRepair),
                reload = Interlocked.Read(ref _textureQueuedReload),
            },
            texturePreviewCacheHits = _worldTextureAssets.PreviewCacheHits,
            textureFailedDownloads = _worldTextureAssets.FailedDownloads,
            textureRefusedDownloads = _worldTextureAssets.RefusedDownloads,
            texturePayloadsReleased = RenderScene.TexturePayloadsReleased,
            texturePayloadBytesReleased = RenderScene.TexturePayloadBytesReleased,
            textureReloadsRequested = RenderScene.TextureReloadsRequested,
            materialInternCount = WorldSurfaceMaterialInterner.Count,
            materialInternHits = WorldSurfaceMaterialInterner.Hits,
            materialInternMisses = WorldSurfaceMaterialInterner.Misses,
            materialInternResets = WorldSurfaceMaterialInterner.Resets,
            texturePreviewDowngradesIgnored = RenderScene.TexturePreviewDowngradesIgnored,
            textureDemandDowngrades = _worldTextureAssets.DemandDowngrades,
            textureUpgrades = _worldTextureAssets.TextureUpgrades,
            textureUpgradesPending = _worldTextureAssets.PendingUpgrades,
            progressivePreviews = _worldTextureAssets.ProgressivePreviews,
            progressiveFallbacks = _worldTextureAssets.ProgressiveFallbacks,
            progressiveRefinements = _worldTextureAssets.ProgressiveRefinements,
            meshRangeFetches = _worldGeometryAssets.MeshRangeFetches,
            meshBlockCacheHits = _worldGeometryAssets.MeshBlockCacheHits,
            sculptMapCacheHits = _worldGeometryAssets.SculptMapCache.Hits,
            sculptMapCacheWrites = _worldGeometryAssets.SculptMapCache.Writes,
            // Mesh decodes, and those that filled lists kept from an earlier decode instead of growing new ones.
            cacheFileOpens = LibFopSLop.Client.CacheFileOpenStats.Totals,
            meshBlocksPrepared = _worldGeometryAssets.MeshBlocksPrepared,
            // Geometry loads started, those of an asset and LOD loaded before (it had left the 256-entry session
            // cache and no object used it any more), and requests answered with a mesh an object still used.
            geometryLoads = _worldGeometryAssets.LoadsStarted,
            geometryFinerLoads = _worldGeometryAssets.FinerLoads,
            geometryWaitingWorn = _worldGeometryAssets.Waiting.Worn,
            geometryWaitingWorld = _worldGeometryAssets.Waiting.World,
            meshHeaderBlocks = _worldGeometryAssets.HeaderBlocks,
            farAvatars = FarAvatarDiagnostics,
            surfacesWaitedForShape = Interlocked.Read(ref _surfacesWaitedForShape),
            geometryRepeatLoads = _worldGeometryAssets.RepeatLoads,
            geometryLiveReuses = _worldGeometryAssets.LiveReuses,
            meshWholeDownloads = _worldGeometryAssets.MeshWholeDownloads,
            meshRangeFallbacks = _worldGeometryAssets.MeshRangeFallbacks,
            wornGeometryRetries = Interlocked.Read(ref _wornGeometryRetriesIssued),
            legacyMaterialRequests = _worldMaterialAssets.Counts,
            assetRetries = new { waiting = _assetRetries.Count, issued = _assetRetries.Issued, recovered = _assetRetries.Recovered, kinds = _assetRetries.Kinds },
            pendingObjectUpdates = _session.PendingObjectChanges,
            coalescedObjectUpdates = _session.CoalescedObjectUpdates,
            objectAdds = _session.ObjectAdds,
            objectFlushBudgetHits = _session.ObjectFlushBudgetHits,
            deferredObjectUpdates = _session.DeferredObjectUpdates,
            materialDecodes = Interlocked.Read(ref _materialDecodes),
            materialCacheHits = Interlocked.Read(ref _materialCacheHits),
            materialCacheEntries = _renderMaterialCache.Count,
            textureDemandEntries = _textureDemandPositions.Count,
            // Decodes answered by another object's (or an earlier arrival's) equal texture entry bytes.
            materialSharedHits = Interlocked.Read(ref _materialSharedHits),
            textureLoadTrace = TextureLoadTrace.Describe(),
            textureCacheLaneStarts = _worldTextureAssets.CacheLane.Starts,
            textureCacheLaneNetworkFetches = _worldTextureAssets.CacheLane.NetworkFetches,
            textureDiskCacheIndexedAssets = _worldTextureAssets.DiskCacheIndexedAssets,
            textureDiskCacheReads = _worldTextureAssets.DiskCacheReads,
            textureLowerCacheHits = _worldTextureAssets.LowerCacheHits,
            textureDownloadWindow = _worldTextureAssets.DownloadConcurrency,
            textureActiveDownloads = _worldTextureAssets.ActiveDownloads,
            textureAwaitingDecode = _worldTextureAssets.AwaitingDecode,
        };

        /// <summary>
        /// Diagnostics: a copy of the per-texture demand buckets the world timer last computed. The world
        /// timer owns the map on the UI thread, so callers should invoke this on the UI thread and join it
        /// with the scene texture cache for <c>GET /textures</c>.
        /// </summary>
        /// <summary>
        /// The last completed texture demand pass (texture id → bucket). UI thread only: the dictionary is swapped
        /// with the building one at the end of each pass, so readers must not keep it across a dispatcher tick.
        /// </summary>
        internal IReadOnlyDictionary<Guid, int> TextureDemandBuckets => _textureDemand;

        internal Dictionary<Guid, int> CaptureTextureDemand()
        {
            return new Dictionary<Guid, int>(_textureDemand);
        }

        private static double? NullableMilliseconds(double value)
        {
            return value < 0 ? null : Math.Round(value, 1);
        }

        internal void BeginRenderLoadTimeline()
        {
            TextureLoadTrace.Reset();
            _loadTimelineStartedTimestamp = Stopwatch.GetTimestamp();
            _loadFirstTerrainMilliseconds = -1;
            _loadFirstObjectMilliseconds = -1;
            _loadHundredObjectsMilliseconds = -1;
            _loadFirstTextureMilliseconds = -1;
            _loadFirstTextureDecodeMilliseconds = -1;
            _loadFirstTextureUploadMilliseconds = -1;
            _loadPeakObjects = 0;
            _loadMilestones.Reset();
            _renderMaterialCache.Clear();
            _sharedFaceMaterials.Clear();
            _peerRiggedLods.Clear();
            _materialDecodes = 0;
            _materialCacheHits = 0;
            _materialSharedHits = 0;
            _wornGeometryRetries.Clear();
            _assetRetries.ClearScene();
            _lastWornGeometrySweepTimestamp = 0;
            _wornGeometryRetriesIssued = 0;
            _hasRenderObjectLodScan = false;
            _renderObjectLodScanRequested = false;
            _renderObjectLodScanActive = false;
            _renderObjectLodScanScene = null;
            _renderObjectLodScanCursor = 0;
            _renderObjectLodScanObjects.Clear();
            _farObjectSleep.Clear();
            _textureDemandPositions.Clear();
            _bakeBoostCandidates.Clear();
            _bakeBoostAvatars.Clear();
            _textureDemandPositionsGeneration = -1;
            _missingTextureScanCursor = 0;
            _missingTextureScanGeneration = -1;
        }

        private void UpdateRenderLoadTimeline(int objectCount)
        {
            if (_loadTimelineStartedTimestamp == 0)
            {
                return;
            }

            if (objectCount > _loadPeakObjects)
            {
                _loadPeakObjects = objectCount;
            }

            var elapsedMs = Stopwatch.GetElapsedTime(_loadTimelineStartedTimestamp).TotalMilliseconds;
            _loadMilestones.Observe(objectCount, elapsedMs);
            if (_loadFirstTerrainMilliseconds >= 0
                && _loadFirstObjectMilliseconds >= 0
                && _loadHundredObjectsMilliseconds >= 0
                && _loadFirstTextureMilliseconds >= 0
                && _loadFirstTextureDecodeMilliseconds >= 0
                && _loadFirstTextureUploadMilliseconds >= 0
                && _loadMilestones.NinetyPercentMs >= 0)
            {
                return;
            }

            if (_loadFirstObjectMilliseconds < 0 && objectCount > 0)
            {
                _loadFirstObjectMilliseconds = elapsedMs;
            }
            if (_loadHundredObjectsMilliseconds < 0 && objectCount >= 100)
            {
                _loadHundredObjectsMilliseconds = elapsedMs;
            }
            if (_loadFirstTerrainMilliseconds < 0 && RenderScene.TerrainPatchCount > 0)
            {
                _loadFirstTerrainMilliseconds = elapsedMs;
            }
            if (_loadFirstTextureMilliseconds < 0 && RenderScene.TextureCount > 0)
            {
                _loadFirstTextureMilliseconds = elapsedMs;
            }
            if (_loadFirstTextureDecodeMilliseconds < 0 && _worldTextureAssets.CompletedDownloads > 0)
            {
                _loadFirstTextureDecodeMilliseconds = elapsedMs;
            }
            if (_loadFirstTextureUploadMilliseconds < 0 && RenderScene.TextureUploadCount > 0)
            {
                _loadFirstTextureUploadMilliseconds = elapsedMs;
            }
        }

        public sealed record AvatarMorphParameterDiagnostic(            int Id,
            string Name,
            float Weight,
            float Min,
            float Max,
            float Default,
            float Effective);
        private static readonly (int Face, string Name)[] s_avatarBakedTextureNames =
        [
            (SecondLifeAvatarGeometryBuilder.HeadMaterialFace, "head"),
            (SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace, "upper"),
            (SecondLifeAvatarGeometryBuilder.LowerBodyMaterialFace, "lower"),
            (SecondLifeAvatarGeometryBuilder.EyesMaterialFace, "eyes"),
            (SecondLifeAvatarGeometryBuilder.SkirtMaterialFace, "skirt"),
            (SecondLifeAvatarGeometryBuilder.HairMaterialFace, "hair"),
            // Universal-wearable bakes (TEX_LEFT_ARM_BAKED .. TEX_AUX3_BAKED). Only Bakes-on-Mesh faces
            // draw them, so they download only once a worn face refers to them.
            (SecondLifeAvatarTextureIds.LeftArmBakedFace, "leftarm"),
            (SecondLifeAvatarTextureIds.LeftLegBakedFace, "leftleg"),
            (SecondLifeAvatarTextureIds.Aux1BakedFace, "aux1"),
            (SecondLifeAvatarTextureIds.Aux2BakedFace, "aux2"),
            (SecondLifeAvatarTextureIds.Aux3BakedFace, "aux3"),
        ];
        private static readonly int[] s_avatarTextureFaces = s_avatarBakedTextureNames.Select(entry => entry.Face).ToArray();

        public WorldScene RenderScene { get; } = new();

        public WorldCamera RenderCamera { get; } = new();

        private WorldParcelBanLines? _renderBanLines;

        /// <summary>
        /// Parcel collision walls from the last ParcelCollisionReceivedEvent (or the synthetic
        /// diagnostics injection), bound to the viewport's ban-line pass. Null when there is nothing
        /// to draw; the renderer also hides it once its ten-second window expires.
        /// </summary>
        public WorldParcelBanLines? RenderBanLines
        {
            get => _renderBanLines;
            private set => SetProperty(ref _renderBanLines, value);
        }

        // The effective document installed for lighting, plus the two sources the viewer selects
        // between: the region's ExtEnvironment and the agent parcel's (LLEnvironment::getSelectedEnvironmentInstance
        // walks ENV_PARCEL then ENV_REGION, so a parcel environment overrides the region's).
        private EnvironmentSettings? _environmentSettings;
        private EnvironmentSettings? _regionEnvironmentSettings;
        private EnvironmentSettings? _parcelEnvironmentSettings;
        private int? _parcelEnvironmentId;
        private int _parcelEnvironmentRequestId;
        private ulong _parcelEnvironmentRequestRegionHandle;
        private ulong _environmentRegionHandle;
        // Experience pushes select ENV_PUSH, ahead of parcel and region (LLEnvironment enum order).
        // A full push carries a settings asset; a partial push carries sky/water override maps.
        private PushedEnvironment? _pushedEnvironment;
        private int _environmentPushGeneration;
        private sealed record PushedEnvironment(Guid ExperienceId, LlsdXml.Map Root, bool Partial);
        private double? _forcedEnvironmentPosition;
        private float? _forcedMoistureLevel;
        private float? _forcedIceLevel;
        private float? _forcedDropletRadius;
        private Guid? _forcedSunTextureId;
        private WorldEnvironmentLighting? _renderEnvironmentLighting;
        private double _lastEnvironmentPosition = double.NaN;
        private int _lastEnvironmentTrack = -1;
        private readonly HashSet<Guid> _environmentTextureRequests = [];
        // Official environment transitions (LLEnvironment::updateEnvironment) blend the new region's
        // sky/water settings over TRANSITION_DEFAULT (5 s) on a crossing or TRANSITION_FAST (1 s)
        // during a teleport (llenvironment.cpp:812,1498-1520,1860-1900). The presented sample is
        // interpolated from the frozen outgoing sample to the live incoming one each fade tick.
        private WorldEnvironmentLighting? _environmentTransitionFrom;
        private DateTimeOffset _environmentTransitionStartedAt;
        private double _environmentTransitionDuration = 5;
        private double _nextEnvironmentTransitionDuration = 5;
        private readonly DispatcherTimer _environmentTransitionTimer;
        private ulong _environmentRequestHandle;

        /// <summary>The name of the environment document currently driving the sky, or null before one loads.</summary>
        internal string? ActiveEnvironmentName => _environmentSettings?.Name;

        /// <summary>
        /// Which selection layer supplies the active environment: <c>parcel</c> when the agent's parcel
        /// defines its own day cycle, otherwise <c>region</c>. Null before either document loads.
        /// </summary>
        internal string? ActiveEnvironmentSource => LocalEnvironmentActive
            ? "personal"
            : _pushedEnvironment is not null
            ? "experience"
            : _parcelEnvironmentSettings is not null
                ? "parcel"
                : _regionEnvironmentSettings is not null ? "region" : null;

        /// <summary>The parcel whose own environment is active, or null while the region document applies.</summary>
        internal int? ActiveEnvironmentParcelId => _parcelEnvironmentSettings is not null ? _parcelEnvironmentId : null;

        /// <summary>The experience whose push currently overrides the base environment, or null.</summary>
        internal Guid? ActiveEnvironmentExperience => _pushedEnvironment?.ExperienceId;

        /// <summary>The sky track number last resolved from the agent altitude (1-4), or null before a resolve.</summary>
        internal int? EnvironmentTrack => _lastEnvironmentTrack >= 0 ? _lastEnvironmentTrack : null;

        /// <summary>
        /// The document currently driving the lighting (experience push, parcel document or region
        /// document, in selection order), or null before one loads. Diagnostics resolve the same
        /// document so `/environment.current` matches the rendered sky.
        /// </summary>
        internal EnvironmentSettings? ActiveEnvironmentDocument => _environmentSettings;

        /// <summary>The region handle whose environment document is currently tracked.</summary>
        internal ulong EnvironmentRegionHandle => _environmentRegionHandle;

        /// <summary>
        /// The in-flight environment transition progress (0..1), or null while the sample is settled.
        /// Diagnostics use this to tell a border sky blend from a snap.
        /// </summary>
        internal double? EnvironmentTransitionProgress
        {
            get
            {
                if (_environmentTransitionFrom is null)
                {
                    return null;
                }

                var elapsed = (TrueTime.UtcNow - _environmentTransitionStartedAt).TotalSeconds;
                return Math.Clamp(elapsed / Math.Max(0.001, _environmentTransitionDuration), 0.0, 1.0);
            }
        }

        /// <summary>The region environment lighting pushed to the viewport; null keeps the default daylight.</summary>
        public WorldEnvironmentLighting? RenderEnvironmentLighting
        {
            get => _renderEnvironmentLighting;
            private set
            {
                if (Equals(_renderEnvironmentLighting, value))
                {
                    return;
                }

                _renderEnvironmentLighting = value;
                OnPropertyChanged(nameof(RenderEnvironmentLighting));
            }
        }

        private float? _renderWaterHeight;

        /// <summary>The region water plane height for the viewport's underwater fog.</summary>
        public float? RenderWaterHeight
        {
            get => _renderWaterHeight;
            private set
            {
                if (Nullable.Equals(_renderWaterHeight, value))
                {
                    return;
                }

                _renderWaterHeight = value;
                OnPropertyChanged(nameof(RenderWaterHeight));
            }
        }

        public int WorldQualityLevel
        {
            get => _settings.WorldQualityLevel;
            set
            {
                var quality = Math.Clamp(value, 0, 3);
                if (_settings.WorldQualityLevel == quality)
                {
                    return;
                }

                _settings.WorldQualityLevel = quality;
                _settings.Save();
                ApplyTextureDecodeBudget();
                if (WorldDrawDistance == 0)
                {
                    _ = UpdateSimulatorDrawDistanceAsync();
                }
                OnPropertyChanged();
            }
        }

        /// <summary>Lets the viewport choose the quality preset from the detected GPU.</summary>
        public bool WorldQualityAuto
        {
            get => _settings.WorldQualityAuto;
            set
            {
                if (_settings.WorldQualityAuto == value)
                {
                    return;
                }

                _settings.WorldQualityAuto = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>Biases volume tessellation without changing the draw distance (0.5×–2×).</summary>
        public double WorldVolumeLodBias
        {
            get => _settings.WorldVolumeLodBias;
            set
            {
                var bias = Math.Clamp(value, 0.5, 2.0);
                if (Math.Abs(_settings.WorldVolumeLodBias - bias) < 0.001)
                {
                    return;
                }

                _settings.WorldVolumeLodBias = bias;
                WorldMeshBuilder.RenderVolumeLodFactor = (float)bias;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// Environment time override: 0 follows the estate/region clock, 1 sunrise, 2 day, 3 sunset,
        /// 4 night. A preset fixes the day-cycle position so the scene is visible regardless of the
        /// region's current time.
        /// </summary>
        public int WorldEnvironmentTime
        {
            get => _settings.WorldEnvironmentTime;
            set
            {
                var time = Math.Clamp(value, 0, 4);
                if (_settings.WorldEnvironmentTime == time)
                {
                    return;
                }

                if (RlvEnvironmentLocked)
                {
                    // RlvActions::canChangeEnvironment; the box goes back to what it was
                    RlvPermits(RlvViewerFeature.Environment);
                    Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(WorldEnvironmentTime)));
                    return;
                }

                _settings.WorldEnvironmentTime = time;
                _settings.Save();
                _lastEnvironmentPosition = double.NaN;
                RefreshEnvironmentLighting();
                RenderScene.MarkProbesStale();
                OnPropertyChanged();
            }
        }

        private double? EffectiveForcedEnvironmentPosition =>
            _forcedEnvironmentPosition ?? WorldEnvironment.PresetPosition(WorldEnvironmentTime);

        /// <summary>Matches the decoded texture cap to the GPU budget the tier can actually use.</summary>
        private void ApplyTextureDecodeBudget()
        {
            _worldTextureAssets.MaximumDecodedDimension = WorldTextureAssetService.SelectDecodeDimension(_settings.WorldQualityLevel);
        }

        private static readonly int[] s_worldDrawDistances = [0, 32, 48, 64, 96, 128, 192, 256, 512, 1024];
        private static readonly int[] s_worldFrameRates = [0, 30, 60, 90, 120, 144];

        /// <summary>
        /// HUD-only World view (<see cref="ViewerSettings.WorldHudOnly"/>): the viewport draws only the worn HUD
        /// attachments, and world geometry, textures, avatar bakes and the avatar animation tick are skipped for
        /// everything else. Objects still stream into the scene so the HUD hierarchy and the text UI stay complete;
        /// turning it off queues the skipped assets.
        /// </summary>
        public bool WorldHudOnly
        {
            get => _settings.WorldHudOnly;
            set
            {
                if (_settings.WorldHudOnly == value)
                {
                    return;
                }

                _settings.WorldHudOnly = value;
                _settings.Save();
                OnPropertyChanged();
                OnPropertyChanged(nameof(WorldTabHeader));
                Login.RefreshWorld();
                // The demand scan rebuilds the texture demand for the new set (HUD textures only, or everything).
                _renderObjectLodScanRequested = true;
                if (value == false)
                {
                    LoadHudOnlyDeferredAssets();
                }

                DiagnosticsHub.Record("world-renderer", value ? "HUD-only World view on." : "Full World view on.", new { hudOnly = value });
            }
        }

        /// <summary>Diagnostics (<c>hudOnly</c> action): the mode and the objects whose assets it skipped.</summary>
        internal object HudOnlyDiagnostics
        {
            get
            {
                lock (_hudOnlyDeferredAssets)
                {
                    return new
                    {
                        hudOnly = WorldHudOnly,
                        deferredObjects = _hudOnlyDeferredAssets.Count,
                        deferredTotal = _hudOnlyDeferredTotal,
                        sceneObjects = RenderScene.ObjectCount,
                        textureDemand = _textureDemand.Count,
                    };
                }
            }
        }

        /// <summary>The centre World tab's header: "HUD" while the HUD-only renderer is selected.</summary>
        public string WorldTabHeader => WorldHudOnly ? "HUD" : "World";

        // Objects whose geometry/textures were skipped in HUD-only mode; queued when the mode turns off, or when a
        // child prim turns out to belong to a HUD after its root arrived. Touched on the UI thread and object-stream
        // handlers, so guarded by its own lock.
        private readonly HashSet<Guid> _hudOnlyDeferredAssets = [];
        private long _hudOnlyDeferredTotal;

        /// <summary>True when HUD-only mode skips loading this object's assets (it is not part of a worn HUD).</summary>
        private bool DeferAssetsForHudOnly(WorldSceneObject worldObject)
        {
            if (_settings.WorldHudOnly == false || RenderScene.IsHudObject(worldObject.Id) == true)
            {
                return false;
            }

            lock (_hudOnlyDeferredAssets)
            {
                if (_hudOnlyDeferredAssets.Add(worldObject.Id) == true)
                {
                    _hudOnlyDeferredTotal++;
                }
            }

            return true;
        }

        /// <summary>
        /// HUD-only mode, once a second: a HUD child prim can arrive before its root and be deferred as a world
        /// object; queue the deferred members of the self avatar's HUD subtrees.
        /// </summary>
        private void QueueDeferredHudAssets(SecondLifeClient client)
        {
            if (_settings.WorldHudOnly == false)
            {
                return;
            }

            lock (_hudOnlyDeferredAssets)
            {
                if (_hudOnlyDeferredAssets.Count == 0)
                {
                    return;
                }
            }

            lock (_hudOnlyDeferredAssets)
            {
                // Objects that left the scene are never queued; drop them once the set outgrows the scene.
                if (_hudOnlyDeferredAssets.Count > RenderScene.ObjectCount + 4096)
                {
                    _hudOnlyDeferredAssets.RemoveWhere(id => RenderScene.TryGetObject(id, out _) == false);
                }
            }

            var hud = RenderScene.CaptureHud(_session.SelfId);
            if (hud is null)
            {
                return;
            }

            foreach (var worldObject in hud.Objects)
            {
                bool removed;
                lock (_hudOnlyDeferredAssets)
                {
                    removed = _hudOnlyDeferredAssets.Remove(worldObject.Id);
                }

                if (removed == true && worldObject.Shape != WorldPrimitiveShape.Avatar)
                {
                    QueueRenderAssets(client, worldObject);
                }
            }
        }

        /// <summary>Leaving HUD-only mode: queue every object whose assets were skipped.</summary>
        private void LoadHudOnlyDeferredAssets()
        {
            Guid[] deferred;
            lock (_hudOnlyDeferredAssets)
            {
                deferred = [.. _hudOnlyDeferredAssets];
                _hudOnlyDeferredAssets.Clear();
            }

            if (_session.Client is not { } client)
            {
                return;
            }

            foreach (var id in deferred)
            {
                if (RenderScene.TryGetObject(id, out var worldObject) == true && worldObject is not null)
                {
                    QueueRenderAssets(client, worldObject);
                }
            }
        }

        /// <summary>3D frame-rate cap in frames per second; 0 renders uncapped.</summary>
        public int WorldMaximumFrameRate
        {
            get => _settings.WorldMaximumFrameRate;
            set
            {
                var rate = value == 0 ? 0 : Math.Clamp(value, 10, 360);
                if (_settings.WorldMaximumFrameRate == rate)
                {
                    return;
                }

                _settings.WorldMaximumFrameRate = rate;
                _settings.Save();
                OnPropertyChanged();
                OnPropertyChanged(nameof(CurrentWorldFrameRateCap));
                OnPropertyChanged(nameof(WorldMaximumFrameRateIndex));
            }
        }

        public int WorldMaximumFrameRateIndex
        {
            get
            {
                var rate = WorldMaximumFrameRate;
                var best = 0;
                for (var index = 1; index < s_worldFrameRates.Length; index++)
                {
                    if (Math.Abs(s_worldFrameRates[index] - rate) < Math.Abs(s_worldFrameRates[best] - rate))
                    {
                        best = index;
                    }
                }

                return best;
            }
            set
            {
                if (value >= 0 && value < s_worldFrameRates.Length)
                {
                    WorldMaximumFrameRate = s_worldFrameRates[value];
                }
            }
        }

        // Index 0 is automatic scaling; the rest are fixed fractions.
        private static readonly double[] s_worldRenderScaleOptions = [0.0, 1.0, 0.9, 0.8, 0.75, 0.66, 0.5];

        /// <summary>3D render resolution scale; the scene renders at this fraction and upscales to the window.</summary>
        public double WorldRenderScale
        {
            get => _settings.WorldRenderScale;
            set
            {
                var scale = Math.Clamp(value, 0.5, 1.0);
                if (Math.Abs(_settings.WorldRenderScale - scale) < 0.0001)
                {
                    return;
                }

                _settings.WorldRenderScale = scale;
                _settings.Save();
                OnPropertyChanged();
                OnPropertyChanged(nameof(WorldRenderScaleIndex));
            }
        }

        /// <summary>Adapt the render scale to the observed frame time instead of a fixed fraction.</summary>
        public bool WorldDynamicRenderResolution
        {
            get => _settings.WorldDynamicRenderResolution;
            set
            {
                if (_settings.WorldDynamicRenderResolution == value)
                {
                    return;
                }

                _settings.WorldDynamicRenderResolution = value;
                _settings.Save();
                OnPropertyChanged();
                OnPropertyChanged(nameof(WorldRenderScaleIndex));
            }
        }

        /// <summary>
        /// HDR scene target plus exposure/ACES tone mapping; see <see cref="ViewerSettings.WorldTonemap"/>.
        /// </summary>
        public bool WorldTonemap
        {
            get => _settings.WorldTonemap;
            set
            {
                if (_settings.WorldTonemap == value)
                {
                    return;
                }

                _settings.WorldTonemap = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// Anti-aliasing mode: 0 none, 1 FXAA, 2 SMAA (official RenderFSAAType); see
        /// <see cref="ViewerSettings.WorldAntiAliasing"/>.
        /// </summary>
        public int WorldAntiAliasing
        {
            get => _settings.WorldAntiAliasing;
            set
            {
                var next = Math.Clamp(value, 0, 2);
                if (_settings.WorldAntiAliasing == next)
                {
                    return;
                }

                _settings.WorldAntiAliasing = next;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        public Models.ColorVisionMode ColorVisionMode
        {
            get => _settings.ColorVisionMode;
            set
            {
                if (_settings.ColorVisionMode != value)
                {
                    _settings.ColorVisionMode = value;
                    _settings.Save();
                    OnPropertyChanged();
                }
            }
        }

        public int ColorVisionStrength
        {
            get => _settings.ColorVisionStrength;
            set
            {
                var next = Math.Clamp(value, 0, 100);
                if (_settings.ColorVisionStrength != next)
                {
                    _settings.ColorVisionStrength = next;
                    _settings.Save();
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>ComboBox display names for <see cref="WorldAntiAliasing"/>.</summary>
        public IReadOnlyList<string> AntiAliasingOptions { get; } = ["None", "FXAA", "SMAA"];

        public int AntiAliasingIndex
        {
            get => WorldAntiAliasing;
            set => WorldAntiAliasing = value;
        }

        /// <summary>
        /// Official RenderDepthOfField (default off): circle-of-confusion + bokeh blur focused on the
        /// camera focus point; see <see cref="ViewerSettings.WorldDepthOfField"/>.
        /// </summary>
        public bool WorldDepthOfField
        {
            get => _settings.WorldDepthOfField;
            set
            {
                if (_settings.WorldDepthOfField == value)
                {
                    return;
                }

                _settings.WorldDepthOfField = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// Official RenderScreenSpaceReflections (default off); see
        /// <see cref="ViewerSettings.WorldScreenSpaceReflections"/>.
        /// </summary>
        public bool WorldScreenSpaceReflections
        {
            get => _settings.WorldScreenSpaceReflections;
            set
            {
                if (_settings.WorldScreenSpaceReflections == value)
                {
                    return;
                }

                _settings.WorldScreenSpaceReflections = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// AMD FidelityFX contrast-adaptive sharpening strength at the end of the HDR post chain
        /// (official RenderCASSharpness, 0 disables); see <see cref="ViewerSettings.WorldCasSharpness"/>.
        /// </summary>
        public double WorldCasSharpness
        {
            get => _settings.WorldCasSharpness;
            set
            {
                var next = Math.Clamp(value, 0.0, 1.0);
                if (Math.Abs(_settings.WorldCasSharpness - next) < 0.0001)
                {
                    return;
                }

                _settings.WorldCasSharpness = next;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        public int WorldRenderScaleIndex
        {
            get
            {
                if (WorldDynamicRenderResolution == true)
                {
                    return 0;
                }

                var scale = WorldRenderScale;
                var best = 1;
                for (var index = 2; index < s_worldRenderScaleOptions.Length; index++)
                {
                    if (Math.Abs(s_worldRenderScaleOptions[index] - scale) < Math.Abs(s_worldRenderScaleOptions[best] - scale))
                    {
                        best = index;
                    }
                }

                return best;
            }
            set
            {
                if (value <= 0)
                {
                    WorldDynamicRenderResolution = true;
                }
                else if (value < s_worldRenderScaleOptions.Length)
                {
                    WorldDynamicRenderResolution = false;
                    WorldRenderScale = s_worldRenderScaleOptions[value];
                }
            }
        }

        /// <summary>World draw distance in metres; 0 means follow the quality preset.</summary>
        public int WorldDrawDistance
        {
            get => _settings.WorldDrawDistance;
            set
            {
                var distance = value == 0 ? 0 : Math.Clamp(value, 32, 1024);
                if (_settings.WorldDrawDistance == distance)
                {
                    return;
                }

                _settings.WorldDrawDistance = distance;
                _settings.Save();
                _ = UpdateSimulatorDrawDistanceAsync();
                OnPropertyChanged();
                OnPropertyChanged(nameof(WorldDrawDistanceIndex));
            }
        }

        /// <summary>Draw floating display-name/username tags above other residents in the 3D view.</summary>
        public bool WorldShowNameTags
        {
            // RLV @shownametags is applied per avatar through WorldNameTagPermit
            get => _settings.WorldShowNameTags;
            set
            {
                if (_settings.WorldShowNameTags == value)
                {
                    return;
                }

                _settings.WorldShowNameTags = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>AvatarNameTagMode "Show briefly": tags fade out after RenderNameShowTime (10 s) in view.</summary>
        public bool WorldBriefNameTags
        {
            get => _settings.WorldBriefNameTags;
            set
            {
                if (_settings.WorldBriefNameTags == value)
                {
                    return;
                }

                _settings.WorldBriefNameTags = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>The metres to everyone else in their name tags. This client's addition.</summary>
        public bool WorldNameTagDistance
        {
            get => _settings.WorldNameTagDistance;
            set
            {
                if (_settings.WorldNameTagDistance == value)
                {
                    return;
                }

                _settings.WorldNameTagDistance = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// UseChatBubbles (official default off; <c>llvoavatar.cpp:3574-3576</c>): show nearby chat and the typing "..." in
        /// bubbles under name tags. Off publishes an empty bubble directory, so no bubble text is rasterized.
        /// </summary>
        public bool WorldUseChatBubbles
        {
            get => _settings.WorldUseChatBubbles;
            set
            {
                if (_settings.WorldUseChatBubbles == value)
                {
                    return;
                }

                _settings.WorldUseChatBubbles = value;
                _settings.Save();
                OnPropertyChanged();
                RefreshChatBubbleDirectory();
            }
        }

        /// <summary>
        /// ShowPropertyLines (official default off): ownership-coloured parcel boundary ribbons that
        /// follow the terrain. The overlay data arrives with ParcelOverlay chunks; toggling this only
        /// controls whether the viewport draws them.
        /// </summary>
        /// <summary>World > Show > Ban Lines: Hide / On Collision / On Proximity (persisted ShowBanLines).</summary>
        public WorldBanLinesMode WorldBanLinesMode
        {
            get => _settings.WorldBanLinesMode is >= 0 and <= 2
                ? (WorldBanLinesMode)_settings.WorldBanLinesMode
                : WorldBanLinesMode.OnCollision;
            set
            {
                if (WorldBanLinesMode == value)
                {
                    return;
                }

                _settings.WorldBanLinesMode = (int)value;
                _settings.Save();
                if (value == WorldBanLinesMode.Hide)
                {
                    // renderParcelCollision skips the draw in Hide; dropping the state also frees the geometry.
                    RenderBanLines = null;
                }

                OnPropertyChanged();
                OnPropertyChanged(nameof(WorldBanLinesHidden));
                OnPropertyChanged(nameof(WorldBanLinesOnCollision));
                OnPropertyChanged(nameof(WorldBanLinesOnProximity));
                DiagnosticsHub.Record("parcel", "Ban line mode changed.", new { mode = value.ToString() });
            }
        }

        public bool WorldBanLinesHidden => WorldBanLinesMode == WorldBanLinesMode.Hide;

        public bool WorldBanLinesOnCollision => WorldBanLinesMode == WorldBanLinesMode.OnCollision;

        public bool WorldBanLinesOnProximity => WorldBanLinesMode == WorldBanLinesMode.OnProximity;

        public void SetWorldBanLinesMode(int mode)
        {
            WorldBanLinesMode = mode is >= 0 and <= 2 ? (WorldBanLinesMode)mode : WorldBanLinesMode.OnCollision;
        }

        public bool WorldShowPropertyLines
        {
            get => _settings.WorldShowPropertyLines;
            set
            {
                if (_settings.WorldShowPropertyLines == value)
                {
                    return;
                }

                _settings.WorldShowPropertyLines = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// ShowParcelOwners (official default off): tint terrain with the parcel ownership overlay
        /// texture (green self, cyan group, red other, orange for sale, purple auction).
        /// </summary>
        public bool WorldShowParcelOwners
        {
            get => _settings.WorldShowParcelOwners;
            set
            {
                if (_settings.WorldShowParcelOwners == value)
                {
                    return;
                }

                _settings.WorldShowParcelOwners = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// RenderHiddenSelections (official default off): show the selection silhouette through
        /// occluding geometry with the official additive hidden-selection pass.
        /// </summary>
        public bool WorldShowHiddenSelection
        {
            get => _settings.WorldShowHiddenSelection;
            set
            {
                if (_settings.WorldShowHiddenSelection == value)
                {
                    return;
                }

                _settings.WorldShowHiddenSelection = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>Advanced > Rendering > Attached Lights (RenderAttachedLights, persisted, default on).</summary>
        public bool WorldRenderAttachedLights
        {
            get => _settings.WorldRenderAttachedLights;
            set
            {
                if (_settings.WorldRenderAttachedLights == value)
                {
                    return;
                }

                _settings.WorldRenderAttachedLights = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>Advanced > Rendering > Attached Particles (RenderAttachedParticles, persisted, default on).</summary>
        public bool WorldRenderAttachedParticles
        {
            get => _settings.WorldRenderAttachedParticles;
            set
            {
                if (_settings.WorldRenderAttachedParticles == value)
                {
                    return;
                }

                _settings.WorldRenderAttachedParticles = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>Beacons floater "Show direction to: Sun" (official sunbeacon, persisted).</summary>
        public bool WorldSunBeacon
        {
            get => _settings.WorldSunBeacon;
            set
            {
                if (_settings.WorldSunBeacon == value)
                {
                    return;
                }

                _settings.WorldSunBeacon = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>Beacons floater "Show direction to: Moon" (official moonbeacon, persisted).</summary>
        public bool WorldMoonBeacon
        {
            get => _settings.WorldMoonBeacon;
            set
            {
                if (_settings.WorldMoonBeacon == value)
                {
                    return;
                }

                _settings.WorldMoonBeacon = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        private bool _worldHighlightTransparent;
        private bool _worldWireframe;

        /// <summary>Develop.Wireframe (Ctrl+Shift+R, <c>gUseWireframe</c>): session-only, as in the official viewer.</summary>
        public bool WorldWireframe
        {
            // RLV @viewwireframe turns it off and keeps it off
            get => _worldWireframe && (_rlv is not { Enabled: true } rlv || rlv.Permissions.CanViewWireframe() == true);
            set
            {
                if (_worldWireframe == value)
                {
                    return;
                }

                if (value == true && RlvPermits(RlvViewerFeature.Wireframe) == false)
                {
                    OnPropertyChanged();
                    return;
                }

                _worldWireframe = value;
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// View.HighlightTransparent (Ctrl+Alt+T): red alpha faces and green invisiprims. The official
        /// sShowDebugAlpha flag is session-only, so this is not persisted.
        /// </summary>
        private bool _worldShowHudAttachments = true;
        private bool _worldPauseClouds;

        /// <summary>World > Environment > Pause Clouds (session-only, as LLEnvironment keeps it).</summary>
        public bool WorldPauseClouds
        {
            get => _worldPauseClouds;
            set => SetProperty(ref _worldPauseClouds, value);
        }

        /// <summary>Me > Show HUD Attachments (session-only, like the official menu check).</summary>
        public bool WorldShowHudAttachments
        {
            get => _worldShowHudAttachments;
            set => SetProperty(ref _worldShowHudAttachments, value);
        }

        public bool WorldHighlightTransparent
        {
            // RLV @viewtransparent turns it off and keeps it off
            get => _worldHighlightTransparent && (_rlv is not { Enabled: true } rlv || rlv.Permissions.CanViewTransparent() == true);
            set
            {
                if (_worldHighlightTransparent == value)
                {
                    return;
                }

                if (value == true && RlvPermits(RlvViewerFeature.HighlightTransparent) == false)
                {
                    OnPropertyChanged();
                    return;
                }

                _worldHighlightTransparent = value;
                OnPropertyChanged();
            }
        }

        /// <summary>RenderLightRadius (official default off): selected prims with a local light draw its radius.</summary>
        public bool WorldShowLightRadius
        {
            get => _settings.WorldShowLightRadius;
            set
            {
                if (_settings.WorldShowLightRadius == value)
                {
                    return;
                }

                _settings.WorldShowLightRadius = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        private bool _showReflectionProbeVolumes;

        /// <summary>
        /// View.ShowReflectionProbeVolumes: outline each active reflection probe's influence volume.
        /// The official setting is session-only (Persist 0).
        /// </summary>
        public bool WorldShowReflectionProbeVolumes
        {
            get => _showReflectionProbeVolumes;
            set
            {
                if (_showReflectionProbeVolumes == value)
                {
                    return;
                }

                _showReflectionProbeVolumes = value;
                OnPropertyChanged();
            }
        }

        private bool _showSelectionOutlines = true;

        /// <summary>
        /// RenderHighlightSelections (default on, session-only): draw selection silhouettes and the
        /// in-progress rectangle highlight.
        /// </summary>
        public int PictureGuide
        {
            get => _settings.PictureGuide;
            set
            {
                if (_settings.PictureGuide != value)
                {
                    _settings.PictureGuide = value;
                    _settings.Save();
                    OnPropertyChanged();
                }
            }
        }

        public bool WorldShowSelectionOutlines
        {
            get => _showSelectionOutlines;
            set
            {
                if (_showSelectionOutlines == value)
                {
                    return;
                }

                _showSelectionOutlines = value;
                OnPropertyChanged();
            }
        }

        /// <summary>GridResolution: the world build grid unit in metres (LLFloaterBuildOptions "Units").</summary>
        public float GridResolution
        {
            get => LibFopSLop.Avalonia.World.WorldBuildGrid.SanitizeResolution(_settings.GridResolution);
            set => SetGridSetting(_settings.GridResolution, LibFopSLop.Avalonia.World.WorldBuildGrid.SanitizeResolution(value), v => _settings.GridResolution = v);
        }

        /// <summary>GridDrawSize: the planar snapping grid's extent in metres (1-50).</summary>
        public float GridDrawSize
        {
            get => Math.Clamp(_settings.GridDrawSize, 1f, 50f);
            set => SetGridSetting(_settings.GridDrawSize, float.IsFinite(value) ? Math.Clamp(value, 1f, 50f) : 12f, v => _settings.GridDrawSize = v);
        }

        /// <summary>GridOpacity: alpha of the ruler, ticks and planar grid (0-1).</summary>
        public float GridOpacity
        {
            get => Math.Clamp(_settings.GridOpacity, 0f, 1f);
            set => SetGridSetting(_settings.GridOpacity, float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0.7f, v => _settings.GridOpacity = v);
        }

        /// <summary>GridSubUnit: snap to sub-units of the grid unit.</summary>
        public bool GridSubUnit
        {
            get => _settings.GridSubUnit;
            set
            {
                if (_settings.GridSubUnit == value)
                {
                    return;
                }

                _settings.GridSubUnit = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        public bool StretchTextures
        {
            get => _settings.StretchTextures;
            set
            {
                if (_settings.StretchTextures != value)
                {
                    _settings.StretchTextures = value;
                    _settings.Save();
                    OnPropertyChanged();
                }
            }
        }

        public bool StretchBothSides
        {
            get => _settings.StretchBothSides;
            set
            {
                if (_settings.StretchBothSides != value)
                {
                    _settings.StretchBothSides = value;
                    _settings.Save();
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>Who spoke last comes first among the participants of every group chat.</summary>
        public bool ShowsSpeakersFirst
        {
            get => _settings.ShowsSpeakersFirst;
            set
            {
                if (_settings.ShowsSpeakersFirst != value)
                {
                    _settings.ShowsSpeakersFirst = value;
                    _settings.Save();
                    OnPropertyChanged();
                    foreach (var conversation in Conversations)
                    {
                        conversation.ShowsSpeakersFirst = value;
                    }
                }
            }
        }

        /// <summary>GridMode for the viewport; the build floater's ruler mode combo binds <see cref="GridModeIndex"/>.</summary>
        public LibFopSLop.Avalonia.World.WorldGridMode GridMode
        {
            get => (LibFopSLop.Avalonia.World.WorldGridMode)Math.Clamp(_settings.GridMode, 0, 2);
            set => GridModeIndex = (int)value;
        }

        public int GridModeIndex
        {
            get => Math.Clamp(_settings.GridMode, 0, 2);
            set
            {
                value = Math.Clamp(value, 0, 2);
                if (_settings.GridMode == value)
                {
                    return;
                }

                _settings.GridMode = value;
                _settings.Save();
                OnPropertyChanged();
                OnPropertyChanged(nameof(GridMode));
            }
        }

        private void SetGridSetting(float current, float value, Action<float> store, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
        {
            if (current == value)
            {
                return;
            }

            store(value);
            _settings.Save();
            OnPropertyChanged(name);
        }

        /// <summary>ShowSelectionBeam (official default on): the grab beam particle trail.</summary>
        public bool WorldShowSelectionBeam
        {
            get => _settings.WorldShowSelectionBeam;
            set
            {
                if (_settings.WorldShowSelectionBeam == value)
                {
                    return;
                }

                _settings.WorldShowSelectionBeam = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// Double-click action on land/objects: 0 none (official default), 1 walk (autopilot), 2 local
        /// teleport. Mirrors the walk_to/teleport_to mouse bindings in the official Move preferences.
        /// </summary>
        public int WorldDoubleClickAction
        {
            get => _settings.WorldDoubleClickAction;
            set
            {
                var action = Math.Clamp(value, 0, 2);
                if (_settings.WorldDoubleClickAction == action)
                {
                    return;
                }

                _settings.WorldDoubleClickAction = action;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>Draw distant remote avatars as cached billboard impostors instead of full overlays.</summary>
        public bool WorldAvatarImpostors
        {
            get => _settings.WorldAvatarImpostors;
            set
            {
                if (_settings.WorldAvatarImpostors == value)
                {
                    return;
                }

                _settings.WorldAvatarImpostors = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        private static readonly IReadOnlyDictionary<Guid, Vector4> s_noJellyAvatars = new Dictionary<Guid, Vector4>();
        private IReadOnlyDictionary<Guid, Vector4> _jellyAvatarColors = s_noJellyAvatars;

        /// <summary>Everything the jelly scan depends on; the scan is skipped while this is unchanged.</summary>
        private readonly record struct JellyScanKey(
            long Revision,
            long TextureRevision,
            long AvatarGeometryVersion,
            uint Limit,
            long RenderModeRevision,
            bool Colorize,
            float AreaLimit,
            WorldAvatarComplexityMode ComplexityMode,
            float? SilhouetteDistance = null,
            long SilhouetteTick = 0);

        private static readonly JellyScanKey InvalidJellyScanKey = new(
            -1, -1, -1, 0, -1, false, -1f, WorldAvatarComplexityMode.LimitByComplexity);

        private JellyScanKey _jellyScanKey = InvalidJellyScanKey;
        private long _avatarRenderModeRevision;

        private static readonly HashSet<Guid> s_noHiddenAvatars = [];
        private HiddenAvatarSet _hiddenAvatars = HiddenAvatarSet.Empty;

        /// <summary>
        /// Residents blocked through the grid mute list. The renderer hides their avatars entirely, the
        /// official AOA_INVISIBLE path (LLVOAvatar::getOverallAppearance, llvoavatar.cpp:12094-12097).
        /// Bound to the viewport; names and attachments disappear with the avatar. <see cref="ShownPeople"/> hides more.
        /// </summary>
        public IReadOnlySet<Guid> HiddenAvatars => _hiddenAvatars;

        /// <summary>
        /// Owners whose particle sources stay off: block list entries that cover particles. The official viewer stops the
        /// particles of every blocked owner (llviewerpartsim.cpp:738-746 passes no flag), which leaves its own
        /// "Block particles" choice without effect; here the choice counts.
        /// </summary>
        public IReadOnlySet<Guid> ParticleBlockedOwners { get; private set; } = s_noHiddenAvatars;

        /// <summary>The ids of the entries that cover particles.</summary>
        internal static HashSet<Guid> CollectParticleBlockedOwners(IEnumerable<ObjectMuteEntry> entries)
        {
            var ids = new HashSet<Guid>();
            foreach (var entry in entries)
            {
                if (entry.Type is ObjectMuteType.Agent or ObjectMuteType.Group
                    && entry.Id != Guid.Empty
                    && (entry.Flags & ObjectMuteFlags.DontMuteParticles) == 0)
                {
                    ids.Add(entry.Id);
                }
            }

            return ids;
        }

        private void RefreshParticleBlockedOwners()
        {
            var ids = _session.Client?.Chat is { } chat
                ? CollectParticleBlockedOwners(chat.ServerMutes.Concat(chat.AppliedServerMutes))
                : [];
            if (ids.SetEquals(ParticleBlockedOwners) == false)
            {
                ParticleBlockedOwners = ids;
                OnPropertyChanged(nameof(ParticleBlockedOwners));
            }
        }

        /// <summary>The block list gained, lost or changed an entry.</summary>
        public event EventHandler? BlockListChanged;

        internal void HandleMuteListEntryUpdated(ObjectMuteEntry entry)
        {
            RefreshParticleBlockedOwners();
            BlockListChanged?.Invoke(this, EventArgs.Empty);
            if (entry.Type == ObjectMuteType.Agent && entry.Id != Guid.Empty)
            {
                if (_hiddenAvatars.Blocked.Contains(entry.Id) == false)
                {
                    _hiddenAvatars = HideAvatars(_hiddenAvatars.Blocked.Append(entry.Id));
                    RefreshNameTagDirectory();
                    InvalidateJellyScan();
                    OnPropertyChanged(nameof(HiddenAvatars));
                }

                return;
            }

            RefreshHiddenAvatarSet();
        }

        /// <summary>Rebuilds the hidden set from the grid mute list plus mutes applied this session.</summary>
        internal void RefreshHiddenAvatars()
        {
            RefreshHiddenAvatarSet();
            BlockListChanged?.Invoke(this, EventArgs.Empty);
        }

        private void RefreshHiddenAvatarSet()
        {
            var ids = new HashSet<Guid>();
            if (_session.Client?.Chat is { } chat)
            {
                foreach (var entry in chat.ServerMutes)
                {
                    AddBlockedAgent(ids, entry);
                }

                foreach (var entry in chat.AppliedServerMutes)
                {
                    AddBlockedAgent(ids, entry);
                }
            }

            RefreshParticleBlockedOwners();
            var next = HideAvatars(ids);
            if (next.Equals(_hiddenAvatars) == false)
            {
                _hiddenAvatars = next;
                RefreshNameTagDirectory();
                InvalidateJellyScan();
            }

            OnPropertyChanged(nameof(HiddenAvatars));
        }

        /// <summary>Forces the next jelly scan to see a changed render override or blocked set.</summary>
        private void InvalidateJellyScan()
        {
            _jellyScanKey = InvalidJellyScanKey;
            RefreshJellyAvatars();
        }

        private static void AddBlockedAgent(HashSet<Guid> ids, ObjectMuteEntry entry)
        {
            if (entry.Type == ObjectMuteType.Agent && entry.Id != Guid.Empty)
            {
                ids.Add(entry.Id);
            }
        }

        /// <summary>
        /// Remote avatars above the complexity limit, mapped to their official jelly-doll tint. Bound to
        /// the viewport; empty when the limit is 0 (the official default = unlimited).
        /// </summary>
        public IReadOnlyDictionary<Guid, Vector4> JellyAvatarColors
        {
            get => _jellyAvatarColors;
            private set
            {
                if (ReferenceEquals(_jellyAvatarColors, value))
                {
                    return;
                }

                var previous = _jellyAvatarColors;
                _jellyAvatarColors = value;
                RebuildAvatarGeometryForJellyChange(previous, value);
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// ARC-style complexity limit for remote avatars (RenderAvatarMaxComplexity): avatars above it
        /// render as flat-coloured jelly dolls with their attachments hidden. 0 = unlimited.
        /// </summary>
        public int WorldAvatarMaxComplexity
        {
            get => (int)Math.Min(_settings.WorldAvatarMaxComplexity, 1_000_000u);
            set
            {
                var clamped = (uint)Math.Clamp(value, 0, 1_000_000);
                if (_settings.WorldAvatarMaxComplexity == clamped)
                {
                    return;
                }

                _settings.WorldAvatarMaxComplexity = clamped;
                _settings.Save();
                _jellyScanKey = InvalidJellyScanKey;
                RefreshJellyAvatars();
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// Official RenderAutoMuteSurfaceAreaLimit: with a non-zero complexity limit, worn linksets
        /// whose summed largest primitive axis exceeds this area turn the resident into a jelly doll.
        /// 0 disables the rule; it is ignored while the complexity limit is 0.
        /// </summary>
        public double WorldAvatarMaxAttachmentArea
        {
            get => _settings.WorldAvatarMaxAttachmentArea;
            set
            {
                var clamped = Math.Clamp(value, 0.0, 1_000_000.0);
                if (Math.Abs(_settings.WorldAvatarMaxAttachmentArea - clamped) < 1e-9)
                {
                    return;
                }

                _settings.WorldAvatarMaxAttachmentArea = clamped;
                _settings.Save();
                _jellyScanKey = InvalidJellyScanKey;
                RefreshJellyAvatars();
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// Official RenderAvatarComplexityMode: the complexity/area limits apply to everyone
        /// (default), spare friends, or apply only to friends.
        /// </summary>
        public WorldAvatarComplexityMode WorldAvatarComplexityMode
        {
            get => _settings.WorldAvatarComplexityMode;
            set
            {
                if (_settings.WorldAvatarComplexityMode == value)
                {
                    return;
                }

                _settings.WorldAvatarComplexityMode = value;
                _settings.Save();
                _jellyScanKey = InvalidJellyScanKey;
                RefreshJellyAvatars();
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// Per-avatar render overrides (the official LLRenderMuteList visual-mute setting). The
        /// resolved jelly colours already carry the rendering effect; this map feeds the context
        /// menu and diagnostics.
        /// </summary>
        public IReadOnlyDictionary<Guid, WorldAvatarRenderMode> AvatarRenderModes => _settings.WorldAvatarRenderModes;

        public WorldAvatarRenderMode AvatarRenderModeFor(Guid avatarId)
        {
            return _settings.WorldAvatarRenderModes.TryGetValue(avatarId, out var mode)
                ? mode
                : WorldAvatarRenderMode.Normal;
        }

        /// <summary>
        /// Sets the per-avatar render override and persists it, then recomputes the jelly-doll set.
        /// Matching the official priority, NeverRender always draws a jelly doll and AlwaysRender
        /// exempts the resident from the complexity limit; a blocked resident stays invisible.
        /// </summary>
        public void SetAvatarRenderMode(Guid avatarId, WorldAvatarRenderMode mode)
        {
            if (avatarId == Guid.Empty)
            {
                return;
            }

            var modes = _settings.WorldAvatarRenderModes;
            if (mode == WorldAvatarRenderMode.Normal)
            {
                if (modes.Remove(avatarId) == false)
                {
                    return;
                }
            }
            else
            {
                if (modes.TryGetValue(avatarId, out var existing) && existing == mode)
                {
                    return;
                }

                modes[avatarId] = mode;
            }

            _settings.Save();
            _avatarRenderModeRevision++;
            _jellyScanKey = InvalidJellyScanKey;
            RefreshJellyAvatars();
            OnPropertyChanged(nameof(AvatarRenderModes));
            OnPropertyChanged(nameof(WorldTuningExemptAvatars));
        }

        /// <summary>
        /// Draw jelly dolls with calcMutedAVColor's UUID spectrum instead of grey. This mirrors the
        /// official COLORIZE_JELLYDOLLS compile option, which the released source does not define.
        /// </summary>
        public bool ColorizeJellyDolls
        {
            get => _settings.WorldAvatarColorizeJellyDolls;
            set
            {
                if (_settings.WorldAvatarColorizeJellyDolls == value)
                {
                    return;
                }

                _settings.WorldAvatarColorizeJellyDolls = value;
                _settings.Save();
                _jellyScanKey = InvalidJellyScanKey;
                RefreshJellyAvatars();
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// Recomputes the jelly-doll set from the current scene, the per-avatar render overrides and
        /// the complexity limit. Skipped when there is nothing to resolve (no limit, no NeverRender
        /// override and no OnlyShowFriends mode) or when the scene revisions and inputs are unchanged
        /// since the last scan. Blocked residents are skipped: invisibility outranks every
        /// visual-mute setting.
        /// </summary>
        internal void RefreshJellyAvatars()
        {
            var limit = _settings.WorldAvatarMaxComplexity;
            var areaLimit = (float)_settings.WorldAvatarMaxAttachmentArea;
            var modes = _settings.WorldAvatarRenderModes;
            var colorize = _settings.WorldAvatarColorizeJellyDolls;
            var complexityMode = _settings.WorldAvatarComplexityMode;
            var hasNeverRender = false;
            foreach (var mode in modes.Values)
            {
                if (mode == WorldAvatarRenderMode.NeverRender)
                {
                    hasNeverRender = true;
                    break;
                }
            }

            var silhouetteDistance = RlvSilhouetteDistance;
            if (limit == 0
                && silhouetteDistance is null
                && hasNeverRender == false
                && complexityMode != WorldAvatarComplexityMode.OnlyShowFriends)
            {
                JellyAvatarColors = s_noJellyAvatars;
                return;
            }

            var version = RenderScene.CaptureVersion();
            var modeRevision = Volatile.Read(ref _avatarRenderModeRevision);
            var key = new JellyScanKey(
                version.Revision,
                version.TextureRevision,
                version.AvatarGeometryVersion,
                limit,
                modeRevision,
                colorize,
                areaLimit,
                complexityMode,
                silhouetteDistance,
                silhouetteDistance is null ? 0 : Environment.TickCount64 / 500);
            if (key == _jellyScanKey)
            {
                return;
            }

            _jellyScanKey = key;
            var snapshot = RenderScene.Capture(includeAttachmentState: false);
            var wornByAvatar = WorldAvatarComplexityEstimator.CollectWornByAvatar(snapshot);
            var selfId = SelfId;
            var hidden = HiddenAvatars;
            var ownPosition = RenderCamera.Capture().Position;
            var colors = new Dictionary<Guid, Vector4>();
            foreach (var avatar in snapshot.Objects)
            {
                if (avatar.Shape != WorldPrimitiveShape.Avatar || avatar.Id == selfId)
                {
                    continue;
                }

                if (hidden.Contains(avatar.Id))
                {
                    // isInMuteList() outranks every visual-mute setting in getOverallAppearance.
                    continue;
                }

                if (silhouetteDistance is { } silhouettesFrom
                    && Vector3.Distance(avatar.Position, ownPosition) > silhouettesFrom)
                {
                    // LLVOAvatar::getOverallAppearance: a silhouette outranks Always Render
                    colors[avatar.Id] = s_silhouetteColor;
                    continue;
                }

                var mode = modes.TryGetValue(avatar.Id, out var renderMode)
                    ? renderMode
                    : WorldAvatarRenderMode.Normal;
                if (mode == WorldAvatarRenderMode.AlwaysRender)
                {
                    continue;
                }

                var overLimit = false;
                var overArea = false;
                if (limit > 0)
                {
                    wornByAvatar.TryGetValue(avatar.Id, out var worn);
                    var estimate = WorldAvatarComplexityEstimator.Estimate(
                        worn ?? s_noWornObjects,
                        snapshot.Textures);
                    overLimit = estimate.Total > limit;
                    // RenderAutoMuteSurfaceAreaLimit applies only alongside a non-zero complexity
                    // limit (LLVOAvatar::isTooComplex, llvoavatar.cpp:8823-8845).
                    overArea = areaLimit > 0
                        && WorldAvatarComplexityEstimator.AttachmentSurfaceArea(worn ?? s_noWornObjects) > areaLimit;
                }

                var isFriend = complexityMode != WorldAvatarComplexityMode.LimitByComplexity
                    && IsFriend(avatar.Id);
                if (WorldAvatarMuting.IsJellyDoll(mode, overLimit, overArea, isFriend, complexityMode))
                {
                    colors[avatar.Id] = WorldAvatarMuting.JellyColor(avatar.Id, mode, colorize);
                }
            }

            JellyAvatarColors = colors.Count == 0 ? s_noJellyAvatars : colors;
        }

        private static readonly List<WorldSceneObject> s_noWornObjects = [];
        private static readonly Vector4 s_silhouetteColor = new(0f, 0f, 0f, 1f);

        internal float EffectiveWorldDrawDistance => WorldDrawDistance > 0
            ? WorldDrawDistance : WorldViewport.SelectQualityDrawDistance(WorldQualityLevel);

        private async Task UpdateSimulatorDrawDistanceAsync()
        {
            if (State != SessionState.Connected || _session.Client is not { } client)
            {
                return;
            }

            var distance = SimulatorDrawDistance;
            try
            {
                await client.Movement.SetDrawDistanceAsync(distance);
            }
            catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or GridException)
            {
                DiagnosticsHub.Record("renderer", "Could not update the simulator draw distance.", new { distance, error.Message });
            }
        }

        public int WorldDrawDistanceIndex
        {
            get
            {
                var distance = WorldDrawDistance;
                var best = 0;
                for (var index = 1; index < s_worldDrawDistances.Length; index++)
                {
                    if (Math.Abs(s_worldDrawDistances[index] - distance) < Math.Abs(s_worldDrawDistances[best] - distance))
                    {
                        best = index;
                    }
                }

                return best;
            }
            set
            {
                if (value >= 0 && value < s_worldDrawDistances.Length)
                {
                    WorldDrawDistance = s_worldDrawDistances[value];
                }
            }
        }

        private void InitializeRenderFixtureIfRequested()
        {
            if (string.Equals(Environment.GetEnvironmentVariable("LIBFOPSLOP_WORLD_FIXTURE"), "1", StringComparison.Ordinal) == false)
            {
                return;
            }

            var fixtureScene = WorldSceneFixture.Create();
            _renderFixtureActive = true;
            // The session-start path starts the animation timer; the fixture has no session, so
            // start it here to exercise posing, look-at and animation offline.
            _avatarAnimationTimer.Start();
            var fixture = fixtureScene.Capture();
            RenderScene.ReplaceObjects(fixture.Objects);
            // ReplaceObjects copies the object table only; overlay geometry lives in a separate scene store, so a
            // fixture crowd (LIBFOPSLOP_WORLD_FIXTURE_AVATARS) needs its synthetic bodies copied explicitly.
            foreach (var avatarGeometry in fixtureScene.CaptureAvatarGeometry())
            {
                RenderScene.SetAvatarGeometry(avatarGeometry.Key, avatarGeometry.Value);
            }
            foreach (var patch in fixture.Terrain)
            {
                RenderScene.AddOrUpdate(patch);
            }

            var generation = RenderScene.Capture().Generation;
            foreach (var texture in fixture.Textures.Values)
            {
                RenderScene.ApplyTexture(generation, texture);
            }
            RenderScene.SetWaterHeight(fixture.WaterHeight);
            RenderWaterHeight = fixture.WaterHeight;
            RenderScene.SetSelfAvatarPresentation(WorldSceneFixture.SelfAvatarId, null);
            RenderCamera.Update(new Vector3(128, 128, 24), Vector3.UnitX);
            // The synthetic crowd has no roster entries; give it tag names so the offline fixture
            // exercises the name-tag pass (the middle of the nearest row stands behind the wall,
            // which exercises the official depth test).
            _fixtureNameTagDirectory = WorldSceneFixture.CreateCrowdNameTagDirectory();
            RefreshNameTagDirectory();
            KeepChatOpenAfterDisconnect = true;

            var fixtureEdit = Environment.GetEnvironmentVariable("LIBFOPSLOP_WORLD_FIXTURE_EDIT");
            if (fixtureEdit is "1" or "blink")
            {
                // Periodically retint one static prim so static rebuilds run while the camera is stationary,
                // exercising the per-cell geometry cache. It moves a little as well: one that only changes its
                // look soon leaves the static mesh (WorldSceneObject.IsRestyled), which "blink" is there to show.
                var isBlinking = fixtureEdit == "blink";
                var target = fixture.Objects.FirstOrDefault(worldObject =>
                    worldObject.IsMoving == false
                    && worldObject.AttachmentPoint == 0
                    && worldObject.Shape == WorldPrimitiveShape.Box);
                if (target is not null)
                {
                    _fixtureEditTimer = new DispatcherTimer(DispatcherPriority.Default) { Interval = TimeSpan.FromSeconds(isBlinking ? 2 : 5) };
                    _fixtureEditTimer.Tick += (_, _) =>
                    {
                        if (RenderScene.TryGetObject(target.Id, out var current) && current is not null)
                        {
                            var isBright = current.Color.X > 0.5f;
                            var tint = isBright
                                ? new Vector4(0.3f, current.Color.Y, current.Color.Z, current.Color.W)
                                : new Vector4(0.9f, current.Color.Y, current.Color.Z, current.Color.W);
                            RenderScene.AddOrUpdate(isBlinking
                                ? current with { Color = tint, Scale = target.Scale * (isBright ? 0.6f : 1f) }
                                : current with { Color = tint, Position = target.Position + new Vector3(0, 0, isBright ? 0.01f : 0) });
                        }
                    };
                    _fixtureEditTimer.Start();
                }
            }
        }

        internal void RefreshRenderCamera()
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var location = client.Avatar.Location;
                if (location is null)
                {
                    _selfAvatarMotion.Reset();
                    RenderScene.SetSelfAvatarPresentation(_selfId, null);
                    return;
                }

                // The library location is in its region's frame; the scene may still be in the previous region's
                // frame for the moment between a crossing's promotion and RegionEntered.
                if (TryGetRenderOffset(location.RegionHandle, location.RegionHandle, out var selfOffset) == false)
                {
                    return;
                }

                var presented = PresentSelfAvatar(client, location) is { } presentedLocal ? presentedLocal + selfOffset : (Vector3?)null;
                _selfPresentedBasePosition = presented;
                // HoverHeightAffectsCamera defaults to true (settings.xml:16388-16398): the camera
                // follows the hover-raised self root, so the same offset feeds the camera position.
                var cameraPosition = presented is { } cameraBase
                    ? cameraBase + new Vector3(0f, 0f, IsSeated || SelfParented ? 0f : _selfHoverHeight)
                    : location.Position + selfOffset;
                // Sitting suppresses constraints (llagentcamera.cpp:1941); otherwise the simulator's
                // half-plane pulls the eye in so the camera does not clip through walls.
                RenderCamera.ConstraintPlane = IsSeated || SelfParented || IsMouselook ? null : client.Camera.ConstraintPlane;
                // Mouselook looks along the local yaw/pitch (updated by pointer motion); third person
                // follows the avatar's heading, or the local steering heading while a drag turns the body.
                var heading = IsMouselook
                    ? MouselookHeading
                    : _cameraSteeringActive
                        ? CameraSteeringHeading
                        : client.Avatar.Heading;
                var (subjectRotation, sitCamera) = ResolveCameraSubject(heading);
                RenderCamera.Update(cameraPosition, heading, subjectRotation, selfOffset, sitCamera);
                var pose = RenderCamera.CapturePose();
                if (float.IsFinite(pose.Eye.X) && float.IsFinite(pose.Eye.Y) && float.IsFinite(pose.Eye.Z))
                {
                    // The official viewer reports its real third-person camera in AgentUpdate.CameraCenter;
                    // the simulator uses it for camera-collision constraints and spatial priority.
                    client.Camera.CenterOffset = pose.Eye - cameraPosition;
                }

                var distance = EffectiveWorldDrawDistance;
                _session.UpdateObjectView(RenderFrameRegion(location.RegionHandle), pose.Eye, distance);
                SyncSelfAvatarRenderTransform(client, location, presented, selfOffset);
                if (presented is null)
                {
                    RenderScene.SetSelfAvatarPresentation(_selfId, null);
                }
            }
            catch (InvalidOperationException)
            {
                // Position events can race the session teardown/connect handshake; the next frame
                // retries as soon as the session is usable again.
            }
        }

        /// <summary>
        /// Dead-reckons and damps the local avatar between simulator updates, returning the position the body and
        /// camera are drawn at this frame. Seated or unknown motion presents the simulator position unchanged.
        /// </summary>
        private Vector3? PresentSelfAvatar(SecondLifeClient client, AvatarLocation location)
        {
            var now = Stopwatch.GetTimestamp();
            var frameSeconds = _selfAvatarMotionTimestamp == 0 ? 0 : Stopwatch.GetElapsedTime(_selfAvatarMotionTimestamp, now).TotalSeconds;
            _selfAvatarMotionTimestamp = now;
            var motion = client.Avatar.Motion;
            if (motion is null || motion.RegionHandle != location.RegionHandle)
            {
                _selfAvatarMotion.Reset();
                return null;
            }

            var sample = new WorldMotionSample(
                motion.RegionHandle,
                motion.Position,
                motion.Velocity,
                motion.Acceleration,
                motion.TimeDilation,
                motion.SinceUpdate.TotalSeconds,
                motion.SincePacket.TotalSeconds,
                motion.Version);
            var halfHeight = 0.5f * motion.Scale.Z;
            var cameraDistance = _selfAvatarMotion.HasPosition == true
                ? Vector3.Distance(RenderCamera.CapturePose().Eye, _selfAvatarMotion.PresentedPosition)
                : 0f;
            return _selfAvatarMotion.Advance(
                sample,
                frameSeconds,
                cameraDistance,
                (x, y) => RenderScene.TryGetLandHeight(x, y, out var land) == true ? land + halfHeight : null);
        }

        /// <summary>
        /// Keeps the self avatar model on the same server-simulated transform the camera reads, and tells the
        /// renderer the dead-reckoned pose to present it at. The avatar scene entity can arrive later than the
        /// position event, which made a jump move the camera first and the body a moment afterwards.
        /// </summary>
        private void SyncSelfAvatarRenderTransform(SecondLifeClient client, AvatarLocation location, Vector3? presented = null, Vector3 frameOffset = default)
        {
            if (_selfId == Guid.Empty)
            {
                return;
            }

            var heading = _cameraSteeringActive ? CameraSteeringHeading : client.Avatar.Heading;
            if (heading.LengthSquared() < 0.0001f)
            {
                if (presented is not null)
                {
                    RenderScene.SetSelfAvatarPresentation(_selfId, null);
                }

                return;
            }

            // Seated, the body takes the seat's rotation composed with its sit rotation (LLVOAvatar render rotation).
            var rotation = _selfSeatedRotation
                ?? Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.Atan2(heading.Y, heading.X));
            RenderScene.SetAvatarTransform(_selfId, location.Position + frameOffset, rotation);
            if (IsMouselook)
            {
                // First person hides the own avatar and its attachments (sVisibleInFirstPerson defaults off).
                RenderScene.SetSelfAvatarPresentation(_selfId, null);
                return;
            }
            // Official skips the hover offset while seated (llvoavatar.cpp:4827-4829): the seat
            // places the body, so a hovered resident must not float above it. Reapply the hover
            // each tick because the self scene entity can arrive after the appearance event.
            var renderHover = IsSeated || SelfParented ? 0f : _selfHoverHeight;
            RenderScene.SetAvatarHoverHeight(_selfId, renderHover);
            if (presented is { } presentedBase)
            {
                _selfPresentedBasePosition = presentedBase;
            }

            // The self skin presenter draws the avatar at this pose directly (no dead reckoning), so
            // the hover must be folded into the presentation; the tick path reuses the last presented
            // base to apply a hover or sit change without waiting for another movement event.
            if ((presented ?? _selfPresentedBasePosition) is { } presentationBase)
            {
                RenderScene.SetSelfAvatarPresentation(
                    _selfId,
                    new WorldRigidPose(presentationBase + new Vector3(0f, 0f, renderHover), rotation));
            }
        }

        private void UpsertRenderAvatar(SceneEntity entity, bool isSelf)
        {
            lock (_avatarStateLock)
            {
                UpsertRenderAvatarCore(entity, isSelf);
            }
        }

        /// <summary>
        /// The scene id for an object's simulator id. An object that moved to another region (an attachment carried
        /// across a border, a prim pushed over one) keeps the scene id it already has: its linkset children name that
        /// id until the new region resends them, and drawing them unparented meanwhile flashed them off.
        /// </summary>
        private uint MapObjectSceneLocalId(WorldObjectSnapshot worldObject, ulong currentRegionHandle)
        {
            if (_sceneLocalIds.TryGet(worldObject.RegionHandle, worldObject.LocalId, out var mapped) == true)
            {
                return mapped;
            }

            // First sight of this simulator id: rare after loading, so the scene lookup stays off the update path.
            var preferred = RenderScene.TryGetObject(worldObject.Id, out var prior) == true ? prior!.LocalId : 0u;
            return _sceneLocalIds.MapPreferring(worldObject.RegionHandle, worldObject.LocalId, currentRegionHandle, preferred);
        }

        private void UpsertRenderAvatarCore(SceneEntity entity, bool isSelf)
        {
            if (entity.Id == Guid.Empty || entity.LocalId == 0)
            {
                return;
            }

            var client = _session.Client;
            var location = client?.Avatar.Location;
            if (client is null || location is null)
            {
                return;
            }

            // Residents in the eight adjacent regions are visible across a border. Their region-local
            // positions need the same 256 m frame shift as neighbouring prims; farther regions are not
            // streamed through child agents.
            // The self position is the library location's, in its region's frame.
            if (TryGetRenderOffset(isSelf ? location.RegionHandle : entity.RegionHandle, location.RegionHandle, out var regionOffset) == false)
            {
                return;
            }

            var position = isSelf == true ? location.Position : entity.Position;
            if (position is not { } avatarPosition)
            {
                return;
            }

            avatarPosition += regionOffset;
            var rotation = entity.Rotation ?? Quaternion.Identity;
            if (isSelf == true)
            {
                var heading = _cameraSteeringActive ? CameraSteeringHeading : client.Avatar.Heading;
                if (heading.LengthSquared() > 0.0001f)
                {
                    rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.Atan2(heading.Y, heading.X));
                }
            }

            var existing = RenderScene.TryGetObject(entity.Id, out var found) == true && found!.Shape == WorldPrimitiveShape.Avatar
                ? found
                : null;
            var faceMaterials = ApplyAvatarComposition(
                entity.Id,
                _avatarAppearanceMaterials.TryGetValue(entity.Id, out var appearanceMaterials) == true
                    ? appearanceMaterials
                    : existing?.FaceMaterials ?? Array.Empty<WorldSurfaceMaterial>());
            if (_avatarPendingBakeSwaps.Contains(entity.Id) == true)
            {
                faceMaterials = ResolveShownAvatarMaterials(entity.Id, faceMaterials, existing?.FaceMaterials);
            }
            var proportions = _avatarAppearanceProportions.TryGetValue(entity.Id, out var cachedProportions) == true
                ? cachedProportions
                : WorldAvatarProportions.Neutral;
            var geometry = _avatarAppearanceGeometry.TryGetValue(entity.Id, out var cachedGeometry) == true
                ? cachedGeometry
                : null;
            var scale = geometry is null
                ? new Vector3(proportions.ThicknessScale, proportions.ThicknessScale, 1.5f * proportions.HeightScale)
                : Vector3.One;
            // The entity's local id belongs to the simulator that sent it, and its attachments map their
            // parent through that same region (ToRenderObject). Mapping the self avatar with the agent's
            // current region instead split the two during a crossing and orphaned the attachments (A11).
            var avatarRegionHandle = entity.RegionHandle != 0 ? entity.RegionHandle : location.RegionHandle;

            // The cloud state is owned by the appearance path; a movement update must not flash a
            // clouded avatar's default body by resetting it to loaded (A4).
            var appearanceLoaded = existing?.AppearanceLoaded
                ?? (isSelf == true || IsAvatarAppearanceCloudedCore(entity.Id) == false);
            // An avatar keeps its scene id when it changes region (a crossing gives it a new simulator local id):
            // its worn attachments still name the old id until the new region resends them, ~140 ms later for the
            // self avatar, and drawing them unparented meanwhile flashed the outfit off at every crossing.
            var avatar = new WorldSceneObject(
                entity.Id,
                _sceneLocalIds.MapPreferring(avatarRegionHandle, entity.LocalId, RenderFrameRegion(location.RegionHandle), existing?.LocalId ?? 0),
                0,
                avatarPosition,
                rotation,
                scale,
                WorldPrimitiveShape.Avatar,
                Vector4.One)
            {
                RegionHandle = entity.RegionHandle,
                SimulatorLocalId = entity.LocalId,
                FaceMaterials = faceMaterials,
                Avatar = proportions,
                AvatarGeometry = geometry,
                AppearanceLoaded = appearanceLoaded,
                Velocity = isSelf == true ? Vector3.Zero : entity.Velocity ?? Vector3.Zero,
                Acceleration = isSelf == true ? Vector3.Zero : entity.Acceleration ?? Vector3.Zero,
            };
            _avatarAngularVelocities[entity.Id] = entity.AngularVelocity ?? Vector3.Zero;
            if (entity.FootPlane is { } footPlane && footPlane != Vector4.Zero)
            {
                // Region-frame plane into the scene frame: n . (p - offset) = w  =>  n . p = w + n . offset.
                _avatarFootPlanes[entity.Id] = footPlane with
                {
                    W = footPlane.W + Vector3.Dot(new Vector3(footPlane.X, footPlane.Y, footPlane.Z), regionOffset),
                };
            }
            else
            {
                _avatarFootPlanes.Remove(entity.Id);
            }

            // The renderer dead-reckons remote roots from the sample time, so only a new position or velocity restarts it.
            avatar = avatar with
            {
                MotionTimestamp = existing is not null && existing.Position == avatar.Position && existing.Velocity == avatar.Velocity
                    ? existing.MotionTimestamp
                    : Stopwatch.GetTimestamp(),
            };
            RenderScene.AddOrUpdate(avatar);

            // Seated avatars are stored with their composed seat transform (avatar roots are region
            // frame); remember the seat so the animation pump keeps them on a moving seat between
            // avatar updates, which the simulator does not send while only the seat moves (A4).
            if (isSelf == false && entity.ParentLocalId != 0)
            {
                _avatarSeats[entity.Id] = new AvatarSeat(entity.RegionHandle, entity.ParentLocalId);
            }
            else
            {
                _avatarSeats.Remove(entity.Id);
            }

            if (faceMaterials.Count > 0
                && (existing is null || existing.FaceMaterials.SequenceEqual(faceMaterials) == false))
            {
                QueueRenderAssets(client, avatar);
            }

            if (isSelf == false)
            {
                RestoreAvatarAppearanceCore(client, entity.Id, isNewSceneEntry: existing is null);
            }
        }

        /// <summary>
        /// Rebuilds a peer's decoded appearance from its last AvatarAppearance bytes when the decoded state is
        /// missing (dropped when the avatar left the scene, crossed a border or arrived after its appearance).
        /// An appearance that arrived before the avatar existed is also re-requested once, as
        /// LLVOAvatar's sEarlyAppearanceList does, in case a newer one was sent meanwhile.
        /// </summary>
        private void RestoreAvatarAppearanceCore(SecondLifeClient client, Guid avatarId, bool isNewSceneEntry)
        {
            if (_avatarRawAppearanceEpoch != _avatarSessionEpoch)
            {
                _avatarRawAppearance.Clear();
                _avatarRuthTimers.Clear();
                _avatarRawAppearanceEpoch = _avatarSessionEpoch;
            }

            if (_avatarRawAppearance.TryGetValue(avatarId, out var raw) == false)
            {
                return;
            }

            if (raw.ArrivedBeforeAvatar == true && isNewSceneEntry == true)
            {
                _avatarRawAppearance[avatarId] = raw with { ArrivedBeforeAvatar = false };
                Interlocked.Increment(ref _avatarEarlyAppearanceRequests);
                _ = SlSessionService.RequestAvatarTexturesQuietlyAsync(client, avatarId);
            }

            if (_avatarAppearanceParameters.ContainsKey(avatarId) == true
                && _avatarAppearanceMaterials.ContainsKey(avatarId) == true)
            {
                return;
            }

            Interlocked.Increment(ref _avatarAppearanceRestores);
            ApplyAvatarAppearanceCore(avatarId, raw.TextureEntry, raw.VisualParameters, compositionInvalidated: false);
        }

        /// <summary>
        /// Keeps seated peers on their seat. The avatar root is stored in the region frame, so when only the
        /// seat moves (a vehicle, a dead-reckoned prim) the avatar is re-placed from the seat's current scene
        /// transform and the simulator's seat-relative offset. Runs on the animation pump at 30 Hz; the work is
        /// proportional to the number of seated avatars.
        /// </summary>
        private void FollowSeatedAvatarsCore(SecondLifeClient client)
        {
            if (_avatarPendingSeats.Count > 0)
            {
                PlacePendingSeatedAvatarsCore(client);
            }

            if (_avatarSeats.Count == 0)
            {
                return;
            }

            foreach (var pair in _avatarSeats)
            {
                var seat = pair.Value;
                if (client.Objects.TryGetObservedById(pair.Key, out var raw) == false
                    || raw.ParentLocalId != seat.SimulatorParentLocalId
                    || raw.Position is not { } localOffset
                    || _sceneLocalIds.TryGet(seat.RegionHandle, seat.SimulatorParentLocalId, out var seatSceneId) == false
                    || RenderScene.TryGetObjectByLocalId(seatSceneId, out var seatObject) == false
                    || seatObject is null
                    || TryResolveSceneRigid(seatObject, out var seatPosition, out var seatRotation) == false)
                {
                    continue;
                }

                var localRotation = raw.Rotation ?? Quaternion.Identity;
                var position = seatPosition + Vector3.Transform(localOffset, seatRotation);
                var rotation = Quaternion.Normalize(seatRotation * localRotation);
                RenderScene.SetAvatarTransform(pair.Key, position, rotation);
            }
        }

        /// <summary>
        /// Places avatars that were hidden because their seat had not streamed in (orphans, AV2) once the seat is known.
        /// Runs under <c>_avatarStateLock</c> from the animation pump; nothing to do while the pending set is empty.
        /// </summary>
        private void PlacePendingSeatedAvatarsCore(SecondLifeClient client)
        {
            List<Guid>? placed = null;
            foreach (var pair in _avatarPendingSeats)
            {
                var pending = pair.Value;
                var transform = ScenePositionResolver.ResolveSeatedAvatarTransform(
                    pending,
                    localId => client.Objects.TryGetObservedByLocalId(pending.RegionHandle, localId, out var seat) ? seat : null);
                if (transform is not { } seated)
                {
                    continue;
                }

                var entity = pending with { Position = seated.Position, Rotation = seated.Rotation };
                _avatarPositions[entity.Id] = entity;
                SetAvatarLocomotion(entity.Id, AvatarLocomotion.Idle, 0);
                UpsertRenderAvatarCore(entity, isSelf: false);
                (placed ??= []).Add(pair.Key);
            }

            if (placed is not null)
            {
                foreach (var id in placed)
                {
                    _avatarPendingSeats.Remove(id);
                }
            }
        }

        /// <summary>Composes a scene object's rigid world transform through its parents (render-scene ids).</summary>
        private bool TryResolveSceneRigid(WorldSceneObject worldObject, out Vector3 position, out Quaternion rotation)
        {
            position = worldObject.Position;
            rotation = worldObject.Rotation;
            var parentLocalId = worldObject.ParentLocalId;
            for (var depth = 0; parentLocalId != 0; depth++)
            {
                if (depth >= 32
                    || RenderScene.TryGetObjectByLocalId(parentLocalId, out var parent) == false
                    || parent is null)
                {
                    // An incomplete chain would place the avatar in the wrong frame; keep the last pose.
                    return false;
                }

                position = parent.Position + Vector3.Transform(position, parent.Rotation);
                rotation = Quaternion.Normalize(parent.Rotation * rotation);
                parentLocalId = parent.ParentLocalId;
            }

            return true;
        }

        /// <summary>
        /// Applies the AppearanceHover block (or the local AgentPreferences hover) to an avatar's
        /// render root. The simulator position used for movement, picking and radar is untouched,
        /// matching LLVOAvatar's hover offset.
        /// </summary>
        private void ApplyAvatarHoverHeight(Guid avatarId, Vector3? hoverHeight)
        {
            if (avatarId == Guid.Empty)
            {
                return;
            }

            var isSelf = avatarId == _selfId || avatarId == _session.SelfId;
            if (isSelf == true)
            {
                // The self hover is owned by AgentPreferences. The sim can echo an appearance
                // hover of zero after sit/stand even while the saved preference is non-zero, so
                // only a non-zero appearance value updates the preference; explicit preference
                // changes (including zero) go through ApplySelfHoverPreference.
                if (hoverHeight is { } selfHover && selfHover.Z != 0f)
                {
                    _selfHoverHeight = Math.Clamp(selfHover.Z, -3f, 3f);
                }

                RenderScene.SetAvatarHoverHeight(avatarId, IsSeated ? 0f : _selfHoverHeight);
                return;
            }

            var height = Math.Clamp(hoverHeight?.Z ?? 0f, -3f, 3f);
            RenderScene.SetAvatarHoverHeight(avatarId, height);
        }

        /// <summary>Applies an AgentPreferences hover change (the authoritative self value, zero included).</summary>
        private void ApplySelfHoverPreference(float height)
        {
            var avatarId = _selfId == Guid.Empty ? _session.SelfId : _selfId;
            if (avatarId == Guid.Empty)
            {
                return;
            }

            _selfHoverHeight = Math.Clamp(height, -3f, 3f);
            RenderScene.SetAvatarHoverHeight(avatarId, IsSeated ? 0f : _selfHoverHeight);
        }

        private void ApplyAvatarAppearance(
            Guid avatarId,
            ReadOnlyMemory<byte> textureEntry,
            ReadOnlyMemory<byte> visualParameters,
            bool compositionInvalidated = false)
        {
            lock (_avatarStateLock)
            {
                ApplyAvatarAppearanceCore(avatarId, textureEntry, visualParameters, compositionInvalidated);
            }
        }

        private void ApplyAvatarAppearanceCore(
            Guid avatarId,
            ReadOnlyMemory<byte> textureEntry,
            ReadOnlyMemory<byte> visualParameters,
            bool compositionInvalidated)
        {
            if (avatarId == Guid.Empty)
            {
                return;
            }

            // A keyed lookup: capturing the whole scene per appearance message was O(objects) (A12).
            var avatar = RenderScene.TryGetObject(avatarId, out var found) == true
                && found is not null
                && found.Shape == WorldPrimitiveShape.Avatar
                    ? found
                    : null;

            if (_avatarRawAppearanceEpoch != _avatarSessionEpoch)
            {
                _avatarRawAppearance.Clear();
                _avatarRuthTimers.Clear();
                _avatarRawAppearanceEpoch = _avatarSessionEpoch;
            }

            // Keep the bytes so the decoded state can be rebuilt if it is dropped while the simulator
            // has nothing new to send (A1). A restore passes the stored arrays straight back.
            if ((_avatarRawAppearance.TryGetValue(avatarId, out var storedRaw) == false
                    || MemoryMarshal.TryGetArray(textureEntry, out var teSegment) == false
                    || ReferenceEquals(teSegment.Array, storedRaw.TextureEntry) == false)
                && (textureEntry.IsEmpty == false || visualParameters.IsEmpty == false))
            {
                _avatarRawAppearance[avatarId] = new AvatarRawAppearance(
                    textureEntry.IsEmpty == true && storedRaw is not null ? storedRaw.TextureEntry : textureEntry.ToArray(),
                    visualParameters.IsEmpty == true && storedRaw is not null ? storedRaw.VisualParameters : visualParameters.ToArray(),
                    ArrivedBeforeAvatar: avatar is null);
            }

            var materials = _avatarAppearanceMaterials.TryGetValue(avatarId, out var cachedMaterials) == true
                ? cachedMaterials
                : avatar?.FaceMaterials ?? Array.Empty<WorldSurfaceMaterial>();
            var bakedChanged = false;
            if (textureEntry.IsEmpty == false)
            {
                try
                {
                    var surfaces = ObjectSurfaceCodec.DecodeTextureEntry(textureEntry.Span, ObjectSurfaceCodec.MaximumFaceCount);
                    var decodedMaterials = Enumerable.Range(0, surfaces.Count)
                        .Select(_ => new WorldSurfaceMaterial())
                        .ToArray();
                    foreach (var faceIndex in s_avatarTextureFaces)
                    {
                        if (faceIndex < surfaces.Count)
                        {
                            decodedMaterials[faceIndex] = ApplyAvatarFaceAlpha(faceIndex, ToWorldMaterial(surfaces[faceIndex]));
                        }
                    }

                    var decoded = Array.AsReadOnly(decodedMaterials);
                    bakedChanged = decoded.SequenceEqual(materials) == false;
                    materials = decoded;
                    _avatarAppearanceMaterials[avatarId] = decoded;
                }
                catch (ObjectException exception)
                {
                    Debug.WriteLine($"Could not decode baked avatar texture entries for {avatarId}: {exception.Code}");
                }
            }

            // Client-composed wearable layers win over the server bake, but keep the bake underneath so any
            // region the compositor did not produce still has its server texture.
            materials = ApplyAvatarComposition(avatarId, materials);
            // The scene keeps showing a previous bake until its replacement has downloaded; the geometry
            // options and the downloads below follow the new appearance.
            var shownMaterials = ResolveShownAvatarMaterials(avatarId, materials, avatar?.FaceMaterials);
            var materialsChanged = bakedChanged == true
                || (avatar is not null && shownMaterials.SequenceEqual(avatar.FaceMaterials) == false);

            // An appearance without visual parameters keeps the shape already known (processAvatarAppearance:
            // "we already have a non-default shape"); only an avatar that never had one stays without.
            var hadParameters = _avatarAppearanceParameters.TryGetValue(avatarId, out var cachedParameters) == true;
            var parameters = visualParameters.IsEmpty == false
                ? visualParameters.ToArray()
                : hadParameters == true ? cachedParameters! : Array.Empty<byte>();
            if (visualParameters.IsEmpty == true && hadParameters == true)
            {
                visualParameters = cachedParameters;
            }

            var parametersChanged = hadParameters == false
                || cachedParameters.AsSpan().SequenceEqual(parameters) == false;
            _avatarAppearanceParameters[avatarId] = parameters;
            if (parametersChanged == true)
            {
                RefreshAvatarMotionRemap(avatarId);
            }
            var isSelf = avatarId == _selfId
                || avatarId == _session.SelfId
                || avatarId == _session.Client?.Avatar.Id;
            if (isSelf == true && parametersChanged == true && parameters.Length > 0)
            {
                var physicsWeights = SecondLifeAvatarGeometryBuilder.DecodeDefaultWeights(
                    parameters,
                    GetAvatarWearableWeights(avatarId));
                var definition = SecondLifeAvatarGeometryBuilder.Definition;
                var settings = definition.ParametersById.Values
                    .Where(parameter => parameter.Name.Contains("_Physics_", StringComparison.Ordinal))
                    .Select(parameter => new
                    {
                        parameter.Name,
                        weight = physicsWeights.TryGetValue(parameter.Id, out var weight) ? weight : 0f,
                    })
                    .Where(setting => setting.weight != 0)
                    .ToArray();
                DiagnosticsHub.Record("avatar-physics", "Self avatar physics parameters.", new
                {
                    avatarId,
                    settings,
                });
            }

            if (isSelf == true
                && parameters.Length > 0
                && (parametersChanged == true || compositionInvalidated == true))
            {
                _ = StartSelfWearableComposition(avatarId, visualParameters);
            }

            var proportions = _avatarAppearanceProportions.TryGetValue(avatarId, out var cachedProportions) == true
                ? cachedProportions
                : WorldAvatarProportions.Neutral;
            if (WorldAvatarVisualParameters.TryGetProportions(visualParameters.Span, out var decodedProportions) == true)
            {
                proportions = decodedProportions;
                _avatarAppearanceProportions[avatarId] = proportions;
            }

            // LLVOAvatar::getHasMissingParts drives the loading cloud and the "Loading" tag line.
            var clouded = IsAvatarAppearanceClouded(avatarId);
            var cloudStateChanged = _avatarCloudState.TryGetValue(avatarId, out var previousClouded) == false
                || previousClouded != clouded;
            _avatarCloudState[avatarId] = clouded;
            if (cloudStateChanged == true)
            {
                RefreshNameTagDirectory();
            }

            // Geometry depends on the visual parameters, the included face set and wearable weights,
            // not on the texture ids/colours inside the face materials. A new bake texture that keeps
            // the same included faces must not re-tessellate the whole body (and invalidate the
            // avatar's overlay fragment geometry): only a changed geometry-options record rebuilds.
            var options = CreateAvatarGeometryOptions(materials, _jellyAvatarColors.ContainsKey(avatarId)) with
            {
                LodBucket = _avatarLodBuckets.GetValueOrDefault(avatarId),
            };
            var optionsChanged = _avatarAppearanceOptions.TryGetValue(avatarId, out var cachedOptions) == false
                || cachedOptions != options;
            var geometryNeedsRebuild = parametersChanged == true
                || optionsChanged == true
                || _avatarAppearanceGeometry.ContainsKey(avatarId) == false;
            WorldAvatarGeometry? geometry = _avatarAppearanceGeometry.TryGetValue(avatarId, out var cachedGeometry) == true
                ? cachedGeometry
                : null;
            if (geometryNeedsRebuild == true)
            {
                _avatarAppearanceOptions[avatarId] = options;
                geometry = TryBuildAvatarGeometry(
                    avatarId,
                    parameters,
                    options,
                    GetAvatarWearableWeights(avatarId),
                    _avatarHandPoses.GetValueOrDefault(avatarId, DefaultHandPose));
                // The initial body carries the relaxed pose until an animation requests another one.
                _avatarHandPoses.TryAdd(avatarId, DefaultHandPose);
                if (geometry is not null)
                {
                    // An empty result is meaningful: every body face was alpha-masked or used a sentinel
                    // texture, so the avatar should render nothing rather than fall back to the proxy.
                    _avatarAppearanceGeometry[avatarId] = geometry;
                    RenderScene.SetAvatarGeometry(avatarId, geometry);
                }
                else
                {
                    _avatarAppearanceGeometry.Remove(avatarId);
                }
            }

            if (avatar is null)
            {
                return;
            }

            var updatedScale = geometry is null
                ? new Vector3(proportions.ThicknessScale, proportions.ThicknessScale, 1.5f * proportions.HeightScale)
                : Vector3.One;
            var scaleChanged = avatar.Scale != updatedScale;
            var proportionsChanged = avatar.Avatar != proportions;
            var geometryChanged = ReferenceEquals(avatar.AvatarGeometry, geometry) == false;
            // The scene flag is the inverse of the cloud state; a change rebuilds the overlay so the
            // body/cloud swap takes effect.
            var appearanceLoadedChanged = avatar.AppearanceLoaded == clouded;
            if (materialsChanged == false && scaleChanged == false && proportionsChanged == false
                && geometryChanged == false && appearanceLoadedChanged == false)
            {
                return;
            }

            var updated = avatar with
            {
                FaceMaterials = shownMaterials,
                Scale = updatedScale,
                Avatar = proportions,
                AvatarGeometry = geometry,
                AppearanceLoaded = clouded == false,
            };
            RenderScene.AddOrUpdate(updated);
            if ((materialsChanged == true || geometryChanged == true) && _session.Client is { } client)
            {
                QueueRenderAssets(client, updated);
            }
        }

        private Task StartSelfWearableComposition(Guid avatarId, ReadOnlyMemory<byte> visualParameters)
        {
            lock (_avatarStateLock)
            {
                if (_session.Client is not { } client || IsTextOnly)
                {
                    return Task.CompletedTask;
                }

                var version = _avatarAppearanceCompositionVersions.TryGetValue(avatarId, out var current)
                    ? current + 1
                    : 1;
                _avatarAppearanceCompositionVersions[avatarId] = version;
                return ComposeSelfWearablesAsync(client, avatarId, visualParameters.ToArray(), version);
            }
        }

        private async Task ComposeSelfWearablesAsync(
            SecondLifeClient client,
            Guid avatarId,
            byte[] visualParameters,
            int version)
        {
            SecondLifeSelfWearableComposition? composition;
            try
            {
                composition = await _selfWearables.ComposeAsync(
                    client,
                    avatarId,
                    visualParameters,
                    _sessionLifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_sessionLifetime.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is OperationCanceledException or System.Net.Http.HttpRequestException)
            {
                composition = null;
            }

            var retryKey = new AssetRetryKey(AssetRetryKind.SelfWearables, avatarId, Guid.Empty);
            if (composition is null || composition.IsIncomplete)
            {
                _assetRetries.Failed(retryKey);
            }
            else
            {
                _assetRetries.Arrived(retryKey);
            }

            if (composition is null)
            {
                return;
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                lock (_avatarStateLock)
                {
                if (_disposed == true
                    || _avatarAppearanceCompositionVersions.TryGetValue(avatarId, out var current) == false
                    || current != version)
                {
                    return;
                }

                ApplySelfCompositionLocked(avatarId, composition, visualParameters, applyTextures: true, isPreview: false);
                if (_appearanceEdits.Count > 0)
                {
                    // A fresh outfit composition replaced the previewed weights; show the unsaved edits again.
                    ScheduleAppearancePreview(geometry: true, textures: true);
                }
                }
            });
        }

        /// <summary>
        /// Applies a self-avatar composition: the worn weights, then (when <paramref name="applyTextures"/>) the composed body
        /// textures as face overrides, then rebuilds the body geometry. Callers hold <c>_avatarStateLock</c> on the UI thread.
        /// </summary>
        private void ApplySelfCompositionLocked(
            Guid avatarId,
            SecondLifeSelfWearableComposition composition,
            byte[] visualParameters,
            bool applyTextures,
            bool isPreview,
            bool rebuildGeometry = true,
            bool partialTextures = false)
        {
            // The worn wearables are authoritative for the self avatar's parameters, just as
            // LLWearable::writeToAvatar overwrites the appearance message values in the viewer.
            _avatarWearableWeights[avatarId] = composition.Weights;
            if (applyTextures == false)
            {
                RebuildSelfGeometryLocked(avatarId, visualParameters);
                return;
            }

            // A partial preview recomposes only some regions; the others keep their current composite.
            var overrides = partialTextures && _avatarCompositionMaterials.TryGetValue(avatarId, out var current)
                ? new Dictionary<int, WorldSurfaceMaterial>(current)
                : new Dictionary<int, WorldSurfaceMaterial>();
            var applied = new List<object>();
            foreach (var region in composition.Textures)
            {
                if (_selfCompositionTextureFaces.TryGetValue(region.BodyRegion, out var face) == false)
                {
                    continue;
                }

                var textureId = CompositionTextureId(avatarId, region.BodyRegion);
                var hasAlpha = WorldPixelAlpha.HasAlphaBelow(region.Rgba, 255);

                RenderScene.ApplyTexture(new WorldTextureAsset(
                    textureId,
                    region.Width,
                    region.Height,
                    region.Rgba,
                    hasAlpha)
                {
                    Retain = true,
                    Revision = ++_compositionRevision,
                });
                // A local composite goes through the same avatar passes as a server bake: body,
                // head and eyes alpha-tested at 0.2, hair and skirt in the transparent sequence.
                overrides[face] = ApplyAvatarFaceAlpha(face, new WorldSurfaceMaterial { TextureId = textureId });
                applied.Add(new
                {
                    region = region.BodyRegion,
                    face,
                    textureId,
                    region.Width,
                    region.Height,
                });
            }

            if (overrides.Count > 0)
            {
                _avatarCompositionMaterials[avatarId] = overrides;
                RenderScene.ApplyFaceMaterialOverrides(avatarId, overrides);
            }

            if (rebuildGeometry)
            {
                RebuildSelfGeometryLocked(avatarId, visualParameters);
            }

            DiagnosticsHub.Record("avatar-wearable", "Composed self wearable textures.", new
            {
                avatarId,
                regions = applied,
                preview = isPreview,
                bakeFaces = _avatarAppearanceMaterials.TryGetValue(avatarId, out var bake) == true
                    ? bake.Count
                    : 0,
            });
        }

        private long _compositionRevision;

        private void RebuildSelfGeometryLocked(Guid avatarId, byte[] visualParameters)
        {
            var baked = _avatarAppearanceMaterials.TryGetValue(avatarId, out var cachedMaterials) == true
                ? cachedMaterials
                : Array.Empty<WorldSurfaceMaterial>();
            var materials = ApplyAvatarComposition(avatarId, baked);

            var options = CreateAvatarGeometryOptions(materials) with
            {
                LodBucket = _avatarLodBuckets.GetValueOrDefault(avatarId),
            };
            _avatarAppearanceOptions[avatarId] = options;
            var parameters = _avatarAppearanceParameters.TryGetValue(avatarId, out var cachedParameters) == true
                ? cachedParameters
                : visualParameters;
            var geometry = TryBuildAvatarGeometry(
                avatarId,
                parameters,
                options,
                GetAvatarWearableWeights(avatarId),
                _avatarHandPoses.GetValueOrDefault(avatarId, DefaultHandPose));
            _avatarHandPoses.TryAdd(avatarId, DefaultHandPose);
            if (geometry is not null)
            {
                _avatarAppearanceGeometry[avatarId] = geometry;
                RenderScene.SetAvatarGeometry(avatarId, geometry);
            }
            else
            {
                _avatarAppearanceGeometry.Remove(avatarId);
            }
        }

        /// <summary>
        /// Layers the client-composed wearable textures over the baked materials. The compositor only owns six
        /// body faces; every other face, and any region it did not produce, keeps the server bake.
        /// </summary>
        private IReadOnlyList<WorldSurfaceMaterial> ApplyAvatarComposition(
            Guid avatarId,
            IReadOnlyList<WorldSurfaceMaterial> materials)
        {
            lock (_avatarStateLock)
            {
                return _avatarCompositionMaterials.TryGetValue(avatarId, out var overrides) == true
                    ? SecondLifeAvatarComposition.Apply(materials, overrides)
                    : materials;
            }
        }

        private static Guid CompositionTextureId(Guid avatarId, string bodyRegion)
        {
            Span<byte> avatarBytes = stackalloc byte[16];
            avatarId.TryWriteBytes(avatarBytes);
            var regionBytes = Encoding.UTF8.GetBytes(bodyRegion);
            var input = new byte[avatarBytes.Length + regionBytes.Length];
            avatarBytes.CopyTo(input);
            regionBytes.CopyTo(input, avatarBytes.Length);
            return new Guid(MD5.HashData(input));
        }

        /// <summary>
        /// Resolves an avatar's system mesh LOD bucket from its on-screen size (LLVOAvatar::updateJointLODs) and, when it
        /// changes for an avatar with a built body, stores the new options and queues a rebuild. Counts the avatars in
        /// front of the camera for the next tick's crowd factor (sNumVisibleAvatars is also last frame's count).
        /// </summary>
        private float UpdateAvatarLodBucket(
            WorldSceneObject avatar,
            bool isSelf,
            SecondLifeAvatarGeometryOptions? options,
            Vector3 cameraPosition,
            Vector3? cameraForward,
            ref int visibleCount)
        {
            var toAvatar = avatar.Position - cameraPosition;
            var distance = toAvatar.Length();
            if (isSelf == false
                && (cameraForward is not { } forward || Vector3.Dot(toAvatar, forward) >= 0.5f * distance))
            {
                visibleCount++;
            }

            // LLVOAvatar::calculateSpatialExtents: the joint box padded by 0.25 m, about 1.3 m of half size for a
            // standing adult; it scales with the avatar's height.
            var heightScale = _avatarAppearanceProportions.TryGetValue(avatar.Id, out var proportions) == true
                ? proportions.HeightScale
                : 1f;
            var pixelsPerRadian = _avatarTickRequestPixelsPerRadian > 0f
                ? _avatarTickRequestPixelsPerRadian
                : 1000f / WorldCamera.DefaultFieldOfView;
            var area = SecondLifeAvatarLod.PixelArea(distance, 1.3f * heightScale, pixelsPerRadian);
            _avatarPixelAreas[avatar.Id] = area;
            var adjusted = SecondLifeAvatarLod.AdjustedPixelArea(
                area,
                isSelf,
                fullDetail: isSelf && _avatarTickRequestMouselook,
                _avatarLodVisibleCount,
                SecondLifeAvatarLod.RenderLodFactor);
            var current = _avatarLodBuckets.TryGetValue(avatar.Id, out var known) == true ? known : -1;
            var bucket = _avatarLodEnabled ? SecondLifeAvatarLod.Bucket(adjusted, current) : 0;
            _avatarLodBuckets[avatar.Id] = bucket;
            if (options is null || options.LodBucket == bucket || _avatarAppearanceGeometry.ContainsKey(avatar.Id) == false)
            {
                return area;
            }

            _avatarAppearanceOptions[avatar.Id] = options with { LodBucket = bucket };
            _avatarLodGeometryPending.Add(avatar.Id);
            Interlocked.Increment(ref _avatarLodChanges);
            return area;
        }

        internal static SecondLifeAvatarGeometryOptions CreateAvatarGeometryOptions(IReadOnlyList<WorldSurfaceMaterial> materials, bool jelly = false)
        {
            if (jelly == true)
            {
                // A jelly doll is drawn from the head, upper, lower and eyes meshes even when their bakes are
                // invisible, never hair (or skirt and eyelashes): LLVOAvatar::updateImpostor and the muted
                // render path use only the rigid body parts (llvoavatar.cpp:5493-5513, 5564).
                return new SecondLifeAvatarGeometryOptions
                {
                    IncludeHead = true,
                    IncludeUpperBody = true,
                    IncludeLowerBody = true,
                    IncludeHair = false,
                    IncludeSkirt = false,
                    IncludeEyes = true,
                    IncludeEyelashes = false,
                    BindPose = true,
                };
            }

            var includeHead = HasAvatarTexture(materials, SecondLifeAvatarGeometryBuilder.HeadMaterialFace);
            return new SecondLifeAvatarGeometryOptions
            {
                IncludeHead = includeHead,
                IncludeUpperBody = HasAvatarTexture(materials, SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace),
                IncludeLowerBody = HasAvatarTexture(materials, SecondLifeAvatarGeometryBuilder.LowerBodyMaterialFace),
                IncludeHair = HasAvatarTexture(materials, SecondLifeAvatarGeometryBuilder.HairMaterialFace),
                IncludeSkirt = HasAvatarTexture(materials, SecondLifeAvatarGeometryBuilder.SkirtMaterialFace),
                IncludeEyes = HasAvatarTexture(materials, SecondLifeAvatarGeometryBuilder.EyesMaterialFace),
                // LLVOAvatar::renderTransparent draws the eyelashes whenever the head bake is visible, with
                // the head bake; they share the head's material slot, so Bakes-on-Mesh hides them with it.
                IncludeEyelashes = includeHead,
                BindPose = true,
            };
        }

        /// <summary>
        /// Merges the winning hand pose's Hands_* morph weights over any physics-driven overrides.
        /// LLHandMotion owns these params (relaxed by default), overriding the appearance packet.
        /// </summary>
        internal static Dictionary<int, float> MergeHandPoseWeights(
            IReadOnlyDictionary<int, float>? physicsWeights,
            uint handPose)
        {
            var weights = physicsWeights is null
                ? new Dictionary<int, float>(HandPoseParameters.Length)
                : new Dictionary<int, float>(physicsWeights);
            for (var index = 1; index < HandPoseParameters.Length; index++)
            {
                weights[HandPoseParameters[index]] = 0f;
            }

            if (handPose > 0 && handPose < HandPoseParameters.Length)
            {
                weights[HandPoseParameters[handPose]] = 1f;
            }

            return weights;
        }

        /// <summary>
        /// Interpolates the Hands_* morph weights between two hand poses, as LLHandMotion ramps incoming
        /// and outgoing weights over HAND_MORPH_BLEND_TIME.
        /// </summary>
        internal static Dictionary<int, float> BlendHandPoseWeights(uint from, uint to, float progress)
        {
            var weights = MergeHandPoseWeights(null, from);
            if (from == to)
            {
                return weights;
            }

            var target = MergeHandPoseWeights(null, to);
            progress = Math.Clamp(progress, 0f, 1f);
            for (var index = 1; index < HandPoseParameters.Length; index++)
            {
                var parameterId = HandPoseParameters[index];
                weights[parameterId] += (target[parameterId] - weights[parameterId]) * progress;
            }

            return weights;
        }

        /// <summary>
        /// LLHeadRotMotion's blink morph curve: both eyes close over 0.015 s (right eye 5 ms behind),
        /// hold closed for 0.03 s, then open over 0.015 s.
        /// </summary>
        internal static (float Left, float Right) BlinkMorphWeights(float seconds)
        {
            if (float.IsFinite(seconds) == false || seconds <= 0f)
            {
                return (0f, 0f);
            }

            var closeDuration = BlinkCloseTime + BlinkEyeDelta;
            if (seconds < closeDuration)
            {
                return (
                    Math.Clamp(seconds / BlinkCloseTime, 0f, 1f),
                    Math.Clamp((seconds - BlinkEyeDelta) / BlinkCloseTime, 0f, 1f));
            }

            if (seconds < closeDuration + BlinkHoldTime)
            {
                return (1f, 1f);
            }

            var open = seconds - closeDuration - BlinkHoldTime;
            if (open < closeDuration)
            {
                return (
                    1f - Math.Clamp(open / BlinkCloseTime, 0f, 1f),
                    1f - Math.Clamp((open - BlinkEyeDelta) / BlinkCloseTime, 0f, 1f));
            }

            return (0f, 0f);
        }

        private (float Left, float Right) UpdateAvatarBlink(Guid avatarId, long now)
        {
            if (_avatarBlinks.TryGetValue(avatarId, out var blink) == false)
            {
                blink = new AvatarBlinkState
                {
                    NextBlinkTimestamp = BlinksEnabled ? now + RandomBlinkDelay() : long.MaxValue,
                };
                _avatarBlinks[avatarId] = blink;
            }

            if (BlinksEnabled == false)
            {
                return (0f, 0f);
            }

            if (blink.StartTimestamp == 0)
            {
                if (now < blink.NextBlinkTimestamp)
                {
                    return (0f, 0f);
                }

                blink.StartTimestamp = now;
            }

            var elapsed = (float)Stopwatch.GetElapsedTime(blink.StartTimestamp, now).TotalSeconds;
            if (elapsed >= 2f * (BlinkCloseTime + BlinkEyeDelta) + BlinkHoldTime)
            {
                blink.StartTimestamp = 0;
                blink.NextBlinkTimestamp = now + RandomBlinkDelay();
                return (0f, 0f);
            }

            return BlinkMorphWeights(elapsed);
        }

        private static long RandomBlinkDelay()
        {
            // EYE_BLINK_MIN_TIME 0.5 s .. EYE_BLINK_MAX_TIME 8 s (llheadrotmotion.cpp:60-61).
            var seconds = 0.5 + Random.Shared.NextDouble() * 7.5;
            return (long)(seconds * Stopwatch.Frequency);
        }

        /// <summary>The lip sync morph amounts for an avatar now (0 when it is quiet, lip sync is off or voice is down).</summary>
        private (float Ooh, float Aah) UpdateAvatarLipSync(Guid avatarId, long now)
        {
            WorldVoiceIndicator indicator = default;
            var speaking = _lipSyncEnabled
                && VoiceIndicators.TryGet(avatarId, out indicator)
                && indicator.Speaking;
            if (_avatarLipSync.TryGetValue(avatarId, out var state) == false)
            {
                if (speaking == false)
                {
                    return (0f, 0f);
                }

                state = new AvatarLipSyncState();
                _avatarLipSync[avatarId] = state;
            }

            if (speaking == false)
            {
                state.Speaking = false;
                if (state.AppliedOoh == 0f && state.AppliedAah == 0f)
                {
                    _avatarLipSync.Remove(avatarId);
                }

                return (0f, 0f);
            }

            if (state.Speaking == false)
            {
                // setStartSpeaking: the Ooh/Aah strings restart from their first frame.
                state.Speaking = true;
                state.StartTimestamp = now;
            }

            return WorldLipSync.Weights(Stopwatch.GetElapsedTime(state.StartTimestamp, now).TotalSeconds, indicator.Amplitude);
        }

        /// <summary>Writes the lip morphs (explicit zeros at rest, so a previous mouth shape cannot linger).</summary>
        private static Dictionary<int, float> MergeLipSyncWeights(Dictionary<int, float> weights, float ooh, float aah)
        {
            weights[WorldLipSync.OohParameter] = Math.Clamp(ooh, 0f, 1f);
            weights[WorldLipSync.AahParameter] = Math.Clamp(aah, 0f, 1f);
            return weights;
        }

        private static Dictionary<int, float> MergeBlinkWeights(
            Dictionary<int, float> weights,
            float left,
            float right)
        {
            weights[BlinkLeftParameter] = Math.Clamp(left, 0f, 1f);
            weights[BlinkRightParameter] = Math.Clamp(right, 0f, 1f);
            return weights;
        }

        private static string HandPoseName(uint handPose)
        {
            return handPose < SecondLifeAnimation.HandPoseNames.Length
                ? SecondLifeAnimation.HandPoseNames[handPose]
                : "unknown";
        }

        private static WorldAvatarGeometry? TryBuildAvatarGeometry(
            Guid avatarId,
            ReadOnlySpan<byte> parameters,
            SecondLifeAvatarGeometryOptions options,
            IReadOnlyDictionary<int, float>? wearableWeights = null,
            uint handPose = DefaultHandPose)
        {
            return TryBuildAvatarGeometry(
                avatarId,
                parameters,
                options,
                wearableWeights,
                MergeHandPoseWeights(null, handPose));
        }

        private static WorldAvatarGeometry? TryBuildAvatarGeometry(
            Guid avatarId,
            ReadOnlySpan<byte> parameters,
            SecondLifeAvatarGeometryOptions options,
            IReadOnlyDictionary<int, float>? wearableWeights,
            IReadOnlyDictionary<int, float>? handPoseWeights)
        {
            try
            {
                var geometry = SecondLifeAvatarGeometryBuilder.BuildDefault(
                    parameters,
                    options,
                    weightOverrides: handPoseWeights ?? MergeHandPoseWeights(null, DefaultHandPose),
                    baseWeightOverrides: wearableWeights);
                DiagnosticsHub.Record("avatar-geometry", "Built avatar body geometry.", new
                {
                    avatarId,
                    vertices = geometry.VertexCount,
                    triangles = geometry.TriangleCount,
                    includeHead = options.IncludeHead,
                    includeUpperBody = options.IncludeUpperBody,
                    includeLowerBody = options.IncludeLowerBody,
                    includeHair = options.IncludeHair,
                    includeSkirt = options.IncludeSkirt,
                    includeEyes = options.IncludeEyes,
                    parameterBytes = parameters.Length,
                });
                return geometry;
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
            {
                DiagnosticsHub.Record("avatar-geometry", "Avatar body geometry failed.", new
                {
                    avatarId,
                    type = exception.GetType().Name,
                    message = exception.Message,
                });
                Debug.WriteLine($"Could not build avatar geometry for {avatarId}: {exception.Message}");
                return null;
            }
        }

        private static bool HasAvatarTexture(IReadOnlyList<WorldSurfaceMaterial> materials, int faceIndex)
        {
            return faceIndex >= 0
                && faceIndex < materials.Count
                && SecondLifeAvatarTextureIds.IsRenderable(materials[faceIndex].TextureId);
        }

        private void HandleAvatarAnimationState(AvatarAnimationStateEvent animation)
        {
            if (TryEnterAvatarState() == false)
            {
                lock (_deferredAnimationGate)
                {
                    _deferredAnimationStates[animation.State.AvatarId] = animation;
                }

                Interlocked.Increment(ref _animationStatesDeferred);
                return;
            }

            try
            {
                HandleAvatarAnimationStateCore(animation);
            }
            finally
            {
                ExitAvatarState();
            }
        }

        /// <summary>
        /// Takes _avatarStateLock without blocking and applies whatever was parked while it was busy. False when the
        /// animation worker holds it for its tick: park the work with <see cref="DeferAvatarState"/> instead.
        /// </summary>
        private bool TryEnterAvatarState()
        {
            if (Monitor.TryEnter(_avatarStateLock) == false)
            {
                return false;
            }

            DrainDeferredAnimationStatesLocked();
            return true;
        }

        private void ExitAvatarState()
        {
            Monitor.Exit(_avatarStateLock);
        }

        /// <summary>Runs <paramref name="action"/> under _avatarStateLock now, or after the worker's tick.</summary>
        private void RunAvatarStateOrDefer(Action action)
        {
            if (TryEnterAvatarState() == false)
            {
                DeferAvatarState(action);
                return;
            }

            try
            {
                action();
            }
            finally
            {
                ExitAvatarState();
            }
        }

        private void DeferAvatarState(Action action)
        {
            lock (_deferredAnimationGate)
            {
                _deferredAvatarStateActions.Enqueue(action);
            }

            Interlocked.Increment(ref _animationStatesDeferred);
        }

        /// <summary>
        /// Applies parked work in arrival order (actions, then the latest animation set per avatar); the caller
        /// holds _avatarStateLock.
        /// </summary>
        private void DrainDeferredAnimationStatesLocked()
        {
            var pending = _deferredAnimationScratch;
            Action[]? actions = null;
            lock (_deferredAnimationGate)
            {
                if (_deferredAnimationStates.Count == 0 && _deferredAvatarStateActions.Count == 0)
                {
                    return;
                }

                if (_deferredAvatarStateActions.Count > 0)
                {
                    actions = _deferredAvatarStateActions.ToArray();
                    _deferredAvatarStateActions.Clear();
                }

                pending.AddRange(_deferredAnimationStates.Values);
                _deferredAnimationStates.Clear();
            }

            if (actions is not null)
            {
                foreach (var action in actions)
                {
                    action();
                }
            }

            foreach (var animation in pending)
            {
                HandleAvatarAnimationStateCore(animation);
            }

            pending.Clear();
        }

        /// <summary>Drains parked animation-state events when the worker is idle; never blocks the UI thread.</summary>
        private void TryDrainDeferredAnimationStates()
        {
            if ((_deferredAnimationStates.Count == 0 && _deferredAvatarStateActions.Count == 0)
                || TryEnterAvatarState() == false)
            {
                return;
            }

            ExitAvatarState();
        }

        private void HandleAvatarAnimationStateCore(AvatarAnimationStateEvent animation)
        {
            if (animation.State.AvatarId == Guid.Empty)
            {
                return;
            }

            var signals = animation.State.Animations.ToArray();
            _avatarAnimationSignals[animation.State.AvatarId] = signals;
            // Away/busy name-tag status follows the signaled animation set, so refresh that avatar's entry.
            RefreshNameTagDirectory(animation.State.AvatarId);
            if (DiagnosticsHub.IsEnabled == true)
            {
                DiagnosticsHub.Record("avatar-animation-state", "Avatar animation state changed.", new
                {
                    avatarId = animation.State.AvatarId,
                    animations = signals.Select(signal => new
                    {
                        signal.Id,
                        signal.Sequence,
                        signal.SourceObjectId,
                    }).ToArray(),
                });
            }

            RequestAvatarAnimations(animation.State.AvatarId, signals);
        }

        /// <summary>
        /// Drives the local avatar's walk/run animation from the simulator's motion velocity. The roster path only
        /// tracks other residents, so without this the local avatar kept its stand pose while walking.
        /// </summary>
        private void TrackSelfLocomotion(SecondLifeClient client)
        {
            lock (_avatarStateLock)
            {
                TrackSelfLocomotionCore(client);
            }
        }

        private void TrackSelfLocomotionCore(SecondLifeClient client)
        {
            if (_selfId == Guid.Empty)
            {
                return;
            }

            var motion = client.Avatar.Motion;
            var velocity = motion?.Velocity ?? Vector3.Zero;
            var speed = new Vector2(velocity.X, velocity.Y).Length();
            var mode = motion is null || speed < 0.35f
                ? AvatarLocomotion.Idle
                : speed >= 4.2f
                    ? AvatarLocomotion.Run
                    : AvatarLocomotion.Walk;
            if (mode == AvatarLocomotion.Idle)
            {
                // The simulator does not always echo a moving agent's velocity back promptly (agent
                // movement is client-driven), which left the self avatar sliding in its stand pose.
                // The locally held controls are authoritative while they are pressed.
                var held = client.Movement.Diagnostics.HeldControls;
                var moving = (held & (MovementControls.Forward
                    | MovementControls.Backward
                    | MovementControls.StrafeLeft
                    | MovementControls.StrafeRight
                    | MovementControls.Up
                    | MovementControls.Down)) != 0;
                if (moving == true)
                {
                    mode = IsRunning ? AvatarLocomotion.Run : AvatarLocomotion.Walk;
                    speed = MathF.Max(speed, IsRunning ? 5f : 1.5f);
                }
            }

            SetAvatarLocomotion(_selfId, mode, speed);
            if (mode != AvatarLocomotion.Idle)
            {
                _avatarMotionSamples[_selfId] = (client.Avatar.Location?.Position ?? default, Stopwatch.GetTimestamp());
            }
        }

        /// <summary>
        /// Observes region-local position updates to choose the viewer's locally simulated walk or run
        /// animation. The simulator does not broadcast locomotion animations for other avatars; each
        /// viewer derives them from movement speed.
        /// </summary>
        private void TrackAvatarLocomotion(Guid avatarId, Vector3 position)
        {
            lock (_avatarStateLock)
            {
                TrackAvatarLocomotionCore(avatarId, position);
            }
        }

        private void TrackAvatarLocomotionCore(Guid avatarId, Vector3 position)
        {
            if (avatarId == Guid.Empty)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (_avatarMotionSamples.TryGetValue(avatarId, out var previous) == false)
            {
                _avatarMotionSamples[avatarId] = (position, now);
                return;
            }

            var elapsed = Stopwatch.GetElapsedTime(previous.Timestamp, now).TotalSeconds;
            _avatarMotionSamples[avatarId] = (position, now);
            if (elapsed <= 0.02 || elapsed > 1.5)
            {
                return;
            }

            var delta = Vector2.Distance(
                new Vector2(previous.Position.X, previous.Position.Y),
                new Vector2(position.X, position.Y));
            if (delta > 12)
            {
                // A local teleport or region crossing is not locomotion.
                SetAvatarLocomotion(avatarId, AvatarLocomotion.Idle, 0);
                return;
            }

            var speed = delta / elapsed;
            var current = _avatarLocomotion.GetValueOrDefault(avatarId);
            var mode = speed >= 4.2
                ? AvatarLocomotion.Run
                : speed >= 0.35
                    ? AvatarLocomotion.Walk
                    : current;
            if (mode != current)
            {
                SetAvatarLocomotion(avatarId, mode, speed);
            }
        }

        private void SetAvatarLocomotion(Guid avatarId, AvatarLocomotion mode, double speed)
        {
            lock (_avatarStateLock)
            {
                SetAvatarLocomotionCore(avatarId, mode, speed);
            }
        }

        private void SetAvatarLocomotionCore(Guid avatarId, AvatarLocomotion mode, double speed)
        {
            var current = _avatarLocomotion.GetValueOrDefault(avatarId);
            if (current == mode)
            {
                return;
            }

            if (mode == AvatarLocomotion.Idle)
            {
                _avatarLocomotion.Remove(avatarId);
            }
            else
            {
                _avatarLocomotion[avatarId] = mode;
            }

            DiagnosticsHub.Record("avatar-locomotion", "Avatar locomotion changed.", new
            {
                avatarId,
                mode = mode.ToString(),
                speed,
            });
            var signals = _avatarAnimationSignals.GetValueOrDefault(avatarId) ?? Array.Empty<AvatarAnimationSignal>();
            RequestAvatarAnimations(avatarId, signals);
        }

        /// <summary>
        /// Drops per-avatar appearance state for avatars no longer in the scene. The geometry entry is
        /// the large one (positions, normals, UVs, indices, skin joints/weights), so leaving it behind
        /// for every visitor a busy region ever showed grows without bound over a long session.
        /// </summary>
        private void PruneInactiveAvatarState(IReadOnlySet<Guid> activeAvatars)
        {
            lock (_avatarStateLock)
            {
                PruneInactiveAvatarStateCore(activeAvatars);
            }
        }

        private void PruneInactiveAvatarStateCore(IReadOnlySet<Guid> activeAvatars)
        {
            PruneInactiveAvatarStateCore(activeAvatars, Stopwatch.GetTimestamp());
        }

        /// <summary>
        /// A1: appearance state is dropped only after the avatar has been out of the scene for
        /// <see cref="AvatarStateRetentionSeconds"/>. Pruning every tick deleted appearances that arrived
        /// while the avatar's scene entry was still held back (the avatar flush runs every 300 ms, and
        /// neighbour-region avatars can lag longer); the simulator does not resend them, so those
        /// avatars stayed clouds for good. The scan runs once a second.
        /// </summary>
        private void PruneInactiveAvatarStateCore(IReadOnlySet<Guid> activeAvatars, long now)
        {
            if (now - _lastAvatarPruneTimestamp < Stopwatch.Frequency)
            {
                return;
            }

            _lastAvatarPruneTimestamp = now;
            var retentionTicks = (long)(AvatarStateRetentionSeconds * Stopwatch.Frequency);

            // Returning avatars are present again; forget their absence.
            var stale = _avatarPruneScratch;
            stale.Clear();
            foreach (var pair in _avatarAbsentSince)
            {
                if (activeAvatars.Contains(pair.Key) == true)
                {
                    stale.Add(pair.Key);
                }
            }

            for (var index = 0; index < stale.Count; index++)
            {
                _avatarAbsentSince.Remove(stale[index]);
            }

            NoteAbsent(_avatarAppearanceGeometry);
            NoteAbsent(_avatarAppearanceOptions);
            NoteAbsent(_avatarAppearanceParameters);
            NoteAbsent(_avatarAppearanceMaterials);
            NoteAbsent(_avatarAppearanceProportions);
            NoteAbsent(_avatarCompositionMaterials);
            NoteAbsent(_avatarWearableWeights);
            NoteAbsent(_avatarCloudState);
            NoteAbsent(_avatarCloudFirstSeen);
            NoteAbsent(_avatarTitles);
            NoteAbsent(_avatarSkeletonPoses);
            NoteAbsent(_avatarPublishedPoses);
            NoteAbsent(_avatarPoseBuffers);
            NoteAbsent(_avatarRawAppearance);
            NoteAbsent(_avatarRuthTimers);
            NoteAbsent(_avatarSeats);
            foreach (var avatarId in _avatarTexturesEverLoaded)
            {
                if (activeAvatars.Contains(avatarId) == false)
                {
                    _avatarAbsentSince.TryAdd(avatarId, now);
                }
            }

            stale.Clear();
            foreach (var pair in _avatarAbsentSince)
            {
                if (now - pair.Value >= retentionTicks)
                {
                    stale.Add(pair.Key);
                }
            }

            for (var index = 0; index < stale.Count; index++)
            {
                var avatarId = stale[index];
                _avatarAbsentSince.Remove(avatarId);
                _avatarAppearanceGeometry.Remove(avatarId);
                _avatarAppearanceOptions.Remove(avatarId);
                _avatarAppearanceParameters.Remove(avatarId);
                _avatarAppearanceMaterials.Remove(avatarId);
                _avatarAppearanceProportions.Remove(avatarId);
                _avatarCompositionMaterials.Remove(avatarId);
                _avatarWearableWeights.Remove(avatarId);
                _avatarCloudState.Remove(avatarId);
                _avatarCloudFirstSeen.Remove(avatarId);
                _avatarTexturesEverLoaded.Remove(avatarId);
                ForgetAvatarLoadState(avatarId);
                _avatarTitles.Remove(avatarId);
                _avatarSkeletonPoses.Remove(avatarId);
                _avatarPublishedPoses.Remove(avatarId);
                _avatarPoseBuffers.Remove(avatarId);
                _avatarRawAppearance.Remove(avatarId);
                _avatarRuthTimers.Remove(avatarId);
                _avatarSeats.Remove(avatarId);
            }

            void NoteAbsent<T>(Dictionary<Guid, T> dictionary)
            {
                foreach (var pair in dictionary)
                {
                    if (activeAvatars.Contains(pair.Key) == false)
                    {
                        _avatarAbsentSince.TryAdd(pair.Key, now);
                    }
                }
            }
        }

        /// <summary>
        /// Removes entries whose avatar is no longer in the scene using a reused scratch list,
        /// avoiding a Keys.ToArray() allocation per per-avatar dictionary on every animation tick.
        /// </summary>
        private void PruneInactiveFrom<T>(Dictionary<Guid, T> dictionary, HashSet<Guid> activeAvatars)
        {
            if (dictionary.Count == 0)
            {
                return;
            }

            var stale = _animationPruneScratch;
            stale.Clear();
            foreach (var pair in dictionary)
            {
                if (activeAvatars.Contains(pair.Key) == false)
                {
                    stale.Add(pair.Key);
                }
            }

            for (var index = 0; index < stale.Count; index++)
            {
                dictionary.Remove(stale[index]);
            }
        }

        /// <summary>
        /// Managed bytes held by the scene's decoded mesh assets (shared per asset, counted once).
        /// Meshes are the other large-array holder besides textures in a mesh-heavy region, so /memory
        /// reports them separately.
        /// </summary>
        public object CaptureMeshAssetMemoryDiagnostics()
        {
            var snapshot = RenderScene.Capture();
            var meshes = new HashSet<WorldObjectMesh>(ReferenceEqualityComparer.Instance);
            var sculpts = new HashSet<WorldSculptMap>(ReferenceEqualityComparer.Instance);
            var uniqueMaterials = new HashSet<WorldSurfaceMaterial>(ReferenceEqualityComparer.Instance);
            long meshBytes = 0;
            long sculptBytes = 0;
            long materialCount = 0;
            long objectBytes = 0;
            var meshObjects = 0;
            foreach (var worldObject in snapshot.Objects)
            {
                var faceMaterials = worldObject.FaceMaterials;
                materialCount += faceMaterials.Count;
                // Rough small-object estimate: the record itself plus its face-material reference array.
                // Materials are interned, so each distinct record is counted once below; geometry arrays
                // are shared per asset and counted once too.
                objectBytes += 512 + (faceMaterials.Count * 8);
                for (var face = 0; face < faceMaterials.Count; face++)
                {
                    uniqueMaterials.Add(faceMaterials[face]);
                }
                if (worldObject.HoverText is { } hoverText)
                {
                    objectBytes += hoverText.Length * 2;
                }

                if (worldObject.Geometry is { } geometry)
                {
                    meshObjects++;
                    if (meshes.Add(geometry))
                    {
                        meshBytes += geometry.EstimateMemoryBytes();
                    }

                    if (geometry.SculptMap is { } sculptMap && sculpts.Add(sculptMap))
                    {
                        sculptBytes += sculptMap.Rgba.LongLength;
                    }
                }
            }

            return new
            {
                objectCount = snapshot.Objects.Count,
                materialCount,
                uniqueMaterials = uniqueMaterials.Count,
                // ~400 bytes per distinct material record (ids, colours, transforms, strings).
                estimatedMaterialBytes = uniqueMaterials.Count * 400L,
                estimatedObjectBytes = objectBytes,
                meshObjects,
                uniqueMeshes = meshes.Count,
                meshBytes,
                uniqueSculptMaps = sculpts.Count,
                sculptBytes,
            };
        }

        /// <summary>
        /// Managed memory retained by the per-avatar appearance/geometry dictionaries. Call on the UI
        /// thread; /memory pairs this with the renderer and texture caches.
        /// </summary>
        public object CaptureAvatarMemoryDiagnostics()
        {
            lock (_avatarStateLock)
            {
                return CaptureAvatarMemoryDiagnosticsCore();
            }
        }

        private object CaptureAvatarMemoryDiagnosticsCore()
        {
            long geometryBytes = 0;
            long geometryVertices = 0;
            foreach (var geometry in _avatarAppearanceGeometry.Values)
            {
                geometryVertices += geometry.VertexCount;
                geometryBytes += geometry.Positions.LongLength * (sizeof(float) * 3) * 2
                    + geometry.TextureCoordinates.LongLength * (sizeof(float) * 2)
                    + geometry.Indices.LongLength * sizeof(uint)
                    + geometry.MaterialSlots.LongLength * sizeof(int)
                    + (geometry.SkinJoints?.LongLength ?? 0) * (sizeof(float) * 4)
                    + (geometry.SkinWeights?.LongLength ?? 0) * (sizeof(float) * 4);
            }

            return new
            {
                appearanceGeometryEntries = _avatarAppearanceGeometry.Count,
                geometryVertices,
                geometryBytes,
                appearanceOptions = _avatarAppearanceOptions.Count,
                appearanceParameters = _avatarAppearanceParameters.Count,
                appearanceMaterials = _avatarAppearanceMaterials.Count,
                appearanceProportions = _avatarAppearanceProportions.Count,
                compositionMaterials = _avatarCompositionMaterials.Count,
                wearableWeights = _avatarWearableWeights.Count,
                titles = _avatarTitles.Count,
                // A1/A2/A4/A6 health: retained raw appearances, avatars counting down to prune, appearance
                // restores, ruth-timer and early-appearance re-requests, first-pose gate bypasses, seated
                // peers followed, and the event pumps' fault/resubscribe/overflow counters.
                rawAppearances = _avatarRawAppearance.Count,
                absentAvatars = _avatarAbsentSince.Count,
                appearanceRestores = Interlocked.Read(ref _avatarAppearanceRestores),
                ruthRequests = Interlocked.Read(ref _avatarRuthRequests),
                ruthTimers = _avatarRuthTimers.Count,
                earlyAppearanceRequests = Interlocked.Read(ref _avatarEarlyAppearanceRequests),
                firstPoseBypasses = Interlocked.Read(ref _avatarFirstPoseBypasses),
                seatedAvatars = _avatarSeats.Count,
                subscriptionFaults = _session.SubscriptionFaults,
                subscriptionResubscriptions = _session.SubscriptionResubscriptions,
                subscriptionOverflowedEvents = _session.SubscriptionOverflowedEvents,
                resyncedObjects = _session.ResyncedObjects,
                resyncedAvatars = _session.ResyncedAvatars,
                resyncedAppearanceRequests = _session.ResyncedAppearanceRequests,
            };
        }

        private void ForgetAvatarAnimationState(Guid avatarId)
        {
            lock (_avatarStateLock)
            {
                ForgetAvatarAnimationStateCore(avatarId);
            }
        }

        private void ForgetAvatarAnimationStateCore(Guid avatarId)
        {
            _avatarAnimationSignals.Remove(avatarId);
            _avatarAnimationRemapFemale.Remove(avatarId);
            _avatarWalkAdjust.Remove(avatarId);
            _avatarAnimationPlaybacks.Remove(avatarId);
            _avatarAnimationRequestSequences.Remove(avatarId);
            _avatarAnimationPending.Remove(avatarId);
            _avatarAnimationNextAttempt.Remove(avatarId);
            _avatarAnimationInFlight.Remove(avatarId);
            _avatarLocomotion.Remove(avatarId);
            _avatarMotionSamples.Remove(avatarId);
            _avatarPointAt.Remove(avatarId);
            _avatarPointAtBlends.Remove(avatarId);
            _avatarPointAtSolved.Remove(avatarId);
            _avatarPointAtFailure.Remove(avatarId);
            _avatarLookAt.Remove(avatarId);
            _avatarHeadMotions.Remove(avatarId);
            _avatarEyeMotions.Remove(avatarId);
            _avatarLookAtFadeOuts.Remove(avatarId);
            _avatarCloudState.Remove(avatarId);
            _avatarTexturesEverLoaded.Remove(avatarId);
            _avatarCloudFirstSeen.Remove(avatarId);
            ForgetAvatarLoadState(avatarId);
            _avatarHandPoses.Remove(avatarId);
            _avatarHandPoseBlends.Remove(avatarId);
            _avatarSkeletonPoses.Remove(avatarId);
            _avatarBlinks.Remove(avatarId);
            _avatarLipSync.Remove(avatarId);
            _avatarExpressions.Remove(avatarId);
            foreach (var key in _avatarConstraintStates.Keys.ToArray())
            {
                if (key.AvatarId == avatarId)
                {
                    _avatarConstraintStates.Remove(key);
                }
            }
        }

        /// <summary>
        /// Drops constraint solver state whose animation left the playback or was reloaded with a
        /// different asset: the chain lengths and position history belong to one animation instance.
        /// </summary>
        private void PruneAvatarConstraintStates(
            Guid avatarId,
            IReadOnlyList<AvatarAnimationEntry> current,
            AvatarAnimationPlayback? previous)
        {
            lock (_avatarStateLock)
            {
                PruneAvatarConstraintStatesCore(avatarId, current, previous);
            }
        }

        private void PruneAvatarConstraintStatesCore(
            Guid avatarId,
            IReadOnlyList<AvatarAnimationEntry> current,
            AvatarAnimationPlayback? previous)
        {
            if (_avatarConstraintStates.Count == 0)
            {
                return;
            }

            var activeIds = current.Select(entry => entry.Id).ToHashSet();
            foreach (var key in _avatarConstraintStates.Keys.ToArray())
            {
                if (key.AvatarId != avatarId)
                {
                    continue;
                }

                var stillActive = activeIds.Contains(key.AnimationId);
                if (stillActive == true && previous is not null)
                {
                    var previousEntry = previous.Animations.FirstOrDefault(entry => entry.Id == key.AnimationId);
                    var currentEntry = current.FirstOrDefault(entry => entry.Id == key.AnimationId);
                    if (previousEntry is not null
                        && currentEntry is not null
                        && ReferenceEquals(previousEntry.Animation, currentEntry.Animation) == false)
                    {
                        stillActive = false;
                    }
                }

                if (stillActive == false)
                {
                    _avatarConstraintStates.Remove(key);
                }
            }
        }

        private bool IsAvatarFemaleForMotions(Guid avatarId)
        {
            var parameters = _avatarAppearanceParameters.TryGetValue(avatarId, out var known) == true ? known : [];
            return SecondLifeMotionRemap.IsFemale(SecondLifeAvatarGeometryBuilder.Definition, parameters, GetAvatarWearableWeights(avatarId));
        }

        /// <summary>
        /// Re-requests an avatar's animations when its shape's sex no longer matches the one its walk/run/sit ids were
        /// remapped for (appearance arrived after the first animation update, or the shape changed).
        /// </summary>
        private void RefreshAvatarMotionRemap(Guid avatarId)
        {
            lock (_avatarStateLock)
            {
                if (_avatarAnimationRemapFemale.TryGetValue(avatarId, out var female) == false
                    || female == IsAvatarFemaleForMotions(avatarId))
                {
                    return;
                }

                RequestAvatarAnimationsCore(avatarId, _avatarAnimationSignals.GetValueOrDefault(avatarId) ?? []);
            }
        }

        private void RequestAvatarAnimations(Guid avatarId, IReadOnlyList<AvatarAnimationSignal> signals)
        {
            lock (_avatarStateLock)
            {
                RequestAvatarAnimationsCore(avatarId, signals);
            }
        }

        private void RequestAvatarAnimationsCore(Guid avatarId, IReadOnlyList<AvatarAnimationSignal> signals)
        {
            if (_disposed == true || avatarId == Guid.Empty || _session.Client is not { } client)
            {
                return;
            }

            if (_avatarAnimationInFlight.Contains(avatarId) == true)
            {
                _avatarAnimationPending[avatarId] = signals;
                return;
            }

            var baseAnimationId = _avatarLocomotion.GetValueOrDefault(avatarId) switch
            {
                AvatarLocomotion.Walk => AnimationsClient.WalkAnimationId,
                AvatarLocomotion.Run => AnimationsClient.RunAnimationId,
                _ => AnimationsClient.StandAnimationId,
            };
            // The simulator broadcasts built-in locomotion for self and peers. Adding our derived base
            // on top of it would blend two equal-priority locomotion motions (e.g. the old walk under a
            // female-walk variant, or a run under the server-side fly asset). Keep the base only for
            // overlay-only signal sets (a gesture or idle extra without any locomotion).
            // LLVOAvatar::remapMotionID: the new walk/run cycles, and female variants for female shapes.
            var female = IsAvatarFemaleForMotions(avatarId);
            _avatarAnimationRemapFemale[avatarId] = female;
            ObserveExpressionSignalsLocked(avatarId, signals);
            signals = WithoutOthersLocked(avatarId, signals);
            var animationIds = new List<Guid>();
            if (AnimationsClient.NeedsBaseAnimation(signals) == true)
            {
                animationIds.Add(SecondLifeMotionRemap.Remap(baseAnimationId, female));
            }
            foreach (var signal in signals)
            {
                if (SecondLifeExpression.ParameterOf(signal.Id) is not null)
                {
                    // Built into the viewer: there is no asset to ask for
                    continue;
                }

                var remapped = SecondLifeMotionRemap.Remap(signal.Id, female);
                if (remapped != Guid.Empty && animationIds.Contains(remapped) == false)
                {
                    animationIds.Add(remapped);
                }
            }

            AppendLocalSelfAnimationsLocked(avatarId, animationIds);
            var sequence = _avatarAnimationRequestSequences.TryGetValue(avatarId, out var previous) == true
                ? previous + 1
                : 1;
            _avatarAnimationRequestSequences[avatarId] = sequence;
            _avatarAnimationInFlight.Add(avatarId);
            _ = LoadAvatarAnimationsAsync(client, avatarId, animationIds, sequence, _sessionLifetime.Token);
        }

        private async Task LoadAvatarAnimationsAsync(
            SecondLifeClient client,
            Guid avatarId,
            IReadOnlyList<Guid> animationIds,
            int sequence,
            CancellationToken cancellationToken)
        {
            var animations = new List<(Guid Id, SecondLifeAnimation Animation)>();
            try
            {
                foreach (var animationId in animationIds)
                {
                    var animation = await _worldAnimations.GetAsync(client, animationId, cancellationToken).ConfigureAwait(false);
                    if (animation is not null)
                    {
                        animations.Add((animationId, animation));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                await Dispatcher.UIThread.InvokeAsync(() => RunAvatarStateOrDefer(() =>
                {
                    _avatarAnimationInFlight.Remove(avatarId);
                }));
                return;
            }

            // The animation worker holds _avatarStateLock for its whole tick; apply the result after it instead of
            // blocking the UI thread.
            await Dispatcher.UIThread.InvokeAsync(() => RunAvatarStateOrDefer(() =>
            {
                if (_avatarAnimationRequestSequences.TryGetValue(avatarId, out var current) == false || current != sequence)
                {
                    return;
                }

                _avatarAnimationInFlight.Remove(avatarId);
                if (_disposed == true)
                {
                    return;
                }

                var now = Stopwatch.GetTimestamp();
                var previous = _avatarAnimationPlaybacks.GetValueOrDefault(avatarId);
                var ordered = animations
                    .Select(entry =>
                    {
                        var previousEntry = previous?.Animations.FirstOrDefault(previousEntry => previousEntry.Id == entry.Id);
                        return new AvatarAnimationEntry(
                            entry.Id,
                            entry.Animation,
                            previousEntry?.StartedTimestamp ?? now,
                            previousEntry?.WalkClock
                                ?? (SecondLifeWalkAdjust.IsKeyframeWalkMotion(entry.Id) ? new SecondLifeWalkMotionClock() : null));
                    })
                    .OrderBy(entry => entry.Animation.BasePriority)
                    .ToArray();
                if (ordered.Length > 0)
                {
                    foreach (var entry in ordered)
                    {
                        if (entry.Animation.ExpressionParameter is { } face
                            && previous?.Animations.Any(previousEntry => previousEntry.Id == entry.Id) != true)
                        {
                            StartExpressionLocked(avatarId, face);
                        }
                    }

                    _avatarAnimationPlaybacks[avatarId] = new AvatarAnimationPlayback(ordered);
                    PruneAvatarConstraintStates(avatarId, ordered, previous);
                    _avatarAnimationNextAttempt.Remove(avatarId);
                    DiagnosticsHub.Record("avatar-animation", "Avatar animation ready.", new
                    {
                        avatarId,
                        animations = ordered.Select(entry => new
                        {
                            id = entry.Id,
                            entry.Animation.BasePriority,
                            entry.Animation.Duration,
                            entry.Animation.Loop,
                            joints = entry.Animation.Joints.Count,
                        }).ToArray(),
                    });
                }
                else
                {
                    _avatarAnimationNextAttempt[avatarId] = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 30;
                    DiagnosticsHub.Record("avatar-animation", "No animation asset was available for an avatar.", new
                    {
                        avatarId,
                        requested = animationIds.Count,
                    });
                }

                if (_avatarAnimationPending.Remove(avatarId, out var pending) == true)
                {
                    RequestAvatarAnimations(avatarId, pending);
                }
            }));
        }

        private void StartAvatarAnimationWorker()
        {
            if (_avatarTickThread is not null)
            {
                return;
            }

            // Leave at least two cores for the render thread, UI and GC; max three helper threads.
            var helperCount = Math.Clamp(Environment.ProcessorCount - 2, 1, 4) - 1;
            _avatarParallelDegree = helperCount + 1;
            if (helperCount > 0)
            {
                _avatarParallelHelpers = new Thread[helperCount];
                for (var index = 0; index < helperCount; index++)
                {
                    var helper = new Thread(AvatarParallelHelperLoop)
                    {
                        Name = "Avatar pose helper",
                        IsBackground = true,
                    };
                    _avatarParallelHelpers[index] = helper;
                    helper.Start();
                }
            }

            _avatarTickThread = new Thread(AvatarAnimationWorkerLoop)
            {
                Name = "Avatar animation",
                IsBackground = true,
            };
            _avatarTickThread.Start();
        }

        private void StopAvatarAnimationWorker()
        {
            _avatarTickShutdown = true;
            _avatarTickSignal.Set();
            var thread = _avatarTickThread;
            if (thread is not null && thread.IsAlive == true)
            {
                thread.Join();
            }

            _avatarTickThread = null;
            lock (_avatarParallelGate)
            {
                _avatarParallelStop = true;
                Monitor.PulseAll(_avatarParallelGate);
            }

            foreach (var helper in _avatarParallelHelpers)
            {
                if (helper.IsAlive == true)
                {
                    helper.Join();
                }
            }

            _avatarParallelHelpers = [];
        }

        /// <summary>
        /// UI-thread timer pump: gates pausing/visibility, applies the small UI-affine avatar
        /// updates (self transform, locomotion, cloud state), captures the avatar forest and hands
        /// the tick to the dedicated worker. Coalesces ticks while the worker is still busy so a
        /// slow crowd frame never builds a backlog.
        /// </summary>
        private void PumpAvatarAnimationTick()
        {
            if (_disposed == true || (IsConnected == false && _renderFixtureActive == false))
            {
                return;
            }

            TryDrainDeferredAnimationStates();

            if (PauseAvatarAnimation == true)
            {
                return;
            }

            // Nothing renders the 3D view while another centre tab is selected, so posing every tick
            // would allocate and skin for frames nobody displays. The next visible tick re-poses from
            // the live animation clock (poses are a pure function of time). The HUD-only view draws
            // no avatars either.
            if (IsWorldViewVisible == false || IsWorldResting == true || _settings.WorldHudOnly == true)
            {
                return;
            }

            // The viewport presents at 4 FPS while the window is inactive. Cap posing at 5 Hz so the
            // background window keeps a live pose for those frames without 30 Hz of wasted work.
            if (IsViewerWindowActive == false)
            {
                var pausedNow = Stopwatch.GetTimestamp();
                if (_lastInactivePoseTimestamp != 0
                    && Stopwatch.GetElapsedTime(_lastInactivePoseTimestamp, pausedNow).TotalMilliseconds < 200)
                {
                    return;
                }

                _lastInactivePoseTimestamp = pausedNow;
            }

            var started = Stopwatch.GetTimestamp();
            var allocatedStart = GC.GetAllocatedBytesForCurrentThread();
            try
            {
                if (Volatile.Read(ref _avatarTickBusy) != 0)
                {
                    Interlocked.Increment(ref _animationDroppedTicks);
                    return;
                }

                lock (_avatarStateLock)
                {
                    if (_session.Client is { } selfClient && selfClient.Avatar.Location is { } selfLocation
                        && TryGetRenderOffset(selfLocation.RegionHandle, selfLocation.RegionHandle, out var selfFrameOffset))
                    {
                        SyncSelfAvatarRenderTransform(selfClient, selfLocation, frameOffset: selfFrameOffset);
                        TrackSelfLocomotion(selfClient);
                    }
                }

                EnsureCloudParticleTexture();
                var objects = _animationObjectBuffer;
                // Walking the scene's parent index avoids copying every region prim at 30 Hz; only
                // avatar roots and their worn linksets need posing. Lite mode looks for changed attachments
                // at every third tick only.
                if (_settings.WorldLiteMode == false
                    || ++_avatarForestTick % LiteAvatarForestTicks == 0
                    || RenderScene.TryRefreshForestAvatars(objects, _animationAvatarIndices, _avatarForestGeneration) == false)
                {
                    CaptureAnimationForest();
                }

                ListAnimationAvatars();

                var generation = _avatarForestGeneration;
                var now = Stopwatch.GetTimestamp();
                lock (_avatarStateLock)
                {
                    // Texture downloads finish outside the appearance event, so the cloud state is
                    // re-evaluated periodically instead of waiting for another ObjectUpdate.
                    RefreshCloudAppearanceStates(_animationAvatars, now);
                    if (_session.Client is { } seatClient)
                    {
                        FollowSeatedAvatarsCore(seatClient);
                    }

                    UpdateRenderLoadTimeline(RenderScene.ObjectCount);
                    _avatarTickRequestEpoch = _avatarSessionEpoch;
                    _avatarTickRequestGeneration = generation;
                    _avatarTickRequestSelfId = _selfId;
                    _avatarTickRequestCameraPose = RenderCamera.CapturePose();
                    _avatarTickRequestPixelsPerRadian = RenderCamera.PixelsPerRadian;
                    _avatarTickRequestMouselook = RenderCamera.Mouselook;
                }

                Volatile.Write(ref _avatarTickBusy, 1);
                _avatarTickSignal.Set();
            }
            finally
            {
                Interlocked.Exchange(ref _animationPumpAllocatedBytes, GC.GetAllocatedBytesForCurrentThread() - allocatedStart);
                Interlocked.Exchange(ref _animationPumpMilliseconds, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }

        /// <summary>
        /// One avatar animation tick on the calling thread; the caller holds <see cref="_avatarStateLock"/>, so the
        /// worker cannot be inside a tick or reading the capture buffer meanwhile.
        /// </summary>
        private void RunAvatarAnimationTickInlineLocked()
        {
            if (_disposed == true || PauseAvatarAnimation == true || IsWorldViewVisible == false || _settings.WorldHudOnly == true)
            {
                return;
            }

            var objects = _animationObjectBuffer;
            _avatarTickRequestEpoch = _avatarSessionEpoch;
            CaptureAnimationForest();
            ListAnimationAvatars();
            _avatarTickRequestGeneration = _avatarForestGeneration;
            _avatarTickRequestSelfId = _selfId;
            _avatarTickRequestCameraPose = RenderCamera.CapturePose();
            _avatarTickRequestPixelsPerRadian = RenderCamera.PixelsPerRadian;
            _avatarTickRequestMouselook = RenderCamera.Mouselook;
            try
            {
                AdvanceAvatarAnimations();
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("avatar-animation", "Inline avatar animation tick failed.", new
                {
                    type = exception.GetType().Name,
                    message = exception.Message,
                });
            }
        }

        private void CaptureAnimationForest()
        {
            _avatarForestGeneration = RenderScene.CaptureAvatarForest(_animationObjectBuffer, _animationAvatarIndices, out var changed);
            if (changed || ReuseAvatarForest == false)
            {
                _avatarForestCapture++;
            }
        }

        private void ListAnimationAvatars()
        {
            _animationAvatars.Clear();
            foreach (var index in _animationAvatarIndices)
            {
                _animationAvatars.Add(_animationObjectBuffer[index]);
            }
        }

        /// <summary>Diagnostics A/B: the animation tick keeps what it knows of an unchanged list of worn objects.</summary>
        public bool ReuseAvatarForest { get; set; } = true;

        private const int LiteAvatarForestTicks = 3;
        private int _avatarForestTick;
        private long _avatarForestGeneration = -1;

        private void AvatarAnimationWorkerLoop()
        {
            while (true)
            {
                _avatarTickSignal.WaitOne();
                if (_avatarTickShutdown == true)
                {
                    return;
                }

                FrameThreadPolicy.ApplyToFrameFeedThread();

                try
                {
                    lock (_avatarStateLock)
                    {
                        if (_avatarTickShutdown == true
                            || _disposed == true
                            || _avatarTickRequestEpoch != _avatarSessionEpoch
                            || RenderScene.IsCurrentGeneration(_avatarTickRequestGeneration) == false)
                        {
                            continue;
                        }

                        var started = Stopwatch.GetTimestamp();
                        var allocatedStart = GC.GetAllocatedBytesForCurrentThread();
                        try
                        {
                            AdvanceAvatarAnimations();
                        }
                        catch (Exception exception)
                        {
                            DiagnosticsHub.Record("avatar-animation", "Avatar animation tick failed.", new
                            {
                                type = exception.GetType().Name,
                                message = exception.Message,
                            });
                        }
                        finally
                        {
                            Interlocked.Exchange(ref _lastAnimationTickAllocatedBytes, GC.GetAllocatedBytesForCurrentThread() - allocatedStart);
                            Interlocked.Exchange(ref _lastAnimationTickMilliseconds, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                            Interlocked.Add(ref _animationTickTotalTicks, Stopwatch.GetTimestamp() - started);
                            Interlocked.Increment(ref _animationTickCount);
                        }
                    }
                }
                finally
                {
                    Volatile.Write(ref _avatarTickBusy, 0);
                }
            }
        }

        private void AdvanceAvatarAnimations()
        {
            var tickAllocatedStart = GC.GetAllocatedBytesForCurrentThread();
            long avatarSamplesAllocated = 0;
            long avatarPoseAllocated = 0;
            long avatarAttachmentAllocated = 0;
            long avatarPhysicsAllocated = 0;
            var stageStarted = Stopwatch.GetTimestamp();
            var objects = _animationObjectBuffer;
            var generation = _avatarTickRequestGeneration;
            // Even with no avatars the rest of the tick publishes empty attachment frames, clearing a
            // departing avatar's last pose instead of leaving ghosted attachments in the scene.

            var now = Stopwatch.GetTimestamp();
            var skeleton = SecondLifeAvatarGeometryBuilder.Skeleton;
            EnsureIdleMotionBones(skeleton);
            var selfId = _avatarTickRequestSelfId;
            var cameraPose = _avatarTickRequestCameraPose;
            var cameraPosition = cameraPose.Eye;
            var cameraForward = cameraPose.Focus - cameraPose.Eye;
            var cameraForwardLength = cameraForward.Length();
            var hasCameraForward = cameraForwardLength > 0.001f;
            if (hasCameraForward == true)
            {
                cameraForward /= cameraForwardLength;
            }
            var animationTick = ++_avatarAnimationTickCounter;
            _avatarPointAtSolved.Clear();
            var avatars = _animationAvatars;
            var objectsByLocalId = _animationObjectsByLocalId;
            // Group worn objects by owner once per tick. The collectors used to scan every scene
            // object for each avatar, which is O(avatars x objects) at 30 Hz in crowded regions.
            var wornObjectsByAvatar = _animationWornObjectsByAvatar;
            if (_groupedForestCapture == _avatarForestCapture && ReuseAvatarForest)
            {
                // The list the groups were made from, with fresh avatars in it
                foreach (var avatar in avatars)
                {
                    objectsByLocalId[avatar.LocalId] = avatar;
                }
            }
            else
            {
                _groupedForestCapture = -1;
                objectsByLocalId.Clear();
                foreach (var worldObject in objects)
                {
                    objectsByLocalId[worldObject.LocalId] = worldObject;
                }

                if (wornObjectsByAvatar.Count > 512)
                {
                    // Drop empty avatar entries accumulated over a long session before reusing the lists.
                    wornObjectsByAvatar.Clear();
                }

                foreach (var wornList in wornObjectsByAvatar.Values)
                {
                    wornList.Clear();
                }

                foreach (var worldObject in objects)
                {
                    if (worldObject.ParentLocalId == 0)
                    {
                        continue;
                    }

                    if (WorldAttachmentHierarchy.TryFindAvatarAncestor(worldObject, objectsByLocalId, out var owner) == false)
                    {
                        continue;
                    }

                    if (wornObjectsByAvatar.TryGetValue(owner.Id, out var wornList) == false)
                    {
                        wornList = [];
                        wornObjectsByAvatar[owner.Id] = wornList;
                    }

                    wornList.Add(worldObject);
                }

                _groupedForestCapture = _avatarForestCapture;
            }

            _attachmentFrames.Clear();
            var avatarRoots = new Dictionary<Guid, WorldAvatarRoot>(Math.Clamp(objects.Count / 8, 8, 64));
            var geometryRequests = new List<AvatarGeometryRequest>();
            var remoteGeometryRequests = new List<AvatarGeometryRequest>();
            var lodVisibleCount = 0;
            var lodRequests = 0;
            Interlocked.Exchange(ref _animationPrepMilliseconds, (long)Stopwatch.GetElapsedTime(stageStarted).TotalMilliseconds);
            Interlocked.Add(ref _animationPrepTicksTotal, Stopwatch.GetTimestamp() - stageStarted);
            var prepAllocatedEnd = GC.GetAllocatedBytesForCurrentThread();
            Interlocked.Exchange(ref _animationPrepAllocatedBytes, prepAllocatedEnd - tickAllocatedStart);
            stageStarted = Stopwatch.GetTimestamp();

            // Only the nearest peers render as full avatars; skip rebuilding poses for the proxy stand-ins.
            var fullRemoteAvatars = _animationFullRemoteAvatars;
            fullRemoteAvatars.Clear();
            _animationRemoteAvatars.Clear();
            foreach (var worldObject in avatars)
            {
                if (worldObject.Id == selfId)
                {
                    continue;
                }

                var deltaX = worldObject.Position.X - cameraPosition.X;
                var deltaY = worldObject.Position.Y - cameraPosition.Y;
                _animationRemoteAvatars.Add((worldObject.Id, (deltaX * deltaX) + (deltaY * deltaY)));
            }

            // Card avatars (V5) are posed too: their impostor bakes draw the animated skeleton.
            var hasRemoteAvatarLimit = _animationRemoteAvatars.Count > WorldAvatarOverlayBuilder.DefaultMaximumBuiltRemoteAvatars;
            if (hasRemoteAvatarLimit == true)
            {
                _animationRemoteAvatars.Sort((left, right) => left.DistanceSquared.CompareTo(right.DistanceSquared));
                for (var index = 0; index < WorldAvatarOverlayBuilder.DefaultMaximumBuiltRemoteAvatars; index++)
                {
                    fullRemoteAvatars.Add(_animationRemoteAvatars[index].AvatarId);
                }
            }

            _animationSampleBufferUsed = 0;
            // Lite mode: avatars the renderer shows as impostor cards (null outside lite mode).
            var cardAvatars = RenderScene.CardAvatars;
            var liteNoMorphs = _settings.WorldLiteMode == true && _liteAvatarMorphs == false;
            var jellyAvatars = JellyAvatarColors;
            var jellySkipped = 0;
            var cardSkipped = 0;

            // Parallel prepass: sampling/blending and the base skeleton pose are pure functions of
            // per-avatar inputs (playback, appearance parameters, physics/wearable weights, joint
            // overrides), so eligible avatars run on a small bounded worker set. All shared
            // dictionaries stay owned by this serial tick phase; each work item writes only its own
            // pose buffer and per-avatar blended sample buffer, and the serial loop below keeps
            // constraints, point-at/look-at, morph geometry, physics, attachments and publishing.
            _animationParallelLookup.Clear();
            var parallelCount = 0;
            if (_avatarParallelPosingEnabled == true && _avatarParallelDegree > 1 && objects.Count > 1)
            {
                foreach (var candidate in avatars)
                {
                    if (_poseHolds.ContainsKey(candidate.Id))
                    {
                        continue;
                    }

                    var candidateIsSelf = candidate.Id == selfId;
                    if (candidateIsSelf == false
                        && jellyAvatars.ContainsKey(candidate.Id)
                        && _avatarAttachmentFrames.ContainsKey(candidate.Id))
                    {
                        continue;
                    }

                    var candidateDistanceSquared = candidateIsSelf ? 0f : Vector3.DistanceSquared(candidate.Position, cameraPosition);
                    // A2: an avatar that never published a pose is posed regardless of the proxy, stride and
                    // view-cone gates, so its rigged attachments never fall back to an unposed palette.
                    if (candidateIsSelf == false && _avatarPublishedPoses.ContainsKey(candidate.Id) == true)
                    {
                        if (hasRemoteAvatarLimit == true && fullRemoteAvatars.Contains(candidate.Id) == false)
                        {
                            continue;
                        }

                        var candidateStride = candidateDistanceSquared > 48f * 48f
                            ? 8
                            : candidateDistanceSquared > 24f * 24f
                                ? 4
                                : candidateDistanceSquared > 8f * 8f
                                    ? 2
                                    : 1;
                        if (cardAvatars is not null && cardAvatars.Contains(candidate.Id))
                        {
                            // Same gate as the serial loop below.
                            candidateStride = Math.Max(candidateStride, LiteCardAnimationStride);
                        }

                        if (candidateStride > 1 && (animationTick + (candidate.Id.GetHashCode() & 0x7FFFFFFF)) % candidateStride != 0)
                        {
                            continue;
                        }

                        if (hasCameraForward == true && candidateDistanceSquared > 12f * 12f)
                        {
                            var toCandidate = candidate.Position - cameraPosition;
                            if (Vector3.Dot(toCandidate, cameraForward) < 0.5f * MathF.Sqrt(toCandidate.LengthSquared() + 0.0001f))
                            {
                                continue;
                            }
                        }
                    }

                    // Locomotion timeout is a state mutation handled by the serial loop; leave those
                    // avatars to the fallback path for this tick.
                    if (_avatarLocomotion.ContainsKey(candidate.Id) == true
                        && (_avatarMotionSamples.TryGetValue(candidate.Id, out var candidateMotionSample) == false
                            || Stopwatch.GetElapsedTime(candidateMotionSample.Timestamp, now).TotalSeconds >= 0.7))
                    {
                        continue;
                    }

                    IReadOnlyList<WorldSceneObject> candidateWorn = wornObjectsByAvatar.TryGetValue(candidate.Id, out var candidateWornList)
                        ? candidateWornList
                        : Array.Empty<WorldSceneObject>();
                    SecondLifeJointOverrides candidateJointOverrides;
                    try
                    {
                        candidateJointOverrides = GetAvatarJointOverrides(candidate.Id, candidateWorn, objectsByLocalId);
                    }
                    catch (Exception)
                    {
                        // Let the serial loop report the failure with its existing diagnostics.
                        continue;
                    }

                    _avatarAnimationPlaybacks.TryGetValue(candidate.Id, out var candidatePlayback);
                    var candidateParameters = _avatarAppearanceParameters.TryGetValue(candidate.Id, out var candidateAppearanceParameters) == true
                        ? candidateAppearanceParameters
                        : Array.Empty<byte>();
                    var candidatePhysicsWeights = _avatarPhysics.TryGetValue(candidate.Id, out var candidatePhysics) == true
                        && candidatePhysics.HasDrivenWeights
                        ? candidatePhysics.DrivenWeights
                        : null;
                    var candidateWearableWeights = GetAvatarWearableWeights(candidate.Id);
                    var candidatePoseBuffers = GetAvatarPoseBuffers(candidate.Id);

                    if (parallelCount == _animationParallelWork.Length)
                    {
                        Array.Resize(ref _animationParallelWork, Math.Max(8, _animationParallelWork.Length * 2));
                    }

                    _animationParallelWork[parallelCount] = new AvatarParallelWork
                    {
                        AvatarId = candidate.Id,
                        Avatar = candidate,
                        Parameters = candidateParameters,
                        PhysicsWeights = candidatePhysicsWeights,
                        WearableWeights = candidateWearableWeights,
                        JointOverrides = candidateJointOverrides,
                        PoseBuffers = candidatePoseBuffers,
                        Playback = candidatePlayback,
                        WalkSpeed = GetAvatarWalkSpeed(candidate.Id),
                        IdleMotions = GetIdleMotionFlags(candidate.Id, candidate.Id == selfId),
                        IdleSeconds = IdleMotionSeconds(candidate.Id, now),
                        FlyRoll = GetFlyRoll(candidate.Id),
                        TargetingRotation = GetTargetingRotation(candidate.Id),
                        Stand = GetStandState(candidate.Id),
                        Fall = PrepareFallState(candidate, candidatePlayback, candidate.Id == selfId),
                        Blended = null,
                        ActiveHandPose = DefaultHandPose,
                        HandPosePriority = int.MinValue,
                        Completed = false,
                    };
                    _animationParallelLookup[candidate.Id] = parallelCount;
                    parallelCount++;
                }

                if (parallelCount >= MinimumParallelPoses)
                {
                    // Warm the lazily built joint-priority/sample-index caches on the animation assets
                    // before tasks read them concurrently; the caches are read-only afterwards.
                    for (var index = 0; index < parallelCount; index++)
                    {
                        if (_animationParallelWork[index].Playback is not { } warmupPlayback)
                        {
                            continue;
                        }

                        foreach (var entry in warmupPlayback.Animations)
                        {
                            entry.Animation.GetMaxPriority(skeleton);
                        }
                    }

                    RunAvatarParallelItems(parallelCount, skeleton, now);
                }
                else
                {
                    _animationParallelLookup.Clear();
                }
            }

            foreach (var avatar in avatars)
            {
                // Roots are cheap and drive every frame's placement, so every avatar publishes one each tick.
                avatarRoots[avatar.Id] = WorldAvatarRoot.FromObject(avatar, objectsByLocalId);

                // Attachments follow their joints even before the appearance arrives; the viewer poses them on the default
                // skeleton. Only the body geometry waits for the appearance.
                var hasAppearance = _avatarAppearanceOptions.TryGetValue(avatar.Id, out var options) == true
                    & _avatarAppearanceParameters.TryGetValue(avatar.Id, out var appearanceParameters) == true;
                var parameters = appearanceParameters ?? Array.Empty<byte>();

                // Building skeleton poses and skin palettes for every attachment of every avatar is the tick's dominant
                // cost in a crowd. Like the viewer's distance-based animation update rate, distant peers pose on a
                // staggered fraction of ticks; the self avatar and anyone nearby pose every tick. Skipped avatars keep
                // their last palette and attachment frame, while their root still moves every rendered frame.
                var isSelfForStride = avatar.Id == selfId;
                if (isSelfForStride == false
                    && jellyAvatars.ContainsKey(avatar.Id)
                    && _avatarAttachmentFrames.ContainsKey(avatar.Id))
                {
                    // LLVOAvatar::processAnimationStateChanges clears every playing animation for a
                    // non-normal overall appearance (llvoavatar.cpp:6233-6241). A jelly doll is a
                    // static silhouette, so keep the last published pose and skip the 30 Hz skeleton,
                    // physics and attachment work; the hidden attachments need no fresh frame.
                    jellySkipped++;
                    continue;
                }

                var distanceSquared = isSelfForStride ? 0f : Vector3.DistanceSquared(avatar.Position, cameraPosition);
                var avatarPixelArea = UpdateAvatarLodBucket(
                    avatar,
                    isSelfForStride,
                    hasAppearance ? options : null,
                    cameraPosition,
                    hasCameraForward ? cameraForward : null,
                    ref lodVisibleCount);
                // A2: the overlay chooses its full avatars with its own ranking (visible, in range), which can
                // differ from this tick's; an avatar with no published pose is posed now whatever the gates say,
                // so the overlay never draws its rigged attachments through an unposed palette.
                var neverPosed = isSelfForStride == false && _avatarPublishedPoses.ContainsKey(avatar.Id) == false;
                if (neverPosed == true)
                {
                    Interlocked.Increment(ref _avatarFirstPoseBypasses);
                }

                if (isSelfForStride == false && neverPosed == false)
                {
                    if (hasRemoteAvatarLimit == true && fullRemoteAvatars.Contains(avatar.Id) == false)
                    {
                        // Proxy stand-ins reuse the last published frame; they do not need a live pose.
                        MergeAvatarAttachmentFrame(avatar, wornObjectsByAvatar, objectsByLocalId);
                        continue;
                    }

                    var stride = distanceSquared > 48f * 48f
                        ? 8
                        : distanceSquared > 24f * 24f
                            ? 4
                            : distanceSquared > 8f * 8f
                                ? 2
                                : 1;
                    var carded = cardAvatars is not null && cardAvatars.Contains(avatar.Id);
                    if (carded == true)
                    {
                        // A card is a picture re-baked every 0.2-1.5 s; a fresh pose on every tick is never seen.
                        stride = Math.Max(stride, LiteCardAnimationStride);
                    }

                    if (stride > 1 && (animationTick + (avatar.Id.GetHashCode() & 0x7FFFFFFF)) % stride != 0)
                    {
                        if (carded == true)
                        {
                            cardSkipped++;
                        }

                        MergeAvatarAttachmentFrame(avatar, wornObjectsByAvatar, objectsByLocalId);
                        continue;
                    }

                    // Peers well outside the view frustum do not need new poses either. The roots still move
                    // every rendered frame, and their last pose is reused until they re-enter the view cone.
                    if (hasCameraForward == true && distanceSquared > 12f * 12f)
                    {
                        var toAvatar = avatar.Position - cameraPosition;
                        if (Vector3.Dot(toAvatar, cameraForward) < 0.5f * MathF.Sqrt(toAvatar.LengthSquared() + 0.0001f))
                        {
                            MergeAvatarAttachmentFrame(avatar, wornObjectsByAvatar, objectsByLocalId);
                            continue;
                        }
                    }
                }

                IReadOnlyList<WorldSceneObject> avatarWorn = wornObjectsByAvatar.TryGetValue(avatar.Id, out var avatarWornList)
                    ? avatarWornList
                    : Array.Empty<WorldSceneObject>();
                // A loaded mesh body hides the classic body mesh that carries the blink/hand-pose
                // morphs; rebuilding it then invalidates the peer's whole overlay fragment (a 97k
                // vertex outfit) for a morph that is not even drawn.
                var showsClassicBody = _avatarAppearanceGeometry.ContainsKey(avatar.Id)
                    && AvatarShowsClassicBodyCached(avatar.Id, avatarWorn);
                var updatesMorphGeometry = showsClassicBody
                    && liteNoMorphs == false
                    && (isSelfForStride || distanceSquared <= MorphGeometryUpdateDistanceSquared);
                // A seated avatar's rotation is against its seat, so nothing is known about its side
                var showsFace = updatesMorphGeometry
                    && (avatar.ParentLocalId != 0
                        || IsFaceTowards(avatar.Position, avatar.Rotation, cameraPosition)
                        || (TryResolveLookAtDirection(avatar, out var lookingAt) && IsFaceTowards(avatar.Position, avatar.Rotation, cameraPosition, lookingAt)));
                if (_avatarLocomotion.ContainsKey(avatar.Id) == true
                    && (_avatarMotionSamples.TryGetValue(avatar.Id, out var motionSample) == false
                        || Stopwatch.GetElapsedTime(motionSample.Timestamp, now).TotalSeconds >= 0.7))
                {
                    SetAvatarLocomotion(avatar.Id, AvatarLocomotion.Idle, 0);
                }

                var usedPrepass = false;
                var preparedWork = default(AvatarParallelWork);
                if (_animationParallelLookup.TryGetValue(avatar.Id, out var parallelWorkIndex) == true)
                {
                    preparedWork = _animationParallelWork[parallelWorkIndex];
                    usedPrepass = preparedWork.Completed && ReferenceEquals(preparedWork.Avatar, avatar);
                }

                var sampleAllocStart = GC.GetAllocatedBytesForCurrentThread();
                SecondLifeAnimationSample? blended = null;
                var activeHandPose = DefaultHandPose;
                var handPosePriority = int.MinValue;
                if (usedPrepass == true)
                {
                    blended = preparedWork.Blended;
                    activeHandPose = preparedWork.ActiveHandPose;
                    handPosePriority = preparedWork.HandPosePriority;
                    if (_avatarAnimationPlaybacks.ContainsKey(avatar.Id) == false
                        && _avatarAnimationInFlight.Contains(avatar.Id) == false
                        && _avatarAnimationPending.ContainsKey(avatar.Id) == false
                        && (_avatarAnimationNextAttempt.TryGetValue(avatar.Id, out var nextAttempt) == false || now >= nextAttempt))
                    {
                        RequestAvatarAnimations(avatar.Id, Array.Empty<AvatarAnimationSignal>());
                    }
                }
                else if (_avatarAnimationPlaybacks.TryGetValue(avatar.Id, out var playback) == false)
                {
                    if (_avatarAnimationInFlight.Contains(avatar.Id) == false
                        && _avatarAnimationPending.ContainsKey(avatar.Id) == false
                        && (_avatarAnimationNextAttempt.TryGetValue(avatar.Id, out var nextAttempt) == false || now >= nextAttempt))
                    {
                        RequestAvatarAnimations(avatar.Id, Array.Empty<AvatarAnimationSignal>());
                    }
                }
                else
                {
                    var samples = _animationSamples;
                    samples.Clear();
                    var walkSpeed = GetAvatarWalkSpeed(avatar.Id);
                    var idleMotions = GetIdleMotionFlags(avatar.Id, isSelfForStride);
                    var idleSeconds = IdleMotionSeconds(avatar.Id, now);
                    var standState = GetStandState(avatar.Id);
                    var fallState = PrepareFallState(avatar, playback, isSelfForStride);
                    var torsoTaken = 0f;
                    var pelvisTaken = 0f;
                    if ((idleMotions & IdleMotionFlags.Breathe) != 0)
                    {
                        AddBreatheSample(idleMotions, idleSeconds, RentAnimationSampleBuffer(skeleton.Bones.Count), samples);
                    }

                    foreach (var entry in playback.Animations)
                    {
                        var elapsed = (float)Stopwatch.GetElapsedTime(entry.StartedTimestamp, now).TotalSeconds;
                        if (entry.Animation.Loop == false
                            && elapsed > entry.Animation.Duration + entry.Animation.EaseOutDuration)
                        {
                            // One-shot gestures end instead of holding their last frame forever.
                            continue;
                        }

                        var weight = EntryBlendWeight(entry, elapsed, fallState);
                        if (weight <= 0)
                        {
                            continue;
                        }

                        // LLKeyframeMotion sets the hand pose from the highest-priority playing motion
                        // (>= lets a later motion win ties); no motion leaves LLHandMotion's relaxed.
                        var animationPriority = entry.Animation.GetMaxPriority(skeleton);
                        if (animationPriority >= handPosePriority)
                        {
                            handPosePriority = animationPriority;
                            activeHandPose = entry.Animation.HandPose;
                        }

                        var animationSample = RentAnimationSampleBuffer(skeleton.Bones.Count);
                        entry.Animation.SampleInto(skeleton, ResolveAnimationEntryTime(entry, elapsed, walkSpeed), animationSample);
                        if (WorldAvatarOverlayBuilder.DebugIgnoreAnimationPositions == true)
                        {
                            Array.Clear(animationSample.Positions, 0, animationSample.Positions.Length);
                        }

                        ApplyStandMotionSample(standState, entry, animationSample);
                        ApplyFallMotionSample(fallState, entry, elapsed, animationSample);

                        var serialPriorities = entry.Animation.GetJointPrioritiesCached(skeleton);
                        torsoTaken += TorsoWeightTaken(idleMotions, animationSample, serialPriorities, weight);
                        pelvisTaken += PelvisWeightTaken(idleMotions, animationSample, serialPriorities, weight);
                        samples.Add((
                            animationSample,
                            serialPriorities,
                            weight));
                    }

                    if (samples.Count > 0)
                    {
                        var output = GetAvatarBlendedSampleBuffer(avatar.Id, skeleton.Bones.Count);
                        lock (_avatarSampleLock)
                        {
                            SecondLifeAnimation.BlendInto(samples, output);
                            ApplyBodyNoise(idleMotions, idleSeconds, torsoTaken, output);
                            ApplyFlyRoll(idleMotions, GetFlyRoll(avatar.Id), pelvisTaken, output);
                            ApplyTargeting(idleMotions, GetTargetingRotation(avatar.Id), torsoTaken, output);
                        }

                        blended = output;
                    }
                }

                avatarSamplesAllocated += GC.GetAllocatedBytesForCurrentThread() - sampleAllocStart;
                var hold = PoseHoldOf(avatar.Id);

                // LLEditingMotion also requests a relaxed right hand (HAND_POSE_RELAXED_R) while a
                // POINTAT hint is active, with its own Hand Pose Priority (lleditingmotion.cpp).
                if (_avatarPointAt.ContainsKey(avatar.Id))
                {
                    activeHandPose = 7;
                }

                // Hand poses are Hands_* visual-param morphs baked into the body mesh. Follow
                // LLHandMotion's 0.2 s morph cross-fade by rebuilding at a few steps through the fade
                // (the first build applies the outgoing pose, later ones interpolate toward the new).
                var appliedHandPose = _avatarHandPoses.GetValueOrDefault(avatar.Id, DefaultHandPose);
                if (_avatarHandPoseBlends.TryGetValue(avatar.Id, out var handPoseBlend) == false)
                {
                    if (appliedHandPose != activeHandPose)
                    {
                        handPoseBlend = new AvatarHandPoseBlend
                        {
                            From = appliedHandPose,
                            To = activeHandPose,
                            Started = now,
                        };
                        _avatarHandPoseBlends[avatar.Id] = handPoseBlend;
                    }
                }
                else if (handPoseBlend.To != activeHandPose)
                {
                    // The winning pose changed mid-fade; restart from the last completed pose.
                    handPoseBlend.From = appliedHandPose;
                    handPoseBlend.To = activeHandPose;
                    handPoseBlend.Started = now;
                    handPoseBlend.LastBuild = 0;
                }

                if (updatesMorphGeometry
                    && handPoseBlend is not null
                    && _avatarAppearanceParameters.TryGetValue(avatar.Id, out var handPoseParameters)
                    && _avatarAppearanceOptions.TryGetValue(avatar.Id, out var handPoseOptions))
                {
                    var blendSeconds = (float)Stopwatch.GetElapsedTime(handPoseBlend.Started, now).TotalSeconds;
                    var progress = Math.Clamp(blendSeconds / 0.2f, 0f, 1f);
                    var sinceBuild = handPoseBlend.LastBuild == 0
                        ? float.PositiveInfinity
                        : (float)Stopwatch.GetElapsedTime(handPoseBlend.LastBuild, now).TotalSeconds;
                    if (sinceBuild >= 0.04f || progress >= 1f)
                    {
                        var handPoseGeometry = TryBuildAvatarGeometry(
                            avatar.Id,
                            handPoseParameters,
                            handPoseOptions,
                            GetAvatarWearableWeights(avatar.Id),
                            WithExpression(avatar.Id, BlendHandPoseWeights(handPoseBlend.From, handPoseBlend.To, progress)));
                        if (handPoseGeometry is not null)
                        {
                            _avatarAppearanceGeometry[avatar.Id] = handPoseGeometry;
                            RenderScene.SetAvatarGeometry(avatar.Id, handPoseGeometry, "handPose");
                        }

                        handPoseBlend.LastBuild = now;
                        if (progress >= 1f)
                        {
                            _avatarHandPoses[avatar.Id] = handPoseBlend.To;
                            _avatarHandPoseBlends.Remove(avatar.Id);
                        }
                    }
                }

                // LLHeadRotMotion's eye blinks are Blink_Left/Blink_Right morphs on the head. Rebuild
                // the body at ~20 ms steps while a blink runs (a full blink lasts about 0.07 s).
                var (blinkLeft, blinkRight) = UpdateAvatarBlink(avatar.Id, now);
                var blinkState = _avatarBlinks[avatar.Id];
                var blinkChanged = Math.Abs(blinkLeft - blinkState.AppliedLeft) >= 0.2f
                    || Math.Abs(blinkRight - blinkState.AppliedRight) >= 0.2f
                    || ((blinkLeft == 0f && blinkRight == 0f)
                        && (blinkState.AppliedLeft != 0f || blinkState.AppliedRight != 0f));
                // idleUpdateLipSync (llvoavatar.cpp:3401-3433): Lipsync_Ooh/Aah follow the speaking power while the
                // avatar talks in voice, rebaked with the blink morphs (24 lip frames a second, so ~40 ms steps).
                var (lipOoh, lipAah) = UpdateAvatarLipSync(avatar.Id, now);
                var lipState = _avatarLipSync.GetValueOrDefault(avatar.Id);
                var lipChanged = lipState is not null
                    && (Math.Abs(lipOoh - lipState.AppliedOoh) >= 0.1f
                        || Math.Abs(lipAah - lipState.AppliedAah) >= 0.1f
                        || (lipOoh == 0f && lipAah == 0f && (lipState.AppliedOoh != 0f || lipState.AppliedAah != 0f)));
                var lipActive = lipOoh > 0f || lipAah > 0f || (lipState is not null && (lipState.AppliedOoh > 0f || lipState.AppliedAah > 0f));
                var expression = UpdateExpressionLocked(avatar.Id, now);
                if (updatesMorphGeometry
                    && (expression is not null
                        || (showsFace
                            && blinkChanged
                            && (blinkLeft > 0f || blinkRight > 0f || blinkState.AppliedLeft > 0f || blinkState.AppliedRight > 0f))
                        || (showsFace && lipChanged && lipActive))
                    && _avatarAppearanceParameters.TryGetValue(avatar.Id, out var blinkParameters)
                    && _avatarAppearanceOptions.TryGetValue(avatar.Id, out var blinkOptions))
                {
                    var sinceBlinkBuild = blinkState.LastBuildTimestamp == 0
                        ? float.PositiveInfinity
                        : (float)Stopwatch.GetElapsedTime(blinkState.LastBuildTimestamp, now).TotalSeconds;
                    var blinkRunning = blinkLeft > 0f || blinkRight > 0f || blinkState.AppliedLeft > 0f || blinkState.AppliedRight > 0f;
                    if (sinceBlinkBuild >= (blinkRunning ? 0.02f : 0.04f))
                    {
                        var blinkHandWeights = _avatarHandPoseBlends.TryGetValue(avatar.Id, out var blinkBlend)
                            ? BlendHandPoseWeights(
                                blinkBlend.From,
                                blinkBlend.To,
                                Math.Clamp(
                                    (float)Stopwatch.GetElapsedTime(blinkBlend.Started, now).TotalSeconds / 0.2f,
                                    0f,
                                    1f))
                            : MergeHandPoseWeights(null, _avatarHandPoses.GetValueOrDefault(avatar.Id, DefaultHandPose));
                        if (expression is not null)
                        {
                            SetAppliedExpression(avatar.Id, expression);
                        }

                        var blinkGeometry = TryBuildAvatarGeometry(
                            avatar.Id,
                            blinkParameters,
                            blinkOptions,
                            GetAvatarWearableWeights(avatar.Id),
                            MergeLipSyncWeights(MergeBlinkWeights(WithExpression(avatar.Id, blinkHandWeights), blinkLeft, blinkRight), lipOoh, lipAah));
                        if (blinkGeometry is not null)
                        {
                            _avatarAppearanceGeometry[avatar.Id] = blinkGeometry;
                            RenderScene.SetAvatarGeometry(avatar.Id, blinkGeometry, expression is not null ? "expression" : lipChanged && lipActive ? "lipSync" : "blink");
                        }

                        blinkState.AppliedLeft = blinkLeft;
                        blinkState.AppliedRight = blinkRight;
                        blinkState.LastBuildTimestamp = now;
                        if (lipState is not null)
                        {
                            lipState.AppliedOoh = lipOoh;
                            lipState.AppliedAah = lipAah;
                            if (blinkGeometry is not null && (lipOoh > 0f || lipAah > 0f))
                            {
                                Interlocked.Increment(ref _lipSyncBuilds);
                                var milli = (int)(Math.Max(lipOoh, lipAah) * 1000f);
                                if (milli > Volatile.Read(ref _lipSyncPeakMilli))
                                {
                                    Volatile.Write(ref _lipSyncPeakMilli, milli);
                                }
                            }
                        }
                    }
                }

                if (blended is not null)
                {
                    SetAvatarBlendedSample(avatar.Id, blended);
                }

                // The animations go on underneath, in their own buffer, for the moment the avatar is let go
                blended = hold?.Sample ?? blended;

                var wearableWeights = GetAvatarWearableWeights(avatar.Id);
                SecondLifeJointOverrides jointOverrides;
                if (usedPrepass == true)
                {
                    jointOverrides = preparedWork.JointOverrides!;
                }
                else
                {
                    try
                    {
                        jointOverrides = GetAvatarJointOverrides(avatar.Id, avatarWorn, objectsByLocalId);
                    }
                    catch (Exception exception)
                    {
                        DiagnosticsHub.Record("avatar-animation", "Avatar joint overrides could not be built.", new
                        {
                            avatarId = avatar.Id,
                            type = exception.GetType().Name,
                            message = exception.Message,
                        });
                        MergeAvatarAttachmentFrame(avatar, wornObjectsByAvatar, objectsByLocalId);
                        continue;
                    }
                }

                var poseAllocStart = GC.GetAllocatedBytesForCurrentThread();
                SecondLifeSkeletonPose? pose = null;
                var poseBuffers = usedPrepass == true ? preparedWork.PoseBuffers! : GetAvatarPoseBuffers(avatar.Id);
                try
                {
                    // Physics morphs that move collision volumes reach rigged meshes through the pose, as in the viewer.
                    var physicsPoseWeights = _avatarPhysics.TryGetValue(avatar.Id, out var posePhysics) == true && posePhysics.HasDrivenWeights
                        ? posePhysics.DrivenWeights
                        : null;
                    // Build into a reusable full pose (local/world transforms included) and publish only
                    // a fresh matrix-only copy to the renderer/overlay builders. The parallel prepass
                    // already built this avatar's base pose into PoseBuffers.Primary.
                    var currentPose = poseBuffers.Primary;
                    if (usedPrepass == false)
                    {
                        SecondLifeAvatarGeometryBuilder.BuildPoseDefaultInto(
                            currentPose,
                            parameters,
                            blended,
                            weightOverrides: physicsPoseWeights,
                            baseWeightOverrides: wearableWeights,
                            jointOverrides: jointOverrides);
                    }
                    pose = currentPose;

                    // LLKeyframeMotion::applyConstraints runs the .anm joint constraints on the posed
                    // skeleton before the editing/look-at motions override their own joints.
                    if (hold is null && ApplyAvatarConstraints(
                        avatar,
                        skeleton,
                        parameters,
                        physicsPoseWeights,
                        wearableWeights,
                        jointOverrides,
                        now,
                        distanceSquared,
                        pose,
                        blended,
                        poseBuffers) is { } constrained)
                    {
                        blended = constrained.Blended;
                        pose = constrained.Pose;
                    }

                    // An incoming (or locally applied) POINTAT hint poses the left arm like
                    // LLEditingMotion, including its 0.1 s target lag and 0.5 s ease-out.
                    if (hold is null && ApplyAvatarPointAtPose(
                        avatar,
                        skeleton,
                        pose,
                        poseBuffers.Other(pose),
                        poseBuffers,
                        blended,
                        parameters,
                        physicsPoseWeights,
                        wearableWeights,
                        jointOverrides,
                        now,
                        out var pointAtBlended,
                        out var pointAtPose) == true)
                    {
                        blended = pointAtBlended;
                        pose = pointAtPose!;
                        SetAvatarBlendedSample(avatar.Id, pointAtBlended!);
                    }

                    // A received (or injected) LOOK_AT row turns the head, neck and torso like
                    // LLHeadRotMotion, composing with the point-at arm overrides in one rebuild.
                    if (hold is null && ApplyAvatarLookAtPose(
                        avatar,
                        skeleton,
                        pose,
                        poseBuffers.Other(pose),
                        poseBuffers,
                        blended,
                        parameters,
                        physicsPoseWeights,
                        wearableWeights,
                        jointOverrides,
                        now,
                        out var lookAtBlended,
                        out var lookAtPose) == true)
                    {
                        blended = lookAtBlended;
                        pose = lookAtPose!;
                        SetAvatarBlendedSample(avatar.Id, lookAtBlended!);
                    }

                    _avatarSkeletonPoses[avatar.Id] = pose;
                    UpdateAvatarWalkAdjust(avatar, skeleton, pose, isSelfForStride, avatarPixelArea, now);
                    UpdateAvatarTargeting(avatar, pose, avatarPixelArea, now);
                    UpdateAvatarStandMotion(avatar, pose, avatarPixelArea);
                    UpdateAvatarFootsteps(avatar, skeleton, pose);
                    var publishedPose = poseBuffers.NextPublishedPose(pose.WorldMatrices.Length);
                    lock (RenderScene.AvatarSkinFrameLock)
                    {
                        pose.WorldMatrices.AsSpan().CopyTo(publishedPose.WorldMatrices);
                        _avatarPublishedPoses[avatar.Id] = publishedPose;
                    }

                    avatarPoseAllocated += GC.GetAllocatedBytesForCurrentThread() - poseAllocStart;
                    var attachmentAllocStart = GC.GetAllocatedBytesForCurrentThread();

                    // The body, its attachments and rigged meshes are all skinned on the GPU from this one pose, so held
                    // items and the hand can no longer drift apart while a geometry rebuild catches up. The frame's
                    // dictionaries are reused per avatar: they are only merged into the fresh per-tick published
                    // dictionaries, so clearing and refilling them removes three dictionary allocations per avatar
                    // per 30 Hz tick without exposing mutable state to the renderer.
                    var frame = _avatarAttachmentFrames.TryGetValue(avatar.Id, out var cachedFrame) == true
                        ? cachedFrame
                        : new AvatarAttachmentFrame();
                    frame.Restart();
                    CollectAttachmentTransforms(objectsByLocalId, avatar, pose, jointOverrides, frame.Transforms, frame.LocalTransforms, avatarWorn);
                    frame.ComposeChildren(avatarWornList ?? s_noWornObjects, objectsByLocalId, _groupedForestCapture);
                    _animationPosedAvatarsTotal++;
                    // Rigged attachment skin matrices are composed by the render frame from the published
                    // skeleton pose (WorldSkinSlot.InverseBind * pose.WorldMatrices[bone]); the tick no
                    // longer allocates one Matrix4x4[] palette per worn rigged mesh.
                    if (_avatarAppearanceGeometry.TryGetValue(avatar.Id, out var bodyGeometry) == true && bodyGeometry.Palette is { } recipe)
                    {
                        _avatarBodyPalettes[avatar.Id] = SecondLifeAvatarGeometryBuilder.EvaluatePalette(recipe, pose);
                    }
                    _avatarAttachmentFrames[avatar.Id] = frame;
                    if (avatar.Id == selfId)
                    {
                        _appearanceHintTickVisits++;
                    }

                    if (avatar.Id == selfId && RenderScene.AppearanceHints.TryTakeForPose(out var hintJob))
                    {
                        PoseAppearanceHint(hintJob, avatar, parameters, blended, wearableWeights, jointOverrides, objects, objectsByLocalId, avatarWorn);
                    }

                    MergeAvatarAttachmentFrame(avatar, wornObjectsByAvatar, objectsByLocalId);
                    avatarAttachmentAllocated += GC.GetAllocatedBytesForCurrentThread() - attachmentAllocStart;
                }
                catch (Exception exception)
                {
                    MergeAvatarAttachmentFrame(avatar, wornObjectsByAvatar, objectsByLocalId);
                    DiagnosticsHub.Record("avatar-animation", "Avatar pose or attachment skinning could not be built.", new
                    {
                        avatarId = avatar.Id,
                        type = exception.GetType().Name,
                        message = exception.Message,
                    });
                    Debug.WriteLine($"Could not pose avatar {avatar.Id}: {exception.Message}");
                }

                // The viewer runs the same spring/damper physics for every avatar. Peer physics tuning
                // parameters are transmitted in the appearance; the driven morph values are not.
                var physicsChanged = false;
                var physicsAllocStart = GC.GetAllocatedBytesForCurrentThread();
                if (liteNoMorphs == true)
                {
                    // Lite mode: no spring simulation and no physics-driven body rebuilds.
                    _animationLiteMorphSkips++;
                }
                else if (pose is not null && hasAppearance == true)
                {
                    if (_avatarPhysics.TryGetValue(avatar.Id, out var physics) == false)
                    {
                        physics = SecondLifeAvatarPhysicsController.Create(SecondLifeAvatarGeometryBuilder.Definition);
                        if (physics is not null)
                        {
                            _avatarPhysics[avatar.Id] = physics;
                        }
                    }

                    if (physics is not null)
                    {
                        SecondLifeAvatarGeometryBuilder.DecodeDefaultWeightsInto(
                            parameters,
                            wearableWeights,
                            _animationPhysicsWeightsScratch);
                        physicsChanged = physics.Update(
                            now / (double)Stopwatch.Frequency,
                            pose,
                            _animationPhysicsWeightsScratch,
                            avatar.Position,
                            avatar.Rotation,
                            _physicsTestEnabled);
                    }
                }

                avatarPhysicsAllocated += GC.GetAllocatedBytesForCurrentThread() - physicsAllocStart;

                // A new LOD bucket rebuilds the body like a physics change, but is not paced by distance: far avatars
                // are exactly the ones that drop to the coarse meshes. Batches stay bounded per tick.
                if (_avatarLodGeometryPending.Contains(avatar.Id) == true
                    && lodRequests < MaximumAvatarLodRequestsPerTick
                    && pose is not null
                    && hasAppearance == true
                    && avatar.AvatarGeometry is { VertexCount: > 0 }
                    && _avatarAppearanceGeometry.TryGetValue(avatar.Id, out var lodPreviousGeometry) == true
                    && (avatar.Id == selfId ? _selfAvatarGeometryBuildInFlight : _remoteAvatarGeometryBuildInFlight) == false)
                {
                    var lodPhysics = _avatarPhysics.TryGetValue(avatar.Id, out var lodActivePhysics) == true && lodActivePhysics.HasDrivenWeights
                        ? lodActivePhysics.DrivenWeights.ToDictionary(pair => pair.Key, pair => pair.Value)
                        : null;
                    var lodRequest = new AvatarGeometryRequest(
                        avatar.Id,
                        parameters,
                        options!,
                        WithExpression(avatar.Id, MergeHandPoseWeights(lodPhysics, _avatarHandPoses.GetValueOrDefault(avatar.Id, DefaultHandPose))),
                        wearableWeights,
                        lodPreviousGeometry);
                    _avatarGeometryRequestTimestamps[avatar.Id] = now;
                    _avatarLodGeometryPending.Remove(avatar.Id);
                    _avatarPhysicsGeometryPending.Remove(avatar.Id);
                    lodRequests++;
                    (avatar.Id == selfId ? geometryRequests : remoteGeometryRequests).Add(lodRequest);
                    continue;
                }

                // Animation reaches the body through the palette; only physics morphs change the bind-pose vertices
                // (LLPolyMorphTarget), so they are the one reason to rebuild a body after its appearance.
                var isSelfAvatar = avatar.Id == selfId;
                if (physicsChanged == true)
                {
                    _avatarPhysicsGeometryPending.Add(avatar.Id);
                }

                if (pose is null
                    || hasAppearance == false
                    || avatar.AvatarGeometry is not { VertexCount: > 0 }
                    || _avatarAppearanceGeometry.TryGetValue(avatar.Id, out var previousGeometry) == false
                    || (isSelfAvatar ? _selfAvatarGeometryBuildInFlight : _remoteAvatarGeometryBuildInFlight)
                    || _avatarPhysicsGeometryPending.Contains(avatar.Id) == false)
                {
                    continue;
                }

                // Peers outside the camera view cone do not need body morphs updated: the overlay still
                // draws their last pose, and this object stays in _avatarPhysicsGeometryPending so the
                // next tick that turns the camera toward them rebuilds immediately (subject to the
                // distance tier below). This avoids rebuilding/republishing overlays for crowd members
                // behind or beside the camera at every physics cadence.
                if (isSelfAvatar == false
                    && hasCameraForward == true
                    && distanceSquared > 4f * 4f
                    && Vector3.Dot(avatar.Position - cameraPosition, cameraForward)
                        < 0.5f * MathF.Sqrt(distanceSquared + 0.0001f))
                {
                    continue;
                }

                // A physics rebuild also rebuilds the overlay that holds the body. Peers are paced by distance and distant
                // jiggle is skipped, so a moving crowd does not keep the remote overlay rebuilding back to back.
                // Remote avatar geometry updates are the main steady-state allocation/CPU source in a crowd:
                // each body rebuild invalidates the overlay fragment and republishes ~12 MB of merged GPU
                // buffers. Tier the interval so only peers close enough to notice the jiggle exceed 1 Hz.
                var geometryIntervalSeconds = isSelfAvatar
                    ? 0.0
                    : distanceSquared > 24f * 24f
                        ? double.PositiveInfinity
                        : distanceSquared > 12f * 12f
                            ? 2.0
                            : distanceSquared > 4f * 4f
                                ? 1.0
                                : 0.5;
                if (geometryIntervalSeconds > 0
                    && _avatarGeometryRequestTimestamps.TryGetValue(avatar.Id, out var lastGeometryRequest)
                    && Stopwatch.GetElapsedTime(lastGeometryRequest, now).TotalSeconds < geometryIntervalSeconds)
                {
                    continue;
                }

                var physicsOverrides = _avatarPhysics.TryGetValue(avatar.Id, out var activePhysics) == true && activePhysics.HasDrivenWeights
                    ? activePhysics.DrivenWeights.ToDictionary(pair => pair.Key, pair => pair.Value)
                    : null;
                var request = new AvatarGeometryRequest(
                    avatar.Id,
                    parameters,
                    options!,
                    WithExpression(avatar.Id, MergeHandPoseWeights(
                        physicsOverrides,
                        _avatarHandPoses.GetValueOrDefault(avatar.Id, DefaultHandPose))),
                    // The wearable weights dictionary is replaced wholesale when the composition
                    // changes and the background builder only reads it while the request is current.
                    wearableWeights,
                    previousGeometry);
                _avatarGeometryRequestTimestamps[avatar.Id] = now;
                _avatarPhysicsGeometryPending.Remove(avatar.Id);
                if (isSelfAvatar)
                {
                    geometryRequests.Add(request);
                }
                else
                {
                    remoteGeometryRequests.Add(request);
                }
            }

            var activeAvatars = _animationActiveAvatars;
            activeAvatars.Clear();
            foreach (var avatar in avatars)
            {
                activeAvatars.Add(avatar.Id);
            }

            Interlocked.Exchange(ref _animationAvatarMilliseconds, (long)Stopwatch.GetElapsedTime(stageStarted).TotalMilliseconds);
            Interlocked.Add(ref _animationAvatarTicksTotal, Stopwatch.GetTimestamp() - stageStarted);
            Interlocked.Exchange(ref _animationJellySkipped, jellySkipped);
            Interlocked.Exchange(ref _animationCardSkipped, cardSkipped);
            var avatarAllocatedEnd = GC.GetAllocatedBytesForCurrentThread();
            Interlocked.Exchange(ref _animationAvatarAllocatedBytes, avatarAllocatedEnd - prepAllocatedEnd);
            Interlocked.Exchange(ref _animationSamplesAllocatedBytes, avatarSamplesAllocated);
            Interlocked.Exchange(ref _animationPoseAllocatedBytes, avatarPoseAllocated);
            Interlocked.Exchange(ref _animationAttachmentAllocatedBytes, avatarAttachmentAllocated);
            Interlocked.Exchange(ref _animationPhysicsAllocatedBytes, avatarPhysicsAllocated);
            stageStarted = Stopwatch.GetTimestamp();

            PruneInactiveFrom(_avatarPhysics, activeAvatars);
            PruneInactiveFrom(_avatarWalkAdjust, activeAvatars);
            PruneInactiveFrom(_avatarPixelAreas, activeAvatars);
            PruneInactiveFrom(_avatarFlyAdjust, activeAvatars);
            PruneInactiveFrom(_avatarTargeting, activeAvatars);
            PruneInactiveFrom(_avatarStand, activeAvatars);
            PruneInactiveFrom(_avatarFall, activeAvatars);
            PruneInactiveFrom(_avatarFootPlanes, activeAvatars);
            PruneInactiveFrom(_avatarFeetOnGround, activeAvatars);
            PruneInactiveFrom(_avatarAngularVelocities, activeAvatars);
            PruneInactiveFrom(_avatarBodyPalettes, activeAvatars);
            _avatarPhysicsGeometryPending.IntersectWith(activeAvatars);
            lock (_avatarSampleLock)
            {
                PruneInactiveFrom(_avatarBlendedSamples, activeAvatars);
            }
            PruneInactiveFrom(_avatarJointOverrides, activeAvatars);
            PruneInactiveFrom(_avatarJointOverrideSignatures, activeAvatars);
            PruneInactiveFrom(_avatarAttachmentFrames, activeAvatars);
            PruneInactiveFrom(_avatarGeometryRequestTimestamps, activeAvatars);
            PruneInactiveFrom(_avatarLodBuckets, activeAvatars);
            _avatarLodGeometryPending.IntersectWith(activeAvatars);
            _avatarLodVisibleCount = lodVisibleCount;

            // Per-avatar appearance state lives only while the avatar is in the scene. The removal
            // event clears most of it, but a busy region cycles thousands of unique visitors and any
            // entry that misses the event (or is rebuilt after it) kept its skin mesh and materials
            // for the rest of the session; this prune is the backstop that bounds the dictionaries by
            // the current avatar count instead of the session's visitor count.
            PruneInactiveAvatarState(activeAvatars);

            var animeshRevision = Interlocked.Read(ref _animeshPaletteRevision);
            var animeshUpdateDue = _animeshPlaybacks.Count == 0
                || animeshRevision != _lastAnimeshPaletteUpdateRevision
                || _lastAnimeshPaletteUpdateTimestamp == 0
                || Stopwatch.GetElapsedTime(_lastAnimeshPaletteUpdateTimestamp, now).TotalSeconds
                    >= AnimeshPaletteUpdateSeconds * (_settings.WorldLiteMode == true ? LiteAnimeshCadence : 1.0);
            if (animeshUpdateDue == true)
            {
                var animeshAllocStart = GC.GetAllocatedBytesForCurrentThread();
                UpdateAnimeshPalettes(_session.Client, skeleton, now);
                _animeshPaletteUpdates++;
                _lastAnimeshPaletteUpdateTimestamp = now;
                _lastAnimeshPaletteUpdateRevision = Interlocked.Read(ref _animeshPaletteRevision);
                Interlocked.Exchange(ref _animationAnimeshAllocatedBytes, GC.GetAllocatedBytesForCurrentThread() - animeshAllocStart);
            }
            else
            {
                Interlocked.Exchange(ref _animationAnimeshAllocatedBytes, 0);
            }

            // Every frame merged above already holds its linked children
            var attachmentTable = _attachmentTablePublished;
            if (_attachmentBonesEnabled == true)
            {
                // The renderer reads the published tables until the next frame, so the other ones are brought up to date
                var everything = ReuseAvatarForest == false;
                attachmentTable = 1 - _attachmentTablePublished;
                _attachmentTables[attachmentTable].Update(_attachmentFrames, everything);
                _attachmentFramesCopied += _attachmentLocalTables[attachmentTable].Update(_attachmentFrames, everything);
                var published = (long)_attachmentFrames.Count;
                foreach (var (_, frame) in _attachmentFrames)
                {
                    published = (published * 31) + frame.Version;
                }

                RenderScene.PublishAvatarAttachmentTransforms(
                    _attachmentTables[attachmentTable].Transforms,
                    _attachmentLocalTables[attachmentTable].Transforms,
                    changed: published != _attachmentFramesPublished);
                _attachmentFramesPublished = published;
            }
            else
            {
                RenderScene.SetAvatarAttachmentTransforms(s_emptyAttachmentTransforms, s_emptyAttachmentTransforms);
            }

            _avatarWalkAdjustInstances = avatarRoots.Count;
            var avatarPoses = new Dictionary<Guid, SecondLifeSkeletonPose>(activeAvatars.Count);
            foreach (var avatarId in activeAvatars)
            {
                if (_avatarPublishedPoses.TryGetValue(avatarId, out var activePose) == true)
                {
                    avatarPoses[avatarId] = activePose;
                }
            }

            var publishedLocalTransforms = _attachmentBonesEnabled == true ? _attachmentLocalTables[attachmentTable].Transforms : s_emptyAttachmentTransforms;
            var skinFrame = new WorldAvatarSkinFrame(
                avatarRoots,
                new Dictionary<Guid, Matrix4x4[]>(_avatarBodyPalettes),
                publishedLocalTransforms,
                s_emptyAttachmentSkins,
                ++_avatarSkinFrameVersion)
            {
                Poses = _attachmentBonesEnabled == true ? avatarPoses : s_emptyPoses,
            };
            lock (RenderScene.AvatarSkinFrameLock)
            {
                RenderScene.SetAvatarSkinFrame(skinFrame);
                _attachmentTablePublished = attachmentTable;
            }
            if (geometryRequests.Count > 0)
            {
                _selfAvatarGeometryBuildInFlight = true;
                _ = RebuildAvatarGeometryAsync(geometryRequests, generation, isSelf: true);
            }
            if (remoteGeometryRequests.Count > 0)
            {
                _remoteAvatarGeometryBuildInFlight = true;
                _ = RebuildAvatarGeometryAsync(remoteGeometryRequests, generation, isSelf: false);
            }

            Interlocked.Exchange(ref _animationPublishMilliseconds, (long)Stopwatch.GetElapsedTime(stageStarted).TotalMilliseconds);
            Interlocked.Add(ref _animationPublishTicksTotal, Stopwatch.GetTimestamp() - stageStarted);
            Interlocked.Exchange(ref _animationPublishAllocatedBytes, GC.GetAllocatedBytesForCurrentThread() - avatarAllocatedEnd);
        }

        /// <summary>
        /// Updates the animesh/ObjectAnimation playback from a signaled state (LLControlAvatar's
        /// object animation stream). A changed id set restarts the playback and bumps the palette
        /// revision so the viewport rebuilds its dynamic mesh.
        /// </summary>
        private void HandleObjectAnimationSignal(ObjectAnimationState state)
        {
            lock (_avatarStateLock)
            {
                HandleObjectAnimationSignalCore(state);
            }
        }

        private void HandleObjectAnimationSignalCore(ObjectAnimationState state)
        {
            if (state.ObjectId == Guid.Empty)
            {
                return;
            }

            if (DiagnosticsHub.IsEnabled == true)
            {
                DiagnosticsHub.Record("object-animation", "Object animation state changed.", new
                {
                    objectId = state.ObjectId,
                    animations = state.Animations
                        .Select(pair => new { id = pair.Key, sequence = pair.Value })
                        .ToArray(),
                });
            }

            if (state.Animations.Count == 0)
            {
                if (_animeshPlaybacks.TryGetValue(state.ObjectId, out var stopped) == false)
                {
                    return;
                }

                if (RenderScene.TryGetObject(state.ObjectId, out var stillAnimated) && stillAnimated?.IsAnimatedMesh == true)
                {
                    // The control avatar outlives its motions: it stands in the default pose.
                    stopped.Sequences.Clear();
                    stopped.Started.Clear();
                    stopped.Animations.Clear();
                }
                else
                {
                    _animeshPlaybacks.Remove(state.ObjectId);
                }

                Interlocked.Increment(ref _animeshPaletteRevision);
                return;
            }

            if (_animeshPlaybacks.TryGetValue(state.ObjectId, out var playback) == false)
            {
                playback = new AnimeshObjectPlayback();
                _animeshPlaybacks[state.ObjectId] = playback;
            }

            // A changed animation id or sequence restarts that animation; the official compares the
            // stored sequence id and calls startMotion again when it differs (llvoavatar.cpp:6263).
            // Only a start/stop changes which objects are skinned, so only that bumps the mesh
            // revision; a sequence restart is picked up by the tick's palette sampling.
            if (AnimeshPlaybackState.Apply(
                playback.Sequences,
                playback.Started,
                playback.Animations,
                state.Animations,
                Stopwatch.GetTimestamp()) == true)
            {
                Interlocked.Increment(ref _animeshPaletteRevision);
            }
        }

        /// <summary>
        /// An animated-object root gets its control avatar as soon as the flag is set (LLVOVolume::updateControlAvatar),
        /// before any ObjectAnimation arrives, and stands in the default pose until a motion loads. Clearing the flag
        /// drops a playback that has nothing signalled.
        /// </summary>
        private void TrackAnimatedMeshRoot(WorldSceneObject renderObject)
        {
            // The lock-free set keeps ordinary object updates off _avatarStateLock (held for a whole animation tick);
            // the lock is taken only when an object's flag actually changes.
            var animated = renderObject.IsAnimatedMesh && (renderObject.ParentLocalId == 0 || renderObject.AttachmentPoint != 0);
            if (animated ? _animatedMeshRoots.TryAdd(renderObject.Id, 0) == false : _animatedMeshRoots.TryRemove(renderObject.Id, out _) == false)
            {
                return;
            }

            lock (_avatarStateLock)
            {
                if (animated)
                {
                    if (_animeshPlaybacks.ContainsKey(renderObject.Id) == false)
                    {
                        _animeshPlaybacks[renderObject.Id] = new AnimeshObjectPlayback();
                        Interlocked.Increment(ref _animeshPaletteRevision);
                    }
                }
                else if (_animeshPlaybacks.TryGetValue(renderObject.Id, out var playback) && playback.Sequences.Count == 0)
                {
                    _animeshPlaybacks.Remove(renderObject.Id);
                    Interlocked.Increment(ref _animeshPaletteRevision);
                }
            }
        }

        /// <summary>Seeds object animation states already received before the view model subscribed.</summary>
        private void SeedObjectAnimations()
        {
            if (Client is not { } client)
            {
                return;
            }

            try
            {
                foreach (var state in client.Animations.GetObjectStates())
                {
                    HandleObjectAnimationSignal(state);
                }
            }
            catch (InvalidOperationException)
            {
            }
        }

        /// <summary>Debug view of one object's animesh playback, used by the /animesh diagnostics rows.</summary>
        public AnimeshPlaybackDebug? CaptureAnimeshPlayback(Guid objectId)
        {
            lock (_avatarStateLock)
            {
                return _animeshPlaybacks.TryGetValue(objectId, out var playback)
                    ? new AnimeshPlaybackDebug(playback.Sequences.Count, playback.Animations.Count, playback.Loading.Count, playback.Missing.Count, _animeshPaletteUpdates, playback.RiggedMembers, playback.ConstraintTranslation, playback.ConstraintScale)
                    : null;
            }
        }

        /// <summary>
        /// Samples every animated mesh object's signaled animations, builds a default-skeleton pose and
        /// publishes its skinning palette. The viewport's dynamic mesh rebuild consumes the snapshot.
        /// </summary>
        private void UpdateAnimeshPalettes(SecondLifeClient? client, SecondLifeSkeleton skeleton, long now)
        {
            if (client is null)
            {
                return;
            }

            if (_animeshPlaybacks.Count == 0)
            {
                if (_animeshPalettes.Count > 0)
                {
                    _animeshPalettes = s_emptyAnimeshPalettes;
                    Interlocked.Increment(ref _animeshPaletteRevision);
                }

                return;
            }

            var palettes = new Dictionary<Guid, Matrix4x4[]>(_animeshPlaybacks.Count);
            var samples = _animeshSamples;
            var poseScratch = _animeshPoseScratch ??= SecondLifeAvatarGeometryBuilder.CreateDefaultPose();
            foreach (var (objectId, playback) in _animeshPlaybacks)
            {
                // Fetch whatever the signaled set needs. Each animation's clock starts when its own
                // asset arrives, so a slow download cannot eat the animation's play time.
                foreach (var animationId in playback.Sequences.Keys)
                {
                    if (playback.Animations.ContainsKey(animationId) == false
                        && playback.Missing.Contains(animationId) == false
                        && playback.Loading.Add(animationId) == true)
                    {
                        _ = LoadAnimeshAnimationAsync(client, playback, animationId);
                    }
                }

                // The control avatar skins every rigged prim of the linkset, not only the root.
                var rigged = _animeshRigged;
                rigged.Clear();
                RenderScene.CollectLinksetMembers(objectId, rigged);
                if (rigged.Count == 0)
                {
                    if (playback.Sequences.Count == 0)
                    {
                        // Gone from the scene with nothing signalled: drop it after the loop.
                        (_animeshDeparted ??= []).Add(objectId);
                    }

                    continue;
                }

                var linksetRoot = rigged[0];
                for (var index = rigged.Count - 1; index >= 0; index--)
                {
                    if (rigged[index].Geometry is not { Skin: not null, SkinWeights: not null })
                    {
                        rigged.RemoveAt(index);
                    }
                }

                if (rigged.Count == 0)
                {
                    continue;
                }

                samples.Clear();
                _animationSampleBufferUsed = 0;
                foreach (var animationId in playback.Sequences.Keys)
                {
                    if (playback.Animations.TryGetValue(animationId, out var animation) == false
                        || playback.Started.TryGetValue(animationId, out var started) == false)
                    {
                        continue;
                    }

                    var elapsed = (float)Stopwatch.GetElapsedTime(started, now).TotalSeconds;
                    var weight = animation.GetBlendWeight(elapsed);
                    if (weight <= 0)
                    {
                        continue;
                    }

                    var animationSample = RentAnimationSampleBuffer(skeleton.Bones.Count);
                    animation.SampleInto(skeleton, animation.ResolveTime(elapsed), animationSample);
                    samples.Add((
                        animationSample,
                        animation.GetJointPrioritiesCached(skeleton),
                        weight));
                }

                SecondLifeAnimationSample? sample = null;
                if (samples.Count > 0)
                {
                    sample = BlendAnimeshSamples(skeleton, samples);
                }

                // No loaded motion: the control avatar's default pose (an unanimated animesh is still skinned).
                SecondLifeAvatarGeometryBuilder.BuildPoseDefaultInto(
                    poseScratch,
                    ReadOnlySpan<byte>.Empty,
                    sample,
                    jointOverrides: playback.JointOverridesFor(rigged));
                foreach (var member in rigged)
                {
                    palettes[member.Id] = WorldMeshSkinPalette.Build(skeleton, member.Geometry!.Skin!, poseScratch);
                }

                ApplyAnimeshConstraints(skeleton, poseScratch, linksetRoot, rigged, palettes, playback);
            }

            if (_animeshDeparted is { Count: > 0 } departed)
            {
                foreach (var objectId in departed)
                {
                    _animeshPlaybacks.Remove(objectId);
                    _animatedMeshRoots.TryRemove(objectId, out _);
                }

                departed.Clear();
            }

            PublishAnimeshPalettes(palettes);
        }

        private SecondLifeAnimationSample BlendAnimeshSamples(
            SecondLifeSkeleton skeleton,
            List<(SecondLifeAnimationSample Sample, int[] Priorities, float Weight)> samples)
        {
            var sample = _animeshBlendedScratch;
            if (sample is null
                || sample.Rotations.Length != skeleton.Bones.Count
                || sample.Positions.Length != skeleton.Bones.Count)
            {
                sample = new SecondLifeAnimationSample(
                    new Quaternion?[skeleton.Bones.Count],
                    new Vector3?[skeleton.Bones.Count]);
                _animeshBlendedScratch = sample;
            }

            SecondLifeAnimation.BlendInto(samples, sample);
            return sample;
        }

        private void PublishAnimeshPalettes(Dictionary<Guid, Matrix4x4[]> palettes)
        {
            var keysChanged = palettes.Count != _animeshPalettes.Count;
            if (keysChanged == false)
            {
                foreach (var objectId in palettes.Keys)
                {
                    if (_animeshPalettes.ContainsKey(objectId) == false)
                    {
                        keysChanged = true;
                        break;
                    }
                }
            }

            _animeshPalettes = palettes;
            if (keysChanged == true)
            {
                Interlocked.Increment(ref _animeshPaletteRevision);
            }
        }

        /// <summary>
        /// LLControlAvatar::matchVolumeTransform's constraint fixups (llcontrolavatar.cpp:100-155, 158-240), baked into
        /// the palettes so the renderer pays nothing: extents in the root's rotated frame relative to its position, then
        /// the scale about the control avatar's root and the pull-back translation in skeleton space.
        /// </summary>
        private static void ApplyAnimeshConstraints(
            SecondLifeSkeleton skeleton,
            SecondLifeSkeletonPose pose,
            WorldSceneObject root,
            List<WorldSceneObject> rigged,
            Dictionary<Guid, Matrix4x4[]> palettes,
            AnimeshObjectPlayback playback)
        {
            var worn = root.ParentLocalId != 0 || root.AttachmentPoint != 0;
            // A region root's frame: bind-shape rotation then object rotation (as ResolveAnimeshRootTransform).
            var frameRotation = Quaternion.Identity;
            if (worn == false)
            {
                frameRotation = root.Rotation;
                if (root.Geometry?.Skin is { } rootSkin
                    && Matrix4x4.Decompose(rootSkin.BindShapeMatrix, out _, out var bindRotation, out _)
                    && float.IsFinite(bindRotation.LengthSquared()))
                {
                    frameRotation = Quaternion.Normalize(bindRotation) * frameRotation;
                }
            }

            var toFrame = Matrix4x4.CreateFromQuaternion(frameRotation);
            var pelvisIndex = skeleton.IndexOf("mPelvis");
            var pelvis = pelvisIndex >= 0 && pelvisIndex < pose.WorldMatrices.Length ? pose.WorldMatrices[pelvisIndex].Translation : Vector3.Zero;
            AnimeshConstraints.Begin(pelvis, toFrame, out var min, out var max);
            foreach (var member in rigged)
            {
                AnimeshConstraints.Accumulate(member.Geometry!, palettes[member.Id], toFrame, ref min, ref max);
            }

            var (translation, scale) = AnimeshConstraints.Compute(min, max, positionLimited: worn == false);
            playback.RiggedMembers = rigged.Count;
            playback.ConstraintTranslation = translation;
            playback.ConstraintScale = scale;
            if (scale == 1f && translation == Vector3.Zero)
            {
                return;
            }

            // The translation is in the frame's axes; the palettes output skeleton space.
            var fix = AnimeshConstraints.ToPaletteMatrix(Vector3.Transform(translation, Quaternion.Conjugate(frameRotation)), scale);
            foreach (var member in rigged)
            {
                var palette = palettes[member.Id];
                for (var index = 0; index < palette.Length; index++)
                {
                    palette[index] *= fix;
                }
            }
        }

        private async Task LoadAnimeshAnimationAsync(SecondLifeClient client, AnimeshObjectPlayback playback, Guid animationId)
        {
            try
            {
                var animation = await _worldAnimations.GetAsync(client, animationId, _sessionLifetime.Token).ConfigureAwait(false);
                lock (_avatarStateLock)
                {
                    if (animation is not null)
                    {
                        playback.Missing.Remove(animationId);
                        // The clock starts now, as LLKeyframeMotion does when it is instantiated. A
                        // sequence that changed during the download still restarts from here.
                        AnimeshPlaybackState.MarkLoaded(
                            playback.Sequences,
                            playback.Started,
                            playback.Animations,
                            animationId,
                            animation,
                            Stopwatch.GetTimestamp());
                    }
                    else
                    {
                        playback.Missing.Add(animationId);
                    }
                }

                if (animation is null && DiagnosticsHub.IsEnabled == true)
                {
                    DiagnosticsHub.Record("animesh", "Object animation asset was not available.", new { animationId });
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException)
            {
                if (exception is not OperationCanceledException)
                {
                    lock (_avatarStateLock)
                    {
                        playback.Missing.Add(animationId);
                    }
                    DiagnosticsHub.Record("animesh", "Object animation asset load failed.", new
                    {
                        animationId,
                        type = exception.GetType().Name,
                        message = exception.Message,
                    });
                }
            }
            finally
            {
                lock (_avatarStateLock)
                {
                    playback.Loading.Remove(animationId);
                }
            }
        }

        private async Task RebuildAvatarGeometryAsync(
            IReadOnlyList<AvatarGeometryRequest> requests,
            long generation,
            bool isSelf)
        {
            try
            {
                var results = await Task.Run(() =>
                {
                    var completed = new List<AvatarGeometryResult>(requests.Count);
                    foreach (var request in requests)
                    {
                        try
                        {
                            var geometry = SecondLifeAvatarGeometryBuilder.BuildDefault(request.Parameters, request.Options, animationSample: null, request.PhysicsWeights, request.WearableWeights);
                            completed.Add(new AvatarGeometryResult(request, geometry, null));
                        }
                        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
                        {
                            completed.Add(new AvatarGeometryResult(request, null, exception));
                        }
                    }
                    return completed;
                }).ConfigureAwait(false);

                lock (_avatarStateLock)
                {
                    if (_disposed == true || RenderScene.IsCurrentGeneration(generation) == false)
                    {
                        return;
                    }

                    foreach (var result in results)
                    {
                        var request = result.Request;
                        if (result.Error is { } error)
                        {
                            DiagnosticsHub.Record("renderer", "Avatar animation geometry failed.", new { avatarId = request.AvatarId, message = error.Message });
                            Trace.TraceError($"Could not animate avatar {request.AvatarId}: {error}");
                            continue;
                        }
                        if (result.Geometry is not { VertexCount: > 0 } geometry
                            || RenderScene.TryGetObject(request.AvatarId, out _) == false
                            || _avatarAppearanceGeometry.TryGetValue(request.AvatarId, out var current) == false
                            || ReferenceEquals(current, request.PreviousGeometry) == false
                            || _avatarAppearanceParameters.TryGetValue(request.AvatarId, out var parameters) == false
                            || ReferenceEquals(parameters, request.Parameters) == false
                            || _avatarAppearanceOptions.TryGetValue(request.AvatarId, out var options) == false
                            || options != request.Options)
                        {
                            continue;
                        }

                        _avatarAppearanceGeometry[request.AvatarId] = geometry;
                        RenderScene.SetAvatarGeometry(request.AvatarId, geometry);
                        if (isSelf)
                        {
                            Interlocked.Increment(ref _selfAvatarGeometryUpdates);
                        }
                        else
                        {
                            Interlocked.Increment(ref _remoteAvatarGeometryUpdates);
                        }
                    }
                }
            }
            finally
            {
                lock (_avatarStateLock)
                {
                    if (isSelf)
                    {
                        _selfAvatarGeometryBuildInFlight = false;
                    }
                    else
                    {
                        _remoteAvatarGeometryBuildInFlight = false;
                    }
                }
            }
        }

        /// <summary>Enables or disables pose-following for worn attachments; used by diagnostics A/B captures.</summary>
        public void SetAttachmentBonesEnabled(bool enabled)
        {
            _attachmentBonesEnabled = enabled;
        }

        /// <summary>
        /// Forces every physics motion to its maximum effect, like the viewer's physics_test switch, so the
        /// deformation can be exercised live without editing the account's physics wearable.
        /// </summary>
        public void SetPhysicsTestEnabled(bool enabled)
        {
            _physicsTestEnabled = enabled;
        }

        /// <summary>The hair mesh morph inputs for one avatar, for live diagnostics.</summary>
        public IReadOnlyList<AvatarMorphParameterDiagnostic> GetAvatarHairMorphDiagnostics(Guid avatarId)
        {
            lock (_avatarStateLock)
            {
                return GetAvatarHairMorphDiagnosticsCore(avatarId);
            }
        }

        private IReadOnlyList<AvatarMorphParameterDiagnostic> GetAvatarHairMorphDiagnosticsCore(Guid avatarId)
        {
            if (_avatarAppearanceParameters.TryGetValue(avatarId, out var visualParameters) == false)
            {
                return [];
            }

            var definition = SecondLifeAvatarGeometryBuilder.Definition;
            var weights = SecondLifeAvatarGeometryBuilder.DecodeDefaultWeights(
                visualParameters,
                GetAvatarWearableWeights(avatarId));
            var mesh = definition.GetBaseMesh("hairMesh");
            if (mesh is null)
            {
                return [];
            }

            var sex = SecondLifeAvatarGeometryBuilder.ResolveSex(definition, weights);
            var result = new List<AvatarMorphParameterDiagnostic>(mesh.MorphParameters.Count);
            foreach (var morph in mesh.MorphParameters)
            {
                var parameter = definition.GetParameter(morph.Id);
                weights.TryGetValue(morph.Id, out var weight);
                result.Add(new AvatarMorphParameterDiagnostic(
                    morph.Id,
                    morph.Name,
                    weight,
                    parameter?.MinWeight ?? 0,
                    parameter?.MaxWeight ?? 1,
                    parameter?.DefaultWeight ?? 0,
                    parameter is null ? 0 : parameter.EffectiveWeight(weight, sex)));
            }

            return result;
        }

        private IReadOnlyDictionary<int, float>? GetAvatarWearableWeights(Guid avatarId)
        {
            lock (_avatarStateLock)
            {
                return _avatarWearableWeights.TryGetValue(avatarId, out var weights) ? weights : null;
            }
        }

        /// <summary>The number of VisualParam rows last received for one avatar, for live diagnostics.</summary>
        public int GetAvatarVisualParameterCount(Guid avatarId)
        {
            lock (_avatarStateLock)
            {
                return _avatarAppearanceParameters.TryGetValue(avatarId, out var parameters) ? parameters.Length : 0;
            }
        }

        /// <summary>
        /// LLVOAvatar::getHasMissingParts: an avatar stays a cloud while its shape (visual params) or
        /// its head/upper/lower baked textures are missing. RenderUnloadedAvatar draws a default body
        /// instead; the self avatar and the offline fixture always render.
        /// </summary>
        /// <summary>
        /// Mirrors the avatar overlay's Bakes-on-Mesh visibility rule (LLVOAvatar::updateMeshVisibility)
        /// for the parts that carry the blink and hand-pose morphs: true while the classic head (with the
        /// eyelashes) or upper body is still drawn.
        /// </summary>
        private static bool AvatarShowsClassicBody(IReadOnlyList<WorldSceneObject> worn)
        {
            const AvatarBakeMask MorphParts = AvatarBakeMask.Head | AvatarBakeMask.Upper;
            return (WorldAvatarBakeVisibility.ComputeHiddenParts(worn) & MorphParts) != MorphParts;
        }

        private bool IsAvatarAppearanceClouded(Guid avatarId)
        {
            lock (_avatarStateLock)
            {
                return IsAvatarAppearanceCloudedCore(avatarId);
            }
        }

        /// <summary>Diagnostics: which branch of the cloud gate holds an avatar back (null when not clouded).</summary>
        internal string? AvatarCloudReason(Guid avatarId)
        {
            lock (_avatarStateLock)
            {
                if (IsAvatarAppearanceCloudedCore(avatarId) == false)
                {
                    return null;
                }

                if (_avatarCloudOverrides.ContainsKey(avatarId))
                {
                    return "override";
                }

                if (_avatarAppearanceParameters.TryGetValue(avatarId, out var parameters) == false || parameters.Length == 0)
                {
                    return _avatarAppearanceParameters.ContainsKey(avatarId) ? "emptyParameters" : "noParameters";
                }

                if (_avatarAppearanceMaterials.TryGetValue(avatarId, out var materials) == false)
                {
                    return "noMaterials";
                }

                var faces = new[]
                {
                    SecondLifeAvatarGeometryBuilder.HeadMaterialFace,
                    SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace,
                    SecondLifeAvatarGeometryBuilder.LowerBodyMaterialFace,
                };
                foreach (var face in faces)
                {
                    if (IsBakedTextureDefined(materials, face) == false)
                    {
                        return face < materials.Count
                            ? $"undefinedBake face={face} id={materials[face].TextureId}"
                            : $"missingBakeFace face={face} count={materials.Count}";
                    }
                }

                return "bakesDownloading";
            }
        }

        private bool IsAvatarAppearanceCloudedCore(Guid avatarId)
        {
            if (_avatarCloudOverrides.TryGetValue(avatarId, out var overridden) == true)
            {
                return overridden;
            }

            if (_settings.WorldRenderUnloadedAvatars
                || _renderFixtureActive
                || avatarId == _selfId
                || _session.Client is null)
            {
                return false;
            }

            if (_avatarAppearanceParameters.TryGetValue(avatarId, out var parameters) == false
                || parameters.Length == 0)
            {
                return true;
            }

            if (_avatarAppearanceMaterials.TryGetValue(avatarId, out var materials) == false)
            {
                return true;
            }

            if (IsBakedTextureDefined(materials, SecondLifeAvatarGeometryBuilder.HeadMaterialFace) == false
                || IsBakedTextureDefined(materials, SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace) == false
                || IsBakedTextureDefined(materials, SecondLifeAvatarGeometryBuilder.LowerBodyMaterialFace) == false)
            {
                return true;
            }

            // After the first full load only missing parts (above) cloud an avatar again
            // (llvoavatar.cpp:8650-8661): an outfit change or a texture-cache eviction keeps it visible.
            if (_avatarTexturesEverLoaded.Contains(avatarId) == true)
            {
                return false;
            }

            // The first reveal also waits for the bakes to finish downloading, up to
            // MAX_TEXTURE_WAIT_TIME_SEC (60 s), and for the attachments (EvaluateFirstReveal).
            var now = Stopwatch.GetTimestamp();
            if (_avatarCloudFirstSeen.TryGetValue(avatarId, out var firstSeen) == false)
            {
                _avatarCloudFirstSeen[avatarId] = now;
                firstSeen = now;
            }

            var bakesReady = AreAvatarBakedTexturesLoaded(materials) == true
                || Stopwatch.GetElapsedTime(firstSeen, now).TotalSeconds >= CloudTextureWaitSeconds;
            if (EvaluateFirstReveal(avatarId, bakesReady, now, firstSeen) == true)
            {
                return true;
            }

            _avatarTexturesEverLoaded.Add(avatarId);
            _avatarCloudFirstSeen.Remove(avatarId);
            _avatarRevealProgress.Remove(avatarId);
            return false;
        }

        private static bool IsBakedTextureDefined(IReadOnlyList<WorldSurfaceMaterial> materials, int face)
        {
            return face < materials.Count && SecondLifeAvatarTextureIds.IsBakeDefined(materials[face].TextureId);
        }

        /// <summary>True when the three essential avatar bakes are decoded in the scene texture cache.</summary>
        private bool AreAvatarBakedTexturesLoaded(IReadOnlyList<WorldSurfaceMaterial> materials)
        {
            return IsBakedTextureLoaded(materials, SecondLifeAvatarGeometryBuilder.HeadMaterialFace)
                && IsBakedTextureLoaded(materials, SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace)
                && IsBakedTextureLoaded(materials, SecondLifeAvatarGeometryBuilder.LowerBodyMaterialFace);
        }

        private bool IsBakedTextureLoaded(IReadOnlyList<WorldSurfaceMaterial> materials, int face)
        {
            if (face >= materials.Count)
            {
                return false;
            }

            // An invisible or null bake has nothing to download (A3; the official fetch of a null bake
            // fails at once and the avatar renders untextured).
            var textureId = materials[face].TextureId;
            return textureId == SecondLifeAvatarTextureIds.Invisible
                || textureId == Guid.Empty
                || (SecondLifeAvatarTextureIds.IsRenderable(textureId) && RenderScene.TryGetTexture(textureId, out _));
        }

        /// <summary>
        /// Diagnostics: forces (<paramref name="clouded"/> true) or suppresses the loading cloud for
        /// one avatar and updates its scene object so the next overlay build reflects the change.
        /// </summary>
        public void SetAvatarCloudOverride(Guid avatarId, bool clouded)
        {
            if (avatarId == Guid.Empty)
            {
                return;
            }

            lock (_avatarStateLock)
            {
                _avatarCloudOverrides[avatarId] = clouded;
                if (RenderScene.TryGetObject(avatarId, out var avatar) == true
                    && avatar is not null
                    && avatar.Shape == WorldPrimitiveShape.Avatar
                    && avatar.AppearanceLoaded == clouded)
                {
                    RenderScene.AddOrUpdate(avatar with { AppearanceLoaded = clouded == false });
                }

                _avatarCloudState[avatarId] = clouded;
                RefreshNameTagDirectory();
            }
        }

        /// <summary>
        /// LLVOAvatar's ruth timer for one peer: while it stays a cloud, re-request its appearance with the
        /// avatartexturesrequest GenericMessage every 60 s while no visual parameters are known and every
        /// 120 s otherwise (processAvatarAppearance / updateRuthTimer). Loaded avatars clear the timer.
        /// </summary>
        private void UpdateRuthTimerCore(SecondLifeClient client, Guid avatarId, bool clouded, long now)
        {
            if (avatarId == _selfId || clouded == false || _avatarCloudOverrides.ContainsKey(avatarId) == true)
            {
                _avatarRuthTimers.Remove(avatarId);
                return;
            }

            if (_avatarRuthTimers.TryGetValue(avatarId, out var started) == false)
            {
                _avatarRuthTimers[avatarId] = now;
                return;
            }

            var seconds = RuthTimerSeconds(_avatarAppearanceParameters.TryGetValue(avatarId, out var parameters) == true
                && parameters.Length > 0);
            if (now - started < (long)(seconds * Stopwatch.Frequency))
            {
                return;
            }

            _avatarRuthTimers[avatarId] = now;
            Interlocked.Increment(ref _avatarRuthRequests);
            _ = SlSessionService.RequestAvatarTexturesQuietlyAsync(client, avatarId);
        }

        internal static double RuthTimerSeconds(bool hasVisualParameters)
        {
            return hasVisualParameters == true ? RuthLoadingSeconds : RuthNoParametersSeconds;
        }

        /// <summary>
        /// Re-evaluates the loading-cloud state for every scene avatar at ~4 Hz and updates each
        /// changed scene object, so a completed bake download clears the cloud (or the 60 s wait
        /// expires) without another appearance update; the name tag's "Loading" line follows.
        /// </summary>
        private void RefreshCloudAppearanceStates(List<WorldSceneObject> forest, long now)
        {
            lock (_avatarStateLock)
            {
                RefreshCloudAppearanceStatesCore(forest, now);
            }
        }

        private void RefreshCloudAppearanceStatesCore(List<WorldSceneObject> forest, long now)
        {
            if (now - _lastCloudRefreshTimestamp < Stopwatch.Frequency / 4)
            {
                return;
            }

            _lastCloudRefreshTimestamp = now;
            RefreshAvatarLoadStateCore(forest, now);
            var changed = false;
            var client = _session.Client;
            foreach (var avatar in forest)
            {
                if (avatar.Shape != WorldPrimitiveShape.Avatar)
                {
                    continue;
                }

                var clouded = IsAvatarAppearanceClouded(avatar.Id);
                if (avatar.AppearanceLoaded != (clouded == false))
                {
                    // The forest is a snapshot; only flip the flag on the live object so a newer
                    // position or appearance is not overwritten.
                    var live = RenderScene.TryGetObject(avatar.Id, out var current) == true && current is not null
                        ? current
                        : avatar;
                    RenderScene.AddOrUpdate(live with { AppearanceLoaded = clouded == false });
                    _avatarCloudState[avatar.Id] = clouded;
                    changed = true;
                }

                if (client is not null)
                {
                    UpdateRuthTimerCore(client, avatar.Id, clouded, now);
                }
            }

            if (changed == true)
            {
                RefreshNameTagDirectory();
            }
        }

        /// <summary>
        /// Installs the synthetic loading-cloud puff in the scene texture cache once per scene
        /// lifetime; cloud emitters reference its stable id.
        /// </summary>
        private void EnsureCloudParticleTexture()
        {
            if (_cloudParticleTextureApplied == true)
            {
                return;
            }

            RenderScene.ApplyTexture(WorldCloudParticleTexture.Create());
            _cloudParticleTextureApplied = true;
        }

        public long SelfAvatarGeometryUpdateCount => Interlocked.Read(ref _selfAvatarGeometryUpdates);

        public long RemoteAvatarGeometryUpdateCount => Interlocked.Read(ref _remoteAvatarGeometryUpdates);

        /// <summary>
        /// System avatar mesh LOD state: bucket changes since login, the crowd count the tick used, avatars waiting for a
        /// rebuild, and how many avatars sit in each bucket (index 0 = full detail).
        /// </summary>
        public object DescribeAvatarLod()
        {
            lock (_avatarStateLock)
            {
                var histogram = new int[SecondLifeAvatarLod.BucketCount];
                foreach (var bucket in _avatarLodBuckets.Values)
                {
                    histogram[Math.Clamp(bucket, 0, histogram.Length - 1)]++;
                }

                var built = new int[SecondLifeAvatarLod.BucketCount];
                foreach (var options in _avatarAppearanceOptions.Values)
                {
                    built[Math.Clamp(options.LodBucket, 0, built.Length - 1)]++;
                }

                long bodyTriangles = 0;
                long bodyVertices = 0;
                foreach (var geometry in _avatarAppearanceGeometry.Values)
                {
                    bodyTriangles += geometry.TriangleCount;
                    bodyVertices += geometry.VertexCount;
                }

                return new
                {
                    enabled = _avatarLodEnabled,
                    changes = Interlocked.Read(ref _avatarLodChanges),
                    visibleAvatars = _avatarLodVisibleCount,
                    pending = _avatarLodGeometryPending.Count,
                    pixelsPerRadian = _avatarTickRequestPixelsPerRadian,
                    buckets = histogram,
                    builtBuckets = built,
                    bodyTriangles,
                    bodyVertices,
                };
            }
        }

        /// <summary>The last blended animation sample for one avatar, for live diagnostics.</summary>
        public SecondLifeAnimationSample? GetAvatarAnimationSample(Guid avatarId)
        {
            lock (_avatarSampleLock)
            {
                if (_avatarBlendedSamples.TryGetValue(avatarId, out var sample) == false)
                {
                    return null;
                }

                // The tick reuses the sample arrays; hand the diagnostics endpoint an immutable copy.
                return new SecondLifeAnimationSample(
                    (Quaternion?[])sample.Rotations.Clone(),
                    (Vector3?[])sample.Positions.Clone());
            }
        }

        private SecondLifeAnimationSample RentAnimationSampleBuffer(int boneCount)
        {
            if (_animationSampleBufferUsed >= _animationSampleBufferPool.Count)
            {
                _animationSampleBufferPool.Add(new SecondLifeAnimationSample(
                    new Quaternion?[boneCount],
                    new Vector3?[boneCount]));
            }

            return _animationSampleBufferPool[_animationSampleBufferUsed++];
        }

        private SecondLifeAnimationSample GetAvatarBlendedSampleBuffer(Guid avatarId, int boneCount)
        {
            lock (_avatarSampleLock)
            {
                if (_avatarBlendedSamples.TryGetValue(avatarId, out var sample) == true
                    && sample.Rotations.Length == boneCount
                    && sample.Positions.Length == boneCount)
                {
                    return sample;
                }

                var created = new SecondLifeAnimationSample(
                    new Quaternion?[boneCount],
                    new Vector3?[boneCount]);
                _avatarBlendedSamples[avatarId] = created;
                return created;
            }
        }

        private void SetAvatarBlendedSample(Guid avatarId, SecondLifeAnimationSample sample)
        {
            lock (_avatarSampleLock)
            {
                _avatarBlendedSamples[avatarId] = sample;
            }
        }

        /// <summary>The worn-mesh joint overrides last applied to one avatar, for live diagnostics.</summary>
        public SecondLifeJointOverrides? GetAvatarJointOverrides(Guid avatarId)
        {
            lock (_avatarStateLock)
            {
                return _avatarJointOverrides.GetValueOrDefault(avatarId);
            }
        }

        /// <summary>
        /// Runs every active .anm joint constraint for one avatar, mirroring
        /// LLKeyframeMotion::applyConstraints. Chains that move disjoint joints are solved against
        /// one pose and applied in a single rebuild (stand_2's two hands); a chain sharing a joint
        /// with an already-solved chain flushes those rotations first so it sees them, like the
        /// viewer's sequential in-place joint updates. The iteration count follows the viewer's
        /// screen-area heuristic, approximated by camera distance (20 iterations up close, 1 at 40 m).
        /// </summary>
        private (SecondLifeAnimationSample? Blended, SecondLifeSkeletonPose Pose)? ApplyAvatarConstraints(
            WorldSceneObject avatar,
            SecondLifeSkeleton skeleton,
            ReadOnlySpan<byte> parameters,
            IReadOnlyDictionary<int, float>? weightOverrides,
            IReadOnlyDictionary<int, float>? baseWeightOverrides,
            SecondLifeJointOverrides jointOverrides,
            long now,
            float distanceSquared,
            SecondLifeSkeletonPose basePose,
            SecondLifeAnimationSample? baseBlended,
            AvatarPoseBuffers poseBuffers)
        {
            if (_avatarAnimationPlaybacks.TryGetValue(avatar.Id, out var playback) == false
                || ConstraintSolvingEnabled == false)
            {
                return null;
            }

            var pose = basePose;
            var blended = baseBlended;

            var iterationCount = distanceSquared <= 25f
                ? SecondLifeConstraintSolver.MaximumIterations
                : distanceSquared >= 40f * 40f
                    ? SecondLifeConstraintSolver.MinimumIterations
                    : Math.Clamp(
                        (int)(SecondLifeConstraintSolver.MaximumIterations
                            - (MathF.Sqrt(distanceSquared) - 5f) * (SecondLifeConstraintSolver.MaximumIterations - 1) / 35f),
                        SecondLifeConstraintSolver.MinimumIterations,
                        SecondLifeConstraintSolver.MaximumIterations);
            var applied = false;
            // Overrides are accumulated and applied in one pose rebuild when the chains move
            // disjoint joints, which is the common case (e.g. stand_2's two hands). A chain that
            // shares a joint with an unsent chain flushes first, so it sees those rotations.
            // Both collectors are reused across avatars/ticks; this method runs once per avatar
            // every tick, so allocating them here also paid for avatars with no constraints at all.
            var pending = _avatarConstraintPending;
            var pendingJoints = _avatarConstraintPendingJoints;
            pending.Clear();
            pendingJoints.Clear();

            bool Flush(ReadOnlySpan<byte> parameterBytes)
            {
                if (pending.Count == 0)
                {
                    return true;
                }

                if (TryBuildPoseWithRotations(
                    skeleton,
                    blended,
                    parameterBytes,
                    weightOverrides,
                    baseWeightOverrides,
                    jointOverrides,
                    CollectionsMarshal.AsSpan(pending),
                    poseBuffers.Other(pose),
                    poseBuffers,
                    out var constrainedBlended,
                    out var constrainedPose) == false
                    || constrainedPose is null)
                {
                    return false;
                }

                blended = constrainedBlended;
                pose = constrainedPose;
                pending.Clear();
                pendingJoints.Clear();
                return true;
            }

            foreach (var entry in playback.Animations)
            {
                var constraints = entry.Animation.Constraints;
                if (constraints.Count == 0)
                {
                    continue;
                }

                var elapsed = (float)Stopwatch.GetElapsedTime(entry.StartedTimestamp, now).TotalSeconds;
                if (entry.Animation.Loop == false
                    && elapsed > entry.Animation.Duration + entry.Animation.EaseOutDuration)
                {
                    continue;
                }

                var time = entry.Animation.ResolveTime(elapsed);
                for (var index = 0; index < constraints.Count; index++)
                {
                    var constraint = constraints[index];
                    var key = (avatar.Id, entry.Id, index);
                    if (_avatarConstraintStates.TryGetValue(key, out var state) == false)
                    {
                        // The chain must be resolved while the base pose is current; the segment
                        // lengths are fixed from it (llkeyframemotion.cpp initializeConstraint).
                        var animatedNames = entry.Animation.Joints
                            .Select(joint => joint.JointName)
                            .ToHashSet(StringComparer.Ordinal);
                        state = new SecondLifeConstraintRuntime();
                        SecondLifeConstraintSolver.TryInitialize(skeleton, pose, constraint, animatedNames, state);
                        _avatarConstraintStates[key] = state;
                    }

                    if (state.Initialized == false)
                    {
                        continue;
                    }

                    if (pending.Count > 0)
                    {
                        var overlaps = false;
                        foreach (var jointIndex in state.JointIndexes)
                        {
                            if (pendingJoints.Contains(jointIndex))
                            {
                                overlaps = true;
                                break;
                            }
                        }

                        if (overlaps == true && Flush(parameters) == false)
                        {
                            continue;
                        }
                    }

                    var ground = constraint.IsGroundTarget
                        ? SampleAvatarGround(avatar, skeleton, pose, constraint)
                        : null;
                    if (SecondLifeConstraintSolver.TrySolve(
                        skeleton,
                        pose,
                        constraint,
                        state,
                        time,
                        iterationCount,
                        ground,
                        now,
                        out var overrides) == false)
                    {
                        continue;
                    }

                    foreach (var (jointIndex, rotation) in overrides)
                    {
                        pending.Add((jointIndex, rotation));
                        pendingJoints.Add(jointIndex);
                    }

                    applied = true;
                }
            }

            if (applied == false || Flush(parameters) == false)
            {
                return null;
            }

            if (blended is not null)
            {
                SetAvatarBlendedSample(avatar.Id, blended);
            }

            return (blended, pose);
        }

        /// <summary>
        /// Samples the land under a ground-target constraint's source volume. The pose frame is the
        /// avatar-local Second Life frame, so the volume is lifted through the avatar's region
        /// transform, the height field is sampled around it, and the result is brought back into the
        /// pose frame (the solver works in avatar-local space).
        /// </summary>
        private SecondLifeGroundTarget? SampleAvatarGround(
            WorldSceneObject avatar,
            SecondLifeSkeleton skeleton,
            SecondLifeSkeletonPose pose,
            SecondLifeAnimationConstraint constraint)
        {
            if (SecondLifeConstraintChain.TryFindVolume(skeleton, constraint.SourceVolume, out var volumeBone) == false)
            {
                return null;
            }

            var local = SecondLifeConstraintChain.VolumePosition(pose, volumeBone, constraint.SourceOffset);
            var rotation = Quaternion.Normalize(avatar.Rotation);
            var region = avatar.Position + Vector3.Transform(local, rotation);
            if (RenderScene.TryGetLandHeight(region.X, region.Y, out var height) == false)
            {
                return null;
            }

            var normal = LandNormalAt(region.X, region.Y, height);
            var inverse = Quaternion.Inverse(rotation);
            return new SecondLifeGroundTarget(
                Vector3.Transform(new Vector3(region.X, region.Y, height) - avatar.Position, inverse),
                Vector3.Normalize(Vector3.Transform(normal, inverse)));
        }

        /// <summary>
        /// Applies the POINTAT editing pose to one avatar: target resolution, LLEditingMotion's 0.1 s
        /// target-lag half-life, the 0.5 s ease-out when the hint disappears, and the left-arm solve.
        /// Returns true when the returned sample/pose replace the base ones.
        /// </summary>
        private bool ApplyAvatarPointAtPose(
            WorldSceneObject avatar,
            SecondLifeSkeleton skeleton,
            SecondLifeSkeletonPose basePose,
            SecondLifeSkeletonPose targetPose,
            AvatarPoseBuffers poseBuffers,
            SecondLifeAnimationSample? blended,
            ReadOnlySpan<byte> parameters,
            IReadOnlyDictionary<int, float>? weightOverrides,
            IReadOnlyDictionary<int, float>? baseWeightOverrides,
            SecondLifeJointOverrides jointOverrides,
            long now,
            out SecondLifeAnimationSample? resultBlended,
            out SecondLifeSkeletonPose? resultPose)
        {
            resultBlended = blended;
            resultPose = null;
            var avatarId = avatar.Id;
            var hasHint = _avatarPointAt.TryGetValue(avatarId, out var pointAt);
            var targetLocal = Vector3.Zero;
            var resolved = hasHint && TryResolvePointAtTarget(avatar, pointAt!, out targetLocal);
            if (hasHint && resolved == false)
            {
                // The official unpack also drops the pose when the target object is not in the
                // receiver's object list (llhudeffectpointat.cpp); the editing motion then eases out.
                _avatarPointAtFailure[avatarId] = "target-missing";
            }
            else if (hasHint == false)
            {
                _avatarPointAtFailure.Remove(avatarId);
            }

            if (resolved)
            {
                if (_avatarPointAtBlends.TryGetValue(avatarId, out var activeBlend) == false)
                {
                    activeBlend = new AvatarPointAtBlend();
                    _avatarPointAtBlends[avatarId] = activeBlend;
                }

                activeBlend.EaseOutStarted = 0;
                var deltaSeconds = activeBlend.HasSmoothTarget && activeBlend.LastTargetTimestamp != 0
                    ? (float)Stopwatch.GetElapsedTime(activeBlend.LastTargetTimestamp, now).TotalSeconds
                    : 0f;
                var interpolant = SecondLifeEditingMotion.SmoothingInterpolant(0.1f, deltaSeconds);
                activeBlend.SmoothTarget = activeBlend.HasSmoothTarget
                    ? Vector3.Lerp(activeBlend.SmoothTarget, targetLocal, interpolant)
                    : targetLocal;
                activeBlend.HasSmoothTarget = true;
                activeBlend.LastTargetTimestamp = now;

                if (SecondLifeEditingMotion.TrySolvePointAt(skeleton, basePose, activeBlend.SmoothTarget, out var solved) == false)
                {
                    _avatarPointAtFailure[avatarId] = "solve-failed";
                    return false;
                }

                activeBlend.HasSolved = true;
                activeBlend.ShoulderIndex = solved.ShoulderIndex;
                activeBlend.ElbowIndex = solved.ElbowIndex;
                activeBlend.WristIndex = solved.WristIndex;
                activeBlend.Shoulder = solved.ShoulderRotation;
                activeBlend.Elbow = solved.ElbowRotation;
                activeBlend.Wrist = solved.WristRotation;
                _avatarPointAtSolved.Add(avatarId);
                _avatarPointAtFailure.Remove(avatarId);
                return TryBuildPointAtPose(
                    skeleton,
                    blended,
                    parameters,
                    weightOverrides,
                    baseWeightOverrides,
                    jointOverrides,
                    solved.ShoulderIndex,
                    solved.ElbowIndex,
                    solved.WristIndex,
                    solved.ShoulderRotation,
                    solved.ElbowRotation,
                    solved.WristRotation,
                    targetPose,
                    poseBuffers,
                    out resultBlended,
                    out resultPose);
            }

            // No active hint (or its target left the scene): LLEditingMotion eases out over 0.5 s.
            // Blend the last solve toward the current animated rotations with the cubic step.
            if (_avatarPointAtBlends.TryGetValue(avatarId, out var easing) == false || easing.HasSolved == false)
            {
                return false;
            }

            if (easing.EaseOutStarted == 0)
            {
                easing.EaseOutStarted = now;
            }

            var elapsed = (float)Stopwatch.GetElapsedTime(easing.EaseOutStarted, now).TotalSeconds;
            if (elapsed >= 0.5f)
            {
                _avatarPointAtBlends.Remove(avatarId);
                _avatarPointAtSolved.Remove(avatarId);
                return false;
            }

            var weight = 1f - SecondLifeEditingMotion.CubicStep(elapsed / 0.5f);
            var shoulder = Quaternion.Slerp(BaseJointRotation(blended, skeleton, easing.ShoulderIndex), easing.Shoulder, weight);
            var elbow = Quaternion.Slerp(BaseJointRotation(blended, skeleton, easing.ElbowIndex), easing.Elbow, weight);
            var wrist = Quaternion.Slerp(BaseJointRotation(blended, skeleton, easing.WristIndex), easing.Wrist, weight);
            return TryBuildPointAtPose(
                skeleton,
                blended,
                parameters,
                weightOverrides,
                baseWeightOverrides,
                jointOverrides,
                easing.ShoulderIndex,
                easing.ElbowIndex,
                easing.WristIndex,
                shoulder,
                elbow,
                wrist,
                targetPose,
                poseBuffers,
                out resultBlended,
                out resultPose);
        }

        /// <summary>Resolves a stored point-at hint into the avatar's local pose space.</summary>
        private bool TryResolvePointAtTarget(WorldSceneObject avatar, AvatarPointAtState pointAt, out Vector3 targetLocal)
        {
            targetLocal = default;
            if (RenderScene.TryGetObject(pointAt.TargetId, out var target) == false || target is null)
            {
                return false;
            }

            var targetRotation = target.Rotation.LengthSquared() < 0.000001f
                ? Quaternion.Identity
                : Quaternion.Normalize(target.Rotation);
            var targetPosition = target.Position;
            if (target.Shape == WorldPrimitiveShape.Avatar)
            {
                // LLHUDEffectPointAt aims at the target avatar's head joint.
                targetPosition += new Vector3(0f, 0f, AvatarPointAtHeadHeight);
            }

            var targetScene = targetPosition + Vector3.Transform(pointAt.LocalOffset, targetRotation);
            var avatarRotation = avatar.Rotation.LengthSquared() < 0.000001f
                ? Quaternion.Identity
                : Quaternion.Normalize(avatar.Rotation);
            targetLocal = Vector3.Transform(targetScene - avatar.Position, Quaternion.Conjugate(avatarRotation));
            return float.IsFinite(targetLocal.X) && float.IsFinite(targetLocal.Y) && float.IsFinite(targetLocal.Z);
        }

        /// <summary>
        /// Resolves a LOOK_AT target into an avatar-root-local direction from the head. An object
        /// target uses its render position plus the local offset rotated by its orientation, with
        /// mouselook/freelook offsets absolute (llhudeffectlookat.cpp:654-705); a targetless effect
        /// stores a region-space position instead.
        /// </summary>
        private bool TryResolveLookAtDirection(WorldSceneObject avatar, out Vector3 direction)
        {
            direction = default;
            if (_avatarLookAt.TryGetValue(avatar.Id, out var lookAt) == false)
            {
                return false;
            }

            Vector3 targetPosition;
            if (lookAt.TargetId != Guid.Empty)
            {
                if (RenderScene.TryGetObject(lookAt.TargetId, out var target) == false || target is null)
                {
                    return false;
                }

                var targetRotation = target.Rotation.LengthSquared() < 0.000001f
                    ? Quaternion.Identity
                    : Quaternion.Normalize(target.Rotation);
                if (lookAt.TargetType is SimMessages.LookAtTargetMouselook or SimMessages.LookAtTargetFreeLook)
                {
                    // Mouselook and freelook target offsets are absolute, not object-local.
                    targetRotation = Quaternion.Identity;
                }

                targetPosition = target.Position;
                if (target.Shape == WorldPrimitiveShape.Avatar)
                {
                    // LLHUDEffectLookAt aims at the target avatar's head joint.
                    targetPosition += new Vector3(0f, 0f, AvatarPointAtHeadHeight);
                }

                targetPosition += Vector3.Transform(lookAt.Offset, targetRotation);
            }
            else
            {
                targetPosition = lookAt.Offset;
            }

            var headPosition = avatar.Position + new Vector3(0f, 0f, AvatarPointAtHeadHeight);
            var delta = targetPosition - headPosition;
            var avatarRotation = avatar.Rotation.LengthSquared() < 0.000001f
                ? Quaternion.Identity
                : Quaternion.Normalize(avatar.Rotation);
            direction = Vector3.Transform(delta, Quaternion.Conjugate(avatarRotation));
            return float.IsFinite(direction.X) && float.IsFinite(direction.Y) && float.IsFinite(direction.Z);
        }

        /// <summary>
        /// Applies the LLHeadRotMotion look-at pose for an avatar with a LOOK_AT row, composing with
        /// the point-at arm overrides, and eases the head back to the body for
        /// <see cref="LookAtFadeOutSeconds"/> after the row clears. Returns false when there is
        /// nothing to pose so the tick skips the extra pose rebuild.
        /// </summary>
        private bool ApplyAvatarLookAtPose(
            WorldSceneObject avatar,
            SecondLifeSkeleton skeleton,
            SecondLifeSkeletonPose basePose,
            SecondLifeSkeletonPose targetPose,
            AvatarPoseBuffers poseBuffers,
            SecondLifeAnimationSample? blended,
            ReadOnlySpan<byte> parameters,
            IReadOnlyDictionary<int, float>? weightOverrides,
            IReadOnlyDictionary<int, float>? baseWeightOverrides,
            SecondLifeJointOverrides jointOverrides,
            long now,
            out SecondLifeAnimationSample? resultBlended,
            out SecondLifeSkeletonPose? resultPose)
        {
            resultBlended = blended;
            resultPose = null;
            var avatarId = avatar.Id;
            var hasTarget = TryResolveLookAtDirection(avatar, out var direction);
            if (hasTarget == false)
            {
                if (_avatarLookAtFadeOuts.TryGetValue(avatarId, out var fadeStart) == false)
                {
                    _avatarHeadMotions.Remove(avatarId);
                    return false;
                }

                if (Stopwatch.GetElapsedTime(fadeStart, now).TotalSeconds >= LookAtFadeOutSeconds)
                {
                    _avatarLookAtFadeOuts.Remove(avatarId);
                    _avatarHeadMotions.Remove(avatarId);
                    return false;
                }

                // A zero direction makes the solver face along the pelvis, easing the head back.
                direction = Vector3.Zero;
            }
            else
            {
                _avatarLookAtFadeOuts.Remove(avatarId);
            }

            if (_avatarHeadMotions.TryGetValue(avatarId, out var state) == false)
            {
                state = new SecondLifeHeadMotionState();
                _avatarHeadMotions[avatarId] = state;
            }

            var deltaSeconds = state.LastTimestamp == 0
                ? 1f / 30f
                : (float)Stopwatch.GetElapsedTime(state.LastTimestamp, now).TotalSeconds;
            state.LastTimestamp = now;
            if (SecondLifeHeadMotion.TrySolve(skeleton, basePose, direction, deltaSeconds, state, out var solved) == false)
            {
                return false;
            }

            if (_avatarEyeMotions.TryGetValue(avatarId, out var eyeState) == false)
            {
                eyeState = new SecondLifeEyeMotionState();
                _avatarEyeMotions[avatarId] = eyeState;
            }

            // The eyes rotate in head-local space, so aim them with the head orientation the head
            // override just produced rather than the pre-look-at animated head.
            var torsoParentIndex = skeleton.Bones[solved.TorsoIndex].ParentIndex;
            var torsoParentWorld = torsoParentIndex >= 0 ? basePose.WorldRotations[torsoParentIndex] : Matrix4x4.Identity;
            var torsoWorld = Matrix4x4.CreateFromQuaternion(solved.TorsoRotation) * torsoParentWorld;
            var neckParentIndex = skeleton.Bones[solved.NeckIndex].ParentIndex;
            var chestWorld = basePose.LocalRotations[neckParentIndex] * torsoWorld;
            var neckWorld = Matrix4x4.CreateFromQuaternion(solved.NeckRotation) * chestWorld;
            var headWorld = Quaternion.CreateFromRotationMatrix(
                Matrix4x4.CreateFromQuaternion(solved.HeadRotation) * neckWorld);

            Span<(int Index, Quaternion Rotation)> overrides = stackalloc (int, Quaternion)[7];
            overrides[0] = (solved.TorsoIndex, solved.TorsoRotation);
            overrides[1] = (solved.NeckIndex, solved.NeckRotation);
            overrides[2] = (solved.HeadIndex, solved.HeadRotation);
            var overrideCount = 3;
            if (SecondLifeEyeMotion.TrySolve(skeleton, basePose, direction, headWorld, deltaSeconds, eyeState, out var eyes) == true)
            {
                overrides[3] = (eyes.LeftEyeIndex, eyes.LeftEyeRotation);
                overrides[4] = (eyes.RightEyeIndex, eyes.RightEyeRotation);
                overrides[5] = (eyes.AltLeftEyeIndex, eyes.AltLeftEyeRotation);
                overrides[6] = (eyes.AltRightEyeIndex, eyes.AltRightEyeRotation);
                overrideCount = 7;
            }

            return TryBuildPoseWithRotations(
                skeleton,
                blended,
                parameters,
                weightOverrides,
                baseWeightOverrides,
                jointOverrides,
                overrides[..overrideCount],
                targetPose,
                poseBuffers,
                out resultBlended,
                out resultPose);
        }

        private static Quaternion BaseJointRotation(
            SecondLifeAnimationSample? blended,
            SecondLifeSkeleton skeleton,
            int boneIndex)
        {
            if (blended?.RotationFor(boneIndex) is { } rotation)
            {
                return Quaternion.Normalize(rotation);
            }

            var rest = Quaternion.CreateFromRotationMatrix(SecondLifeSkeleton.CreateRotation(skeleton.Bones[boneIndex].RotationDegrees));
            return Quaternion.Normalize(rest);
        }

        private bool TryBuildPointAtPose(
            SecondLifeSkeleton skeleton,
            SecondLifeAnimationSample? blended,
            ReadOnlySpan<byte> parameters,
            IReadOnlyDictionary<int, float>? weightOverrides,
            IReadOnlyDictionary<int, float>? baseWeightOverrides,
            SecondLifeJointOverrides jointOverrides,
            int shoulderIndex,
            int elbowIndex,
            int wristIndex,
            Quaternion shoulder,
            Quaternion elbow,
            Quaternion wrist,
            SecondLifeSkeletonPose targetPose,
            AvatarPoseBuffers poseBuffers,
            out SecondLifeAnimationSample? resultBlended,
            out SecondLifeSkeletonPose? resultPose)
        {
            return TryBuildPoseWithRotations(
                skeleton,
                blended,
                parameters,
                weightOverrides,
                baseWeightOverrides,
                jointOverrides,
                [
                    (shoulderIndex, shoulder),
                    (elbowIndex, elbow),
                    (wristIndex, wrist),
                ],
                targetPose,
                poseBuffers,
                out resultBlended,
                out resultPose);
        }

        /// <summary>
        /// Rebuilds the animation sample and pose with extra joint rotations on top of the current
        /// sample. The point-at arm overrides and the look-at torso/neck/head overrides both go
        /// through here so one tick rebuilds the pose once.
        /// </summary>
        private bool TryBuildPoseWithRotations(
            SecondLifeSkeleton skeleton,
            SecondLifeAnimationSample? blended,
            ReadOnlySpan<byte> parameters,
            IReadOnlyDictionary<int, float>? weightOverrides,
            IReadOnlyDictionary<int, float>? baseWeightOverrides,
            SecondLifeJointOverrides jointOverrides,
            ReadOnlySpan<(int Index, Quaternion Rotation)> overrides,
            SecondLifeSkeletonPose targetPose,
            AvatarPoseBuffers poseBuffers,
            out SecondLifeAnimationSample? resultBlended,
            out SecondLifeSkeletonPose? resultPose)
        {
            if (blended is not null)
            {
                // Constraints, point-at and look-at overrides compose on the per-avatar output
                // sample; applying them in place avoids reallocating two bone-sized arrays for
                // every constraint flush/look-at rebuild at 30 Hz. Diagnostics copies under the
                // same lock.
                lock (_avatarSampleLock)
                {
                    foreach (var (index, rotation) in overrides)
                    {
                        blended.Rotations[index] = rotation;
                    }
                }

                resultBlended = blended;
            }
            else
            {
                // Reuse the per-avatar override sample when there is no animation blend to mutate.
                lock (_avatarSampleLock)
                {
                    var sample = poseBuffers.RentOverrideSample(skeleton.Bones.Count);
                    foreach (var (index, rotation) in overrides)
                    {
                        sample.Rotations[index] = rotation;
                    }

                    resultBlended = sample;
                }
            }

            SecondLifeAvatarGeometryBuilder.BuildPoseDefaultInto(
                targetPose,
                parameters,
                resultBlended,
                weightOverrides: weightOverrides,
                baseWeightOverrides: baseWeightOverrides,
                jointOverrides: jointOverrides);
            resultPose = targetPose;
            return true;
        }

        /// <summary>
        /// LLVOAvatar::reloadAvatar: restart the avatar's baked and attachment texture fetches and
        /// rebuild its body from the last appearance. Self is excluded, as the official early-returns.
        /// </summary>
        public void ReloadAvatar(Guid avatarId)
        {
            var client = _session.Client;
            if (client is null || avatarId == Guid.Empty || avatarId == _selfId)
            {
                return;
            }

            if (RenderScene.TryGetObject(avatarId, out var avatar) == false
                || avatar is null
                || avatar.Shape != WorldPrimitiveShape.Avatar)
            {
                return;
            }

            var forest = new List<WorldSceneObject>();
            RenderScene.CaptureAvatarForest(forest);
            var targets = new List<WorldSceneObject> { avatar };
            foreach (var candidate in forest)
            {
                if (candidate.Id == avatarId
                    || candidate.Id == _selfId
                    || candidate.ParentLocalId == 0
                    || RenderScene.HasAvatarAncestor(candidate.Id, avatarId) == false)
                {
                    continue;
                }

                targets.Add(candidate);
            }

            var textures = TexturesOf(targets);
            var forgotten = RestartTextures(client, targets, textures, alsoFromDisk: false);

            // Rebuild the body and its morphs from the still-cached appearance on the next animation tick.
            lock (_avatarStateLock)
            {
                _avatarPhysicsGeometryPending.Add(avatarId);
            }
            DiagnosticsHub.Record("avatar-reload", "Avatar textures restarted.", new
            {
                avatarId,
                objects = targets.Count,
                textures = textures.Count,
                forgotten,
            });
        }

        private static HashSet<Guid> TexturesOf(IReadOnlyList<WorldSceneObject> targets)
        {
            var textures = new HashSet<Guid>();
            foreach (var worldObject in targets)
            {
                foreach (var face in worldObject.FaceMaterials)
                {
                    AddTexture(face.TextureId);
                    AddTexture(face.NormalTextureId);
                    AddTexture(face.SpecularTextureId);
                    AddTexture(face.PbrMetallicRoughnessTextureId);
                    AddTexture(face.PbrEmissiveTextureId);
                    AddTexture(face.OcclusionTextureId);
                }
            }

            return textures;

            void AddTexture(Guid textureId)
            {
                if (textureId != Guid.Empty)
                {
                    textures.Add(textureId);
                }
            }
        }

        /// <summary>Drops the textures of these objects and asks for them again.</summary>
        /// <returns>How many of them were in the scene.</returns>
        private int RestartTextures(SecondLifeClient client, IReadOnlyList<WorldSceneObject> targets, IReadOnlyCollection<Guid> textures, bool alsoFromDisk)
        {
            var forgotten = 0;
            foreach (var textureId in textures)
            {
                if (RenderScene.ForgetTexture(textureId) == true)
                {
                    forgotten++;
                }

                _worldTextureAssets.Forget(textureId, alsoFromDisk);
            }

            // Re-queue now for a prompt reload; the missing-texture sweep would also catch these.
            foreach (var worldObject in targets)
            {
                QueueRenderAssets(client, worldObject);
            }

            return forgotten;
        }

        /// <summary>Diagnostics: loads (or returns the cached) .anm asset for inspection via GET /animation.</summary>
        public Task<SecondLifeAnimation?> GetAnimationAsync(Guid animationId, CancellationToken cancellationToken = default)
        {
            return Client is { } client
                ? _worldAnimations.GetAsync(client, animationId, cancellationToken)
                : Task.FromResult<SecondLifeAnimation?>(null);
        }

        /// <summary>
        /// Diagnostics: the last composed skeleton pose for one avatar (animation + point-at blend), or
        /// the list of avatars with a pose when no id is given. GET /skeleton exposes this so an agent
        /// can inspect joint positions/rotations and attachment anchors without a capture.
        /// </summary>
        public object CaptureAvatarSkeleton(Guid avatarId)
        {
            lock (_avatarStateLock)
            {
                return CaptureAvatarSkeletonCore(avatarId);
            }
        }

        private object CaptureAvatarSkeletonCore(Guid avatarId)
        {
            if (avatarId == Guid.Empty)
            {
                return new
                {
                    available = false,
                    avatars = _avatarSkeletonPoses.Keys
                        .Select(id => new { avatarId = id, self = id == _selfId })
                        .OrderByDescending(row => row.self)
                        .ThenBy(row => row.avatarId)
                        .ToArray(),
                };
            }

            if (_avatarSkeletonPoses.TryGetValue(avatarId, out var pose) == false)
            {
                return new
                {
                    available = false,
                    avatarId,
                };
            }

            var skeleton = SecondLifeAvatarGeometryBuilder.Skeleton;
            var bones = new object[skeleton.Bones.Count];
            for (var index = 0; index < bones.Length; index++)
            {
                var worldRotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(pose.WorldRotations[index]));
                var localRotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(pose.LocalRotations[index]));
                var worldPosition = pose.WorldPositions[index];
                var localPosition = pose.LocalPositions[index];
                var scale = pose.LocalScales[index];
                bones[index] = new
                {
                    index,
                    name = skeleton.Bones[index].Name,
                    parent = skeleton.Bones[index].ParentIndex,
                    position = new[] { worldPosition.X, worldPosition.Y, worldPosition.Z },
                    rotation = new[] { worldRotation.X, worldRotation.Y, worldRotation.Z, worldRotation.W },
                    localPosition = new[] { localPosition.X, localPosition.Y, localPosition.Z },
                    localRotation = new[] { localRotation.X, localRotation.Y, localRotation.Z, localRotation.W },
                    scale = new[] { scale.X, scale.Y, scale.Z },
                };
            }

            return new
            {
                available = true,
                avatarId,
                self = avatarId == _selfId,
                boneCount = bones.Length,
                handPose = _avatarHandPoses.GetValueOrDefault(avatarId, DefaultHandPose),
                handPoseName = HandPoseName(_avatarHandPoses.GetValueOrDefault(avatarId, DefaultHandPose)),
                pointAt = _avatarPointAt.TryGetValue(avatarId, out var pointAt)
                    ? new
                    {
                        targetId = pointAt.TargetId,
                        offset = new[] { pointAt.LocalOffset.X, pointAt.LocalOffset.Y, pointAt.LocalOffset.Z },
                        targetType = pointAt.TargetType,
                    }
                    : null,
                bones,
            };
        }

        /// <summary>Driven physics morph weights for one avatar, for live diagnostics.</summary>
        public IReadOnlyDictionary<int, float> GetAvatarPhysicsDrivenWeights(Guid avatarId)
        {
            lock (_avatarStateLock)
            {
                return _avatarPhysics.TryGetValue(avatarId, out var physics) == true && physics.HasDrivenWeights
                    ? physics.DrivenWeights
                    : s_emptyPhysicsWeights;
            }
        }

        private static void CollectAttachmentTransforms(
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId,
            WorldSceneObject avatar,
            SecondLifeSkeletonPose pose,
            SecondLifeJointOverrides jointOverrides,
            Dictionary<Guid, Matrix4x4> transforms,
            Dictionary<Guid, Matrix4x4>? localTransforms,
            IReadOnlyList<WorldSceneObject> wornObjects)
        {
            var avatarTransform = SecondLifeCoordinates.ResolveObjectTransform(avatar, objectsByLocalId);
            foreach (var worldObject in wornObjects)
            {
                if (worldObject.AttachmentPoint == 0 || worldObject.ParentLocalId != avatar.LocalId)
                {
                    continue;
                }

                var attachmentPoint = SecondLifeAvatarGeometryBuilder.GetAttachmentPoint(worldObject.AttachmentPoint);
                if (attachmentPoint is null)
                {
                    continue;
                }

                var local = WorldAttachmentTransforms.Compose(worldObject, attachmentPoint, pose, Matrix4x4.Identity, jointOverrides);
                transforms[worldObject.Id] = local * avatarTransform;
                if (localTransforms is not null)
                {
                    localTransforms[worldObject.Id] = local;
                }
            }
        }

        /// <summary>The avatar's joint overrides, built again only when a worn rigged mesh came, left or changed.</summary>
        private SecondLifeJointOverrides GetAvatarJointOverrides(
            Guid avatarId,
            IReadOnlyList<WorldSceneObject> worn,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId)
        {
            var isKnown = _avatarJointOverrides.TryGetValue(avatarId, out var known)
                & _avatarJointOverrideSignatures.TryGetValue(avatarId, out var last);
            if (isKnown && last.ForestCapture == _groupedForestCapture)
            {
                return known!;
            }

            var signature = JointOverrideSignature(worn, objectsByLocalId);
            if (isKnown == false || last.Signature != signature)
            {
                known = CollectAvatarJointOverrides(worn, objectsByLocalId);
                _avatarJointOverrides[avatarId] = known;
            }

            _avatarJointOverrideSignatures[avatarId] = (signature, _groupedForestCapture);
            return known!;
        }

        /// <summary>
        /// Gathers the joint overrides of every loaded rigged mesh in the avatar's worn linksets, like
        /// LLVOAvatar::rebuildAttachmentOverrides. Meshes still loading contribute nothing until their skin arrives.
        /// </summary>
        private static SecondLifeJointOverrides CollectAvatarJointOverrides(
            IReadOnlyList<WorldSceneObject> wornObjects,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId)
        {
            var meshes = new List<(Guid MeshId, WorldMeshSkin Skin)>();
            foreach (var worldObject in wornObjects)
            {
                if (worldObject.Geometry?.Skin is not { } skin
                    || worldObject.GeometryAssetId == Guid.Empty
                    || IsInWornAnimatedLinkset(worldObject, objectsByLocalId))
                {
                    continue;
                }

                meshes.Add((worldObject.GeometryAssetId, skin));
            }

            return SecondLifeJointOverrides.Build(SecondLifeAvatarGeometryBuilder.Definition, meshes);
        }

        /// <summary>
        /// FNV-1a over the worn rigged-mesh inputs (asset id and skin reference) the joint overrides are
        /// built from. An unchanged signature means the previous override instance is still exact.
        /// </summary>
        private static ulong JointOverrideSignature(
            IReadOnlyList<WorldSceneObject> wornObjects,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId)
        {
            var hash = 14695981039346656037UL;
            foreach (var worldObject in wornObjects)
            {
                if (worldObject.Geometry?.Skin is not { } skin
                    || worldObject.GeometryAssetId == Guid.Empty
                    || IsInWornAnimatedLinkset(worldObject, objectsByLocalId))
                {
                    continue;
                }

                hash = (hash ^ (ulong)worldObject.GeometryAssetId.GetHashCode()) * 1099511628211UL;
                hash = (hash ^ (ulong)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(skin)) * 1099511628211UL;
            }

            return hash;
        }

        /// <summary>
        /// An attached animated object's meshes affect only its own control avatar, never the wearer's joints
        /// (LLVOAvatar::rebuildAttachmentOverrides, llvoavatar.cpp:6723-6727). The flag lives on the linkset root
        /// (LLVOVolume::isAnimatedObject reads the root). Worn linksets are one level deep: a child's parent is the root,
        /// and the root's parent is the avatar. Only rigged objects reach this.
        /// </summary>
        internal static bool IsInWornAnimatedLinkset(WorldSceneObject worldObject, IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId) =>
            objectsByLocalId.TryGetValue(worldObject.ParentLocalId, out var parent) && parent.Shape != WorldPrimitiveShape.Avatar
                ? parent.IsAnimatedMesh
                : worldObject.IsAnimatedMesh;

        private static void CollectAttachmentSkinPalettes(
            SecondLifeSkeletonPose pose,
            IReadOnlyList<WorldSceneObject> wornObjects,
            Dictionary<Guid, Matrix4x4[]> palettes)
        {
            var skeleton = SecondLifeAvatarGeometryBuilder.Skeleton;
            foreach (var worldObject in wornObjects)
            {
                var geometry = worldObject.Geometry;
                if (geometry?.Skin is not { } skin || geometry.SkinWeights is null)
                {
                    continue;
                }

                palettes[worldObject.Id] = WorldMeshSkinPalette.Build(skeleton, skin, pose);
            }
        }

        private static void ResolveAttachmentChildren(
            IReadOnlyList<WorldSceneObject> objects,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId,
            Dictionary<Guid, Matrix4x4> transforms,
            Dictionary<Guid, Matrix4x4>? localTransforms = null)
        {
            WorldAttachmentTransforms.ResolveChildren(objects, objectsByLocalId, transforms, localTransforms);
        }

        private void RefreshRenderObjects()
        {
            var client = _session.Client;
            var location = client?.Avatar.Location;
            if (client is null || location is null)
            {
                return;
            }

            var observed = IsTextOnly ? [] : client.Objects.GetObserved();
            var objects = observed
                .Where(worldObject => worldObject.RegionHandle == location.RegionHandle)
                .Select(worldObject => ToRenderObject(worldObject, client.Objects.GetMaterialOverride(worldObject.RegionHandle, worldObject.LocalId)))
                .Where(worldObject => worldObject is not null)
                .Cast<WorldSceneObject>()
                .ToDictionary(worldObject => worldObject.Id);
            foreach (var avatar in RenderScene.Capture().Objects.Where(worldObject => worldObject.Shape == WorldPrimitiveShape.Avatar))
            {
                objects[avatar.Id] = avatar;
            }

            var renderObjects = objects.Values.ToArray();
            lock (_avatarStateLock)
            {
                _avatarSessionEpoch++;
                RenderScene.ReplaceObjects(renderObjects);
            }
            foreach (var worldObject in renderObjects)
            {
                QueueRenderAssets(client, worldObject);
                if (worldObject.IsAnimatedMesh)
                {
                    TrackAnimatedMeshRoot(worldObject);
                }
            }

            RefreshTerrainMaterial(client);
            // Login's first full snapshot; crossings are handled immediately by HandleRegionEntered,
            // which also knows whether the entry is a walk (5 s blend) or a teleport (1 s blend).
            RefreshRenderEnvironmentRegion(client, location.RegionHandle);
        }

        /// <summary>Takes an object or avatar out of the scene, and out of the caches that would keep its meshes and materials.</summary>
        private void RemoveFromRenderScene(Guid id)
        {
            RenderScene.Remove(id);
            _renderMaterialCache.Remove(id);
            _textureDemandPositions.Remove(id);
        }

        /// <summary>
        /// A scan takes several frames, and adds an object again that left the scene meanwhile. The next one finds it here.
        /// </summary>
        private void ForgetUnscannedPositions(Dictionary<uint, WorldSceneObject> scanned)
        {
            foreach (var (id, position) in _textureDemandPositions)
            {
                if (scanned.TryGetValue(position.WorldObject.LocalId, out var worldObject) == false || worldObject.Id != id)
                {
                    // Removing while walking is allowed for a Dictionary
                    _textureDemandPositions.Remove(id);
                }
            }
        }

        private void HandleRenderObjectChanged(ObjectChangedEvent changed)
        {
            ObserveObjectSound(changed);
            var location = _session.Client?.Avatar.Location;
            if (changed.Change == SceneChange.Removed)
            {
                RemoveFromRenderScene(changed.Object.Id);
                return;
            }
            if (location is null || IsTextOnly)
            {
                return;
            }

            // Objects from the eight adjacent regions are streamed through child agents and belong in the
            // scene too: shift them from their own region frame into the current region's frame so the
            // border view shows the neighbouring region's contents. Updates from unknown/farther regions
            // are still ignored.
            if (TryGetRenderOffset(changed.Object.RegionHandle, location.RegionHandle, out var regionOffset) == false)
            {
                return;
            }

            // Cost attribution for the login/streaming object flood: material decode, scene apply and
            // asset queueing are separate phases with their own time/allocations, accumulated into
            // /status timers until resetPerformance.
            var decodeStarted = Stopwatch.GetTimestamp();
            var decodeAllocated = GC.GetAllocatedBytesForCurrentThread();
            var materialOverride = _session.Client?.Objects.GetMaterialOverride(changed.Object.RegionHandle, changed.Object.LocalId);
            var renderObject = ToRenderObject(changed.Object, materialOverride, regionOffset);
            var decodeMicroseconds = (long)Stopwatch.GetElapsedTime(decodeStarted).TotalMicroseconds;
            var decodeBytes = GC.GetAllocatedBytesForCurrentThread() - decodeAllocated;
            if (renderObject is null)
            {
                RemoveFromRenderScene(changed.Object.Id);
                return;
            }

            var applyStarted = Stopwatch.GetTimestamp();
            var applyAllocated = GC.GetAllocatedBytesForCurrentThread();
            // Terse movement updates arrive tens of times per second per object. Geometry and textures do
            // not change with a transform, so skip the asset queues entirely for those updates.
            var motionOnly = RenderScene.IsMotionOnlyUpdate(renderObject.Id, renderObject);
            RenderScene.AddOrUpdate(renderObject, preserveGeometry: true);
            if (motionOnly == false && (renderObject.IsAnimatedMesh || _animatedMeshRoots.IsEmpty == false))
            {
                TrackAnimatedMeshRoot(renderObject);
            }
            var applyMicroseconds = (long)Stopwatch.GetElapsedTime(applyStarted).TotalMicroseconds;
            var applyBytes = GC.GetAllocatedBytesForCurrentThread() - applyAllocated;

            var queueStarted = Stopwatch.GetTimestamp();
            var queueAllocated = GC.GetAllocatedBytesForCurrentThread();
            if (motionOnly == false && _session.Client is { } client)
            {
                QueueRenderAssets(client, renderObject);
            }
            var queueMicroseconds = (long)Stopwatch.GetElapsedTime(queueStarted).TotalMicroseconds;
            var queueBytes = GC.GetAllocatedBytesForCurrentThread() - queueAllocated;

            Interlocked.Add(ref _objectDecodeMicroseconds, decodeMicroseconds);
            Interlocked.Add(ref _objectDecodeAllocatedBytes, decodeBytes);
            Interlocked.Add(ref _objectApplyMicroseconds, applyMicroseconds);
            Interlocked.Add(ref _objectApplyAllocatedBytes, applyBytes);
            Interlocked.Add(ref _objectAssetQueueMicroseconds, queueMicroseconds);
            Interlocked.Add(ref _objectAssetQueueAllocatedBytes, queueBytes);
            Interlocked.Increment(ref _objectUpdateCount);
            if (queueBytes > Interlocked.Read(ref _objectAssetQueueMaxAllocatedBytes))
            {
                // Keep the single most expensive update of the window with its object, so a burst the
                // per-update average hides (avatar baked-texture fetches vs a prim's faces) is
                // identifiable from /status after resetPerformance.
                _objectAssetQueueMaxObjectId = renderObject.Id;
                _objectAssetQueueMaxLocalId = renderObject.LocalId;
                _objectAssetQueueMaxShape = renderObject.Shape.ToString();
                _objectAssetQueueMaxFaces = renderObject.FaceMaterials.Count;
                Interlocked.Exchange(ref _objectAssetQueueMaxMicroseconds, queueMicroseconds);
                Interlocked.Exchange(ref _objectAssetQueueMaxAllocatedBytes, queueBytes);
            }
        }

        private void HandleRenderMaterialOverride(ObjectMaterialOverrideEvent materialOverride)
        {
            var client = _session.Client;
            var location = client?.Avatar.Location;
            if (client is null || location is null || IsTextOnly)
            {
                return;
            }

            if (TryGetRenderOffset(materialOverride.RegionHandle, location.RegionHandle, out var regionOffset) == false)
            {
                return;
            }

            // By its number: with a list of every object made for each message, a region full of materials cost megabytes a second
            if (client.Objects.TryGetObservedByLocalId(materialOverride.RegionHandle, materialOverride.LocalId, out var observed) == false)
            {
                return;
            }

            var renderObject = ToRenderObject(observed, materialOverride, regionOffset);
            if (renderObject is null)
            {
                return;
            }

            RenderScene.AddOrUpdate(renderObject, preserveGeometry: true);
            QueueRenderAssets(client, renderObject);
        }

        private void QueueRenderAssets(SecondLifeClient client, WorldSceneObject worldObject)
        {
            if (DeferAssetsForRest(worldObject.Id) == true || DeferAssetsForHudOnly(worldObject) == true)
            {
                return;
            }

            var isFar = DeferAssetsForFarAvatar(worldObject);
            if (isFar == false)
            {
                QueueRenderGeometry(client, worldObject);
            }

            if (worldObject.Shape == WorldPrimitiveShape.Avatar)
            {
                QueueAvatarBakedTextures(client, worldObject);
            }

            if (worldObject.Particles is { TextureId: var particleTextureId } && particleTextureId != Guid.Empty)
            {
                Interlocked.Increment(ref _textureQueuedParticleLight);
                QueueRenderTexture(client, particleTextureId, demandPriority: FirstTextureBucket(worldObject));
            }
            if (worldObject.LightImage is { TextureId: var lightImageTextureId } && lightImageTextureId != Guid.Empty)
            {
                Interlocked.Increment(ref _textureQueuedParticleLight);
                QueueRenderTexture(client, lightImageTextureId, demandPriority: FirstTextureBucket(worldObject));
            }

            // A far avatar's particles and lights show at any distance, its surfaces do not.
            if (isFar == false)
            {
                QueueSurfaceAssets(client, worldObject);
            }
        }

        /// <summary>
        /// The textures and material documents of an object's faces. Those of a mesh wait until its shape is here
        /// (<see cref="LoadRenderGeometryAsync"/> calls this again): only the shape says how many faces there are, and nothing
        /// shows before it.
        /// </summary>
        private void QueueSurfaceAssets(SecondLifeClient client, WorldSceneObject worldObject)
        {
            if (IsShapeMissing(worldObject) == true)
            {
                Interlocked.Increment(ref _surfacesWaitedForShape);
                return;
            }

            if (worldObject.Shape != WorldPrimitiveShape.Avatar)
            {
                // This runs for every streamed object update. Comparing local IDs against the scene's
                // parent chain avoids capturing the whole scene and building a local-id dictionary per
                // object, which made login-time streaming O(n²).
                var prioritize = (worldObject.ParentLocalId != 0
                        && RenderScene.TryGetObject(_session.SelfId, out var selfRenderObject) == true
                        && worldObject.ParentLocalId == selfRenderObject!.LocalId)
                    || (worldObject.ParentLocalId != 0 && RenderScene.HasAvatarAncestor(worldObject.Id, _session.SelfId));
                // Lite mode: nearby surfaces are the ones the player is looking at while a region streams in, so
                // they do not wait until they are built.
                var mayDefer = prioritize == false
                    && Vector3.DistanceSquared(RenderCamera.CapturePose().Eye, worldObject.Position) > 24f * 24f;
                QueueRenderTextures(client, worldObject.FaceMaterials, prioritize, worldObject, mayDefer);
            }

            var pbrQueued = RentTextureScratch();
            var faceCount = ExistingFaceCount(worldObject);
            for (var face = 0; face < faceCount; face++)
            {
                var material = worldObject.FaceMaterials[face];
                var materialId = material.PbrMaterialId;
                if (materialId == Guid.Empty || pbrQueued.Add(materialId) == false)
                {
                    continue;
                }

                // A cached PBR material document is already applied synchronously during object decode
                // (ToRenderObject assigns GetCached results to the faces), so only missing documents
                // need the async fetch. Previously every update started one request per material id.
                if (_worldPbrMaterialAssets.GetCached(materialId) is not null)
                {
                    continue;
                }

                _ = LoadRenderPbrMaterialAsync(client, worldObject.Id, materialId, _sessionLifetime.Token);
            }

            // Legacy material documents must still be fetched/applied for a changed object, but a mesh
            // with many faces often references one document on every face. Dedupe per update so the
            // 45-face sandbox content starts one async task instead of 45 (the burst path measured at
            // ~818 KB and 1-2.6 ms per such update).
            pbrQueued.Clear();
            for (var face = 0; face < faceCount; face++)
            {
                var material = worldObject.FaceMaterials[face];
                var materialId = material.LegacyMaterialId;
                if (materialId == Guid.Empty || pbrQueued.Add(materialId) == false)
                {
                    continue;
                }

                // A finished request was already applied while decoding (ApplyCompletedLegacyMaterials).
                if (_worldMaterialAssets.TryGetCompleted(materialId, out _) == true)
                {
                    continue;
                }

                _ = LoadRenderMaterialAsync(client, worldObject.Id, materialId, _sessionLifetime.Token);
            }
        }

        /// <summary>Remote avatars whose bakes decode up to 1024 px (V11).</summary>
        internal const int BakeBoostAvatarCount = 3;

        /// <summary>Within this range an avatar fills enough of the view for a 1024 bake to show.</summary>
        internal const float BakeBoostDistance = 8f;

        // Avatars seen by the current demand pass with their distance; consumed at the pass end.
        private readonly List<(WorldSceneObject Avatar, float Distance)> _bakeBoostCandidates = [];
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _bakeBoostAvatars = new();
        private readonly List<Guid> _bakeBoostScratch = [];
        private bool _bakesAreLite;

        /// <summary>Diagnostics A/B switch: false decodes skins in lite mode as large as otherwise.</summary>
        internal bool LiteBakes { get; set; } = true;

        private bool UsesLiteBakes => LiteBakes && _settings.WorldLiteMode;

        /// <summary>Lite mode decodes everything coarse first (<see cref="WorldTextureAssetService.CoarseFirst"/>). <c>LIBFOPSLOP_COARSE_FIRST=0</c> for an A/B.</summary>
        private static readonly bool s_coarseFirst = Environment.GetEnvironmentVariable("LIBFOPSLOP_COARSE_FIRST") != "0";

        /// <summary>Lite mode reads textures at the size it uploads (<see cref="WorldTextureAssetService.FittingReads"/>). <c>LIBFOPSLOP_FITTING_READS=0</c> turns it off.</summary>
        private static readonly bool s_fittingReads = Environment.GetEnvironmentVariable("LIBFOPSLOP_FITTING_READS") != "0";

        /// <summary>
        /// Picks the nearest <see cref="BakeBoostAvatarCount"/> remote avatars within
        /// <see cref="BakeBoostDistance"/> for full-size bakes and re-queues avatars whose state changed.
        /// A boosted avatar drops back to 512 only beyond twice the range (or when gone), so one walking
        /// along the edge does not re-decode every second.
        /// </summary>
        private void UpdateBakeBoost(SecondLifeClient client)
        {
            var candidates = _bakeBoostCandidates;
            if (_bakesAreLite != UsesLiteBakes)
            {
                // Lite mode went on or off: everybody's skins in the other size
                _bakesAreLite = UsesLiteBakes;
                foreach (var (avatar, _) in candidates)
                {
                    QueueAvatarBakedTextures(client, avatar);
                }
            }

            candidates.Sort(static (left, right) => left.Distance.CompareTo(right.Distance));
            var selfId = _session.SelfId;
            var picked = 0;
            foreach (var (avatar, distance) in candidates)
            {
                if (avatar.Id == selfId || avatar.Id == _selfId)
                {
                    continue;
                }

                if (picked >= BakeBoostAvatarCount || distance > BakeBoostDistance)
                {
                    break;
                }

                picked++;
                if (_bakeBoostAvatars.TryAdd(avatar.Id, 0) == true)
                {
                    QueueAvatarBakedTextures(client, avatar);
                }
            }

            var release = _bakeBoostScratch;
            release.Clear();
            foreach (var boostedId in _bakeBoostAvatars.Keys)
            {
                var index = candidates.FindIndex(candidate => candidate.Avatar.Id == boostedId);
                if (index < 0 || candidates[index].Distance > BakeBoostDistance * 2f)
                {
                    release.Add(boostedId);
                }
            }

            foreach (var avatarId in release)
            {
                _bakeBoostAvatars.TryRemove(avatarId, out _);
                var index = candidates.FindIndex(candidate => candidate.Avatar.Id == avatarId);
                if (index >= 0)
                {
                    QueueAvatarBakedTextures(client, candidates[index].Avatar);
                }
            }

            candidates.Clear();
        }

        private void QueueAvatarBakedTextures(SecondLifeClient client, WorldSceneObject avatar)
        {
            if (DeferAssetsForRest(avatar.Id) == true || DeferAssetsForFarAvatar(avatar) == true)
            {
                return;
            }

            var queued = new List<object>();
            IReadOnlyDictionary<int, WorldSurfaceMaterial>? composed;
            IReadOnlyList<WorldSurfaceMaterial> materials;
            AvatarBakeMask universalDemand;
            lock (_avatarStateLock)
            {
                composed = _avatarCompositionMaterials.TryGetValue(avatar.Id, out var compositionFaces) == true
                    ? compositionFaces
                    : null;
                // The scene object may still show the previous bakes while the new ones download
                // (HoldPreviousBakes); always fetch the current appearance's ids.
                materials = _avatarAppearanceMaterials.TryGetValue(avatar.Id, out var appearanceMaterials) == true
                    ? appearanceMaterials
                    : avatar.FaceMaterials;
                universalDemand = _avatarUniversalBakeDemand.GetValueOrDefault(avatar.Id);
            }
            foreach (var (face, name) in s_avatarBakedTextureNames)
            {
                // Never ask the appearance service for a face the client compositor owns: the service
                // answer is cached under the composed texture id and would replace the client bake.
                if (face >= materials.Count
                    || (composed is not null && composed.ContainsKey(face) == true))
                {
                    continue;
                }

                var bake = WorldAvatarBakeVisibility.BakeOfFace(face);
                if ((bake & AvatarBakeMask.Universal) != 0 && (universalDemand & bake) == 0)
                {
                    // No worn Bakes-on-Mesh face uses this universal bake yet.
                    continue;
                }

                var textureId = materials[face].TextureId;
                if (SecondLifeAvatarTextureIds.IsRenderable(textureId) == false)
                {
                    continue;
                }

                queued.Add(new { face, name, textureId });
                _ = LoadAvatarBakedTextureAsync(client, avatar.Id, name, textureId, _sessionLifetime.Token);
            }

            if (queued.Count > 0)
            {
                DiagnosticsHub.Record("avatar-texture", "Queued baked avatar textures.", new
                {
                    avatarId = avatar.Id,
                    parts = queued,
                });
            }
        }

        private async Task LoadAvatarBakedTextureAsync(
            SecondLifeClient client,
            Guid avatarId,
            string textureName,
            Guid textureId,
            CancellationToken cancellationToken)
        {
            // The self avatar's bakes are boosted like BOOST_AVATAR_BAKED_SELF; the nearest few remote
            // avatars get the same cap (V11, the official sizes bakes by pixel area); the rest get half, and in lite
            // mode everybody half of that.
            var isSelf = avatarId == _selfId || avatarId == _session.SelfId;
            var boosted = isSelf || _bakeBoostAvatars.ContainsKey(avatarId);
            // Bakes upload as BC chains and the scene never reads their pixels (the alpha verdict and
            // pick mask survive the strip), so they skip the RGBA like world textures.
            Task<WorldTextureAsset?> LoadAsync() => _worldTextureAssets.GetAvatarBakedAsync(
                client,
                avatarId,
                textureName,
                textureId,
                cancellationToken,
                WorldTextureAssetService.SelectBakeDimension(isSelf, isNear: boosted, UsesLiteBakes),
                pixelsRequired: RenderScene.NeedsTexturePixels(textureId),
                startOnly: UsesLiteBakes);

            var texture = await LoadAsync().ConfigureAwait(false);
            if (texture is null)
            {
                DiagnosticsHub.Record("avatar-texture", "Baked avatar texture unavailable.", new
                {
                    avatarId,
                    textureName,
                    textureId,
                });
                return;
            }

            Apply(texture);
            if (texture.Preview)
            {
                await _worldTextureAssets.FinishAvatarBakedAsync(textureId).ConfigureAwait(false);
                if (await LoadAsync().ConfigureAwait(false) is { Preview: false } finished)
                {
                    Apply(finished);
                }
            }

            void Apply(WorldTextureAsset loaded)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                RenderScene.ApplyTexture(loaded);
                DiagnosticsHub.Record("avatar-texture", "Applied baked avatar texture.", new
                {
                    avatarId,
                    textureName,
                    textureId,
                    loaded.Width,
                    loaded.Height,
                });
            }
        }

        /// <summary>Clears and returns this thread's reusable texture-id scratch set.</summary>
        private static HashSet<Guid> RentTextureScratch()
        {
            var scratch = t_queuedTextureScratch ??= [];
            scratch.Clear();
            return scratch;
        }

        private void QueueRenderTextures(SecondLifeClient client, IReadOnlyList<WorldSurfaceMaterial> materials, bool prioritize, WorldSceneObject? owner, bool mayDefer = true)
        {
            int? bucket = null;
            // Allocation-free per-update path: walk the material texture slots directly instead of
            // SelectMany/Where/Distinct (which allocated a six-Guid array and two iterators per
            // material), dedupe with a reusable set, and skip textures the scene already holds. A
            // streamed region re-references the same textures on every update; re-queueing them
            // started an async download task per texture per update for no effect.
            var queued = RentTextureScratch();
            var faceCount = owner is null ? materials.Count : Math.Min(materials.Count, ExistingFaceCount(owner));
            for (var face = 0; face < faceCount; face++)
            {
                var material = materials[face];
                if (owner is not null && material.IsFullyTransparent == true)
                {
                    // Never drawn. An update that makes it visible comes through here again.
                    continue;
                }

                QueueMaterialTexture(client, material.TextureId, prioritize, owner, mayDefer, ref bucket, queued);
                QueueMaterialTexture(client, material.PbrEmissiveTextureId, prioritize, owner, mayDefer, ref bucket, queued);
                QueueMap(material.NormalTextureId);
                QueueMap(material.SpecularTextureId);
                QueueMap(material.PbrMetallicRoughnessTextureId);
                QueueMap(material.OcclusionTextureId);
            }

            void QueueMap(Guid textureId)
            {
                // Terrain (no owner) is put together from all of its maps
                if (owner is null || LeaveOutSurfaceMap(textureId) == false)
                {
                    QueueMaterialTexture(client, textureId, prioritize, owner, mayDefer, ref bucket, queued);
                }
            }
        }

        /// <summary>
        /// True when the map is left out because the shading does not read it. The scene asks for it as soon as something in use
        /// refers to it: with the shading changed, or as another surface's picture.
        /// </summary>
        private bool LeaveOutSurfaceMap(Guid textureId)
        {
            return RenderScene.AreSurfaceMapsUnread
                && textureId != Guid.Empty
                && WorldStandardBumpMaps.TryGetCode(textureId, out _) == false
                && RenderScene.DeferTextureUntilReferenced(textureId);
        }

        private void QueueMaterialTexture(SecondLifeClient client, Guid textureId, bool prioritize, WorldSceneObject? owner, bool mayDefer, ref int? bucket, HashSet<Guid> queued)
        {
            if (textureId == Guid.Empty
                // Bakes-on-Mesh sentinels resolve to the avatar's bake in the overlay; downloading them
                // returns the "BAKED" placeholder asset instead of an image.
                || SecondLifeAvatarTextureIds.TryGetBakedFaceIndex(textureId, out _)
                || queued.Add(textureId) == false
                || RenderScene.TryGetTexture(textureId, out _))
            {
                return;
            }

            if (prioritize == false && mayDefer == true && TryDeferLiteTexture(textureId) == true)
            {
                // Lite mode: nothing draws this texture yet. The scene queues the load when a mesh references it.
                return;
            }

            Interlocked.Increment(ref prioritize ? ref _textureQueuedFacePrioritized : ref _textureQueuedFace);
            if (prioritize == false && owner is not null)
            {
                bucket ??= FirstTextureBucket(owner);
            }

            QueueRenderTexture(client, textureId, prioritize, bucket);
        }

        private long _surfacesWaitedForShape;

        /// <summary>Whether the object is a mesh whose shape is not in the scene yet.</summary>
        private bool IsShapeMissing(WorldSceneObject worldObject) =>
            worldObject.Geometry is null
            && worldObject.GeometryAssetId != Guid.Empty
            && (worldObject.GeometryType & 0x3F) == 5
            && (RenderScene.TryGetObject(worldObject.Id, out var known) == false
                || known?.Geometry is null
                || known.GeometryAssetId != worldObject.GeometryAssetId);

        /// <summary>
        /// The faces of an object that exist (<see cref="WorldVolumeMeshBuilder.TexturedFaceCount"/>). An object fresh from an update
        /// carries no mesh; the scene kept the one it had.
        /// </summary>
        private int ExistingFaceCount(WorldSceneObject worldObject)
        {
            if (worldObject.Geometry is null
                && worldObject.GeometryAssetId != Guid.Empty
                && RenderScene.TryGetObject(worldObject.Id, out var known) == true
                && known?.Geometry is not null
                && known.GeometryAssetId == worldObject.GeometryAssetId)
            {
                worldObject = known;
            }

            return WorldVolumeMeshBuilder.TexturedFaceCount(worldObject);
        }

        /// <summary>
        /// The size of a texture nobody has sized yet: a small surface. The scan corrects it within a second or
        /// two; a large one is then fetched again, which costs less than fetching every texture whole.
        /// </summary>
        private const int UnknownTextureBucket = 2;

        /// <summary>
        /// The demand bucket the scan would give an object's textures, for those asked for before it has seen
        /// them. They used to start in the nearest bucket, in front of everything that was sized already and
        /// whole: 1,000 of 6,000 textures of an arrival in a city, most of its data, for some 200 that needed it.
        /// </summary>
        private int FirstTextureBucket(WorldSceneObject worldObject)
        {
            if (worldObject.ParentLocalId != 0 && RenderScene.HasAvatarAncestor(worldObject.Id, _session.SelfId))
            {
                return 0;
            }

            var position = worldObject.Position;
            var parentId = worldObject.ParentLocalId;
            for (var depth = 0; parentId != 0 && depth < 4; depth++)
            {
                if (RenderScene.TryGetObjectByLocalId(parentId, out var parent) == false || parent is null)
                {
                    return UnknownTextureBucket;
                }

                position = parent.Position + Vector3.Transform(position, parent.Rotation);
                parentId = parent.ParentLocalId;
            }

            var pose = RenderCamera.CapturePose();
            var forward = pose.Focus - pose.Eye;
            var hasForward = forward.LengthSquared() > 0.000001f;
            return ObjectTexturePriority(
                position,
                MathF.Max(0.1f, worldObject.Scale.Length() * 0.5f),
                pose.Eye,
                hasForward ? Vector3.Normalize(forward) : Vector3.Zero,
                hasForward,
                _textureDemandObjectScale,
                out _,
                out _);
        }

        /// <summary>
        /// Lite mode: true when the texture's first load was left for the scene to queue once a built mesh
        /// references it. Never for ids that are not fetched by id (standard bump codes, the alpha ramps, the
        /// default avatar image): the deferred load goes straight to the texture service. Nor for plants.
        /// </summary>
        private bool TryDeferLiteTexture(Guid textureId)
        {
            return _liteDeferTextures == true
                && _settings.WorldLiteMode == true
                && WorldStandardBumpMaps.TryGetCode(textureId, out _) == false
                && IsAlphaRampTexture(textureId) == false
                && textureId != SecondLifeAvatarTextureIds.DefaultAvatar
                // A few for all plants of a region, and until they come each leaf is a grey card
                && WorldFoliageSpecies.IsFoliageTexture(textureId) == false
                && RenderScene.DeferTextureUntilReferenced(textureId) == true;
        }

        /// <summary>
        /// Queues a legacy material's normal or specular map. Materials resolve for every object in the region
        /// over the first minutes, drawn or not, and each used to queue both maps at once: 1,400 requests and
        /// 120-140 new decodes every 30 s, long after the visible scene had settled.
        /// </summary>
        private void QueueLegacyMaterialMap(SecondLifeClient client, Guid textureId)
        {
            if (textureId == Guid.Empty
                || RenderScene.TryGetTexture(textureId, out _) == true
                || LeaveOutSurfaceMap(textureId)
                || TryDeferLiteTexture(textureId) == true)
            {
                return;
            }

            Interlocked.Increment(ref _textureQueuedLegacyMaps);
            QueueRenderTexture(client, textureId);
        }

        private void QueueRenderGeometry(SecondLifeClient client, WorldSceneObject worldObject, bool force = false)
        {
            if (worldObject.GeometryAssetId == Guid.Empty)
            {
                return;
            }

            if (force == false && ShouldDeferLiteGeometry(worldObject) == true)
            {
                lock (_liteDeferredGeometry)
                {
                    if (_liteDeferredGeometry.Add(worldObject.Id) == true)
                    {
                        _liteGeometryDeferred++;
                    }
                }

                return;
            }

            if (DeferAssetsForFarAvatar(worldObject) == true)
            {
                return;
            }

            RenderScene.TryGetObject(worldObject.Id, out var loaded);
            if (loaded?.Geometry is not null
                && loaded.GeometryAssetId == worldObject.GeometryAssetId
                && loaded.GeometryType == worldObject.GeometryType
                && ((worldObject.GeometryType & 0x3F) != 5
                    || loaded.GeometryLod == SelectRenderMeshLod(loaded, RenderCamera.CapturePose().Eye)))
            {
                return;
            }

            if ((worldObject.GeometryType & 0x3F) == 5)
            {
                var desiredLod = SelectRenderMeshLod(worldObject, RenderCamera.CapturePose().Eye);
                if (desiredLod != worldObject.GeometryLod)
                {
                    RenderScene.TryGetObject(worldObject.Id, out var current);
                    if (current is null || current.GeometryAssetId != worldObject.GeometryAssetId)
                    {
                        return;
                    }

                    worldObject = current with { GeometryLod = desiredLod, Geometry = null };
                    // Keep the previous LOD's geometry on screen while the new asset downloads;
                    // clearing it made worn hair and clothing vanish for each LOD transition while
                    // walking. ApplyGeometry accepts the new mesh once its LOD matches the request.
                    RenderScene.AddOrUpdate(current with { GeometryLod = desiredLod });
                }
            }

            var generation = RenderScene.CaptureVersion().Generation;
            // Avatar roots and worn linksets are what makes an avatar look complete; keep their mesh
            // downloads out of the static region's queue.
            var prioritize = worldObject.Shape == WorldPrimitiveShape.Avatar || worldObject.AttachmentPoint != 0;
            _ = LoadRenderGeometryAsync(client, worldObject, generation, prioritize, _sessionLifetime.Token);
        }

        private int LiteDeferredGeometryCount
        {
            get
            {
                lock (_liteDeferredGeometry)
                {
                    return _liteDeferredGeometry.Count;
                }
            }
        }

        private bool TakeLiteDeferredGeometry(Guid objectId)
        {
            lock (_liteDeferredGeometry)
            {
                return _liteDeferredGeometry.Remove(objectId);
            }
        }

        private const double LiteLodScanSeconds = 3.0;
        private long _renderObjectLodScanStartedAt;
        private int _renderObjectLodObjectCount;

        /// <summary>Whether the next pass of the detail scan can wait, for a camera moved so far and so many objects now and then.</summary>
        internal static bool CanDelayLodScan(float moved, int objects, int objectsThen, double secondsSince)
        {
            return secondsSince < LiteLodScanSeconds && moved < 0.01f && Math.Abs(objects - objectsThen) * 50L <= objectsThen;
        }

        private void RefreshRenderObjectLods()
        {
            var client = _session.Client;
            if (client is null || IsWorldResting == true)
            {
                return;
            }

            var cameraPose = RenderCamera.CapturePose();
            var cameraPosition = cameraPose.Eye;
            var cameraForward = cameraPose.Focus - cameraPose.Eye;
            var hasCameraForward = cameraForward.LengthSquared() > 0.000001f;
            if (hasCameraForward == true)
            {
                cameraForward = Vector3.Normalize(cameraForward);
            }

            // Projected-size LODs and texture demand only change with a scene revision, an object
            // transform, a texture arrival or the camera. A busy region's attachment-only animation
            // snapshots used to force this full scan once per second; with the camera and scene
            // otherwise idle, skipping it removes a measured ~17 ms world tick at Moose Beach.
            var version = RenderScene.CaptureVersion();
            if (_hasRenderObjectLodScan == true
                && version.Revision == _renderObjectLodRevision
                && version.Generation == _renderObjectLodGeneration
                && version.AvatarGeometryVersion == _renderObjectLodAvatarVersion
                && version.TextureRevision == _renderObjectLodTextureRevision
                && version.ObjectTransformVersion == _renderObjectLodTransformVersion
                && hasCameraForward == _renderObjectLodHasCameraForward
                && Vector3.DistanceSquared(cameraPosition, _renderObjectLodCameraPosition) < 0.0001f
                && (hasCameraForward == false
                    || Vector3.Dot(cameraForward, _renderObjectLodCameraForward) > 0.9995f))
            {
                return;
            }

            // Lite mode, a standing camera and no crowd of new objects: what changes is one object or texture at a time,
            // and the pass (every object of the region) can wait for a few of them.
            var objectCount = RenderScene.ObjectCount;
            if (_settings.WorldLiteMode
                && _hasRenderObjectLodScan
                && version.Generation == _renderObjectLodGeneration
                && Vector3.Dot(cameraForward, _renderObjectLodCameraForward) > 0.9995f
                && CanDelayLodScan(
                    Vector3.Distance(cameraPosition, _renderObjectLodCameraPosition),
                    objectCount,
                    _renderObjectLodObjectCount,
                    Stopwatch.GetElapsedTime(_renderObjectLodScanStartedAt).TotalSeconds))
            {
                return;
            }

            _renderObjectLodObjectCount = objectCount;
            _renderObjectLodScanRequested = true;
        }

        private void StartRenderObjectLodScan()
        {
            var client = _session.Client;
            if (client is null)
            {
                _renderObjectLodScanRequested = false;
                return;
            }

            var cameraPose = RenderCamera.CapturePose();
            var cameraPosition = cameraPose.Eye;
            var cameraForward = cameraPose.Focus - cameraPose.Eye;
            var hasCameraForward = cameraForward.LengthSquared() > 0.000001f;
            if (hasCameraForward == true)
            {
                cameraForward = Vector3.Normalize(cameraForward);
            }

            var version = RenderScene.CaptureVersion();
            var scene = RenderScene.Capture();
            if (_textureDemandPositionsGeneration != scene.Generation || _textureDemandWithoutMaps != RenderScene.AreSurfaceMapsUnread)
            {
                _textureDemandWithoutMaps = RenderScene.AreSurfaceMapsUnread;
                _textureDemandPositionsGeneration = scene.Generation;
                _textureDemandPositions.Clear();
            }

            var objects = scene.Objects;
            var objectsByLocalId = _renderObjectLodScanObjects;
            objectsByLocalId.EnsureCapacity(objects.Count);
            objectsByLocalId.Clear();
            foreach (var worldObject in objects)
            {
                objectsByLocalId[worldObject.LocalId] = worldObject;
            }

            _renderObjectLodScanScene = scene;
            _renderObjectLodScanCursor = 0;
            _renderObjectLodScanSleeps = _liteFarObjectSleep && LiteGeometryDeferralActive;
            if (_renderObjectLodScanSleeps)
            {
                _farObjectSleep.Begin(scene.Generation, EffectiveWorldDrawDistance + LiteGeometryMargin, cameraPosition);
            }
            else
            {
                _farObjectSleep.Clear();
            }

            _bakeBoostCandidates.Clear();
            _renderObjectLodScanCameraPosition = cameraPosition;
            _renderObjectLodScanCameraForward = cameraForward;
            _renderObjectLodScanHasCameraForward = hasCameraForward;
            _renderObjectLodScanMeshTicks = 0;
            _renderObjectLodScanDemandTicks = 0;
            _renderObjectLodScanTransformVersion = version.ObjectTransformVersion;
            _renderObjectLodScanStartedAt = Stopwatch.GetTimestamp();
            _textureDemandBuilding.Clear();
            _hudTexturesBuilding = [];
            _renderObjectLodScanRequested = false;
            _renderObjectLodScanActive = true;

            // Record the inputs this pass is based on; the 1 Hz scheduler starts another pass if the
            // region or camera changed while these slices were running.
            _hasRenderObjectLodScan = true;
            _renderObjectLodRevision = version.Revision;
            _renderObjectLodGeneration = version.Generation;
            _renderObjectLodAvatarVersion = version.AvatarGeometryVersion;
            _renderObjectLodTextureRevision = version.TextureRevision;
            _renderObjectLodTransformVersion = version.ObjectTransformVersion;
            _renderObjectLodHasCameraForward = hasCameraForward;
            _renderObjectLodCameraPosition = cameraPosition;
            _renderObjectLodCameraForward = hasCameraForward ? cameraForward : Vector3.Zero;
        }

        /// <summary>
        /// Processes a time-budgeted slice of the current LOD/demand pass. A busy region's full scan
        /// measured 30–45 ms once per second on the UI thread; the 100 ms cadence keeps each slice at
        /// about 4 ms while a complete pass still finishes roughly once a second.
        /// </summary>
        private void AdvanceRenderObjectLodScan()
        {
            if (IsWorldResting == true)
            {
                return;
            }

            if (_renderObjectLodScanActive == false)
            {
                if (_renderObjectLodScanRequested == true)
                {
                    StartRenderObjectLodScan();
                }

                if (_renderObjectLodScanActive == false)
                {
                    return;
                }
            }

            var client = _session.Client;
            var scene = _renderObjectLodScanScene;
            if (client is null || scene is null)
            {
                _renderObjectLodScanActive = false;
                _renderObjectLodScanScene = null;
                return;
            }

            var objects = scene.Objects;
            var objectsByLocalId = _renderObjectLodScanObjects;
            var cameraPosition = _renderObjectLodScanCameraPosition;
            var cameraForward = _renderObjectLodScanCameraForward;
            var hasCameraForward = _renderObjectLodScanHasCameraForward;
            var drawnTextureRadii = DrawnTextureRadiiProvider?.Invoke();
            _textureDemandDrawn = drawnTextureRadii?.Count ?? 0;
            (_textureDemandObjectScale, _textureDemandDrawnScale) = SelectTextureDemandScales(
                _settings.WorldLiteMode,
                _liteTextureDemandScale,
                TextureDemandFocalScaleProvider?.Invoke() ?? 1f);
            var liteGeometryDeferral = LiteGeometryDeferralActive;
            var liteGeometryDrawDistance = EffectiveWorldDrawDistance;
            bool liteGeometryDeferredAny;
            lock (_liteDeferredGeometry)
            {
                liteGeometryDeferredAny = _liteDeferredGeometry.Count > 0;
            }

            var budgetTicks = Stopwatch.Frequency / 250; // 4 ms
            var sliceStarted = Stopwatch.GetTimestamp();
            // One pass over the object list does both the mesh-LOD check and the texture demand; the
            // old two-phase scan walked all 15k objects twice per pass. The resolved world position
            // is shared between the mesh-LOD distance test and the demand priority calculation.
            var totalSteps = objects.Count;
            // HUD-only World view: only worn HUD prims are drawn, so world objects add no mesh LOD or texture demand.
            var hudOnly = _settings.WorldHudOnly;
            var hidden = DerenderedObjects;
            var sleeps = _renderObjectLodScanSleeps && liteGeometryDeferral;
            while (_renderObjectLodScanCursor < totalSteps)
            {
                var worldObject = objects[_renderObjectLodScanCursor];
                if (sleeps && _farObjectSleep.IsAsleep(worldObject))
                {
                    _renderObjectLodScanCursor++;
                    continue;
                }

                var stepStarted = Stopwatch.GetTimestamp();
                if ((hidden.Count > 0 && hidden.Contains(worldObject.Id))
                    || (hudOnly == true && WorldAttachmentHierarchy.IsHudAttachment(worldObject, objectsByLocalId) == false))
                {
                    _renderObjectLodScanCursor++;
                    continue;
                }

                var (worldPosition, worldRadius, worldTextures, worldTextureFactors) = ResolveTextureDemandPosition(scene, worldObject, objectsByLocalId);
                // Lite mode: no geometry work for an object out of range, and the first load of one that came in.
                var worldDistance = Vector3.Distance(worldPosition, cameraPosition);
                var isOnlySkyline = false;
                var isBeyondRange = liteGeometryDeferral && IsBeyondLiteGeometryRange(worldDistance, worldRadius, liteGeometryDrawDistance);
                if (isBeyondRange
                    && WorldSkyline.Includes(worldDistance, worldRadius)
                    && WorldAttachmentHierarchy.IsPlacedInWorld(worldObject, objectsByLocalId))
                {
                    isBeyondRange = false;
                    isOnlySkyline = true;
                }

                if (sleeps)
                {
                    // Nothing draws it, so its textures ask for nothing either. What is worn moves with its avatar
                    var canSleep = isBeyondRange && WorldAttachmentHierarchy.IsPlacedInWorld(worldObject, objectsByLocalId);
                    _farObjectSleep.Record(
                        worldObject,
                        canSleep
                            ? worldDistance - worldRadius - WorldSkyline.Reach(worldRadius, liteGeometryDrawDistance + LiteGeometryMargin)
                            : 0f);
                    if (canSleep)
                    {
                        _renderObjectLodScanMeshTicks += Stopwatch.GetTimestamp() - stepStarted;
                        _renderObjectLodScanCursor++;
                        if (Stopwatch.GetTimestamp() - sliceStarted >= budgetTicks)
                        {
                            break;
                        }

                        continue;
                    }
                }

                var beyondGeometryRange = isBeyondRange && worldObject.GeometryAssetId != Guid.Empty;
                if (beyondGeometryRange == true)
                {
                    _liteGeometryLodSkips++;
                }
                else if (liteGeometryDeferredAny == true && TakeLiteDeferredGeometry(worldObject.Id) == true)
                {
                    _liteGeometryActivated++;
                    QueueRenderGeometry(client, worldObject, force: true);
                }
                else if ((worldObject.GeometryType & 0x3F) == 5
                    && SelectRenderMeshLod(worldObject, cameraPosition, scene, objectsByLocalId, worldPosition) is var desiredLod
                    && desiredLod != worldObject.GeometryLod)
                {
                    if (desiredLod > worldObject.GeometryLod)
                    {
                        _meshLodRaises++;
                        QueueRenderGeometry(client, worldObject, force: liteGeometryDeferral);
                    }
                    else
                    {
                        _meshLodDrops++;
                        QueueRenderGeometry(client, worldObject, force: liteGeometryDeferral);
                    }
                }

                if (worldObject.Shape == WorldPrimitiveShape.Avatar)
                {
                    _bakeBoostCandidates.Add((worldObject, Vector3.Distance(worldPosition, cameraPosition)));
                }

                var meshDone = Stopwatch.GetTimestamp();
                _renderObjectLodScanMeshTicks += meshDone - stepStarted;
                if (isOnlySkyline)
                {
                    // After everything else and small. Without an entry they would load at full size
                    foreach (var textureId in worldTextures)
                    {
                        AddTextureDemand(_textureDemandBuilding, textureId, WorldTextureAssetService.OffScreenPriority);
                    }
                }
                else
                {
                    AddObjectTextureDemand(
                        worldObject,
                        worldPosition,
                        worldRadius,
                        worldTextures,
                        worldTextureFactors,
                        cameraPosition,
                        cameraForward,
                        hasCameraForward,
                        objectsByLocalId,
                        drawnTextureRadii);
                }

                _renderObjectLodScanDemandTicks += Stopwatch.GetTimestamp() - meshDone;
                _renderObjectLodScanCursor++;
                if (Stopwatch.GetTimestamp() - sliceStarted >= budgetTicks)
                {
                    break;
                }
            }

            if (_renderObjectLodScanCursor < totalSteps)
            {
                return;
            }

            foreach (var terrainTextureId in scene.TerrainMaterial.LegacyTextureIds)
            {
                AddTextureDemand(_textureDemandBuilding, terrainTextureId, 0);
            }

            _worldTextureAssets.SetFullDetail(_hudTexturesBuilding);
            _worldTextureAssets.UpdateDemand(_textureDemandBuilding);
            (_textureDemand, _textureDemandBuilding) = (_textureDemandBuilding, _textureDemand);
            UpdateBakeBoost(client);
            Interlocked.Exchange(ref _worldMeshLodMilliseconds, TicksToMilliseconds(_renderObjectLodScanMeshTicks));
            Interlocked.Exchange(ref _worldTextureDemandMilliseconds, TicksToMilliseconds(_renderObjectLodScanDemandTicks));
            Interlocked.Exchange(
                ref _worldLodMilliseconds,
                TicksToMilliseconds(_renderObjectLodScanMeshTicks + _renderObjectLodScanDemandTicks));
            _renderObjectLodScanActive = false;
            _renderObjectLodScanScene = null;
            if (_textureDemandPositions.Count > objects.Count)
            {
                ForgetUnscannedPositions(objectsByLocalId);
            }

            // Those that waited for this scan to size them, or came into use during it, need not wait for the next second too
            if (IsWorldResting == false && (_liteDemandWaiting.Count > 0 || RenderScene.HasTextureReloadRequests))
            {
                DrainTextureReloadRequests(client);
            }

            static long TicksToMilliseconds(long ticks)
            {
                return (long)(ticks * 1000.0 / Stopwatch.Frequency);
            }
        }

        /// <summary>
        /// Adds one object's face, particle and light textures to the current demand pass. Textures on
        /// large or close surfaces jump ahead of distant/tiny ones, and surfaces outside the view cone
        /// fall behind visible work until they come back into view.
        /// </summary>
        private (Vector3 Position, float Radius, Guid[] Textures, float[]? TextureFactors) ResolveTextureDemandPosition(
            WorldSceneSnapshot scene,
            WorldSceneObject worldObject,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId)
        {
            var hasPosedTransform = scene.AvatarAttachmentTransforms.TryGetValue(worldObject.Id, out var posedTransform);
            var transformVersion = _renderObjectLodScanTransformVersion;
            if (_textureDemandPositions.TryGetValue(worldObject.Id, out var cached)
                && ReferenceEquals(cached.WorldObject, worldObject) == true)
            {
                if (hasPosedTransform == true)
                {
                    return (Vector3.Transform(Vector3.Zero, posedTransform), cached.Radius, cached.Textures, cached.TextureFactors);
                }

                // A cached world position is valid only while the scene's placement version is
                // unchanged: child transforms follow a parent chain even when the child instance
                // did not change, so parent movement/reparenting bumps ObjectTransformVersion.
                if (cached.PositionFromPose == false && cached.TransformVersion == transformVersion)
                {
                    return (cached.Position, cached.Radius, cached.Textures, cached.TextureFactors);
                }

                var updatedPosition = Vector3.Transform(
                    Vector3.Zero,
                    SecondLifeCoordinates.ResolveObjectTransform(worldObject, objectsByLocalId));
                _textureDemandPositions[worldObject.Id] = cached with
                {
                    Position = updatedPosition,
                    PositionFromPose = false,
                    TransformVersion = transformVersion,
                };
                return (updatedPosition, cached.Radius, cached.Textures, cached.TextureFactors);
            }

            var radius = MathF.Max(0.1f, worldObject.Scale.Length() * 0.5f);
            var textures = CollectObjectTextures(worldObject, out var textureFactors);
            var position = hasPosedTransform
                ? Vector3.Transform(Vector3.Zero, posedTransform)
                : Vector3.Transform(Vector3.Zero, SecondLifeCoordinates.ResolveObjectTransform(worldObject, objectsByLocalId));
            _textureDemandPositions[worldObject.Id] = new TextureDemandPosition(
                worldObject,
                position,
                radius,
                hasPosedTransform,
                transformVersion,
                textures,
                textureFactors);
            return (position, radius, textures, textureFactors);
        }

        /// <summary>
        /// The distinct non-empty texture ids referenced by an object's face materials, in face/slot
        /// order. Cached alongside the object instance so a scan pass does not walk every face's six
        /// texture slots again for unchanged objects.
        /// </summary>
        private Guid[] CollectObjectTextures(WorldSceneObject worldObject, out float[]? factors)
        {
            factors = null;
            var materials = worldObject.FaceMaterials;
            if (materials.Count == 0)
            {
                return Array.Empty<Guid>();
            }

            var seen = _textureDemandTextureSet;
            var list = _textureDemandTextureList;
            var factorList = _textureDemandFactorList;
            seen.Clear();
            list.Clear();
            factorList.Clear();
            var anyFactor = false;
            var withoutMaps = _textureDemandWithoutMaps;
            var faceCount = WorldVolumeMeshBuilder.TexturedFaceCount(worldObject);
            for (var face = 0; face < faceCount; face++)
            {
                var material = materials[face];
                var baseScale = material.TextureScale;
                Add(material.TextureId, baseScale);
                Add(material.PbrEmissiveTextureId, material.PbrEmissiveTextureTransform?.Scale ?? baseScale);
                if (withoutMaps)
                {
                    continue;
                }

                Add(material.NormalTextureId, material.NormalTextureTransform?.Scale ?? baseScale);
                Add(material.SpecularTextureId, material.PbrMetallicRoughnessTextureTransform?.Scale ?? baseScale);
                Add(material.PbrMetallicRoughnessTextureId, material.PbrMetallicRoughnessTextureTransform?.Scale ?? baseScale);
                Add(material.OcclusionTextureId, material.OcclusionTextureTransform?.Scale ?? baseScale);
            }

            if (anyFactor == true)
            {
                factors = factorList.ToArray();
            }

            return list.Count == 0 ? Array.Empty<Guid>() : list.ToArray();

            void Add(Guid textureId, Vector2 repeats)
            {
                if (textureId == Guid.Empty)
                {
                    return;
                }

                var factor = TextureRepeatDemandScale(repeats);
                if (seen.Add(textureId) == true)
                {
                    list.Add(textureId);
                    factorList.Add(factor);
                }
                else
                {
                    // A texture shared by several faces must be sharp on the face that needs most texels.
                    var index = list.IndexOf(textureId);
                    factor = MathF.Max(factor, factorList[index]);
                    factorList[index] = factor;
                }

                anyFactor |= factor != 1f;
            }
        }

        /// <summary>
        /// LLFace::getTextureVirtualSize divides the face's pixel area by the texture-space area the face
        /// covers, <c>texel_area = pi * |repeats / 2|^2</c> clamped to [1/64, 128], so a texture repeated
        /// 8x8 needs 64x fewer pixels and a face showing a quarter of an atlas 4x more. Returned as the
        /// factor on a projected radius, relative to a face showing the texture once (R29).
        /// </summary>
        internal static float TextureRepeatDemandScale(Vector2 repeats)
        {
            var lengthSquared = (repeats.X * repeats.X) + (repeats.Y * repeats.Y);
            var texelArea = float.IsFinite(lengthSquared) && lengthSquared > 0
                ? lengthSquared * 0.25f * MathF.PI
                : 1f;
            texelArea = Math.Clamp(texelArea, 1f / 64f, 128f);
            var factor = MathF.Sqrt(MathF.PI * 0.5f / texelArea);
            return MathF.Abs(factor - 1f) < 1e-4f ? 1f : factor;
        }

        /// <summary>The demand bucket of an object by what its bounding sphere covers on the screen.</summary>
        private static int ObjectTexturePriority(
            Vector3 position,
            float radius,
            Vector3 cameraPosition,
            Vector3 cameraForward,
            bool hasCameraForward,
            float scale,
            out float projected,
            out bool offScreen)
        {
            projected = radius / MathF.Max(0.1f, Vector3.Distance(cameraPosition, position)) * scale;
            offScreen = false;
            if (hasCameraForward == true)
            {
                var toObject = position - cameraPosition;
                // Same 60-degree half-angle cone the animation stride uses, widened by the object's
                // radius so a large object whose centre is off-axis stays prioritized while any part
                // of it can still be on screen.
                offScreen = Vector3.Dot(toObject, cameraForward)
                    < 0.5f * MathF.Sqrt(toObject.LengthSquared() + 0.0001f) - radius;
            }

            return WorldTextureAssetService.DemandPriority(projected, offScreen);
        }

        private void AddObjectTextureDemand(
            WorldSceneObject worldObject,
            Vector3 position,
            float radius,
            Guid[] textures,
            float[]? textureFactors,
            Vector3 cameraPosition,
            Vector3 cameraForward,
            bool hasCameraForward,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId,
            IReadOnlyDictionary<Guid, float>? drawnTextureRadii)
        {
            var demand = _textureDemandBuilding;
            var drawnScale = _textureDemandDrawnScale;
            var priority = ObjectTexturePriority(
                position, radius, cameraPosition, cameraForward, hasCameraForward, _textureDemandObjectScale, out var projected, out var offScreen);
            var isHud = WorldAttachmentHierarchy.IsHudAttachment(worldObject, objectsByLocalId);
            if (isHud == true)
            {
                // BOOST_HUD: HUD attachments are tiny in world space but cover the screen, so their
                // textures must never be demand-descended to a thumbnail decode.
                priority = 0;
            }

            // A texture that the viewport actually submitted last second uses its drawn projected
            // size instead of this object's bounding radius; culled or screen-tiny faces stop
            // keeping a texture hot. HUD textures keep the boost because they draw in the HUD pass.
            // Texture repeats scale the needed size per texture (R29, getTextureVirtualSize texel area).
            int FacePriority(Guid textureId, float factor)
            {
                if (isHud == true)
                {
                    return 0;
                }

                if (drawnTextureRadii is not null
                    && drawnTextureRadii.TryGetValue(textureId, out var drawnProjected) == true
                    && drawnProjected > 0)
                {
                    return WorldTextureAssetService.DemandPriority(drawnProjected * factor * drawnScale, offScreen: false);
                }

                return factor == 1f ? priority : WorldTextureAssetService.DemandPriority(projected * factor, offScreen);
            }

            for (var textureIndex = 0; textureIndex < textures.Length; textureIndex++)
            {
                var textureId = textures[textureIndex];
                AddTextureDemand(demand, textureId, FacePriority(textureId, textureFactors?[textureIndex] ?? 1f));
                if (isHud == true)
                {
                    _hudTexturesBuilding.Add(textureId);
                }
            }

            if (worldObject.Particles is { TextureId: var particleTextureId })
            {
                AddTextureDemand(demand, particleTextureId, priority);
            }
            if (worldObject.LightImage is { TextureId: var lightTextureId })
            {
                AddTextureDemand(demand, lightTextureId, priority);
            }
        }

        private static void AddTextureDemand(Dictionary<Guid, int> demand, Guid textureId, int priority)
        {
            if (textureId == Guid.Empty)
            {
                return;
            }

            if (demand.TryGetValue(textureId, out var current) == false || priority < current)
            {
                demand[textureId] = priority;
            }
        }

        private int SelectRenderMeshLod(
            WorldSceneObject worldObject,
            Vector3 cameraPosition,
            WorldSceneSnapshot? scene = null,
            IReadOnlyDictionary<uint, WorldSceneObject>? objectsByLocalId = null,
            Vector3? precomputedPosition = null)
        {
            if (ChosenMeshLod(worldObject.Id) is { } chosen)
            {
                return chosen;
            }

            Vector3 position;
            WorldSceneObject? ownerAvatar;
            if (scene is not null)
            {
                objectsByLocalId ??= scene.Objects.ToDictionary(item => item.LocalId);
                position = precomputedPosition
                    ?? (scene.AvatarAttachmentTransforms.TryGetValue(worldObject.Id, out var posedTransform)
                        ? Vector3.Transform(Vector3.Zero, posedTransform)
                        : Vector3.Transform(Vector3.Zero, SecondLifeCoordinates.ResolveObjectTransform(worldObject, objectsByLocalId)));
                ownerAvatar = WorldAttachmentHierarchy.TryFindAvatarAncestor(worldObject, objectsByLocalId, out var owner) ? owner : null;
            }
            else
            {
                // QueueRenderGeometry runs per object as a region streams in; capturing and
                // indexing the whole scene here made area loading O(objects squared).
                position = RenderScene.TryGetAvatarAttachmentTransform(worldObject.Id, out var posedTransform)
                    ? Vector3.Transform(Vector3.Zero, posedTransform)
                    : Vector3.Transform(Vector3.Zero, ResolveSceneObjectTransform(worldObject));
                ownerAvatar = TryFindAvatarAncestorInScene(worldObject);
            }

            if (ownerAvatar is not null)
            {
                // Every part of one avatar must use the same LOD so fitted clothing stays aligned
                // with the body. Choose it from the avatar root once instead of each attachment's
                // arbitrary prim scale, and drop distant avatars quickly: a crowded region can
                // otherwise build millions of full-detail avatar triangles per overlay refresh.
                var avatarPosition = Vector3.Transform(
                    Vector3.Zero,
                    scene is not null
                        ? SecondLifeCoordinates.ResolveObjectTransform(ownerAvatar, objectsByLocalId!)
                        : ResolveSceneObjectTransform(ownerAvatar));
                var avatarDistance = Vector3.Distance(cameraPosition, avatarPosition);
                // G18: the official rigged-volume LOD (LLVOVolume::calcLOD), one value per avatar from
                // the camera distance and the avatar's extents, scaled by RenderVolumeLODFactor. The
                // previous 2/5/10 m tiers dropped every peer to the lowest LOD beyond 10 m.
                // One LOD per avatar with a 10% band around the avatar's last choice, so every worn part
                // switches together and an avatar idling on a threshold does not refetch and rebuild.
                // The local avatar is the outfit the user inspects: it stays at full detail to 24 m and
                // takes the same per-avatar value beyond. Falling through to the per-object choice there
                // (an attachment's prim scale is centimetres) put every worn mesh at its lowest LOD from
                // 24 m, and a fitted outfit's lowest LOD is a few shreds over a bare mesh body.
                var height = (ownerAvatar.Avatar?.HeightScale ?? 1f) * WorldAvatarLodSelector.DefaultAvatarHeight;
                var current = _peerRiggedLods.TryGetValue(ownerAvatar.Id, out var previous) ? previous : -1;
                var lod = WorldAvatarLodSelector.SelectWornMeshLod(
                    avatarDistance,
                    WorldAvatarLodSelector.EstimateAvatarExtentDiagonal(height),
                    (float)_settings.WorldVolumeLodBias,
                    current,
                    ownerAvatar.Id == _selfId);
                if (lod != current)
                {
                    _peerRiggedLods[ownerAvatar.Id] = lod;
                }

                return lod;
            }

            // The position overload: a copy of the object per mesh per scan pass was 0.8 MB/s of garbage.
            return WorldMeshBuilder.SelectMeshLod(worldObject, cameraPosition, position, WorldMeshBuilder.RenderVolumeLodFactor);
        }

        private WorldSceneObject? TryFindAvatarAncestorInScene(WorldSceneObject worldObject)
        {
            var current = worldObject;
            var hasAttachmentRoot = false;
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.AttachmentPoint != 0)
                {
                    hasAttachmentRoot = true;
                }

                if (current.ParentLocalId == 0
                    || RenderScene.TryGetObjectByLocalId(current.ParentLocalId, out var parent) == false
                    || parent is null)
                {
                    return null;
                }

                if (parent.Shape == WorldPrimitiveShape.Avatar)
                {
                    return hasAttachmentRoot ? parent : null;
                }

                current = parent;
            }

            return null;
        }

        private Matrix4x4 ResolveSceneObjectTransform(WorldSceneObject worldObject)
        {
            var transform = Matrix4x4.CreateScale(worldObject.Scale)
                * Matrix4x4.CreateFromQuaternion(worldObject.Rotation)
                * Matrix4x4.CreateTranslation(worldObject.Position);
            var parentLocalId = worldObject.ParentLocalId;
            var visited = new HashSet<uint> { worldObject.LocalId };
            for (var depth = 0; parentLocalId != 0 && depth < 64; depth++)
            {
                if (RenderScene.TryGetObjectByLocalId(parentLocalId, out var parent) == false
                    || parent is null
                    || visited.Add(parent.LocalId) == false)
                {
                    break;
                }

                transform *= Matrix4x4.CreateFromQuaternion(parent.Rotation)
                    * Matrix4x4.CreateTranslation(parent.Position);
                parentLocalId = parent.ParentLocalId;
            }

            return transform;
        }

        private async Task LoadRenderGeometryAsync(
            SecondLifeClient client,
            WorldSceneObject worldObject,
            long generation,
            bool prioritize,
            CancellationToken cancellationToken)
        {
            try
            {
                var geometry = await _worldGeometryAssets.GetAsync(
                    client,
                    worldObject.GeometryAssetId,
                    worldObject.GeometryType,
                    cancellationToken,
                    worldObject.GeometryLod,
                    prioritize,
                    Vector3.Distance(RootPosition(worldObject), RenderCamera.CapturePose().Eye)).ConfigureAwait(false);
                var retryKey = new AssetRetryKey(AssetRetryKind.Shape, worldObject.Id, worldObject.GeometryAssetId);
                if (geometry is not null)
                {
                    _assetRetries.Arrived(retryKey);
                }
                else if (cancellationToken.IsCancellationRequested == false && RenderScene.CaptureVersion().Generation == generation)
                {
                    _assetRetries.Failed(retryKey);
                }

                if (geometry is not null
                    && cancellationToken.IsCancellationRequested == false
                    && RenderScene.ApplyGeometry(
                        worldObject.Id,
                        worldObject.GeometryAssetId,
                        geometry,
                        worldObject.GeometryLod,
                        generation) == true)
                {
                    RenderScene.TryGetObject(worldObject.Id, out var updated);
                    if (updated is not null)
                    {
                        QueueSurfaceAssets(client, updated);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested == true)
            {
            }
        }

        /// <summary>Diagnostics: downloads and decodes any texture id for inspection (environment assets included).</summary>
        internal async Task<WorldTextureAsset?> LoadDiagnosticTextureAsync(Guid textureId, CancellationToken cancellationToken)
        {
            var client = Client ?? throw new InvalidOperationException("The viewer is not connected.");
            return await _worldTextureAssets.GetAsync(client, textureId, cancellationToken, prioritize: true).ConfigureAwait(false);
        }

        /// <summary>
        /// Diagnostics: the raw GLTF JSON of a PBR material asset, so an agent can see the authored
        /// texture UUIDs, factors and extensions behind a face material. Used by <c>GET /material</c>.
        /// </summary>
        internal async Task<string?> LoadDiagnosticMaterialAssetAsync(Guid materialId, CancellationToken cancellationToken)
        {
            var client = Client ?? throw new InvalidOperationException("The viewer is not connected.");
            var bytes = await client.Inventory.GetAssetAsync(materialId, ViewerAssetType.Material, cancellationToken).ConfigureAwait(false);
            var asset = MaterialCodec.Decode(bytes);
            return asset.GltfJson;
        }

        private void QueueRenderTexture(SecondLifeClient client, Guid textureId, bool prioritize = false, int? demandPriority = null)
        {
            // IMG_INVISIBLE is fetched: on a prim it is an ordinary transparent dataserver texture
            // (avatar bake slots filter it with IsRenderable before queueing). The two GL_ALPHA ramps
            // are viewer-local images that the grid does not serve.
            if (textureId == Guid.Empty
                || IsAlphaRampTexture(textureId)
                || textureId == SecondLifeAvatarTextureIds.DefaultAvatar)
            {
                return;
            }

            if (WorldStandardBumpMaps.TryGetCode(textureId, out var standardBump))
            {
                _ = LoadStandardBumpNormalMapAsync(client, textureId, standardBump, _sessionLifetime.Token);
                return;
            }

            _ = LoadRenderTextureAsync(client, textureId, _sessionLifetime.Token, prioritize, demandPriority: prioritize ? null : demandPriority ?? UnknownTextureBucket);
        }

        /// <summary>Publishes a demand upgrade's higher-resolution decode so the next texture sweep uploads it.</summary>
        private void OnTextureUpgraded(WorldTextureAsset texture)
        {
            if (_disposed == true)
            {
                return;
            }

            if (texture.Retain == false)
            {
                // Demand upgrades and refinements are world textures; a published bake retry is retained.
                RenderScene.MarkTextureReloadable(texture.Id);
            }

            RenderScene.ApplyTexture(texture);
        }

        private readonly List<Guid> _textureReloadScratch = [];
        private bool _areColorsOpen;

        /// <summary>
        /// Loads the textures whose released payload the renderer asked for again
        /// (<see cref="WorldScene.RequestTextureReload"/>).
        /// </summary>
        private void DrainTextureReloadRequests(SecondLifeClient client)
        {
            _textureReloadScratch.Clear();
            RenderScene.DrainTextureReloadRequests(_textureReloadScratch);
            var liteDemand = _liteDemandDecode == true && _settings.WorldLiteMode == true;
            _worldTextureAssets.CoarseFirst = s_coarseFirst && _settings.WorldLiteMode;
            _worldTextureAssets.FittingReads = s_fittingReads && _settings.WorldLiteMode;
            if (_worldTextureAssets.CoarseFirst && _areColorsOpen == false)
            {
                _areColorsOpen = true;
                _ = TextureColors.Shared.OpenAsync(Path.Combine(ResolveDecodedTextureCacheDirectory(), "texture-colors"));
            }

            var now = Stopwatch.GetTimestamp();
            if (_liteDemandWaiting.Count > 0)
            {
                // Textures held back on an earlier drain because the demand scan had not sized them yet.
                foreach (var waiting in _liteDemandWaiting.Keys)
                {
                    if (_textureReloadScratch.Contains(waiting) == false)
                    {
                        _textureReloadScratch.Add(waiting);
                    }
                }
            }

            foreach (var textureId in _textureReloadScratch)
            {
                int? demandPriority = null;
                var held = _liteDemandWaiting.TryGetValue(textureId, out var heldSince);
                if (liteDemand == true)
                {
                    // Runs on the UI thread, like the scan that publishes _textureDemand.
                    if (_textureDemand.TryGetValue(textureId, out var bucket) == true && bucket >= 0)
                    {
                        demandPriority = LiteFirstDecodePriority(bucket);
                        _liteDemandDecodeStarts++;
                    }
                    else if (held == false)
                    {
                        // The mesh that uses it was built since the last scan. A load started now would decode at
                        // the tier cap; the scan sizes it within a second or two, so wait for that.
                        _liteDemandWaiting[textureId] = now;
                        if (RenderScene.TryGetTexture(textureId, out _) == true)
                        {
                            _liteDemandWaitingReloads.Add(textureId);
                        }

                        _liteDemandDecodeHeld++;
                        continue;
                    }
                    else if (Stopwatch.GetElapsedTime(heldSince, now).TotalSeconds < LiteDemandWaitSeconds)
                    {
                        continue;
                    }
                    else
                    {
                        _liteDemandDecodeUnknown++;
                    }
                }

                else if (_textureDemand.TryGetValue(textureId, out var known) == true)
                {
                    demandPriority = known;
                }

                if (held == true)
                {
                    _liteDemandWaiting.Remove(textureId);
                    var heldAsReload = _liteDemandWaitingReloads.Remove(textureId);
                    if (ShouldSkipHeldTextureLoad(
                            RenderScene.TryGetTexture(textureId, out _),
                            RenderScene.IsTextureUploaded(textureId),
                            heldAsReload) == true)
                    {
                        continue;
                    }
                }

                Interlocked.Increment(ref _textureQueuedReload);
                // The repair scan that follows would find it missing still and ask for it a second time
                _textureRetryTimestamps[textureId] = now;
                _ = LoadRenderTextureAsync(client, textureId, _sessionLifetime.Token, prioritize: false, reload: true, demandPriority);
            }

            Volatile.Write(ref _liteDemandWaitingCount, _liteDemandWaiting.Count);
        }

        /// <summary>
        /// Whether a texture load that waited for its demand bucket is no longer needed. A first load is not needed
        /// once the scene holds the texture: it arrived through another request. A reload the renderer asked for
        /// (GPU eviction, a lower dimension limit, a new GL context) is for a record the scene held all along with
        /// its payload released, so the record being there says nothing; only a payload that is back does.
        /// </summary>
        internal static bool ShouldSkipHeldTextureLoad(bool present, bool payloadReleased, bool heldAsReload)
        {
            return present == true && (heldAsReload == false || payloadReleased == false);
        }

        /// <summary>
        /// Lite mode's bucket for a texture's first decode. A surface outside the view cone (bucket 4) would
        /// decode at 128 px and wait for an upgrade when the camera turns; it starts as a medium surface (256 px)
        /// instead, so a turn shows something usable before the upgrades arrive.
        /// </summary>
        internal static int LiteFirstDecodePriority(int demandBucket)
        {
            return demandBucket >= 4 ? 2 : Math.Max(0, demandBucket);
        }

        private async Task LoadRenderTextureAsync(
            SecondLifeClient client,
            Guid textureId,
            CancellationToken cancellationToken,
            bool prioritize = false,
            bool reload = false,
            int? demandPriority = null)
        {
            if (reload == false && RenderScene.IsTextureUploaded(textureId) == true)
            {
                // Already on the GPU with its payload released: every object update that references the
                // texture queues it, and fetching it again would reload what the renderer does not need.
                if (prioritize == true)
                {
                    RenderScene.RetainTexture(textureId);
                }

                return;
            }

            if (reload == false && RenderScene.IsInactiveEvictedTexture(textureId) == true)
            {
                // Evicted while nothing drew it and still undrawn: loading it again only fed the evict/reload
                // loop. The scene queues a reload once an active mesh references it (SetActiveTextureIds).
                Interlocked.Increment(ref _inactiveTextureLoadsSkipped);
                return;
            }

            // The scene only uploads world textures and drops the RGBA of compressed ones at apply, so the load is
            // upload-only unless the scene keeps the pixels (terrain PBR).
            var texture = await _worldTextureAssets
                .GetAsync(client, textureId, cancellationToken, prioritize, pixelsRequired: RenderScene.NeedsTexturePixels(textureId), demandPriority)
                .ConfigureAwait(false);
            if (texture is not null && cancellationToken.IsCancellationRequested == false)
            {
                RenderScene.MarkTextureReloadable(textureId);
                // Textures are content-addressed and remain valid across a scene generation change.
                // The old generation guard discarded downloads that completed during region entry or
                // a teleport, leaving mesh and attachment faces untextured with no retry.
                RenderScene.ApplyTexture(texture);
            }
        }

        private async Task LoadRenderMaterialAsync(SecondLifeClient client, Guid objectId, Guid materialId, CancellationToken cancellationToken)
        {
            RenderScene.TryGetObject(objectId, out var asking);
            var regionHandle = asking is { RegionHandle: not 0 } ? asking.RegionHandle : client.Avatar.Location?.RegionHandle ?? 0;
            var legacy = await _worldMaterialAssets.GetAsync(client, regionHandle, materialId, cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested == true)
            {
                return;
            }

            var retryKey = new AssetRetryKey(AssetRetryKind.LegacyMaterial, objectId, materialId);
            if (legacy is null)
            {
                _assetRetries.Failed(retryKey);
                return;
            }

            _assetRetries.Arrived(retryKey);

            RenderScene.TryGetObject(objectId, out var current);
            if (current is null)
            {
                return;
            }

            var changed = false;
            var materials = WorldSurfaceMaterialInterner.Map(current.FaceMaterials, (material, _) =>
            {
                if (material.LegacyMaterialId != materialId)
                {
                    return material;
                }

                changed = true;
                return ApplyLegacyMaterial(material, legacy);
            });
            if (changed == true
                && RenderScene.ApplyFaceMaterials(objectId, current.FaceMaterials, materials) == true
                && ShowsLegacyMaterial(current, materials, materialId) == true)
            {
                QueueLegacyMaterialMap(client, legacy.NormalMap);
                QueueLegacyMaterialMap(client, legacy.SpecularMap);
            }
        }

        /// <summary>Whether a face that exists and can be seen has the material.</summary>
        private bool ShowsLegacyMaterial(WorldSceneObject owner, IReadOnlyList<WorldSurfaceMaterial> materials, Guid materialId)
        {
            var faceCount = Math.Min(materials.Count, ExistingFaceCount(owner));
            for (var face = 0; face < faceCount; face++)
            {
                if (materials[face].LegacyMaterialId == materialId && materials[face].IsFullyTransparent == false)
                {
                    return true;
                }
            }

            return false;
        }

        private async Task LoadRenderPbrMaterialAsync(SecondLifeClient client, Guid objectId, Guid materialId, CancellationToken cancellationToken)
        {
            try
            {
                var pbr = await _worldPbrMaterialAssets.GetAsync(client, materialId, cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                var retryKey = new AssetRetryKey(AssetRetryKind.PbrMaterial, objectId, materialId);
                if (pbr is null)
                {
                    _assetRetries.Failed(retryKey);
                    return;
                }

                _assetRetries.Arrived(retryKey);
                RenderScene.TryGetObject(objectId, out var current);
                var location = client.Avatar.Location;
                if (current is null || location is null)
                {
                    return;
                }

                var overrides = client.Objects.GetMaterialOverride(
                    current.RegionHandle != 0 ? current.RegionHandle : location.RegionHandle,
                    current.SimulatorLocalId);
                var materials = WorldSurfaceMaterialInterner.Map(
                    current.FaceMaterials,
                    (material, face) =>
                    {
                        if (material.PbrMaterialId != materialId)
                        {
                            return material;
                        }

                        var faceOverride = overrides?.Faces.FirstOrDefault(entry => entry.Face == face);
                        var faceMaterial = WithTextureEntryState(pbr, material);
                        return faceOverride is null ? faceMaterial : ApplyPbrOverride(faceMaterial, faceOverride);
                    },
                    face => overrides?.Faces.Any(entry => entry.Face == face) == true);
                if (RenderScene.ApplyFaceMaterials(objectId, current.FaceMaterials, materials))
                {
                    QueueRenderTextures(client, materials, prioritize: false, current);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        }

        /// <summary>
        /// Starts tracking the region environment of the region the agent is now in. The destination
        /// region usually ran as a child agent until the crossing, so its ExtEnvironment document is
        /// already loaded and can seed the border blend immediately; otherwise the agent capability
        /// supplies it. The previous region's sample stays on screen until then (the official viewer
        /// keeps the current sky until the new document is applied) and then blends over
        /// TRANSITION_DEFAULT (5 s) on a crossing or TRANSITION_FAST (1 s) during a teleport.
        /// </summary>
        private void RefreshRenderEnvironmentRegion(SecondLifeClient client, ulong regionHandle)
        {
            if (regionHandle == 0 || _environmentRequestHandle == regionHandle)
            {
                return;
            }

            var changedRegion = _environmentRegionHandle != 0 && _environmentRegionHandle != regionHandle;
            _environmentRegionHandle = regionHandle;
            _environmentRequestHandle = regionHandle;
            if (changedRegion)
            {
                // Keep the presented lighting while the new region's document loads: clearing the
                // document stops RefreshEnvironmentLighting from advancing the outgoing sample. The
                // parcel layer belonged to the previous region's parcels as well.
                _environmentSettings = null;
                _regionEnvironmentSettings = null;
                _parcelEnvironmentSettings = null;
                _parcelEnvironmentId = null;
                _parcelEnvironmentRequestId = 0;
                _lastEnvironmentPosition = double.NaN;
                _lastEnvironmentTrack = -1;
            }

            EnvironmentSettings? cached = null;
            try
            {
                cached = client.Regions.GetEnvironment(regionHandle);
            }
            catch (InvalidOperationException)
            {
                // The event pump can deliver RegionEntered while the session's Connected task is
                // still completing; the async fetch below runs once the session settles.
            }

            if (cached is not null)
            {
                _regionEnvironmentSettings = cached;
                ApplyEnvironmentSelection();
            }

            _ = LoadEnvironmentLightingAsync(client, regionHandle, cached, _sessionLifetime.Token);
        }

        /// <summary>
        /// Fetches the active region's ExtEnvironment document and installs it when the cached child
        /// document did not already cover the crossing. A failure with no cached document falls back
        /// to the fixed daylight instead of holding the previous region's sky indefinitely.
        /// </summary>
        private async Task LoadEnvironmentLightingAsync(
            SecondLifeClient client,
            ulong regionHandle,
            EnvironmentSettings? cached,
            CancellationToken cancellationToken)
        {
            try
            {
                var settings = await client.Environment.GetRegionAsync(cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_environmentRegionHandle == regionHandle)
                    {
                        _regionEnvironmentSettings = settings;
                        ApplyEnvironmentSelection();
                    }
                });
            }
            catch (Exception exception) when (exception is EnvironmentException or GridException or InvalidOperationException or OperationCanceledException)
            {
                var retry = exception is InvalidOperationException or OperationCanceledException;
                // A region that does not grant ExtEnvironment may still serve the legacy Windlight
                // EnvironmentSettings document; the official viewer switches to it when the EEP capability is
                // absent (llenvironment.cpp:1871-1895). Only a successful install keeps the fixed-daylight
                // fallback below from clearing the lighting.
                var legacyInstalled = retry == false
                    && await TryLoadLegacyEnvironmentLightingAsync(client, regionHandle, cancellationToken).ConfigureAwait(false);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_environmentRegionHandle != regionHandle)
                    {
                        return;
                    }

                    if (retry)
                    {
                        // The session or capabilities were not ready for this request; allow the next
                        // region refresh (the login snapshot) to try again.
                        _environmentRequestHandle = 0;
                        return;
                    }

                    // The region may not grant ExtEnvironment; a parcel environment can still apply,
                    // and otherwise the renderer falls back to fixed daylight.
                    if (legacyInstalled == false
                        && cached is null
                        && _regionEnvironmentSettings is null
                        && _parcelEnvironmentSettings is null)
                    {
                        RenderEnvironmentLighting = null;
                    }

                    if (exception is EnvironmentException { IsPassing: true })
                    {
                        _ = AskForSkyLaterAsync(
                            () => _environmentRegionHandle == regionHandle && _environmentRequestHandle == regionHandle,
                            () => LoadEnvironmentLightingAsync(client, regionHandle, cached, cancellationToken),
                            cancellationToken);
                    }
                });
            }
        }

        /// <summary>A sky that the servers could not give is asked for again; without this it was missing for the whole visit.</summary>
        private static async Task AskForSkyLaterAsync(Func<bool> isStillWanted, Func<Task> ask, CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (isStillWanted())
            {
                DiagnosticsHub.Record("environment", "Sky asked for again.", null);
                await ask().ConfigureAwait(true);
            }
        }

        /// <summary>
        /// Fetches the legacy Windlight document through the EnvironmentSettings capability and converts it
        /// into the day-cycle model the renderer consumes (LLEnvironmentRequest + buildFromLegacyMessage,
        /// llwlhandlers.cpp:75-149, llsettingsvo.cpp:1320-1374). Best effort: a missing grant, a document for
        /// another region or a conversion without sky keyframes leaves the caller on the fixed-daylight path.
        /// </summary>
        private async Task<bool> TryLoadLegacyEnvironmentLightingAsync(
            SecondLifeClient client,
            ulong regionHandle,
            CancellationToken cancellationToken)
        {
            GridHttp.LegacyEnvironmentSettings? legacy;
            try
            {
                legacy = await client.Environment.GetLegacyAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or EnvironmentException)
            {
                return false;
            }

            if (legacy is null || EnvironmentSettings.FromLegacy(legacy) is not { } settings)
            {
                DiagnosticsHub.Record("environment", "Legacy Windlight environment unavailable.", new
                {
                    regionHandle,
                    regionId = legacy?.RegionId,
                    matchesRegion = legacy?.MatchesRegion,
                });
                return false;
            }

            var installed = false;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_environmentRegionHandle != regionHandle)
                {
                    return;
                }

                _regionEnvironmentSettings = settings;
                ApplyEnvironmentSelection();
                installed = true;
                DiagnosticsHub.Record("environment", "Legacy Windlight environment applied.", new
                {
                    regionHandle,
                    regionId = legacy.RegionId,
                    frames = settings.FrameCount,
                    tracks = settings.Tracks.Count,
                    dayLength = settings.DayLength,
                    dayOffset = settings.DayOffset,
                });
            });
            return installed;
        }

        /// <summary>
        /// Starts tracking the environment of the agent's current parcel. The viewer selects a parcel
        /// environment over the region one when the parcel defines its own day cycle
        /// (LLEnvironment::getSelectedEnvironmentInstance walks ENV_PARCEL before ENV_REGION), and
        /// clears the parcel selection when the document says it inherits. The change blends with the
        /// same TRANSITION_DEFAULT as a region crossing.
        /// </summary>
        internal void RefreshRenderParcelEnvironment(SecondLifeClient client, int parcelId)
        {
            if (parcelId <= 0 || _parcelEnvironmentRequestId == parcelId)
            {
                return;
            }

            _parcelEnvironmentRequestId = parcelId;
            var regionHandle = _environmentRegionHandle;
            _parcelEnvironmentRequestRegionHandle = regionHandle;
            _ = LoadParcelEnvironmentAsync(client, parcelId, regionHandle, _sessionLifetime.Token);
        }

        private async Task LoadParcelEnvironmentAsync(
            SecondLifeClient client,
            int parcelId,
            ulong regionHandle,
            CancellationToken cancellationToken)
        {
            try
            {
                var settings = await client.Environment.GetParcelAsync(parcelId, cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_parcelEnvironmentRequestId != parcelId
                        || _environmentRegionHandle != regionHandle
                        || regionHandle != _parcelEnvironmentRequestRegionHandle)
                    {
                        return;
                    }

                    // A document without a usable day cycle (or one the server reports for the region
                    // rather than this parcel) means the parcel inherits the region environment; the
                    // viewer clears ENV_PARCEL in that case (llenvironment.cpp:1790-1810).
                    var definesEnvironment = ParcelEnvironmentDefinesItsOwnDayCycle(settings, parcelId);
                    _parcelEnvironmentId = parcelId;
                    _parcelEnvironmentSettings = definesEnvironment ? settings : null;
                    DiagnosticsHub.Record("environment", "Parcel environment resolved.", new
                    {
                        parcelId,
                        regionHandle,
                        name = settings.Name,
                        documentParcelId = settings.ParcelId,
                        ownsEnvironment = definesEnvironment,
                        frames = settings.FrameCount,
                        tracks = settings.Tracks.Count,
                    });
                    ApplyEnvironmentSelection();
                });
            }
            catch (Exception exception) when (exception is EnvironmentException or GridException or InvalidOperationException or OperationCanceledException)
            {
                var retry = exception is InvalidOperationException or OperationCanceledException;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_parcelEnvironmentRequestId != parcelId
                        || _environmentRegionHandle != regionHandle
                        || regionHandle != _parcelEnvironmentRequestRegionHandle)
                    {
                        return;
                    }

                    if (retry)
                    {
                        // The session or capabilities were not ready; the periodic parcel refresh
                        // re-requests the same parcel instead of stranding it on the region sky.
                        _parcelEnvironmentRequestId = 0;
                        return;
                    }

                    // The request failed: fall back to the region document rather than keeping a
                    // previous parcel's sky over this one.
                    _parcelEnvironmentId = parcelId;
                    _parcelEnvironmentSettings = null;
                    DiagnosticsHub.Record("environment", "Parcel environment unavailable.", new
                    {
                        parcelId,
                        regionHandle,
                        code = exception is EnvironmentException environmentError
                            ? environmentError.Code
                            : exception.GetType().Name,
                    });
                    ApplyEnvironmentSelection();
                    if (exception is EnvironmentException { IsPassing: true })
                    {
                        _ = AskForSkyLaterAsync(
                            () => _parcelEnvironmentRequestId == parcelId && _environmentRegionHandle == regionHandle,
                            () => LoadParcelEnvironmentAsync(client, parcelId, regionHandle, cancellationToken),
                            cancellationToken);
                    }
                });
            }
        }

        /// <summary>
        /// True when an ExtEnvironment response is this parcel's own day cycle. The server marks the
        /// owning parcel in <c>parcel_id</c> and the viewer requires both the water and sky tracks
        /// (llenvironment.cpp:1760-1785); responses that omit or negate the id describe the region.
        /// </summary>
        internal static bool ParcelEnvironmentDefinesItsOwnDayCycle(EnvironmentSettings settings, int parcelId)
        {
            if (settings.ParcelId != parcelId)
            {
                return false;
            }

            var hasSky = false;
            var hasWater = false;
            foreach (var track in settings.Tracks)
            {
                foreach (var keyframe in track.Keyframes)
                {
                    if (string.Equals(keyframe.Type, "sky", StringComparison.OrdinalIgnoreCase))
                    {
                        hasSky = true;
                    }
                    else if (string.Equals(keyframe.Type, "water", StringComparison.OrdinalIgnoreCase))
                    {
                        hasWater = true;
                    }
                }
            }

            return hasSky && hasWater;
        }

        /// <summary>
        /// Installs the environment the viewer would select for the agent: an experience push when one
        /// is active, otherwise the parcel's own document, otherwise the region's
        /// (ENV_PUSH before ENV_PARCEL before ENV_REGION).
        /// </summary>
        private void ApplyEnvironmentSelection(double? transitionSeconds = null)
        {
            var effective = BuildPersonalEnvironmentSettings()
                ?? BuildPushedEnvironmentSettings()
                ?? _parcelEnvironmentSettings
                ?? _regionEnvironmentSettings;
            if (effective is not null)
            {
                InstallEnvironmentSettings(effective, transitionSeconds);
            }
        }

        /// <summary>
        /// Applies one PushExpEnvironment generic message (llenvironment.cpp:2455-2490): a clear removes
        /// the experience layer, a partial push injects the inline sky/water maps, and a full push loads
        /// the named settings asset through ViewerAsset first. A newer push or clear supersedes an asset
        /// that is still downloading.
        /// </summary>
        internal void HandleEnvironmentPush(EnvironmentPushReceivedEvent push)
        {
            _environmentPushGeneration++;
            var generation = _environmentPushGeneration;
            DiagnosticsHub.Record("environment", "Experience environment push received.", new
            {
                experienceId = push.ExperienceId,
                action = push.Action.ToString(),
                transitionSeconds = push.TransitionSeconds,
                assetId = push.AssetId,
                objectName = push.ObjectName,
                parcelName = push.ParcelName,
                settingsType = push.Settings is LlsdXml.Map root ? SettingsCodec.ReadType(root) : null,
                hasSky = PushContainsSection(push.Settings, "sky"),
                hasWater = PushContainsSection(push.Settings, "water"),
            });

            switch (push.Action)
            {
                case EnvironmentPushAction.ClearEnvironment:
                    // A clear only removes that experience's injection (llenvironment.cpp:3329-3373).
                    if (_pushedEnvironment is { } active && active.ExperienceId == push.ExperienceId)
                    {
                        _pushedEnvironment = null;
                        ApplyEnvironmentSelection(push.TransitionSeconds);
                    }

                    break;
                case EnvironmentPushAction.PushPartialEnvironment:
                    if (push.Settings is LlsdXml.Map partial)
                    {
                        _pushedEnvironment = new PushedEnvironment(push.ExperienceId, partial, Partial: true);
                        ApplyEnvironmentSelection(push.TransitionSeconds);
                    }

                    break;
                case EnvironmentPushAction.PushFullEnvironment:
                    if (push.AssetId is { } assetId && _session.Client is { } client)
                    {
                        _ = LoadPushedEnvironmentAsync(client, push.ExperienceId, assetId, generation, push.TransitionSeconds, _sessionLifetime.Token);
                    }

                    break;
            }
        }

        private static bool PushContainsSection(LlsdXml.Value? settings, string name)
        {
            return settings is LlsdXml.Map map && map.Entries.ContainsKey(name);
        }

        /// <summary>
        /// Clears an active environment push when the resident blocks or forgets that experience. The
        /// viewer's experience_permission pump maps Block to an instant clear and Forget to
        /// TRANSITION_FAST (1 s) (llenvironment.cpp:2612-2621).
        /// </summary>
        internal void HandleExperiencePermissionChanged(ExperiencePermissionChangedEvent change)
        {
            if (_pushedEnvironment is not { } active || active.ExperienceId != change.ExperienceId)
            {
                return;
            }

            if (string.Equals(change.Permission, "Block", StringComparison.OrdinalIgnoreCase))
            {
                _pushedEnvironment = null;
                _environmentPushGeneration++;
                ApplyEnvironmentSelection(0);
            }
            else if (string.Equals(change.Permission, "Forget", StringComparison.OrdinalIgnoreCase))
            {
                _pushedEnvironment = null;
                _environmentPushGeneration++;
                ApplyEnvironmentSelection(1);
            }
        }

        private async Task LoadPushedEnvironmentAsync(
            SecondLifeClient client,
            Guid experienceId,
            Guid assetId,
            int generation,
            double transitionSeconds,
            CancellationToken cancellationToken)
        {
            try
            {
                var bytes = await client.Inventory.GetAssetAsync(assetId, ViewerAssetType.Settings, cancellationToken).ConfigureAwait(false);
                var value = SettingsCodec.Decode(bytes);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (generation != _environmentPushGeneration || value is not LlsdXml.Map root)
                    {
                        return;
                    }

                    _pushedEnvironment = new PushedEnvironment(experienceId, root, Partial: false);
                    ApplyEnvironmentSelection(transitionSeconds);
                });
            }
            catch (Exception exception) when (exception is GridException or FormatException or InvalidOperationException or OperationCanceledException or ArgumentException)
            {
                DiagnosticsHub.Record("environment", "Experience environment asset unavailable.", new
                {
                    assetId,
                    code = exception is EnvironmentException environmentError
                        ? environmentError.Code
                        : exception is GridException gridError ? gridError.Code.ToString() : exception.GetType().Name,
                });
            }
        }

        /// <summary>
        /// Builds the effective document for the active experience push, layered over the current base
        /// (parcel or region). A full push replaces its sky/water setting statically; a partial push
        /// merges its keys into every base frame so the base animation is retained under the overrides.
        /// </summary>
        private EnvironmentSettings? BuildPushedEnvironmentSettings()
        {
            if (_pushedEnvironment is not { } pushed)
            {
                return null;
            }

            var baseSettings = _parcelEnvironmentSettings ?? _regionEnvironmentSettings;
            var dayLength = baseSettings?.DayLength ?? EnvironmentSettings.DefaultDayLength;
            var dayOffset = baseSettings?.DayOffset ?? EnvironmentSettings.DefaultDayOffset;
            var type = SettingsCodec.ReadType(pushed.Root);
            if (string.Equals(type, "daycycle", StringComparison.OrdinalIgnoreCase))
            {
                return EnvironmentSettings.ReadDayCycle(pushed.Root, dayLength, dayOffset) is { } day
                    ? day with { Name = day.Name ?? "Experience environment" }
                    : null;
            }

            var sky = string.Equals(type, "sky", StringComparison.OrdinalIgnoreCase)
                ? pushed.Root
                : pushed.Root.Entries.GetValueOrDefault("sky") as LlsdXml.Map;
            var water = string.Equals(type, "water", StringComparison.OrdinalIgnoreCase)
                ? pushed.Root
                : pushed.Root.Entries.GetValueOrDefault("water") as LlsdXml.Map;
            if (sky is null && water is null)
            {
                return null;
            }

            return pushed.Partial
                ? MergePartialEnvironment(baseSettings, sky, water, dayLength, dayOffset)
                : MergePushedEnvironment(baseSettings, sky, water, dayLength, dayOffset);
        }

        internal static EnvironmentSettings MergePushedEnvironment(
            EnvironmentSettings? baseSettings,
            LlsdXml.Map? sky,
            LlsdXml.Map? water,
            double dayLength,
            double dayOffset)
        {
            var tracks = baseSettings is null ? [] : new List<EnvironmentTrack>(baseSettings.Tracks);
            var frames = CopyFrames(baseSettings);
            if (sky is not null)
            {
                ReplaceTrackOfType(tracks, "sky", new EnvironmentKeyframe(0, "$push-sky", "sky", null));
                frames["$push-sky"] = sky;
            }

            if (water is not null)
            {
                ReplaceTrackOfType(tracks, "water", new EnvironmentKeyframe(0, "$push-water", "water", null));
                frames["$push-water"] = water;
            }

            return CreatePushedSettings(tracks, frames, baseSettings, dayLength, dayOffset);
        }

        internal static EnvironmentSettings MergePartialEnvironment(
            EnvironmentSettings? baseSettings,
            LlsdXml.Map? sky,
            LlsdXml.Map? water,
            double dayLength,
            double dayOffset)
        {
            var tracks = baseSettings is null ? [] : new List<EnvironmentTrack>(baseSettings.Tracks);
            var frames = CopyFrames(baseSettings);
            MergePartialSection(tracks, frames, "sky", sky);
            MergePartialSection(tracks, frames, "water", water);
            return CreatePushedSettings(tracks, frames, baseSettings, dayLength, dayOffset);
        }

        private static EnvironmentSettings CreatePushedSettings(
            List<EnvironmentTrack> tracks,
            Dictionary<string, LlsdXml.Value> frames,
            EnvironmentSettings? baseSettings,
            double dayLength,
            double dayOffset)
        {
            return new EnvironmentSettings
            {
                Name = "Experience environment",
                IsDefault = false,
                DayLength = dayLength,
                DayOffset = dayOffset,
                Tracks = tracks.AsReadOnly(),
                Frames = frames,
                FrameCount = frames.Count,
                TrackAltitudes = baseSettings?.TrackAltitudes ?? Array.Empty<double>(),
            };
        }

        private static Dictionary<string, LlsdXml.Value> CopyFrames(EnvironmentSettings? settings)
        {
            var frames = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
            if (settings is not null)
            {
                foreach (var (name, frame) in settings.Frames)
                {
                    frames[name] = frame;
                }
            }

            return frames;
        }

        private static void ReplaceTrackOfType(List<EnvironmentTrack> tracks, string type, EnvironmentKeyframe keyframe)
        {
            tracks.RemoveAll(track => track.Keyframes.Any(existing =>
                string.Equals(existing.Type, type, StringComparison.OrdinalIgnoreCase)));
            tracks.Add(new EnvironmentTrack([keyframe]));
        }

        private static void MergePartialSection(
            List<EnvironmentTrack> tracks,
            Dictionary<string, LlsdXml.Value> frames,
            string type,
            LlsdXml.Map? overrides)
        {
            if (overrides is null)
            {
                return;
            }

            var merged = false;
            foreach (var track in tracks)
            {
                if (track.Keyframes.Any(keyframe => string.Equals(keyframe.Type, type, StringComparison.OrdinalIgnoreCase)) == false)
                {
                    continue;
                }

                foreach (var keyframe in track.Keyframes)
                {
                    if (string.Equals(keyframe.Type, type, StringComparison.OrdinalIgnoreCase) == false
                        || frames.TryGetValue(keyframe.KeyName, out var existing) == false
                        || existing is not LlsdXml.Map existingMap)
                    {
                        continue;
                    }

                    frames[keyframe.KeyName] = MergeLlsdMaps(existingMap, overrides);
                    merged = true;
                }
            }

            if (merged == false)
            {
                // No base frame of this type: the overrides form a static frame of their own.
                var keyName = "$push-" + type;
                frames[keyName] = overrides;
                tracks.Add(new EnvironmentTrack([new EnvironmentKeyframe(0, keyName, type, null)]));
            }
        }

        private static LlsdXml.Map MergeLlsdMaps(LlsdXml.Map baseMap, LlsdXml.Map overrides)
        {
            var entries = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
            foreach (var (name, value) in baseMap.Entries)
            {
                entries[name] = value;
            }

            foreach (var (name, value) in overrides.Entries)
            {
                entries[name] = value;
            }

            return new LlsdXml.Map(entries);
        }

        /// <summary>
        /// Installs one environment document on the dispatcher. Installing a document equal to the one
        /// already in use does not restart the blend (the cached child document and the agent capability
        /// return the same region document). A push's own transition time overrides the region default.
        /// </summary>
        private void InstallEnvironmentSettings(EnvironmentSettings settings, double? transitionSeconds = null)
        {
            if (_environmentSettings is not null && EnvironmentDocumentsMatch(_environmentSettings, settings))
            {
                return;
            }

            var from = _renderEnvironmentLighting;
            _environmentSettings = settings;
            _environmentTextureRequests.Clear();
            _lastEnvironmentPosition = double.NaN;
            _lastEnvironmentTrack = -1;
            var duration = transitionSeconds is { } requested
                ? Math.Clamp(requested, 0, 30)
                : _nextEnvironmentTransitionDuration;
            if (from is not null && duration > 0)
            {
                _environmentTransitionFrom = from;
                _environmentTransitionStartedAt = TrueTime.UtcNow;
                _environmentTransitionDuration = duration;
                _environmentTransitionTimer.Start();
            }
            else
            {
                _environmentTransitionFrom = null;
                _environmentTransitionTimer.Stop();
                // No fade: the sky is about to change immediately, so the reflection probes must
                // recapture (the viewer resets its reflection maps on a sky/water environment change).
                RenderScene.MarkProbesStale();
            }

            // Both sky frames' textures are needed across the blend; request the incoming set now so
            // it is resident when the ids switch at the blend's break point.
            if (Client is { } client
                && WorldEnvironment.Resolve(settings, TrueTime.UtcNow, EffectiveForcedEnvironmentPosition, CurrentEnvironmentAltitude) is { } incoming)
            {
                QueueEnvironmentTextures(client, ApplyAtmosphereOverrides(incoming));
            }

            RefreshEnvironmentLighting();
        }

        /// <summary>
        /// True when two parsed documents describe the same region environment. The child seed and
        /// the agent capability return the same JSON document, but their resolved frame collections
        /// are separate objects, so compare the identity fields and keyframe layout instead of
        /// restarting a transition for an identical document.
        /// </summary>
        internal static bool EnvironmentDocumentsMatch(EnvironmentSettings current, EnvironmentSettings next)
        {
            if (current.AssetId != next.AssetId
                || current.EnvironmentVersion != next.EnvironmentVersion
                || current.IsDefault != next.IsDefault
                || current.DayAssetId != next.DayAssetId
                || current.DayLength != next.DayLength
                || current.DayOffset != next.DayOffset
                || current.FrameCount != next.FrameCount
                || current.Tracks.Count != next.Tracks.Count)
            {
                return false;
            }

            for (var index = 0; index < current.Tracks.Count; index++)
            {
                var currentKeyframes = current.Tracks[index].Keyframes;
                var nextKeyframes = next.Tracks[index].Keyframes;
                if (currentKeyframes.Count != nextKeyframes.Count)
                {
                    return false;
                }

                for (var keyframe = 0; keyframe < currentKeyframes.Count; keyframe++)
                {
                    if (currentKeyframes[keyframe] != nextKeyframes[keyframe])
                    {
                        return false;
                    }
                }
            }

            // Identical keyframe layouts can still carry different frame values (a parcel environment
            // may reuse the region's key names with its own sky/water settings), so compare the
            // resolved frames structurally as well. LlsdXml maps use dictionary reference equality,
            // which would otherwise make every pair of documents look identical.
            if (current.Frames.Count != next.Frames.Count)
            {
                return false;
            }

            foreach (var (name, frame) in current.Frames)
            {
                if (next.Frames.TryGetValue(name, out var other) == false
                    || LlsdValuesEqual(frame, other) == false)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool LlsdValuesEqual(LlsdXml.Value current, LlsdXml.Value next)
        {
            // Scalar<T> and Undefined are records whose value equality is exactly what is needed; the
            // map and array records compare their collection references, so recurse into those.
            if (current is LlsdXml.Array array)
            {
                if (next is not LlsdXml.Array otherArray || array.Items.Count != otherArray.Items.Count)
                {
                    return false;
                }

                for (var index = 0; index < array.Items.Count; index++)
                {
                    if (LlsdValuesEqual(array.Items[index], otherArray.Items[index]) == false)
                    {
                        return false;
                    }
                }

                return true;
            }

            if (current is LlsdXml.Map map)
            {
                if (next is not LlsdXml.Map otherMap || map.Entries.Count != otherMap.Entries.Count)
                {
                    return false;
                }

                foreach (var (key, value) in map.Entries)
                {
                    if (otherMap.Entries.TryGetValue(key, out var otherValue) == false
                        || LlsdValuesEqual(value, otherValue) == false)
                    {
                        return false;
                    }
                }

                return true;
            }

            return Equals(current, next);
        }

        /// <summary>
        /// Re-resolves the active sky frame from the cached environment document and advances any
        /// active region-environment blend. Called from the 1 s world timer (sub-threshold day-cycle
        /// ticks skip the resolve) and from the fade timer while a transition runs.
        /// </summary>
        private void RefreshEnvironmentLighting()
        {
            var settings = _environmentSettings;
            if (settings is null)
            {
                return;
            }

            var now = TrueTime.UtcNow;
            var forcedPosition = EffectiveForcedEnvironmentPosition;
            var position = forcedPosition ?? WorldEnvironment.TrackPosition(settings.DayLength, settings.DayOffset, now);
            // The viewer selects the sky track from the agent's region-local altitude
            // (LLEnvironment::onAgentPositionHasChanged); crossing a track threshold must re-resolve
            // even when the day-cycle position has barely moved.
            var altitude = CurrentEnvironmentAltitude;
            var track = WorldEnvironment.CalculateSkyTrackForAltitude(settings.TrackAltitudes, altitude);
            if (_environmentTransitionFrom is null
                && forcedPosition is null
                && track == _lastEnvironmentTrack
                && double.IsFinite(position)
                && Math.Abs(position - _lastEnvironmentPosition) < 0.0005)
            {
                return;
            }

            var lighting = WorldEnvironment.Resolve(settings, now, forcedPosition, altitude);
            if (lighting is null)
            {
                // A document without a usable sky track cannot blend; keep the presented sample and
                // end the transition instead of leaving the fade timer running forever.
                _environmentTransitionFrom = null;
                _environmentTransitionTimer.Stop();
                return;
            }

            lighting = ApplyAtmosphereOverrides(lighting);
            if (_environmentTransitionFrom is null
                && _lastEnvironmentTrack >= 0
                && track != _lastEnvironmentTrack
                && _renderEnvironmentLighting is { } previousTrackSample)
            {
                // A sky-track change blends over LLEnvironment::TRANSITION_ALTITUDE (5 s) as the
                // viewer's LLSettingsDay track blender does (llenvironment.cpp:256,2808-2825).
                _environmentTransitionFrom = previousTrackSample;
                _environmentTransitionStartedAt = now;
                _environmentTransitionDuration = 5;
                _environmentTransitionTimer.Start();
            }

            if (_environmentTransitionFrom is { } from)
            {
                var elapsed = (now - _environmentTransitionStartedAt).TotalSeconds;
                var mix = elapsed / Math.Max(0.001, _environmentTransitionDuration);
                if (mix >= 1)
                {
                    _environmentTransitionFrom = null;
                    _environmentTransitionTimer.Stop();
                    // The blended sky has settled; recapture the reflection probes once so their
                    // cubemaps show the finished environment instead of the outgoing one.
                    RenderScene.MarkProbesStale();
                }
                else
                {
                    lighting = WorldEnvironmentLighting.Lerp(from, lighting, (float)mix);
                }
            }

            RenderEnvironmentLighting = lighting;
            _lastEnvironmentPosition = lighting.Position;
            _lastEnvironmentTrack = track;
            if (Client is { } client)
            {
                QueueEnvironmentTextures(client, lighting);
            }
        }

        /// <summary>The agent's region-local Z, the altitude the viewer selects the sky track with.</summary>
        private double CurrentEnvironmentAltitude => Client?.Avatar.Location?.Position.Z ?? 0;

        /// <summary>
        /// Loads the sky frame's authored cloud, moon, rainbow and halo textures and the water normal
        /// map into the scene texture cache; the viewport keeps them resident through ActiveTextureIds
        /// and samples them in the sky and water passes.
        /// </summary>
        private void QueueEnvironmentTextures(SecondLifeClient client, WorldEnvironmentLighting lighting)
        {
            QueueEnvironmentTexture(client, lighting.CloudTextureId);
            QueueEnvironmentTexture(client, lighting.MoonTextureId);
            QueueEnvironmentTexture(client, lighting.SunTextureId);
            QueueEnvironmentTexture(client, lighting.WaterNormalTextureId);
            QueueEnvironmentTexture(client, lighting.RainbowTextureId);
            QueueEnvironmentTexture(client, lighting.HaloTextureId);
            QueueEnvironmentTexture(client, lighting.BloomTextureId);
            foreach (var nextId in lighting.NextTextureIds)
            {
                QueueEnvironmentTexture(client, nextId);
            }
        }

        private void QueueEnvironmentTexture(SecondLifeClient client, Guid textureId)
        {
            if (textureId != Guid.Empty && _environmentTextureRequests.Add(textureId))
            {
                _ = LoadRenderTextureAsync(client, textureId, _sessionLifetime.Token, prioritize: true);
            }
        }

        /// <summary>
        /// Diagnostics: forces a day-cycle position (0..1) for A/B captures, or null to resume the
        /// selected estate/preset time. The environment document must already be loaded.
        /// </summary>
        internal void SetForcedEnvironmentPosition(double? position)
        {
            _forcedEnvironmentPosition = position is >= 0 and <= 1 ? position : null;
            _lastEnvironmentPosition = double.NaN;
            RefreshEnvironmentLighting();
            RenderScene.MarkProbesStale();
        }

        /// <summary>
        /// Diagnostics: forces the rainbow/halo optics for A/B captures (moisture, ice and droplet
        /// radius, each 0..1 or null to resume the frame's authored values). Re-resolves immediately.
        /// </summary>
        internal void SetAtmosphereOverrides(float? moisture, float? ice, float? dropletRadius)
        {
            _forcedMoistureLevel = moisture is null ? null : Math.Clamp(moisture.Value, 0f, 1f);
            _forcedIceLevel = ice is null ? null : Math.Clamp(ice.Value, 0f, 1f);
            _forcedDropletRadius = dropletRadius is null ? null : Math.Clamp(dropletRadius.Value, 5f, 1000f);
            _lastEnvironmentPosition = double.NaN;
            RefreshEnvironmentLighting();
            RenderScene.MarkProbesStale();
        }

        /// <summary>
        /// Diagnostics: forces the sun texture for A/B captures of an authored sun disc (the region
        /// frames usually leave <c>sun_id</c> null); null resumes the frame's authored id.
        /// </summary>
        internal void SetSunTextureOverride(Guid? textureId)
        {
            _forcedSunTextureId = textureId;
            _lastEnvironmentPosition = double.NaN;
            RefreshEnvironmentLighting();
            RenderScene.MarkProbesStale();
        }

        private (Guid Cloud, Guid Sun, Guid Star, Guid Water, float Blend)? _forcedNextEnvironmentTextures;

        /// <summary>Diagnostics: blends the clouds, sun, stars and waves into these textures; null ends it.</summary>
        internal void SetNextEnvironmentTextures((Guid Cloud, Guid Sun, Guid Star, Guid Water, float Blend)? next)
        {
            _forcedNextEnvironmentTextures = next;
            _lastEnvironmentPosition = double.NaN;
            RefreshEnvironmentLighting();
        }

        /// <summary>
        /// Applies the diagnostics atmosphere overrides (rainbow/halo optics and the sun texture) to
        /// a resolved sample. Shared by the renderer and /environment so the endpoint reports what
        /// is on screen.
        /// </summary>
        internal WorldEnvironmentLighting ApplyAtmosphereOverrides(WorldEnvironmentLighting lighting)
        {
            if (_forcedSunTextureId is { } sunTextureId)
            {
                lighting = lighting with { SunTextureId = sunTextureId, NextSunTextureId = Guid.Empty };
            }

            if (_forcedNextEnvironmentTextures is { } next)
            {
                lighting = lighting with
                {
                    NextCloudTextureId = next.Cloud,
                    NextSunTextureId = next.Sun,
                    NextBloomTextureId = next.Star,
                    NextWaterNormalTextureId = next.Water,
                    SkyTextureBlend = next.Blend,
                    WaterTextureBlend = next.Blend,
                };
            }

            if (_forcedMoistureLevel is null && _forcedIceLevel is null && _forcedDropletRadius is null)
            {
                return lighting;
            }

            return lighting with
            {
                MoistureLevel = Math.Clamp(_forcedMoistureLevel ?? lighting.MoistureLevel, 0f, 1f),
                IceLevel = Math.Clamp(_forcedIceLevel ?? lighting.IceLevel, 0f, 1f),
                DropletRadius = Math.Clamp(_forcedDropletRadius ?? lighting.DropletRadius, 5f, 1000f),
            };
        }

        // Terrain materials by simulator handle. The agent region's entry also becomes the scene default;
        // each child region gets its own material from its RegionHandshake so border patches use that
        // region's detail textures and height bands (LLDrawPoolTerrain resolves regionp->getComposition()).
        private readonly Dictionary<ulong, WorldTerrainMaterial> _terrainMaterialsByRegion = [];

        private void SetActiveTerrainMaterial(SecondLifeClient client, WorldTerrainMaterial material)
        {
            RenderScene.SetTerrainMaterial(material);
            var regionHandle = client.Regions.Current?.Handle ?? 0;
            if (regionHandle == 0)
            {
                return;
            }

            _terrainMaterialsByRegion[regionHandle] = material;
            RenderScene.SetTerrainMaterials(_terrainMaterialsByRegion);
        }

        /// <summary>
        /// Builds a neighbour region's terrain material from its own handshake. Child-region PBR terrain
        /// swatches are not fetched yet (ExtEnvironment/ModifyRegion are per-region capabilities); the
        /// advertised flags let the legacy detail textures render until that fetch exists.
        /// </summary>
        private void RefreshNeighborTerrainMaterial(ulong regionHandle)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            if (client.Regions.GetHandshake(regionHandle) is not { } handshake)
            {
                return;
            }

            var features = client.Regions.GetSimulatorFeatures(regionHandle);
            var detailIds = WorldTerrainMaterial.ResolveDetailTextureIds(handshake.TerrainTextureIds.Skip(4).Take(4));
            _terrainMaterialsByRegion[regionHandle] = new WorldTerrainMaterial(
                detailIds,
                handshake.TerrainHeightStarts,
                handshake.TerrainHeightRanges)
            {
                PbrAdvertised = features?.PbrTerrainEnabled == true,
                PbrTransformsAdvertised = features?.PbrTerrainTransformsEnabled == true,
            };
            RenderScene.SetTerrainMaterials(_terrainMaterialsByRegion);
            if (features?.PbrTerrainEnabled == true && detailIds.Any(id => WorldTerrainMaterial.IsDefaultDetailTexture(id) == false))
            {
                _ = LoadNeighborTerrainPbrMaterialsAsync(regionHandle, detailIds);
            }
        }

        /// <summary>
        /// Fetches a neighbour region's terrain PBR swatches: the detail assets are grid-wide GLTF materials
        /// (cached), while its ModifyRegion overrides come from that region's own capability. The update only
        /// applies while the region's material still describes the same detail set.
        /// </summary>
        private async Task LoadNeighborTerrainPbrMaterialsAsync(ulong regionHandle, IReadOnlyList<Guid> detailIds)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var materials = await Task.WhenAll(detailIds.Select(id => id == Guid.Empty || WorldTerrainMaterial.IsDefaultDetailTexture(id)
                    ? Task.FromResult<WorldSurfaceMaterial?>(null)
                    : _worldPbrMaterialAssets.GetAsync(client, id, _sessionLifetime.Token))).ConfigureAwait(true);
                if (materials.All(material => material is null) || _sessionLifetime.IsCancellationRequested)
                {
                    return;
                }

                IReadOnlyList<ObjectMaterialFaceOverride> overrides = Array.Empty<ObjectMaterialFaceOverride>();
                try
                {
                    overrides = await client.Objects.GetTerrainMaterialOverridesForRegionAsync(regionHandle, _sessionLifetime.Token).ConfigureAwait(true);
                }
                catch (GridException exception)
                {
                    DiagnosticsHub.Record("terrain", "Neighbour terrain material overrides could not be loaded.", new
                    {
                        regionHandle,
                        code = exception.Code.ToString(),
                        status = exception.HttpStatus,
                    });
                }

                var resolved = materials
                    .Select((material, index) =>
                    {
                        var swatchOverride = overrides.FirstOrDefault(entry => entry.Face == index);
                        return material is null || swatchOverride is null ? material : ApplyPbrOverride(material, swatchOverride);
                    })
                    .ToArray();
                if (_terrainMaterialsByRegion.TryGetValue(regionHandle, out var current) == false
                    || current.LegacyTextureIds.SequenceEqual(detailIds) == false
                    || _sessionLifetime.IsCancellationRequested)
                {
                    return;
                }

                _terrainMaterialsByRegion[regionHandle] = current with { PbrMaterials = resolved };
                RenderScene.SetTerrainMaterials(_terrainMaterialsByRegion);
                QueueRenderTextures(client, resolved.OfType<WorldSurfaceMaterial>().ToArray(), prioritize: true, owner: null);
            }
            catch (OperationCanceledException) when (_sessionLifetime.IsCancellationRequested)
            {
            }
        }

        private void RefreshTerrainMaterial(SecondLifeClient client)
        {
            var handshake = client.Regions.Handshake;
            if (handshake is null)
            {
                return;
            }

            var features = client.Features.Current;
            var detailIds = WorldTerrainMaterial.ResolveDetailTextureIds(handshake.TerrainTextureIds.Skip(4).Take(4));
            var previous = RenderScene.TerrainMaterial;
            var material = new WorldTerrainMaterial(
                detailIds,
                handshake.TerrainHeightStarts,
                handshake.TerrainHeightRanges)
            {
                PbrAdvertised = features?.PbrTerrainEnabled == true,
                PbrTransformsAdvertised = features?.PbrTerrainTransformsEnabled == true,
                PbrMaterials = previous.LegacyTextureIds.SequenceEqual(detailIds) ? previous.PbrMaterials : Array.Empty<WorldSurfaceMaterial?>(),
            };
            SetActiveTerrainMaterial(client, material);
            var waterHeight = handshake.WaterHeight > 0.01f ? handshake.WaterHeight : (float?)null;
            RenderScene.SetWaterHeight(waterHeight);
            RefreshRenderWaterBodies();
            RenderWaterHeight = waterHeight;
            RefreshTerrainTextures(client);
            _ = LoadTerrainPbrMaterialsAsync(client, detailIds, _sessionLifetime.Token);
        }

        /// <summary>
        /// LLTerrainMaterials fetches every detail asset as both a texture and a GLTF material, then applies the
        /// region's ModifyRegion overrides to the materials (LLPBRTerrainFeatures::queryRegionCoro).
        /// </summary>
        private async Task LoadTerrainPbrMaterialsAsync(SecondLifeClient client, IReadOnlyList<Guid> detailIds, CancellationToken cancellationToken)
        {
            try
            {
                var materials = await Task.WhenAll(detailIds.Select(id => id == Guid.Empty || WorldTerrainMaterial.IsDefaultDetailTexture(id)
                    ? Task.FromResult<WorldSurfaceMaterial?>(null)
                    : _worldPbrMaterialAssets.GetAsync(client, id, cancellationToken))).ConfigureAwait(false);
                if (materials.All(material => material is null) || cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                IReadOnlyList<ObjectMaterialFaceOverride> overrides = Array.Empty<ObjectMaterialFaceOverride>();
                try
                {
                    overrides = await client.Objects.GetTerrainMaterialOverridesAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (GridException exception)
                {
                    DiagnosticsHub.Record("terrain", "Terrain material overrides could not be loaded.", new
                    {
                        code = exception.Code.ToString(),
                        status = exception.HttpStatus,
                        message = exception.Message,
                    });
                }

                var resolved = materials
                    .Select((material, index) =>
                    {
                        var swatchOverride = overrides.FirstOrDefault(entry => entry.Face == index);
                        return material is null || swatchOverride is null ? material : ApplyPbrOverride(material, swatchOverride);
                    })
                    .ToArray();
                var current = RenderScene.TerrainMaterial;
                if (current.LegacyTextureIds.SequenceEqual(detailIds) == false || cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                SetActiveTerrainMaterial(client, current with { PbrMaterials = resolved });
                QueueRenderTextures(client, resolved.OfType<WorldSurfaceMaterial>().ToArray(), prioritize: true, owner: null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        }

        /// <summary>
        /// Terrain detail textures are region assets referenced by the handshake rather than by scene objects.
        /// Keep retrying any that are not in the texture cache yet; a completed download is applied without the
        /// scene-generation guard so a region-entry clear cannot permanently discard it.
        /// </summary>
        /// <summary>
        /// Rebuilds the connected regions' water bodies. Every simulator's handshake reports its own water
        /// height (LLViewerRegion::getWaterHeight, llviewerregion.cpp:858-861); the agent region contributes
        /// its 0..256 square at that height and each seeded neighbour its 256 m square placed by the region
        /// handle delta. Empty means the fixture/pre-neighbour path falls back to one agent-height plane.
        /// </summary>
        private void RefreshRenderWaterBodies()
        {
            var location = _session.Client?.Avatar.Location;
            if (location is null)
            {
                return;
            }

            var bodies = new List<WorldWaterBody>(_neighborWaterHeights.Count + 1);
            if (RenderScene.WaterHeight is { } agentWaterHeight)
            {
                bodies.Add(new WorldWaterBody(agentWaterHeight, 0f, 0f, 256f, 256f));
            }

            foreach (var (handle, height) in _neighborWaterHeights)
            {
                if (WorldTerrainCoordinates.TryGetSceneOffset(RenderFrameRegion(location.RegionHandle), handle, out var offset) == true)
                {
                    bodies.Add(new WorldWaterBody(height, offset.X, offset.Y, offset.X + 256f, offset.Y + 256f));
                }
            }

            RenderScene.SetWaterBodies(bodies);
        }

        private void RefreshTerrainTextures(SecondLifeClient client)
        {
            if (IsTextOnly)
            {
                return;
            }

            foreach (var textureId in RenderScene.TerrainMaterial.LegacyTextureIds)
            {
                if (textureId != Guid.Empty && RenderScene.ContainsTexture(textureId) == false)
                {
                    Interlocked.Increment(ref _textureQueuedTerrain);
                    QueueRenderTexture(client, textureId, prioritize: true);
                }
            }
        }

        /// <summary>
        /// Re-requests mesh geometry for worn objects whose asset failed or never arrived. Without this,
        /// one transient HTTP/decode failure left clothing or attachments missing until the object's next
        /// update; the retry is bounded to three attempts per object so a permanently missing asset does
        /// not generate requests forever.
        /// </summary>
        private void RetryMissingWornGeometry(SecondLifeClient client)
        {
            var now = Stopwatch.GetTimestamp();
            if (_lastWornGeometrySweepTimestamp != 0
                && Stopwatch.GetElapsedTime(_lastWornGeometrySweepTimestamp, now).TotalSeconds < 5)
            {
                return;
            }

            _lastWornGeometrySweepTimestamp = now;
            var scene = RenderScene.Capture(includeAttachmentState: false);
            foreach (var worldObject in scene.Objects)
            {
                if (worldObject.AttachmentPoint == 0
                    || worldObject.GeometryAssetId == Guid.Empty
                    || worldObject.Geometry is not null
                    || _worldGeometryAssets.IsLoading(worldObject.GeometryAssetId, worldObject.GeometryType, worldObject.GeometryLod)
                    || DeferAssetsForFarAvatar(worldObject)
                    || (_settings.WorldHudOnly && worldObject.AttachmentPoint is < 31 or > 38))
                {
                    continue;
                }

                var attempts = 0;
                if (_wornGeometryRetries.TryGetValue(worldObject.Id, out var state) == true)
                {
                    if (state.Attempts >= 3 || now < state.NextTimestamp)
                    {
                        continue;
                    }

                    attempts = state.Attempts;
                }

                attempts++;
                _wornGeometryRetries[worldObject.Id] = new WornGeometryRetryState(
                    attempts,
                    now + (long)(Stopwatch.Frequency * (10 * attempts)));
                QueueRenderGeometry(client, worldObject);
                Interlocked.Increment(ref _wornGeometryRetriesIssued);
            }
        }

        /// <summary>
        /// Re-requests material textures that the bounded scene cache evicted (or that failed and
        /// were dropped). Without this, a texture that lost the cache stayed as the checker until
        /// some unrelated object update happened to queue it again.
        /// </summary>
        private void RefreshMissingTextures(SecondLifeClient client)
        {
            var now = Stopwatch.GetTimestamp();
            if (_textureRetryTimestamps.Count > 16384)
            {
                _textureRetryTimestamps.Clear();
            }

            DrainTextureReloadRequests(client);
            // Only a texture that was drawn and is gone is repaired, and there is hardly ever one: ask that first, and
            // walk the objects (to know that one of them wears it) only for a reason
            var missing = _missingTextures;
            RenderScene.CollectMissingActiveTextures(missing);
            // One that waits for the detail scan to size it starts by itself; asked for here it was decoded at a guessed
            // size first and at the right one after
            missing.RemoveWhere(textureId => SecondLifeAvatarTextureIds.TryGetBakedFaceIndex(textureId, out _)
                || _liteDemandWaiting.ContainsKey(textureId)
                || (_textureRetryTimestamps.TryGetValue(textureId, out var last)
                    && Stopwatch.GetElapsedTime(last, now).TotalSeconds < 60));
            _missingTexturesInDemand.Clear();
            foreach (var textureId in missing)
            {
                if (_textureDemand.ContainsKey(textureId))
                {
                    _missingTexturesInDemand.Add(textureId);
                }
            }

            // The detail scan met these on an object, so there is no need to look for one
            foreach (var textureId in _missingTexturesInDemand)
            {
                QueueMissing(textureId);
            }

            if (missing.Count == 0)
            {
                return;
            }

            var scene = RenderScene.Capture(includeAttachmentState: false);
            var objects = scene.Objects;
            if (scene.Generation != _missingTextureScanGeneration)
            {
                _missingTextureScanGeneration = scene.Generation;
                _missingTextureScanCursor = 0;
            }
            if (objects.Count == 0)
            {
                _missingTextureScanCursor = 0;
                return;
            }

            // Sweep a time-bounded slice every second instead of scanning every object once per
            // five seconds. A crowded region's full miss scan measured ~66 ms during load, which
            // produced a visible periodic hitch; the safety net still completes within a few
            // seconds because the 60 s per-texture retry stamp makes repeat work cheap.
            var budgetTicks = Stopwatch.Frequency / 250; // 4 ms
            var scanned = 0;
            while (scanned < objects.Count && missing.Count > 0)
            {
                if (_missingTextureScanCursor >= objects.Count)
                {
                    _missingTextureScanCursor = 0;
                }

                var worldObject = objects[_missingTextureScanCursor++];
                scanned++;
                var materials = worldObject.FaceMaterials;
                for (var index = 0; index < materials.Count; index++)
                {
                    var material = materials[index];
                    QueueMissing(material.TextureId);
                    QueueMissing(material.NormalTextureId);
                    QueueMissing(material.SpecularTextureId);
                    QueueMissing(material.PbrMetallicRoughnessTextureId);
                    QueueMissing(material.PbrEmissiveTextureId);
                    QueueMissing(material.OcclusionTextureId);
                }

                if (Stopwatch.GetTimestamp() - now >= budgetTicks)
                {
                    break;
                }
            }

            if (scanned >= objects.Count)
            {
                // No object wears these (a particle's, or the sky's): no use in walking them all again next second
                foreach (var textureId in missing)
                {
                    _textureRetryTimestamps[textureId] = now;
                }
            }

            void QueueMissing(Guid textureId)
            {
                // Only repair textures the renderer actually drew last frame. Re-requesting every
                // off-screen texture the byte budget evicted is what kept a busy region in an
                // endless evict/re-decode loop; an object that becomes visible turns active and
                // is repaired on the next scan (its object update also queues textures).
                if (textureId == Guid.Empty || missing.Remove(textureId) == false)
                {
                    return;
                }

                _textureRetryTimestamps[textureId] = now;
                Interlocked.Increment(ref _textureQueuedRepair);
                QueueRenderTexture(client, textureId, demandPriority: _textureDemand.TryGetValue(textureId, out var bucket) ? bucket : null);
            }
        }

        private void HandleRegionWind(RegionWindReceivedEvent wind)
        {
            var field = new WorldWindField(wind.VelocityX, wind.VelocityY);
            // Particles sample the wind of the region that owns their emitter (llviewerpartsim.cpp:347),
            // so every connected region's lattice is kept. Flexible prims keep sampling the agent
            // region's field, matching gAgent.getRegion()->mWind (llflexibleobject.cpp:534).
            RenderScene.SetRegionWind(wind.RegionHandle, field);
            if (_session.Client?.Avatar.Location is { } location && location.RegionHandle == wind.RegionHandle)
            {
                RenderScene.SetWind(field);
            }
        }

        // Land patches by region, most recently used last. The official viewer keeps a departed region (and its surface)
        // until DisableSimulator (llworld.cpp:1206-1216) and reuses it when a teleport returns to the same host
        // (:150-176), so the simulator, which tracks what it already sent, does not resend terrain. A non-adjacent entry
        // clears our scene, so the patches come back from here. The same cache holds a teleport destination's patches
        // that stream before RegionEntered moves the frame. Bounded: 8 regions of up to 4096 patches (about 2 MB).
        private const int TerrainCacheRegionLimit = 8;
        private const int TerrainCachePatchLimit = 4096;
        private readonly Dictionary<ulong, Dictionary<int, TerrainPatchReceivedEvent>> _terrainPatchCache = [];
        private readonly List<ulong> _terrainCacheOrder = [];

        private void HandleTerrainPatch(TerrainPatchReceivedEvent patch)
        {
            const byte LandLayer = 0x4C;
            const byte LandExtendedLayer = 0x4D;
            if (patch.LayerType is not (LandLayer or LandExtendedLayer))
            {
                return;
            }

            CacheTerrainPatch(patch);
            PlaceTerrainPatch(patch);
        }

        private void PlaceTerrainPatch(TerrainPatchReceivedEvent patch)
        {
            var location = _session.Client?.Avatar.Location;
            if (location is null
                || WorldTerrainCoordinates.TryGetPatchOffset(
                    RenderFrameRegion(location.RegionHandle),
                    patch.RegionHandle,
                    patch.Size,
                    out var offsetX,
                    out var offsetY) == false)
            {
                return;
            }

            RenderScene.AddOrUpdate(new WorldTerrainPatch(
                patch.PatchX + offsetX,
                patch.PatchY + offsetY,
                patch.Size,
                patch.Heights)
            {
                // Keep the source region so the renderer can use that region's detail textures and
                // height bands for its own patches.
                RegionHandle = patch.RegionHandle,
            });
        }

        private void CacheTerrainPatch(TerrainPatchReceivedEvent patch)
        {
            var region = patch.RegionHandle;
            if (_terrainPatchCache.TryGetValue(region, out var patches) == false)
            {
                if (_terrainCacheOrder.Count >= TerrainCacheRegionLimit)
                {
                    _terrainPatchCache.Remove(_terrainCacheOrder[0]);
                    _terrainCacheOrder.RemoveAt(0);
                }

                patches = new Dictionary<int, TerrainPatchReceivedEvent>(256);
                _terrainPatchCache[region] = patches;
                _terrainCacheOrder.Add(region);
            }
            else if (_terrainCacheOrder[^1] != region)
            {
                // Patches stream in region-sized bursts, so this move is rare.
                _terrainCacheOrder.Remove(region);
                _terrainCacheOrder.Add(region);
            }

            var key = (patch.PatchX << 16) | (patch.PatchY & 0xFFFF);
            if (patches.Count < TerrainCachePatchLimit || patches.ContainsKey(key))
            {
                patches[key] = patch;
            }
        }

        /// <summary>
        /// Called after RegionEntered has set the new frame and cleared a non-adjacent scene: places every cached
        /// region that maps into the new frame (the entered region and its cached neighbours). Fresh LayerData replaces
        /// these patches as it arrives.
        /// </summary>
        private void RestoreCachedTerrain()
        {
            var restored = 0;
            foreach (var patches in _terrainPatchCache.Values)
            {
                foreach (var patch in patches.Values)
                {
                    PlaceTerrainPatch(patch);
                    restored++;
                }
            }

            if (restored > 0)
            {
                DiagnosticsHub.Record("terrain", "Cached terrain patches restored.", new { restored, regions = _terrainPatchCache.Count });
            }
        }

        private WorldSceneObject? ToRenderObject(
            WorldObjectSnapshot worldObject,
            ObjectMaterialOverrideEvent? materialOverride,
            Vector3 regionOffset = default)
        {
            if (worldObject.Pcode is not (9 or 47 or 95 or 111 or 255)
                || worldObject.Position is not { } position
                || worldObject.Scale is not { } scale)
            {
                return null;
            }

            // Region-local positions are in the source region's frame; shift an adjacent region's
            // objects into the current region's scene frame. Linked children store linkset-local
            // positions and follow their translated root, so only unparented objects carry the offset.
            // Region offsets are exact 256 m multiples, so rotations and scales are unchanged.
            if (worldObject.ParentLocalId == 0)
            {
                position += regionOffset;
            }

            var rotation = worldObject.Rotation ?? Quaternion.Identity;
            var shape = worldObject.Pcode switch
            {
                47 => WorldPrimitiveShape.Avatar,
                95 => WorldPrimitiveShape.Grass,
                111 or 255 => WorldPrimitiveShape.Tree,
                _ => worldObject.Kind switch
                {
                    PrimitiveKind.Cylinder or PrimitiveKind.CylinderHemi or PrimitiveKind.Cone or PrimitiveKind.ConeHemi => WorldPrimitiveShape.Cylinder,
                    PrimitiveKind.Sphere or PrimitiveKind.SphereHemi => WorldPrimitiveShape.Sphere,
                    _ => WorldPrimitiveShape.Box,
                },
            };
            var color = worldObject.Material switch
            {
                ObjectMaterial.Metal => new Vector4(0.52f, 0.57f, 0.62f, 1),
                ObjectMaterial.Wood => new Vector4(0.55f, 0.38f, 0.2f, 1),
                ObjectMaterial.Glass => new Vector4(0.45f, 0.65f, 0.72f, 1),
                ObjectMaterial.Rubber => new Vector4(0.25f, 0.25f, 0.28f, 1),
                ObjectMaterial.Light => new Vector4(0.9f, 0.78f, 0.35f, 1),
                _ => new Vector4(0.62f, 0.58f, 0.52f, 1),
            };

            var sculpt = worldObject.ExtraParams?.Sculpt;
            // A model file tried on the object
            var localModel = _localModels.IsEmpty ? null : _localModels.GetValueOrDefault(worldObject.Id);
            // llvograss.cpp updateSpecies reads the State byte; trees read mData[0].
            var variant = WorldFoliageSpecies.SpeciesByte(shape, worldObject.AttachmentState ?? 0, worldObject.GenericData.Span);
            var currentRegionHandle = RenderFrameRegion(_session.Client?.Avatar.Location?.RegionHandle ?? worldObject.RegionHandle);
            return new WorldSceneObject(
                worldObject.Id,
                MapObjectSceneLocalId(worldObject, currentRegionHandle),
                _sceneLocalIds.Map(worldObject.RegionHandle, worldObject.ParentLocalId, currentRegionHandle),
                position,
                rotation,
                localModel?.Size ?? scale,
                shape,
                color)
            {
                RegionHandle = worldObject.RegionHandle,
                SimulatorLocalId = worldObject.LocalId,
                Flags = worldObject.Flags,
                // LLViewerObject::idleUpdate dead-reckons moving prims from these terse-update fields.
                Velocity = worldObject.Velocity ?? Vector3.Zero,
                Acceleration = worldObject.Acceleration ?? Vector3.Zero,
                AngularVelocity = worldObject.AngularVelocity ?? Vector3.Zero,
                ClickAction = worldObject.ClickAction ?? ObjectClickAction.Touch,
                OwnerId = worldObject.OwnerId,
                AppearanceLoaded = shape != WorldPrimitiveShape.Avatar || IsAvatarAppearanceClouded(worldObject.Id) == false,
                Parameters = ToRenderParameters(worldObject.Shape),
                Variant = variant,
                GeometryAssetId = localModel?.MeshId ?? sculpt?.TextureId ?? Guid.Empty,
                GeometryType = localModel is not null ? MeshSculptType : sculpt?.SculptType ?? 0,
                SculptType = localModel is not null ? MeshSculptType : sculpt?.SculptType ?? 0,
                // Grass uses the official species texture instead of its texture entry; the face is
                // alpha-blended and double-sided (LLVOGrass::getGeometry). Unknown shapes keep the
                // decoded texture entries.
                FaceMaterials = WorldFoliageSpecies.FaceMaterial(shape, variant) is { } foliageMaterial
                    ? new[] { foliageMaterial }
                    : DecodeFaceMaterials(worldObject, color, materialOverride),
                Particles = ShownParticles(worldObject) is { } particleSystem ? ToRenderParticles(particleSystem) : null,
                Light = worldObject.ExtraParams?.Light is { } light ? ToRenderLight(light) : null,
                Flexible = worldObject.ExtraParams?.Flexible is { } flexible ? ToRenderFlexible(flexible) : null,
                ReflectionProbe = worldObject.ExtraParams?.ReflectionProbe is { } probe
                    ? new WorldReflectionProbeParameters(probe.Ambiance, probe.ClipDistance, probe.Flags)
                    : null,
                IsAnimatedMesh = worldObject.ExtraParams?.ExtendedMesh is { } extendedMesh
                    && (extendedMesh.Flags & LibFopSLop.Protocol.Wire.SimExtendedMeshParams.AnimatedMeshEnabled) != 0,
                LightImage = worldObject.ExtraParams?.LightImage is { } lightImage
                    ? new WorldLightImageParameters(lightImage.TextureId, lightImage.Direction)
                    : null,
                AttachmentPoint = worldObject.AttachmentState is { } attachmentState && attachmentState != 0
                    ? AttachmentStateCodec.DecodePoint(attachmentState)
                    : (byte)0,
                // llSetText: the ObjectUpdate Text/TextColor block. The client already un-flips the
                // wire alpha (LLViewerObject does 255 - wireAlpha so zero compresses better).
                HoverText = string.IsNullOrWhiteSpace(worldObject.Text) ? null : worldObject.Text,
                HoverTextColor = ToHoverTextColor(worldObject.TextColor),
            };
        }

        private static Vector4 ToHoverTextColor(byte[]? color)
        {
            if (color is not { Length: >= 4 })
            {
                return Vector4.One;
            }

            return new Vector4(color[0], color[1], color[2], color[3]) / byte.MaxValue;
        }

        private static WorldFlexibleParameters ToRenderFlexible(SimFlexibleParams flexible)
        {
            return new WorldFlexibleParameters(
                flexible.Tension,
                flexible.AirFriction,
                flexible.Gravity,
                flexible.WindSensitivity,
                flexible.UserForce,
                flexible.SimulateLod);
        }

        private static WorldParticleSystem ToRenderParticles(SimParticleSystem system)
        {
            var particle = system.Particle;
            return new WorldParticleSystem
            {
                Crc = system.Crc,
                SourceFlags = system.SourceFlags,
                Pattern = system.Pattern,
                MaxAge = system.MaxAge,
                StartAge = system.StartAge,
                InnerAngle = system.InnerAngle,
                OuterAngle = system.OuterAngle,
                BurstRate = system.BurstRate,
                BurstRadius = system.BurstRadius,
                BurstSpeedMinimum = system.BurstSpeedMinimum,
                BurstSpeedMaximum = system.BurstSpeedMaximum,
                BurstPartCount = system.BurstPartCount,
                AngularVelocity = system.AngularVelocity,
                Acceleration = system.Acceleration,
                TextureId = system.TextureId,
                TargetId = system.TargetId,
                Particle = new WorldParticleData
                {
                    Flags = particle.Flags,
                    MaxAge = particle.MaxAge,
                    StartColor = particle.StartColor,
                    EndColor = particle.EndColor,
                    StartScale = particle.StartScale,
                    EndScale = particle.EndScale,
                    StartGlow = particle.StartGlow,
                    EndGlow = particle.EndGlow,
                    BlendSource = particle.BlendSource,
                    BlendDest = particle.BlendDest,
                },
            };
        }

        private static WorldLocalLight ToRenderLight(SimLightParams light)
        {
            var intensity = light.Alpha / (float)byte.MaxValue;
            var color = new Vector3(light.Red, light.Green, light.Blue) / byte.MaxValue * intensity;
            return new WorldLocalLight(
                color,
                MathF.Max(light.Radius, 0),
                MathF.Max(light.Cutoff, 0),
                Math.Clamp(light.Falloff, 0, 2));
        }

        private IReadOnlyList<WorldSurfaceMaterial> DecodeFaceMaterials(
            WorldObjectSnapshot worldObject,
            Vector4 fallbackColor,
            ObjectMaterialOverrideEvent? materialOverride)
        {
            var textureEntry = worldObject.TextureEntry;
            var textureAnimation = worldObject.TextureAnimation;
            var propertyFaceCount = worldObject.Properties is null
                ? 0
                : worldObject.Properties.TextureIds.Count;
            var renderMaterial = worldObject.ExtraParams?.RenderMaterial;

            // Every input that shapes the decoded materials is held by reference. Terse updates keep
            // the previous texture-entry/animation instances, so they reuse the decoded array; a real
            // material change replaces one of them and forces a decode. PBR render materials consult
            // the material-asset cache while decoding, so those always decode.
            if (renderMaterial is null
                && _renderMaterialCache.TryGetValue(worldObject.Id, out var cached) == true
                && ReferenceEquals(cached.TextureEntry, textureEntry) == true
                && ReferenceEquals(cached.TextureAnimation, textureAnimation) == true
                && cached.PropertyFaceCount == propertyFaceCount
                && ReferenceEquals(cached.Override, materialOverride) == true
                && cached.FallbackColor == fallbackColor)
            {
                Interlocked.Increment(ref _materialCacheHits);
                if (cached.LegacyPending == true)
                {
                    var resolved = ApplyCompletedLegacyMaterials(cached.Materials, out var stillPending);
                    if (ReferenceEquals(resolved, cached.Materials) == false || stillPending == false)
                    {
                        _renderMaterialCache[worldObject.Id] = cached with { Materials = resolved, LegacyPending = stillPending };
                    }

                    return resolved;
                }

                return cached.Materials;
            }

            var shareable = renderMaterial is null && materialOverride is null && textureEntry is { Length: > 0 };
            var sharedKey = shareable == true
                ? new FaceMaterialContentKey(textureEntry!, textureAnimation, propertyFaceCount, fallbackColor)
                : default;
            if (shareable == true && _sharedFaceMaterials.TryGetValue(sharedKey, out var shared) == true)
            {
                Interlocked.Increment(ref _materialSharedHits);
                _renderMaterialCache[worldObject.Id] = new RenderMaterialCacheEntry(
                    textureEntry,
                    textureAnimation,
                    propertyFaceCount,
                    materialOverride,
                    fallbackColor,
                    shared);
                return shared;
            }

            IReadOnlyList<WorldSurfaceMaterial> materials;
            if (textureEntry is null || textureEntry.Length == 0)
            {
                materials = [WorldSurfaceMaterial.TextureEntryDecodeFallback];
            }
            else
            {
                try
                {
                    var faceCount = ObjectSurfaceCodec.MaximumFaceCount;
                    if (propertyFaceCount > 0 && propertyFaceCount <= ObjectSurfaceCodec.MaximumFaceCount)
                    {
                        faceCount = propertyFaceCount;
                    }

                    var faces = ObjectSurfaceCodec.DecodeTextureEntry(textureEntry, faceCount);
                    var decoded = new WorldSurfaceMaterial[faces.Count];
                    ObjectSurfaceFace? previousFace = null;
                    for (var face = 0; face < decoded.Length; face++)
                    {
                        // Faces that only carry the TextureEntry default are value-equal; convert once.
                        decoded[face] = face > 0 && faces[face] == previousFace
                            ? decoded[face - 1]
                            : ToWorldMaterial(faces[face]);
                        previousFace = faces[face];
                    }

                    materials = decoded;
                }
                catch (ObjectException)
                {
                    materials = [WorldSurfaceMaterial.TextureEntryDecodeFallback];
                }
            }

            if (renderMaterial is not null)
            {
                var assigned = materials.ToArray();
                foreach (var entry in renderMaterial.Entries)
                {
                    if (entry.Face >= assigned.Length || entry.MaterialId == Guid.Empty)
                    {
                        continue;
                    }

                    var pbr = _worldPbrMaterialAssets.GetCached(entry.MaterialId)
                        ?? new WorldSurfaceMaterial { PbrMaterialId = entry.MaterialId, AutoDetectAlpha = false, ColorFactorsAreLinear = true, UsesCenteredTextureTransform = false, FlipTextureV = false, FlipTextureInputV = true, Metallic = 1 };
                    assigned[entry.Face] = WithTextureEntryState(pbr, assigned[entry.Face]);
                }
                materials = assigned;
            }

            if (materialOverride is not null)
            {
                var merged = materials.ToArray();
                foreach (var faceOverride in materialOverride.Faces)
                {
                    // LLViewerObject::setTEGLTFMaterialOverride accepts an override only on a face
                    // that has a base glTF material (llviewerobject.cpp:5925-5940); a plain face must
                    // keep its TextureEntry colour and UV rules.
                    if (faceOverride.Face < 0
                        || faceOverride.Face >= merged.Length
                        || merged[faceOverride.Face].PbrMaterialId == Guid.Empty)
                    {
                        continue;
                    }

                    merged[faceOverride.Face] = ApplyPbrOverride(merged[faceOverride.Face], faceOverride);
                }

                materials = merged;
            }

            if (textureAnimation is { Length: 16 } animationBytes
                && ObjectSurfaceCodec.DecodeTextureAnimation(animationBytes) is { } decodedAnimation)
            {
                var animation = new WorldTextureAnimation(
                    decodedAnimation.Mode,
                    decodedAnimation.Face,
                    decodedAnimation.SizeX,
                    decodedAnimation.SizeY,
                    decodedAnimation.Start,
                    decodedAnimation.Length,
                    decodedAnimation.Rate);
                // Every face learns that the prim is animated (legacy normal/specular maps then follow
                // the diffuse transform, O5); targeted faces carry the animation, PBR ones included
                // (texture_matrix0 is applied before the glTF transforms, O4).
                materials = materials
                    .Select((material, face) => animation.AppliesTo(face)
                        ? material with { TextureAnimation = animation, PrimTextureAnimated = true }
                        : material with { PrimTextureAnimated = true })
                    .ToArray();
            }

            materials = ApplyCompletedLegacyMaterials(materials, out var legacyPending);

            // One shared record per distinct value: a TextureEntry decodes to 45 faces that are mostly
            // equal, and equal faces repeat across the region (WorldSurfaceMaterialInterner).
            var interned = materials as WorldSurfaceMaterial[] ?? materials.ToArray();
            WorldSurfaceMaterialInterner.InternInPlace(interned);
            materials = interned;

            if (renderMaterial is null)
            {
                _renderMaterialCache[worldObject.Id] = new RenderMaterialCacheEntry(
                    textureEntry,
                    textureAnimation,
                    propertyFaceCount,
                    materialOverride,
                    fallbackColor,
                    materials)
                {
                    LegacyPending = legacyPending,
                };
                if (shareable == true && legacyPending == false)
                {
                    if (_sharedFaceMaterials.Count >= MaximumSharedFaceMaterials)
                    {
                        _sharedFaceMaterials.Clear();
                    }

                    _sharedFaceMaterials[sharedKey] = materials;
                }
            }
            else
            {
                // PBR render materials re-read the material-asset cache while decoding, so a cached
                // array could go stale when an asset arrives; never keep one for those objects.
                _renderMaterialCache.Remove(worldObject.Id);
            }

            Interlocked.Increment(ref _materialDecodes);
            return materials;
        }

        /// <summary>
        /// Applies every already-downloaded legacy material (LLMaterialMgr::get returns a known material
        /// synchronously) the same way <see cref="LoadRenderMaterialAsync"/> does. Without it each update
        /// re-decoded the bare TextureEntry, which differed from the resolved faces the scene held: one revision
        /// bump for the update and a second when the async resolve put the same material back, so every
        /// scripted attachment or prim update rebuilt its avatar overlay or static cell twice.
        /// </summary>
        private IReadOnlyList<WorldSurfaceMaterial> ApplyCompletedLegacyMaterials(
            IReadOnlyList<WorldSurfaceMaterial> materials,
            out bool pending)
        {
            pending = false;
            WorldSurfaceMaterial[]? resolved = null;
            var lastId = Guid.Empty;
            LegacyMaterial? lastMaterial = null;
            var lastCompleted = false;
            for (var face = 0; face < materials.Count; face++)
            {
                var material = materials[face];
                var materialId = material.LegacyMaterialId;
                if (materialId == Guid.Empty)
                {
                    continue;
                }

                if (materialId != lastId)
                {
                    lastId = materialId;
                    lastCompleted = _worldMaterialAssets.TryGetCompleted(materialId, out lastMaterial);
                }

                if (lastCompleted == false)
                {
                    pending = true;
                    continue;
                }

                if (lastMaterial is null)
                {
                    continue;
                }

                var applied = ApplyLegacyMaterial(material, lastMaterial);
                if (applied == material)
                {
                    continue;
                }

                resolved ??= materials.ToArray();
                resolved[face] = applied;
            }

            if (resolved is null)
            {
                return materials;
            }

            WorldSurfaceMaterialInterner.InternInPlace(resolved);
            return resolved;
        }

        /// <summary>
        /// Avatar hair and skirt bakes use texture alpha for cutout cards, while the body and clothing bakes
        /// are opaque. Blend those two faces instead of drawing their transparent texels as opaque white.
        /// </summary>
        internal static WorldSurfaceMaterial ApplyAvatarFaceAlpha(int face, WorldSurfaceMaterial material)
        {
            // lldrawpoolavatar.cpp draws the body, head and eyes with sMinimumAlpha (0.2) alpha testing and depth writes:
            // the transparent regions of a bake (alpha wearables under mesh bodies and clothes) are cut out, not blended.
            // Blending them left the classic body sorting against mesh attachments and showing through them.
            return face switch
            {
                SecondLifeAvatarGeometryBuilder.HairMaterialFace or SecondLifeAvatarGeometryBuilder.SkirtMaterialFace
                    => material with
                    {
                        AlphaMode = WorldAlphaMode.Blend,
                        // alphaF.glsl minimum_alpha: the avatar alpha shader discards below 0.2 in all
                        // three passes, so the depth-only pass never writes depth for clear texels.
                        AlphaCutoff = AvatarMinimumAlpha,
                        DoubleSided = true,
                        AvatarTransparent = true,
                    },
                _ => material with { AlphaMode = WorldAlphaMode.Mask, AlphaCutoff = AvatarMinimumAlpha, AutoDetectAlpha = false },
            };
        }

        /// <summary>LLDrawPoolAvatar::sMinimumAlpha.</summary>
        private const float AvatarMinimumAlpha = 0.2f;

        internal static WorldSurfaceMaterial ToWorldMaterial(ObjectSurfaceFace face)
        {
            // A face is an invisiprim / water-exclusion surface when its texture is one of the two
            // built-in GL_ALPHA ramps (IMG_ALPHA_GRAD, set by the build tool's "hide water", and
            // IMG_ALPHA_GRAD_2D) and the face is not alpha (llvovolume.cpp genDrawInfo PASS_INVISIBLE).
            // The ramps are viewer-local images, so never request them. IMG_INVISIBLE on a prim is an
            // ordinary (fully transparent) dataserver texture. Attachments and rigged meshes never
            // draw exclusion faces; the water-mask pass leaves avatar meshes out for that.
            var alphaRamp = IsAlphaRampTexture(face.TextureId);
            var waterExclusion = alphaRamp && face.Alpha == byte.MaxValue;
            var alphaMode = face.Alpha < byte.MaxValue ? WorldAlphaMode.Blend : WorldAlphaMode.Opaque;
            // TextureEntry repeat is a raw F32 pair and a malformed attachment can deliver NaN or
            // infinity. A non-finite transform turns every UV in the face into NaN, so clamp each
            // component to the neutral repeat/offset instead of letting it reach the shader.
            var scaleS = float.IsFinite(face.ScaleS) ? face.ScaleS : 1f;
            var scaleT = float.IsFinite(face.ScaleT) ? face.ScaleT : 1f;
            var offsetS = float.IsFinite(face.OffsetS) ? face.OffsetS : 0f;
            var offsetT = float.IsFinite(face.OffsetT) ? face.OffsetT : 0f;
            var rotation = WorldSurfaceMaterial.DecodeTextureEntryRotation(face.Rotation);
            return new WorldSurfaceMaterial
            {
                TextureId = alphaRamp ? Guid.Empty : face.TextureId,
                WaterExclusion = waterExclusion,
                Color = new Vector4(face.Red, face.Green, face.Blue, face.Alpha) / byte.MaxValue,
                TextureScale = new Vector2(scaleS, scaleT),
                TextureOffset = new Vector2(offsetS, offsetT) / short.MaxValue,
                TextureRotation = float.IsFinite(rotation) ? rotation : 0f,
                Fullbright = face.Fullbright,
                Glow = face.Glow / (float)byte.MaxValue,
                Shiny = face.Shiny,
                Bump = face.Bumpmap,
                // Standard bump codes 3-17 draw a normal map generated from a grid texture with the
                // diffuse texture coordinates (LLStandardBumpmap, bumpF.glsl); 1/2 stay in the shader.
                NormalTextureId = WorldStandardBumpMaps.NormalMapId(face.Bumpmap),
                LegacyMaterialId = face.MaterialId,
                PlanarMapping = face.TexGen == 1,
                AlphaMode = alphaMode,
            };
        }

        /// <summary>
        /// Carries the TextureEntry properties that stay in force on a PBR face onto its glTF material:
        /// glow (PASS_GLTF_GLOW, llvovolume.cpp:6940; M1), planar texgen (llface.cpp reads texgen
        /// whatever the material; M2), the TE transform the texture animation reads, and the prim's
        /// texture animation (O4). <paramref name="textureEntryFace"/> is the face's TE-derived material
        /// or a previous PBR material that already carries these values.
        /// </summary>
        internal static WorldSurfaceMaterial WithTextureEntryState(WorldSurfaceMaterial pbr, WorldSurfaceMaterial textureEntryFace)
        {
            var transform = textureEntryFace.UsesCenteredTextureTransform
                ? new WorldTextureTransform(textureEntryFace.TextureScale, textureEntryFace.TextureOffset, textureEntryFace.TextureRotation)
                : textureEntryFace.TextureEntryTransform;
            return pbr with
            {
                Glow = textureEntryFace.Glow,
                PlanarMapping = textureEntryFace.PlanarMapping,
                TextureEntryTransform = transform,
                TextureAnimation = textureEntryFace.TextureAnimation,
                PrimTextureAnimated = textureEntryFace.PrimTextureAnimated,
            };
        }

        /// <summary>IMG_ALPHA_GRAD (llviewertexturelist.cpp, GL_ALPHA8 ramp; the "hide water" texture).</summary>
        internal static readonly Guid AlphaGradientTextureId = new("e97cf410-8e61-7005-ec06-629eba4cd1fb");

        /// <summary>IMG_ALPHA_GRAD_2D (llviewertexturelist.cpp, GL_ALPHA8 2D ramp).</summary>
        internal static readonly Guid AlphaGradient2DTextureId = new("38b86f85-2575-52a9-a531-23108d8da837");

        internal static bool IsAlphaRampTexture(Guid textureId)
        {
            return textureId == AlphaGradientTextureId || textureId == AlphaGradient2DTextureId;
        }

        internal static WorldSurfaceMaterial ApplyLegacyMaterial(WorldSurfaceMaterial material, LegacyMaterial legacy)
        {
            // DIFFUSE_ALPHA_MODE_BLEND (1) is LLMaterial's default, so most faces that only carry a
            // normal or specular map have it. The official pool choice (LLPipeline::getPoolTypeFromTE)
            // looks at the mode only when the face is already alpha (colour alpha < 1 or a texture with
            // alpha); an opaque texture goes to the material pass, where genDrawInfo rewrites blend to
            // none. Keep the face opaque and let the texture-alpha resolve switch it to Blend once the
            // texture is known to carry alpha; CanAutoAlphaMask stays false (legacy material id set),
            // matching canRenderAsMask's refusal for blend-mode materials.
            var alphaMode = legacy.DiffuseAlphaMode switch
            {
                2 => WorldAlphaMode.Mask,
                _ => WorldAlphaMode.Opaque,
            };
            if (material.Color.W < 1)
            {
                alphaMode = WorldAlphaMode.Blend;
            }
            var blendWhenTextureHasAlpha = legacy.DiffuseAlphaMode == 1 && alphaMode == WorldAlphaMode.Opaque;
            var glossiness = Math.Clamp(legacy.SpecularExponent / 255f, 0f, 1f);
            return material with
            {
                AutoDetectAlpha = blendWhenTextureHasAlpha,
                // A material without a normal map keeps the TextureEntry bump (getPoolTypeFromTE sends
                // it to the bump pool), so a standard bump normal map stays with the diffuse transform.
                NormalTextureId = legacy.NormalMap != Guid.Empty ? legacy.NormalMap : material.NormalTextureId,
                NormalTextureTransform = legacy.NormalMap != Guid.Empty
                    ? WorldSurfaceMaterial.CenterLegacyTextureTransform(new Vector2(legacy.NormalRepeatX, legacy.NormalRepeatY), new Vector2(legacy.NormalOffsetX, legacy.NormalOffsetY), legacy.NormalRotation)
                    : material.NormalTextureTransform,
                SpecularTextureId = legacy.SpecularMap,
                PbrMetallicRoughnessTextureTransform = WorldSurfaceMaterial.CenterLegacyTextureTransform(new Vector2(legacy.SpecularRepeatX, legacy.SpecularRepeatY), new Vector2(legacy.SpecularOffsetX, legacy.SpecularOffsetY), legacy.SpecularRotation),
                SpecularColor = new Vector3(legacy.SpecularRed, legacy.SpecularGreen, legacy.SpecularBlue) / byte.MaxValue,
                // The official uniform carries specular color in RGB and the specular exponent
                // (glossiness) in alpha; environment intensity is a separate uniform
                // (llvovolume.cpp:5578-5583, materialF.glsl:204,307).
                SpecularStrength = glossiness,
                SpecularGlossiness = glossiness,
                EnvironmentIntensity = Math.Clamp(legacy.EnvironmentIntensity / 255f, 0f, 1f),
                AlphaMode = alphaMode,
                AlphaCutoff = legacy.AlphaMaskCutoff / 255f,
                // DIFFUSE_ALPHA_MODE_EMISSIVE: opaque, diffuse alpha is the emissive mask.
                EmissiveMask = legacy.DiffuseAlphaMode == 3 && alphaMode == WorldAlphaMode.Opaque,
            };
        }

        internal static WorldSurfaceMaterial ApplyPbrOverride(WorldSurfaceMaterial material, ObjectMaterialFaceOverride faceOverride)
        {
            var textures = faceOverride.Textures;
            var baseColor = faceOverride.BaseColor;
            var emissive = faceOverride.EmissiveColor;
            // LLGLTFMaterial's alpha enum is OPAQUE=0, BLEND=1, MASK=2
            // (indra/llprimitive/llgltfmaterial.h); WorldAlphaMode is Opaque=0, Mask=1, Blend=2.
            var alphaMode = faceOverride.AlphaMode switch
            {
                1 => WorldAlphaMode.Blend,
                2 => WorldAlphaMode.Mask,
                _ => faceOverride.AlphaMode.HasValue ? WorldAlphaMode.Opaque : material.AlphaMode,
            };
            var baseTransform = faceOverride.TextureTransforms.Count > 0
                ? faceOverride.TextureTransforms[0]
                : null;
            // LLSD doubles can carry NaN/infinity; keep non-finite glTF transforms from producing
            // NaN UVs, matching the TextureEntry sanitization in ToWorldMaterial.
            var textureScale = material.TextureScale;
            if (baseTransform?.Scale.Count >= 2)
            {
                var scaleX = (float)baseTransform.Scale[0];
                var scaleY = (float)baseTransform.Scale[1];
                textureScale = new Vector2(
                    float.IsFinite(scaleX) ? scaleX : 1f,
                    float.IsFinite(scaleY) ? scaleY : 1f);
            }

            var textureOffset = material.TextureOffset;
            if (baseTransform?.Offset.Count >= 2)
            {
                var offsetX = (float)baseTransform.Offset[0];
                var offsetY = (float)baseTransform.Offset[1];
                textureOffset = new Vector2(
                    float.IsFinite(offsetX) ? offsetX : 0f,
                    float.IsFinite(offsetY) ? offsetY : 0f);
            }

            var textureRotation = (float)(baseTransform?.Rotation ?? material.TextureRotation);
            if (float.IsFinite(textureRotation) == false)
            {
                textureRotation = 0f;
            }
            return material with
            {
                AutoDetectAlpha = faceOverride.AlphaMode is null && material.AutoDetectAlpha,
                ColorFactorsAreLinear = true,
                TextureId = OverrideTexture(0, material.TextureId),
                NormalTextureId = OverrideTexture(1, material.NormalTextureId),
                PbrMetallicRoughnessTextureId = OverrideTexture(2, material.PbrMetallicRoughnessTextureId),
                PbrEmissiveTextureId = OverrideTexture(3, material.PbrEmissiveTextureId),
                NormalTextureTransform = OverrideTransform(1, material.NormalTextureTransform ?? WorldTextureTransform.Identity),
                PbrMetallicRoughnessTextureTransform = OverrideTransform(2, material.PbrMetallicRoughnessTextureTransform ?? WorldTextureTransform.Identity),
                PbrEmissiveTextureTransform = OverrideTransform(3, material.PbrEmissiveTextureTransform ?? WorldTextureTransform.Identity),
                TextureScale = textureScale,
                TextureOffset = textureOffset,
                TextureRotation = textureRotation,
                UsesCenteredTextureTransform = false,
                FlipTextureV = false,
                FlipTextureInputV = true,
                Color = baseColor.Count >= 4
                    ? new Vector4((float)baseColor[0], (float)baseColor[1], (float)baseColor[2], (float)baseColor[3])
                    : material.Color,
                EmissiveColor = emissive.Count >= 3
                    ? new Vector3((float)emissive[0], (float)emissive[1], (float)emissive[2])
                    : material.EmissiveColor,
                Metallic = (float)Math.Clamp(faceOverride.MetallicFactor ?? material.Metallic, 0, 1),
                Roughness = (float)Math.Clamp(faceOverride.RoughnessFactor ?? material.Roughness, 0, 1),
                AlphaMode = alphaMode,
                AlphaCutoff = (float)Math.Clamp(faceOverride.AlphaCutoff ?? material.AlphaCutoff, 0, 1),
                DoubleSided = faceOverride.DoubleSided ?? material.DoubleSided,
            };

            Guid OverrideTexture(int slot, Guid original)
            {
                var id = slot < textures.Count ? textures[slot] : Guid.Empty;
                return id == new Guid("ffffffff-ffff-ffff-ffff-ffffffffffff") ? Guid.Empty : id == Guid.Empty ? original : id;
            }

            WorldTextureTransform OverrideTransform(int slot, WorldTextureTransform original)
            {
                if (slot >= faceOverride.TextureTransforms.Count)
                {
                    return original;
                }
                var delta = faceOverride.TextureTransforms[slot];
                var scale = original.Scale;
                if (delta.Scale.Count >= 2)
                {
                    var scaleX = (float)delta.Scale[0];
                    var scaleY = (float)delta.Scale[1];
                    scale = new Vector2(
                        float.IsFinite(scaleX) ? scaleX : original.Scale.X,
                        float.IsFinite(scaleY) ? scaleY : original.Scale.Y);
                }

                var offset = original.Offset;
                if (delta.Offset.Count >= 2)
                {
                    var offsetX = (float)delta.Offset[0];
                    var offsetY = (float)delta.Offset[1];
                    offset = new Vector2(
                        float.IsFinite(offsetX) ? offsetX : original.Offset.X,
                        float.IsFinite(offsetY) ? offsetY : original.Offset.Y);
                }

                var rotation = (float)(delta.Rotation ?? original.Rotation);
                if (float.IsFinite(rotation) == false)
                {
                    rotation = original.Rotation;
                }

                return new WorldTextureTransform(scale, offset, rotation);
            }
        }

        private static WorldPrimitiveParameters ToRenderParameters(ObjectShapeParameters? shape)
        {
            if (shape is null)
            {
                return new WorldPrimitiveParameters();
            }

            return new WorldPrimitiveParameters
            {
                PathCurve = shape.PathCurve,
                ProfileCurve = shape.ProfileCurve,
                PathBegin = shape.PathBegin,
                PathEnd = shape.PathEnd,
                PathScaleX = shape.PathScaleX,
                PathScaleY = shape.PathScaleY,
                PathShearX = shape.PathShearX,
                PathShearY = shape.PathShearY,
                PathTwist = shape.PathTwist,
                PathTwistBegin = shape.PathTwistBegin,
                PathRadiusOffset = shape.PathRadiusOffset,
                PathTaperX = shape.PathTaperX,
                PathTaperY = shape.PathTaperY,
                PathRevolutions = shape.PathRevolutions,
                PathSkew = shape.PathSkew,
                ProfileBegin = shape.ProfileBegin,
                ProfileEnd = shape.ProfileEnd,
                ProfileHollow = shape.ProfileHollow,
            };
        }
    }
}
