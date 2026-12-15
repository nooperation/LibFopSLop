using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Input;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Rendering;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>A framebuffer capture in OpenGL's bottom-up RGBA byte order.</summary>
    public sealed record WorldViewportCapture(int Width, int Height, byte[] RgbaPixelsBottomUp);

    /// <summary>CPU milliseconds spent in each render stage during the last rendered frame.</summary>
    public readonly record struct WorldRenderStageTimings(
        double SkyMilliseconds,
        double MeshUploadMilliseconds,
        double TextureUploadMilliseconds,
        double ProbeCaptureMilliseconds,
        double ShadowMilliseconds,
        double SpotShadowMilliseconds,
        double MirrorMilliseconds,
        double SceneMilliseconds,
        double ParticleMilliseconds,
        double PostMilliseconds,
        double HudMilliseconds);

    /// <summary>
    /// GPU milliseconds per render stage from EXT_disjoint_timer_query. A stage is null until a query result
    /// arrives (results lag the frame that issued them) or when the host does not expose the extension.
    /// </summary>
    public readonly record struct WorldGpuStageTimings(
        bool Supported,
        double? SkyMilliseconds,
        double? MeshUploadMilliseconds,
        double? TextureUploadMilliseconds,
        double? ProbeCaptureMilliseconds,
        double? ShadowMilliseconds,
        double? SpotShadowMilliseconds,
        double? MirrorMilliseconds,
        double? SceneMilliseconds,
        double? ParticleMilliseconds,
        double? PostMilliseconds,
        double? HudMilliseconds);

    internal sealed class WorldGpuTexture(
        uint handle,
        long byteCount,
        long lastAccess,
        bool compressed = false,
        int assetWidth = 0,
        int assetHeight = 0,
        int uploadedDimension = 0)
    {
        public uint Handle { get; } = handle;

        public long ByteCount { get; } = byteCount;

        public long LastAccess { get; set; } = lastAccess;

        public bool Compressed { get; } = compressed;

        /// <summary>Dimensions of the scene asset that produced this upload, to detect demand upgrades.</summary>
        public int AssetWidth { get; } = assetWidth;

        public int AssetHeight { get; } = assetHeight;

        public int UploadedDimension { get; } = uploadedDimension;
    }

    public sealed partial class WorldViewport : OpenGlControlBase, ICustomHitTest
    {
        private const long MaximumGpuTextureBytes = 1024L * 1024 * 1024;
        private const long LowQualityGpuTextureBytes = 512L * 1024 * 1024;
        private const long HighQualityGpuTextureBytes = 2 * MaximumGpuTextureBytes;
        private const int MinimumGpuTextureDimension = 128;
        // Texture uploads are also bounded by bytes and wall time, not just count: sixteen 1024² RGBA
        // uploads in one frame can stall a frame for tens of milliseconds on an iGPU.
        private const long MaximumTextureUploadBytesPerFrame = 32L * 1024 * 1024;
        private const double MaximumTextureUploadMillisecondsPerFrame = 6;
        // RenderAvatarMaxNonImpostors: full skinned bodies and garments only for the nearest peers. The
        // self avatar is always drawn in full.
        private const int MaximumFullRemoteAvatars = WorldAvatarOverlayBuilder.DefaultMaximumRemoteAvatars;
        // Static geometry is built beyond the draw distance so small camera moves do not need a rebuild;
        // draw-time distance culling hides the extra ring. A rebuild re-centres only after this much movement.
        private const float StaticRebuildMargin = 48f;
        private const double FlexibleRebuildSeconds = 0.2;
        // Continuous terse updates keep bumping the scene revision. Rebuilding the whole static
        // mesh for every revision starves the render thread, so stationary rebuilds are coalesced
        // into at most one per second; camera movement bypasses the throttle.
        private const double MinimumStationaryRebuildSeconds = 1.0;
        // Texture arrivals only change material alpha resolution, not geometry, and new textures now
        // upload through the scene lookup without a rebuild. Coalesce the alpha refresh so a large
        // region whose mesh takes several seconds to build is not rebuilt back-to-back while its
        // textures stream in; structural and camera rebuilds still refresh it sooner.
        private const double TextureRebuildSeconds = 30.0;
        // Worn flexible prims (hair, skirts) live in the avatar overlay, which is cheap enough to rebuild at
        // close to the viewer's per-frame flexible update rate.
        private const double AvatarFlexibleRebuildSeconds = 0.05;
        // Shadow and probe render-target resolutions by quality tier. Low/Balanced/High share the
        // existing sizes; Ultra doubles them (a 4096x2048 directional atlas and 2048x2048 spot/point
        // atlas, 256 px probe cubes). Ultra resources are recreated when the tier changes.
        private const int BalancedShadowMapSize = 1024;
        private const int BalancedSpotShadowMapSize = 512;
        private const int BalancedProbeCaptureSize = 128;
        private const int UltraShadowMapSize = BalancedShadowMapSize * 2;
        private const int UltraSpotShadowMapSize = BalancedSpotShadowMapSize * 2;
        private const int UltraProbeCaptureSize = BalancedProbeCaptureSize * 2;
        private int _shadowMapSize = BalancedShadowMapSize;
        private int _spotShadowMapSize = BalancedSpotShadowMapSize;
        private int _pointShadowFaceSize = BalancedSpotShadowMapSize / 2;
        private int _probeCaptureSize = BalancedProbeCaptureSize;
        private GlProfileType _glProfileType = GlProfileType.OpenGL;
        // A quality change that alters shadow/spot/probe target sizes is applied on the render thread
        // (where the GL context is current) instead of inside the property-changed callback.
        private bool _qualityTargetsPending;
        private bool _glResourcesInitialized;
        // Skip batches whose projected bounding sphere is smaller than roughly 1.5 pixels across.
        private const float MinimumBatchPixelRadius = 0.75f;
        // Alpha-blend faces cast alpha-tested shadows at the official ALPHA_BLEND_CUTOFF
        // (pipeline.cpp:239, used by LLPipeline::renderAlphaObjects for shadow passes): foliage,
        // curtains and hair still shadow the scene instead of being skipped because they blend.
        private const float ShadowBlendAlphaCutoff = 0.598f;
        private static readonly (Vector3 Direction, Vector3 Up)[] s_probeFaceDirections =
        [
            (Vector3.UnitX, -Vector3.UnitY),
            (-Vector3.UnitX, -Vector3.UnitY),
            (Vector3.UnitY, Vector3.UnitZ),
            (-Vector3.UnitY, -Vector3.UnitZ),
            (Vector3.UnitZ, -Vector3.UnitY),
            (-Vector3.UnitZ, -Vector3.UnitY),
        ];
        private const int MirrorMapSize = 512;

        public static readonly StyledProperty<WorldScene?> SceneProperty =
            AvaloniaProperty.Register<WorldViewport, WorldScene?>(nameof(Scene));

        public static readonly StyledProperty<WorldCamera?> CameraProperty =
            AvaloniaProperty.Register<WorldViewport, WorldCamera?>(nameof(Camera));

        public static readonly StyledProperty<int> QualityLevelProperty =
            AvaloniaProperty.Register<WorldViewport, int>(nameof(QualityLevel), 1, coerce: (_, value) => Math.Clamp(value, 0, 3));

        /// <summary>World draw distance in metres; 0 follows the quality preset. Caps dense regions to a manageable range.</summary>
        public static readonly StyledProperty<int> DrawDistanceProperty =
            AvaloniaProperty.Register<WorldViewport, int>(nameof(DrawDistance), 0, coerce: (_, value) => Math.Clamp(value, 0, 1024));

        /// <summary>3D frame-rate cap in frames per second; 0 renders at the compositor's rate.</summary>
        public static readonly StyledProperty<int> MaximumFrameRateProperty =
            AvaloniaProperty.Register<WorldViewport, int>(nameof(MaximumFrameRate), 0, coerce: (_, value) => Math.Clamp(value, 0, 360));

        /// <summary>Render resolution scale (0.5–1.0); the scene target renders smaller and the post pass upscales it.</summary>
        public static readonly StyledProperty<double> RenderResolutionScaleProperty =
            AvaloniaProperty.Register<WorldViewport, double>(nameof(RenderResolutionScale), 1.0, coerce: (_, value) => Math.Clamp(value, 0.5, 1.0));

        /// <summary>Adjust the render scale automatically to hold the target frame time.</summary>
        public static readonly StyledProperty<bool> DynamicRenderResolutionProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(DynamicRenderResolution));

        /// <summary>
        /// Distant remote avatars draw as cached billboard impostors instead of fully skinned overlay
        /// geometry, matching the official viewer's avatar impostor tier. On by default; the
        /// Preferences > World toggle persists the choice.
        /// </summary>
        public static readonly StyledProperty<bool> AvatarImpostorsProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(AvatarImpostors), true);

        /// <summary>
        /// Renders through the HDR scene target and applies exposure + ACES Hill tone mapping in the
        /// post pass. The Preferences &gt; World toggle persists the choice; diagnostics can also drive
        /// <see cref="SetTonemap"/> directly.
        /// </summary>
        public static readonly StyledProperty<bool> TonemapProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(Tonemap));

        /// <summary>
        /// Anti-aliasing mode: 0 = none, 1 = FXAA (the client's historical look), 2 = SMAA as in the
        /// official RenderFSAAType. Persisted by Preferences &gt; World and bound from the view model.
        /// </summary>
        public static readonly StyledProperty<int> AntiAliasingModeProperty =
            AvaloniaProperty.Register<WorldViewport, int>(nameof(AntiAliasingMode), (int)WorldAntiAliasing.Fxaa);

        /// <summary>
        /// Official RenderDepthOfField (default off): the post-chain CoC + bokeh blur + combine
        /// passes. Persisted by Preferences &gt; World and bound from the view model.
        /// </summary>
        public static readonly StyledProperty<bool> DepthOfFieldProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(DepthOfField));

        /// <summary>
        /// AMD FidelityFX contrast-adaptive sharpening strength (0 disables). The official
        /// <c>RenderCASSharpness</c> default is 0.4; this client ships it off so stored render
        /// regression baselines keep their look, and the Preferences &gt; World sharpening choice
        /// persists the value. Only takes effect with the HDR tone-map target.
        /// </summary>
        public static readonly StyledProperty<double> CasSharpnessProperty =
            AvaloniaProperty.Register<WorldViewport, double>(nameof(CasSharpness));

        /// <summary>
        /// Avatars rendered as flat-coloured jelly dolls with every worn attachment hidden, mapped to their
        /// tint (the official <c>calcMutedAVColor</c> spectrum). The view model computes this from the
        /// avatar complexity limit; the self avatar is never included.
        /// </summary>
        public static readonly StyledProperty<IReadOnlyDictionary<Guid, Vector4>?> JellyAvatarsProperty =
            AvaloniaProperty.Register<WorldViewport, IReadOnlyDictionary<Guid, Vector4>?>(nameof(JellyAvatars));

        private static readonly IReadOnlyDictionary<Guid, Matrix4x4[]> s_emptyAnimeshPalettes =
            new Dictionary<Guid, Matrix4x4[]>();

        /// <summary>
        /// Per-object skinning palettes for animated mesh (animesh) objects. The owner replaces this
        /// with a fresh immutable snapshot; the dynamic mesh build skins those objects through
        /// SecondLifeSceneGeometry's skinPalette path.
        /// </summary>
        public IReadOnlyDictionary<Guid, Matrix4x4[]> AnimeshPalettes { get; set; } = s_emptyAnimeshPalettes;

        /// <summary>Changes when the set of animated mesh objects changes (start/stop/skin change).</summary>
        public long AnimeshPaletteRevision { get; set; }

        /// <summary>
        /// Residents blocked through the grid mute list. Their avatars are not drawn at all, matching the
        /// official <c>AOA_INVISIBLE</c> appearance; names and attachments disappear with them.
        /// </summary>
        public static readonly StyledProperty<IReadOnlySet<Guid>?> HiddenAvatarsProperty =
            AvaloniaProperty.Register<WorldViewport, IReadOnlySet<Guid>?>(nameof(HiddenAvatars));

        /// <summary>
        /// Object ids hidden client-side by Derender. They are excluded from the static and dynamic
        /// meshes, picking, lights and particles until the set changes or the region is replaced.
        /// </summary>
        public static readonly StyledProperty<IReadOnlySet<Guid>?> HiddenObjectsProperty =
            AvaloniaProperty.Register<WorldViewport, IReadOnlySet<Guid>?>(nameof(HiddenObjects));

        /// <summary>True while a region is settling after entry; the renderer keeps uploading but skips the world draw.</summary>
        public static readonly StyledProperty<bool> IsSettlingProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(IsSettling));

        /// <summary>Shows the multi-line per-stage performance overlay above the status bar.</summary>
        public static readonly StyledProperty<bool> ShowPerformanceDetailsProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(ShowPerformanceDetails));

        /// <summary>Chooses the quality preset from the GL_RENDERER string at context initialization.</summary>
        public static readonly StyledProperty<bool> AutoQualityProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(AutoQuality));

        /// <summary>The viewer's RenderVolumeLODFactor: scales volume-detail selection without moving the draw distance.</summary>
        public static readonly StyledProperty<double> VolumeLodFactorProperty =
            AvaloniaProperty.Register<WorldViewport, double>(
                nameof(VolumeLodFactor),
                1.0,
                coerce: (_, value) => Math.Clamp(double.IsFinite(value) ? value : 1.0, 0.25, 4.0));

        public static readonly DirectProperty<WorldViewport, string> PerformanceTextProperty =
            AvaloniaProperty.RegisterDirect<WorldViewport, string>(nameof(PerformanceText), control => control.PerformanceText);

        public static readonly DirectProperty<WorldViewport, string?> InitializationErrorProperty =
            AvaloniaProperty.RegisterDirect<WorldViewport, string?>(nameof(InitializationError), control => control.InitializationError);

        public static readonly DirectProperty<WorldViewport, bool> HasInitializationErrorProperty =
            AvaloniaProperty.RegisterDirect<WorldViewport, bool>(nameof(HasInitializationError), control => control.HasInitializationError);

        public static readonly DirectProperty<WorldViewport, string> StatusTextProperty =
            AvaloniaProperty.RegisterDirect<WorldViewport, string>(nameof(StatusText), control => control.StatusText);

        public static readonly DirectProperty<WorldViewport, string?> FailureDetailProperty =
            AvaloniaProperty.RegisterDirect<WorldViewport, string?>(nameof(FailureDetail), control => control.FailureDetail);

        public static readonly DirectProperty<WorldViewport, string> SelectedObjectTextProperty =
            AvaloniaProperty.RegisterDirect<WorldViewport, string>(nameof(SelectedObjectText), control => control.SelectedObjectText);

        public static readonly DirectProperty<WorldViewport, bool> HasSelectedObjectProperty =
            AvaloniaProperty.RegisterDirect<WorldViewport, bool>(nameof(HasSelectedObject), control => control.HasSelectedObject);

        /// <summary>
        /// The region's resolved EEP/Windlight lighting for the current day-cycle position. Null keeps the
        /// fixed daylight used before environment support; the view model updates it as the cycle advances.
        /// </summary>
        public static readonly StyledProperty<WorldEnvironmentLighting?> EnvironmentLightingProperty =
            AvaloniaProperty.Register<WorldViewport, WorldEnvironmentLighting?>(nameof(EnvironmentLighting));

        public WorldEnvironmentLighting? EnvironmentLighting
        {
            get => GetValue(EnvironmentLightingProperty);
            set => SetValue(EnvironmentLightingProperty, value);
        }

        /// <summary>
        /// The effective direct-light colour after daylight scaling and the atmosphere's zenith-path
        /// extinction (the value uploaded as the world shader's sun colour).
        /// </summary>
        public Vector3 EnvironmentLightColor => _environmentLightColor;

        /// <summary>The region water plane height (Second Life z), or null when the region has no water.</summary>
        public static readonly StyledProperty<float?> WaterHeightProperty =
            AvaloniaProperty.Register<WorldViewport, float?>(nameof(WaterHeight));

        public float? WaterHeight
        {
            get => GetValue(WaterHeightProperty);
            set => SetValue(WaterHeightProperty, value);
        }

        private readonly DispatcherTimer _renderTimer;
        private readonly DispatcherTimer _renderPumpTimer;
        private bool _renderPumpEnabled;
        private CancellationTokenSource _meshLifetime = new();
        private Task? _meshBuild;
        private PreparedMesh? _pendingMesh;
        private PreparedMesh? _staticUpload;
        private long _staticUploadVertexOffset;
        private long _staticUploadIndexOffset;
        private FlexibleMeshBuildResult? _pendingFlexibleMesh;
        private Task<FlexibleMeshBuildResult>? _flexibleMeshBuild;
        private WorldMesh? _activeFlexibleMesh;
        // The primary dynamic mesh's buffers and the merged (primary + avatar proxies) buffers are
        // recycled separately: when proxies are present the active mesh holds the merged arrays, so
        // retiring only the merged arrays made the primary build miss its exact-length reuse check and
        // allocate fresh vertex/index arrays on every flexible rebuild.
        private WorldVertex[]? _flexiblePrimaryVertices;
        private uint[]? _flexiblePrimaryIndices;
        private WorldVertex[]? _flexibleProxyVertices;
        private uint[]? _flexibleProxyIndices;
        private WorldVertex[]? _mergedFlexibleVertices;
        private uint[]? _mergedFlexibleIndices;
        private long _preparedFlexibleRevision = -1;
        private long _preparedAnimeshRevision = -1;
        private long _preparedStaticAnimeshRevision = -1;
        private long _preparedFlexibleJellyRevision = -1;
        private long _preparedFlexibleGeneration = -1;
        // Mouselook hides the self avatar's worn dynamic (flexible/glTF-animated) attachments, so
        // toggling it must rebuild the dynamic mesh.
        private Guid _preparedFlexibleExcludeWornAvatarId;
        private Vector3 _preparedFlexibleCameraPosition = new(float.NaN);
        private long _lastFlexibleMeshRebuildTimestamp;
        private long _lastFlexibleMeshBuildCompletedTimestamp;
        private long _lastFlexibleMeshBuildMilliseconds;
        private long _flexibleMeshBuilds;
        private uint _flexibleVertexArray;
        private uint _flexibleVertexBuffer;
        private uint _flexibleIndexBuffer;
        private int _flexibleIndexCount;
        private int _flexibleTriangleCount;
        private HashSet<Guid> _activeFlexibleTextureIds = [];
        private HashSet<Guid> _activeHudTextureIds = [];
        private HashSet<Guid> _activeStaticTextureIds = [];
        private HashSet<Guid> _activeAvatarTextureIds = [];
        private HashSet<Guid> _activeRemoteAvatarTextureIds = [];
        private HashSet<Guid>? _activeTextureIdCache;
        // Two reusable union sets alternate so rebuilding the active set on every mesh upload does
        // not allocate a fresh multi-hundred-entry HashSet; the scene only ever holds the published
        // one, so clearing the other after a swap is safe under WorldScene's _gate.
        private readonly HashSet<Guid>[] _activeTextureIdBuffers = [[], []];
        private int _activeTextureIdPublishedIndex;
        private long _alphaTextureRevision = -1;
        private const int MaximumGpuTextureDimension = 1024;
        private const int UltraGpuTextureDimension = 2048;
        private int _maximumGpuTextureDimension = MaximumGpuTextureDimension;
        private int _gpuTextureDimensionLimit = MaximumGpuTextureDimension;
        // Keep a fixed per-tier budget; pressure reduces texture resolution, not this budget.
        private long _gpuTextureByteLimit = MaximumGpuTextureBytes;
        private long _gpuTextureEvictions;
        private int _gpuTextureResolutionReductions;
        private long _gpuTextureUploadFailures;
        private uint _lastGpuTextureUploadError;
        private OpenGlApi? _api;
        private uint _vertexArray;
        private uint _vertexBuffer;
        private uint _indexBuffer;
        private uint _standbyVertexArray;
        private uint _standbyVertexBuffer;
        private uint _standbyIndexBuffer;
        private uint _avatarVertexArray;
        private uint _avatarVertexBuffer;
        private uint _avatarIndexBuffer;
        private uint _particleVertexArray;
        private uint _particleVertexBuffer;
        // GPU capacity of the dynamic particle vertex buffer; the per-frame upload then uses
        // BufferSubData so a varying particle count does not reallocate the buffer every frame.
        private int _particleVertexBufferCapacityBytes;
        // Projected radius over distance (max across the batches actually submitted this second) per
        // texture, published for the texture-demand scan instead of the object-level radius estimate.
        private readonly Dictionary<Guid, float> _drawnTextureProjectedRadii = [];
        private IReadOnlyDictionary<Guid, float>? _publishedDrawnTextureProjectedRadii;
        private readonly object _drawnTextureProjectedRadiiGate = new();
        private long _lastDrawnTexturePublishTimestamp;
        private readonly float[] _matrixScratch = new float[16];
        private uint _hudVertexArray;
        private uint _hudVertexBuffer;
        private uint _hudIndexBuffer;
        private WorldMesh? _activeHudMesh;
        private long _hudRevision = -1;
        private long _hudAvatarVersion = -1;
        private long _hudTextureRevision = -1;
        private long _hudGeneration = -1;
        private float _hudAspect;
        private Guid _hudSelfId;
        private long _hudScanTimestamp;
        private long _hudContentSignature;
        private bool _hudContentSignatureValid;
        // HUD attachment geometry changes on attach/detach, appearance and texture updates, not on
        // every object revision. A busy region's revision changes every frame, and rebuilding the
        // whole HUD overlay then allocated 340-540 KB/frame; cap rebuilds at 4 Hz.
        private const double HudRebuildSeconds = 0.25;
        private readonly WorldParticleSimulator _particles = new();
        private readonly uint[] _boundMaterialTextureHandles = new uint[16];
        private int _activeMaterialTextureUnit = -1;
        private long _lastParticleTimestamp;
        private float _shaderTimeSeconds;
        // Deterministic-capture freeze: shader time (water ripples, clouds, texture animation)
        // and the particle step stop advancing while frozen, so A/B captures are pixel-stable.
        private bool _timeFrozen;
        private float _frozenTimeSeconds = 1f;
        // Set when freezing so the flexible simulator is reset and rebuilt once at its rest pose; the
        // wall-clock simulation would otherwise keep bending prims between deterministic captures.
        private bool _flexibleRebuildAfterFreeze;
        // Diagnostics: stop the particle simulator/draw entirely (deterministic captures isolate it).
        private bool _particlesEnabled = true;
        // Particle stage split: simulator update (including wind sampling) vs geometry staging/upload.
        private double _particleUpdateMilliseconds;
        private double _particleDrawMilliseconds;
        private double _particleCaptureMilliseconds;
        private double _particleCollectMilliseconds;
        private double _particleSortMilliseconds;
        private double _particleVertexMilliseconds;
        private double _particleStagingMilliseconds;
        private double _particleSubmitMilliseconds;
        private long _lastFlexibleRebuildTimestamp;
        private long _lastAvatarFlexibleRebuildTimestamp;
        private long _lastMeshBuildCompletedTimestamp;
        private readonly WorldFlexibleSimulator _flexibleSimulator = new();
        private readonly WorldTerrainGeometryCache _terrainCache = new();
        private readonly WorldStaticCellCache _staticCellCache = new();
        private readonly long _renderStartTimestamp = Stopwatch.GetTimestamp();
        private uint _program;
        private uint _skyProgram;
        private uint _skyVertexArray;
        private uint _skyVertexBuffer;
        private uint _probeFramebuffer;
        private uint _probeDepthTexture;
        private readonly uint[] _probeCubeTextures = new uint[2];
        private readonly ProbeCaptureKey[] _capturedProbeKeys = new ProbeCaptureKey[2];
        private readonly ProbeCaptureKey[] _probeCaptureTargetKeys = new ProbeCaptureKey[2];
        private readonly int[] _probeCaptureFace = new int[2];
        private readonly bool[] _probeCapturedOnce = new bool[2];
        private readonly ProbeCaptureKey[] _probeKeysScratch = new ProbeCaptureKey[2];
        private int _capturedProbeCount;
        // Probes whose current cubemap key is not captured yet; 0 means every visible probe cubemap is
        // current. The capture is incremental (one face per frame per probe), so deterministic captures
        // wait for this to settle after a forced recapture.
        private int _probeCapturesPending;
        private readonly int[] _environmentMapLocations = new int[2];
        private int _environmentMapCountLocation;
        private int _environmentMaxLodLocation;
        private int _defaultEnvironmentEnabledLocation = -1;
        private int _defaultEnvironmentMaxLodLocation = -1;
        // A cube becomes mip-complete after its six faces are captured and GenerateMipmap runs; the
        // shader only samples roughness LODs while every bound environment map is ready.
        private readonly bool[] _probeMipReady = new bool[2];
        // Camera-following default probe (official LLReflectionMapManager's mDefaultProbe). Unlike the
        // region probes above it is not a scene object: it sits 64 m above the render camera, captures
        // its six faces at DefaultProbeSize one face per frame whenever the camera moves to a new
        // DefaultProbePositionBucketSize cell (or the environment changes), and is sampled as the
        // environment/ambient fallback when no region probe cube is bound.
        private const int DefaultProbeSize = 64;
        private const float DefaultProbeHeight = 64f;
        private const float DefaultProbePositionBucketSize = 16f;
        // Live content moves and streams; the official refreshes the default probe every 2 s. A 30 s
        // cadence keeps the added six scene faces negligible while avoiding a stale initial cube.
        private const double DefaultProbeRefreshSeconds = 30.0;
        private uint _defaultProbeTexture;
        private uint _defaultProbeDepthTexture;
        private uint _defaultProbeFramebuffer;
        private int _defaultProbeFace;
        private int _defaultProbeTargetKey;
        private int _defaultProbeCapturedKey;
        private bool _defaultProbeCaptured;
        private bool _defaultProbeReady;
        private bool _defaultProbeMipReady;
        private bool _defaultProbeEnabled = true;
        private long _defaultProbeCaptureCount;
        private long _defaultProbeCapturedTimestamp;
        // Region environment lighting (EEP day cycle). Directions are render-space and colors are sRGB;
        // the defaults reproduce the previous fixed daylight until the environment resolves.
        private int _worldSunDirectionLocation;
        private int _worldSunColorLocation;
        private int _worldSkyHorizonLocation;
        private int _worldSkyZenithLocation;
        private int _waterColorLocation;
        private int _waterNormalTexturedLocation;
        private int _waterFogEnabledLocation;
        private int _waterPlaneLocation;
        private int _waterFogColorLocation;
        private int _waterFogDensityLocation;
        private int _waterFogKSLocation;
        private int _waterFresnelModelLocation;
        private int _waterFresnelScaleLocation;
        private int _waterFresnelOffsetLocation;
        private int _ambientScaleLocation;
        private Vector3 _environmentLightDirection = new(0.4f, 0.8f, 0.7f);
        private Vector3 _environmentLightColor = new(0.9f, 0.88f, 0.82f);
        // The sky displays the actual sun and moon discs independently of which one lights the scene.
        private Vector3 _environmentSunDirection = new(0.4f, 0.8f, 0.7f);
        private Vector3 _environmentMoonDirection = -Vector3.UnitZ;
        private Vector3 _environmentSunDiscColor = new(1f, 0.92f, 0.75f);
        private Vector3 _environmentMoonDiscColor = new(0.8f, 0.85f, 1f);
        private Vector3 _environmentHorizonColor = new(0.58f, 0.72f, 0.86f);
        private Vector3 _environmentSunHorizonColor = new(0.58f, 0.72f, 0.86f);
        private Vector3 _environmentZenithColor = new(0.18f, 0.38f, 0.68f);
        // Diagnostics A/B: the EEP atmospheric radiance tonemapped into display range, used as the
        // sky gradient when the atmosphereGradient action is enabled instead of the authored palette.
        private Vector3 _environmentAtmosphereHorizonColor = new(0.58f, 0.72f, 0.86f);
        private Vector3 _environmentAtmosphereSunHorizonColor = new(0.58f, 0.72f, 0.86f);
        private Vector3 _environmentAtmosphereZenithColor = new(0.18f, 0.38f, 0.68f);
        private bool _atmosphereGradientEnabled;
        private float _atmosphereGradientExposure = 0.5f;
        // Diagnostics A/B: the EEP atmospheric fog model (calcAtmosphericVars) replaces the simple
        // square-exponential distance fog whenever a resolved sky exists. Enabled by default; the
        // fixture and underwater paths always keep the legacy fog.
        private bool _atmosFogEnabled = true;
        // Diagnostics A/B for the official per-fragment water fog (submerged fragments only).
        private bool _waterFogEnabled = true;
        // Diagnostics A/B for the official waterF.glsl Fresnel factors; false keeps the Schlick curve.
        private bool _waterFresnelOfficial = true;
        // Default: the authored cloud_id/procedural smoothstep, which reads best with our noise stand-in.
        // 1 = official cloudsF.glsl density model on the sky box's per-face UVs (cloudsV.glsl), kept as an
        // A/B diagnostic: its cube-face seams and blotchy procedural-noise pattern look worse in practice.
        // 2 = the density model with a perspective ground-plane UV.
        private int _cloudModelMode;
        // Immutable environment sample for the per-pixel skyF.glsl atmosphere; written on the UI
        // thread with the environment and read on the render thread.
        private WorldEnvironmentLighting? _environmentLighting;
        private Vector3 _environmentWaterColor = new(0.016f, 0.149f, 0.251f);
        // Raw water_fog_color and underwater_fog_mod (LLSettingsWater), used by the per-fragment
        // water fog; the surface tint above keeps the daylight-scaled _environmentWaterColor.
        private Vector3 _environmentWaterFogColor = new(0.0156f, 0.149f, 0.2509f);
        private float _environmentWaterFogMod = 0.25f;
        private float _environmentWaterFogDensity = 2f;
        private float _environmentWaterFresnelScale = 0.3999f;
        private float _environmentWaterFresnelOffset = 0.5f;
        private float _environmentWaterRefractionScale = 0.0299f;
        private float _environmentWaterRefractionScaleBelow = 0.2f;
        // Screen-space water refraction: the opaque scene color is copied to this target before the
        // transparent pass and sampled by water fragments through the occlusion sampler unit.
        private int _waterScreenTexelSizeLocation;
        private int _waterRefractionScaleLocation;
        private int _waterRefractionEnabledLocation;
        private int _waterDepthEnabledLocation;
        private int _waterDepthDebugLocation;
        private int _shadowDebugLocation;
        private bool _debugShadowEnabled;
        private bool _waterDepthDebugEnabled;
        private int _waterExclusionEnabledLocation;
        private int _waterExclusionMaskPassLocation;
        private int _waterExclusionDebugLocation;
        private int _waterRefractionBlurLocation;
        private int _cameraNearFarLocation;
        private uint _waterRefractionFramebuffer;
        private uint _waterRefractionTexture;
        private uint _waterRefractionDepthFramebuffer;
        private uint _waterRefractionDepthTexture;
        private int _waterRefractionWidth;
        private int _waterRefractionHeight;
        private bool _waterRefractionActive;
        // Set when the main pass wrote the invisiprim/water-exclusion alpha mask into the scene target
        // before the refraction copy; water samples the mask from the refraction texture's alpha.
        private bool _waterExclusionMaskValid;
        private int _waterExclusionMaskDraws;
        private int _waterExclusionMaskTriangles;
        private long _waterExclusionMaskPasses;
        // Main-view visibility funnel for invisiprim batches: built-and-iterated vs surviving culling.
        private int _waterExclusionBatchesSeen;
        private int _waterExclusionBatchesVisible;
        // Classic hair/skirt transparent joint draws: three-pass (large) and inside/outside (small).
        private int _avatarTransparentThreePassBatches;
        private int _avatarTransparentTwoPassBatches;
        // Debug override for the legacy emboss bump (0 = use the material's own bump value).
        private byte _debugForceLegacyBump;
        private bool _waterRefractionEnabled = true;
        private bool _waterRefractionSupported = true;
        // When on, invisiprim faces feed the water-exclusion alpha mask; off is the A/B reference.
        private bool _waterExclusionEnabled = true;
        private bool _waterExclusionDebugEnabled;
        private bool _waterShorelineEnabled = true;
        private bool _waterDepthActive;
        private bool _waterDepthSupported = true;
        private bool _waterDepthCopyValidated;
        private long _waterRefractionCopies;
        private long _waterDepthCopies;
        private float _lastWaterRefractionMilliseconds;
        private float _lastWaterDepthCopyMilliseconds;
        private bool _underwater;
        private float _environmentDaylight = 1f;
        private float _environmentStarBrightness;
        // The active sky frame's authored cloud layer and moon textures, kept resident by
        // ActiveTextureIds so the sky pass can bind them while the scene textures share one eviction budget.
        private Guid _environmentCloudTextureId;
        private Vector3 _environmentCloudColor = new(0.4099f);
        private float _environmentCloudScale = 0.4199f;
        private Vector4 _environmentCloudPosDensity1 = new(1f, 0.526f, 1f, 0f);
        private Vector4 _environmentCloudPosDensity2 = new(1f, 0.526f, 1f, 0f);
        private Vector2 _environmentCloudScrollRate = new(0.2f, 0.01f);
        private float _environmentCloudVariance;
        private float _environmentCloudShadow = 0.2699f;
        private Guid _environmentMoonTextureId;
        private Guid _environmentSunTextureId;
        private Guid _environmentWaterNormalTextureId;
        private Guid _environmentRainbowTextureId;
        private Guid _environmentHaloTextureId;
        private float _environmentMoistureLevel;
        private float _environmentIceLevel;
        private float _environmentDropletRadius = 800f;
        private HashSet<Guid> _activeEnvironmentTextureIds = [];
        // EEP haze colors are coefficients, not final radiance; the environment path needs a higher
        // ambient scale than the fixed-daylight fallback to match the official atmospheric ambient.
        private float _environmentAmbientScale = 0.45f;
        private uint _mirrorFramebuffer;
        private uint _mirrorColorTexture;
        private uint _mirrorDepthTexture;
        private bool _mirrorReady;
        private bool _mirrorCaptured;
        private int _mirrorFrameCounter;
        private int _mirrorTextureLocation;
        private int _mirrorEnabledLocation;
        private int _mirrorViewProjectionLocation;
        private int _mirrorPositionLocation;
        private int _mirrorAxisXLocation;
        private int _mirrorAxisYLocation;
        private int _mirrorAxisZLocation;
        private int _mirrorBoxLocation;
        private int _mirrorParamsLocation;
        private WorldReflectionProbe? _mirrorProbe;
        private Matrix4x4 _mirrorViewProjection = Matrix4x4.Identity;
        // Whole-scene planar water reflection, mirrored across the water plane.
        private const int WaterReflectionMapSize = 512;
        private uint _waterReflectionFramebuffer;
        private uint _waterReflectionColorTexture;
        private uint _waterReflectionDepthTexture;
        private bool _waterReflectionReady;
        private bool _waterReflectionCaptured;
        private bool _waterReflectionEnabled = true;
        private bool _waterReflectionDebugEnabled;
        // 4-tap cross filter on the half-resolution refraction copy; off is the raw-sample A/B.
        private bool _waterRefractionBlurEnabled = true;
        private bool _capturingWaterReflection;
        // Set by the main scene pass when a water batch was visible; the reflection capture runs in
        // the mirror stage before the scene pass, so it uses the previous frame's result to avoid
        // re-rendering the mirror when the camera looks away from water.
        private bool _waterVisibleLastFrame;
        private int _waterReflectionFrameCounter;
        private int _waterReflectionEnabledLocation;
        private int _waterReflectionViewProjectionLocation;
        private int _waterClipLocation;
        private Matrix4x4 _waterReflectionViewProjection = Matrix4x4.Identity;
        private long _waterReflectionCaptures;
        private float _lastWaterReflectionMilliseconds;
        // Batches submitted by the most recent planar-reflection capture (0 means the capture drew
        // nothing, e.g. a broken reflection frustum; used by /status for determinism investigations).
        private int _waterReflectionBatches;
        private long _lastWaterReflectionCaptureTimestamp;
        private uint _shadowFramebuffer;
        private uint _shadowDepthTexture;
        private uint _shadowColorTexture;
        private uint _shadowProgram;
        private bool _shadowReady;
        private readonly bool[] _shadowCascadeCaptured = new bool[2];
        private int _shadowFrameCounter;
        private bool _shadowNeedsCapture = true;
        private Vector3 _shadowCapturedCenter = new(float.NaN);
        private long _shadowCapturedRevision = -1;
        private Vector3 _shadowCapturedLightDirection = new(float.NaN);
        private int _shadowNextCascade;
        private int _shadowViewProjectionLocation;
        private readonly SkinLocations _skinLocations = new();
        private readonly SkinLocations _shadowSkinLocations = new();
        private readonly SkinPaletteBinding _selfSkin = new();
        private readonly SkinPaletteBinding _remoteSkin = new();
        // Mouselook eye height: the self avatar's posed head measured from its rigid head attachments,
        // reusing the name-tag anchor resolver's layout indexing and scratch storage.
        private readonly List<WorldSceneObject> _selfHeadForest = [];
        private readonly Dictionary<Guid, int> _selfHeadRigidSlots = [];
        private readonly Dictionary<Guid, float> _selfHeadHeights = [];
        private WorldSkinLayout? _selfHeadRigidSlotLayout;
        private long _lastSelfHeadMeasureTimestamp;
        private float _mouselookEyeHeightSmoothed = 1.65f;
        private bool _hasMouselookEyeHeight;
        private long _lastSkinTimestamp;
        private int _shadowBaseTextureLocation;
        private int _shadowTextureTransformLocation;
        private int _shadowTextureRotationLocation;
        private int _shadowTextureCoordinateSetLocation;
        private int _shadowTextureFlagsLocation;
        private int _shadowAlphaCutoffLocation;
        private int _shadowMaterialAlphaLocation;
        private int _shadowSamplerLocation;
        private readonly int[] _shadowMatrixLocations = new int[2];
        private int _shadowCascadeCountLocation;
        private int _shadowSplitLocation;
        private int _shadowTexelSizeLocation;
        private int _shadowTapCountLocation = -1;
        // 0 = follow the quality tier (9 taps at High/Ultra, 5 at Balanced/Low); 1-3 override for
        // diagnostics A/Bs.
        private int _shadowTapCountOverride;
        private readonly Matrix4x4[] _shadowMatrices = new Matrix4x4[2];
        private float _shadowSplit;
        private uint _spotShadowFramebuffer;
        private uint _spotShadowColorTexture;
        private uint _spotShadowDepthTexture;
        private readonly bool[] _spotShadowCaptured = new bool[2];
        // Per-slot state of the last capture, so a stationary spot light with no animated caster in
        // range can keep its atlas slot instead of recapturing the casters every 2-3 frames.
        private readonly WorldMesh?[] _spotShadowCapturedMesh = new WorldMesh?[2];
        private readonly Vector3[] _spotShadowCapturedLightCenter = new Vector3[2];
        private readonly Vector3[] _spotShadowCapturedLightDirection = new Vector3[2];
        private readonly float[] _spotShadowCapturedLightRadius = new float[2];
        private readonly float[] _spotShadowCapturedLightCosine = new float[2];
        private readonly bool[] _spotShadowNeedsCapture = new bool[2];
        private long _spotShadowCaptureCount;
        private readonly int[] _spotShadowMapLocations = new int[2];
        private readonly int[] _spotShadowMatrixLocations = new int[2];
        private readonly int[] _spotShadowEnabledLocations = new int[2];
        private int _spotShadowTexelSizeLocation;
        private bool _pointShadowsEnabled = true;
        private bool _spotShadowsEnabled = true;
        private bool _directionalShadowsEnabled = true;
        private bool _terrainDebugEnabled;
        private bool _pointShadowCaptured;
        private Vector3 _pointShadowLightPosition;
        // A stationary point light over a static scene with no animated caster in range can reuse the
        // captured cube; six face passes per capture dominate the secondary-shadow CPU cost otherwise.
        private WorldMesh? _pointShadowCapturedMesh;
        private Vector3 _pointShadowCapturedLightCenter = new(float.NaN);
        private float _pointShadowCapturedLightRadius = -1f;
        private long _pointShadowCaptureCount;
        // Dynamic-scene flags are read by several render stages; a single per-frame snapshot keeps the
        // scene-gate lock out of the measured stage windows.
        private bool _frameHasMovingObjects;
        private int _movingInterpolatedObjects;
        private bool _frameHasFlexibleObjects;
        private bool _frameHasAnimatedWornObjects;
        private readonly Matrix4x4[] _pointShadowMatrices = new Matrix4x4[6];
        private int _pointShadowEnabledLocation;
        private int _pointShadowLightPositionLocation;
        private int _pointShadowTexelSizeLocation;
        private readonly int[] _pointShadowMatrixLocations = new int[6];
        private int _skyHorizonColorLocation;
        private int _skySunHorizonColorLocation;
        private int _skyZenithColorLocation;
        private int _skyAtmosphereHorizonColorLocation;
        private int _skyAtmosphereSunHorizonColorLocation;
        private int _skyAtmosphereZenithColorLocation;
        private int _skyAtmosphereGradientLocation;
        private int _skyAtmosphereBlueDensityLocation;
        private int _skyAtmosphereBlueHorizonLocation;
        private int _skyAtmosphereHazeDensityLocation;
        private int _skyAtmosphereHazeHorizonLocation;
        private int _skyAtmosphereDensityMultiplierLocation;
        private int _skyAtmosphereMaxYLocation;
        private int _skyAtmosphereGlowLocation;
        private int _skyAtmosphereAmbientLocation;
        private int _skyAtmosphereSunlightLocation;
        private int _skyAtmosphereSunGlowFactorLocation;
        private int _skyAtmosphereCloudShadowLocation;
        private int _skyAtmosphereExposureLocation;
        private int _skySunDirectionLocation;
        private int _skySunDiscRadiusLocation;
        private int _skyMoonDiscRadiusLocation;
        private int _skySunColorLocation;
        private int _skyMoonDirectionLocation;
        private int _skyMoonColorLocation;
        private int _skyBrightnessLocation;
        private int _skyStarBrightnessLocation;
        private int _skyCloudTextureLocation;
        private int _skyCloudTexturedLocation;
        private int _skyCloudColorLocation;
        private int _skyCloudScaleLocation;
        private int _skyCloudPosDensity1Location;
        private int _skyCloudPosDensity2Location;
        private int _skyCloudScrollRateLocation;
        private int _skyCloudVarianceLocation;
        private int _skyCloudShadowLocation;
        private int _skyCloudModelLocation;
        private int _skyMoonTextureLocation;
        private int _skyMoonTexturedLocation;
        private int _skySunTextureLocation;
        private int _skySunTexturedLocation;
        private int _skyRainbowTextureLocation;
        private int _skyRainbowTexturedLocation;
        private int _skyHaloTextureLocation;
        private int _skyHaloTexturedLocation;
        private int _skyMoistureLevelLocation;
        private int _skyIceLevelLocation;
        private int _skyDropletRadiusLocation;
        private int _skyTimeLocation;
        private int _skyRightLocation;
        private int _skyUpLocation;
        private int _skyForwardLocation;
        private int _skyTanHalfFovLocation;
        private int _skyAspectLocation;
        private uint _postProgram;
        private uint _ssaoProgram;
        private uint _ssaoFramebuffer;
        private uint _ssaoTexture;
        private uint _ssaoBlurFramebuffer;
        private uint _ssaoBlurTexture;
        private int _ssaoWidth;
        private int _ssaoHeight;
        private int _ssaoDepthTextureLocation;
        private int _ssaoInverseProjectionLocation;
        private int _ssaoScreenSizeLocation;
        private int _ssaoRadiusLocation;
        private int _ssaoMaxRadiusLocation;
        private int _ssaoFactorLocation;
        private int _ssaoFactorInvLocation;
        private int _postSsaoTextureLocation;
        private int _postSsaoStrengthLocation;
        private int _postSsaoDebugLocation;
        // Post-process ambient occlusion (official sunLightSSAOF/aoUtil kernel on the scene depth).
        // Enabled by default on the scene-target tiers; the `ssao` action A/Bs it.
        private bool _ssaoEnabled = true;
        private bool _ssaoDebugEnabled;
        private bool _ssaoActive;
        private float _lastSsaoMilliseconds;
        private float _lastDrawDistance = 128f;
        // Vertical field of view used by the current frame's main pass, after the aspect-ratio clamp
        // (LLCamera::getMinView/getMaxView). Post passes, overlays and picking derive their projection
        // from the same value so a Ctrl+8/9/0 zoom stays consistent across every pass.
        private float _currentFieldOfView = WorldCamera.DefaultFieldOfView;
        private uint _bloomProgram;
        private uint _blurProgram;
        private uint _sceneFramebuffer;
        private uint _sceneColorTexture;
        private uint _sceneDepthTexture;
        private int _sceneWidth;
        private int _sceneHeight;
        // HDR scene target + tonemap. Requested via the `tonemap` diagnostics action; inactive by
        // default (the validated LDR path). When active, the world/sky shaders write linear colour
        // into an RGBA16F scene target and the post pass applies exposure and ACES/Neutral.
        private bool _hdrTonemapRequested;
        private bool _hdrSceneActive;
        private bool _sceneTargetFormatDirty;
        private int _tonemapMode = 1;
        private float _tonemapExposure = 1f;
        private float _tonemapMix = 0.7f;
        // Anti-aliasing mode (WorldAntiAliasing): FXAA is this client's historical single-pass look,
        // SMAA is the official RenderFSAAType 2 path; 0 disables the post AA entirely.
        private int _antiAliasingMode = (int)WorldAntiAliasing.Fxaa;
        private int _postExposureLocation = -1;
        private int _postExposureTextureLocation = -1;
        private int _postAutoExposureLocation = -1;
        private int _postTonemapModeLocation = -1;
        private int _postTonemapMixLocation = -1;
        private int _postLinearOutputLocation = -1;
        private int _postLinearInputLocation = -1;
        private int _hdrSceneLocation = -1;
        private int _skyHdrSceneLocation = -1;
        private int _postSceneTextureLocation;
        private int _postTexelSizeLocation;
        private int _postFxaaEnabledLocation = -1;
        private int _postBloomTextureLocation;
        private int _postBloomStrengthLocation;
        private int _bloomSceneTextureLocation;
        private int _bloomThresholdLocation;
        private int _bloomKneeLocation;
        private int _blurSourceTextureLocation;
        private int _blurTexelSizeLocation;
        private int _blurDirectionLocation;
        private uint _bloomFramebufferA;
        private uint _bloomFramebufferB;
        private uint _bloomTextureA;
        private uint _bloomTextureB;
        private int _bloomWidth;
        private int _bloomHeight;
        private bool _bloomEnabled = true;
        private bool _waterEnabled = true;
        private bool _debugDisableNormalMaps;
        // Diagnostics A/B: force the environment map count to zero so water/env-mapped surfaces use the
        // analytic sky gradient instead of the reflection-probe cubemaps.
        private bool _debugDisableEnvironmentMaps;
        private bool _debugDisableSpecularMaps;
        private bool _debugDisableEmissiveMaps;
        private bool _debugDisableOcclusionMaps;
        private bool _debugTintPbr;
        private int _debugView;
        private uint _checkerTexture;
        private uint _uvDebugCheckerTexture;
        private readonly Dictionary<Guid, WorldGpuTexture> _gpuTextures = [];
        private readonly Queue<WorldTextureAsset> _textureUploads = new();
        private readonly Dictionary<Guid, long> _textureUploadRetryAfter = new();
        private readonly HashSet<Guid> _queuedTextureUploads = [];
        private WorldMesh? _activeMesh;
        private readonly List<GpuStaticCell> _gpuStaticCells = [];
        private readonly Dictionary<int, GpuStaticCell> _gpuStaticCellsByIndex = [];
        private readonly Queue<int> _pendingStaticCellOrder = new();
        private readonly Dictionary<int, PreparedStaticCell> _pendingStaticCellParts = [];
        private PreparedStaticBuild? _pendingStaticBuild;
        private long _activeStaticGeneration = -1;
        private bool _staticMeshUsesCells;
        // Per-cell occlusion queries: proxy boxes are tested against the finished depth buffer once a
        // frame and the previous results skip fully hidden cells. Results are one frame old by design.
        private readonly Dictionary<int, StaticCellOcclusionState> _staticCellOcclusion = [];
        private uint _occlusionProgram;
        private uint _occlusionVertexArray;
        private uint _occlusionVertexBuffer;
        private int _occlusionViewProjectionLocation;
        private int _occlusionModelLocation;
        private bool _occlusionCullingSupported;
        private int _frameOccludedStaticCells;
        private long _occludedStaticCells;
        private WorldMesh? _activeAvatarMesh;
        private WorldAvatarOverlayBuffers? _retiredAvatarBuffers;
        private PreparedMesh? _pendingAvatarMesh;
        private Task? _avatarMeshBuild;
        private long _preparedAvatarGeometryVersion = -1;
        private long _preparedAvatarRevision = -1;
        private long _preparedAvatarTextureRevision = -1;
        private long _preparedAvatarGeneration = -1;
        private Vector3 _preparedAvatarCameraPosition = new(float.NaN);
        private Guid _preparedSelfAvatarId;
        private long _preparedSelfAvatarRevision = -1;
        private long _preparedSelfAvatarRevisionEpoch = -1;
        private long _preparedAvatarAnimeshRevision = -1;
        private int _avatarIndexCount;
        private int _avatarTriangleCount;
        private uint _remoteAvatarVertexArray;
        private uint _remoteAvatarVertexBuffer;
        private uint _remoteAvatarIndexBuffer;
        private WorldMesh? _activeRemoteAvatarMesh;
        private WorldAvatarOverlayBuffers? _retiredRemoteAvatarBuffers;
        private PreparedMesh? _pendingRemoteAvatarMesh;
        private Task? _remoteAvatarMeshBuild;
        private long _preparedRemoteAvatarGeometryVersion = -1;
        private long _preparedRemoteAvatarRevision = -1;
        private long _preparedRemoteAvatarTextureRevision = -1;
        private long _preparedRemoteAvatarGeneration = -1;
        private long _preparedRemoteAvatarJellyRevision = -1;
        private long _preparedRemoteAvatarAnimeshRevision = -1;
        private long _jellyAvatarsRevision;
        private readonly WorldAvatarOverlayBuilder.AvatarFragmentCache _remoteAvatarFragments = new();
        // Revisions/count of the avatars the last remote build actually included, captured from the
        // fragment cache. A geometry-version bump for an avatar outside the overlay (distant peer,
        // proxy or impostor tier) then skips the whole merge/pack instead of rebuilding it.
        private Dictionary<Guid, long>? _preparedRemoteIncludedRevisions;
        private int _preparedRemoteAvatarCount = -1;
        private Vector3 _preparedRemoteAvatarCameraPosition = new(float.NaN);
        private Guid _preparedRemoteSelfAvatarId;
        private int _remoteAvatarIndexCount;
        private int _remoteAvatarTriangleCount;
        private long _lastRemoteAvatarFlexibleRebuildTimestamp;
        private long _lastRemoteAvatarBuildMilliseconds;
        private long _lastRemoteAvatarBuildCompletedTimestamp;
        private long _remoteAvatarMeshBuilds;
        private long _textureAccessSequence;
        private long _gpuTextureBytes;
        private int _viewProjectionLocation;
        private int _modelLocation;
        private int _shadowModelLocation;
        private int _cameraPositionLocation;
        private int _timeLocation;
        private int _fogColorLocation;
        private int _fogDensityLocation;
        private int _atmosFogEnabledLocation;
        private int _atmosBlueDensityLocation;
        private int _atmosBlueHorizonLocation;
        private int _atmosHazeDensityLocation;
        private int _atmosHazeHorizonLocation;
        private int _atmosDensityMultiplierLocation;
        private int _atmosDistanceMultiplierLocation;
        private int _atmosMaxYLocation;
        private int _atmosGlowLocation;
        private int _atmosAmbientLocation;
        private int _atmosSunlightLocation;
        private int _atmosSunGlowFactorLocation;
        private int _atmosCloudShadowLocation;
        private int _textureLocation;
        private int _normalTextureLocation;
        private int _specularTextureLocation;
        private int _emissiveTextureLocation;
        private int _occlusionTextureLocation;
        private int _textureScaleLocation;
        private int _textureOffsetLocation;
        private int _textureRotationLocation;
        private int _legacyTextureTransformsLocation;
        private int _linearColorFactorsLocation;
        private int _alphaModeLocation;
        private int _flipTextureVLocation;
        private int _flipTextureInputVLocation;
        private int _textureCoordinateSetLocation;
        private int _normalTextureCoordinateSetLocation;
        private int _pbrTextureCoordinateSetLocation;
        private int _emissiveTextureCoordinateSetLocation;
        private int _occlusionTextureCoordinateSetLocation;
        private int _normalTextureTransformLocation;
        private int _normalTextureRotationLocation;
        private int _normalScaleLocation;
        private int _legacyBumpLocation;
        private int _baseTexelLocation;
        private int _pbrTextureTransformLocation;
        private int _pbrTextureRotationLocation;
        private int _emissiveTextureTransformLocation;
        private int _emissiveTextureRotationLocation;
        private int _occlusionTextureTransformLocation;
        private int _occlusionTextureRotationLocation;
        private int _occlusionTextureEnabledLocation;
        private int _occlusionStrengthLocation;
        private int _pbrFactorsLocation;
        private int _emissiveTextureEnabledLocation;
        private int _materialColorLocation;
        private int _materialFlagsLocation;
        private int _unlitLocation;
        private int _debugTintPbrLocation;
        private int _debugViewLocation;
        private int _glowLocation;
        private int _specularLocation;
        private int _legacySpecularLocation;
        private int _emissiveLocation;
        private int _alphaCutoffLocation;
        private int _renderModeLocation;
        private int _terrainDebugLocation;
        private int _terrainPbrLocation;
        private int _terrainMetallicLocation;
        private int _terrainRoughnessLocation;
        private int _terrainMinimumAlphaLocation;
        private int _terrainRotationLocation;
        private int _terrainCellSizeLocation;
        private readonly int[] _terrainBaseColorLocations = new int[4];
        private readonly int[] _terrainEmissiveLocations = new int[4];
        private readonly int[] _terrainTransformLocations = new int[4];
        private int _terrainHeightStartsLocation;
        private int _terrainHeightRangesLocation;
        private int _lightCountLocation;
        private int _spotCountLocation;
        private int _probeCountLocation;
        private readonly int[] _terrainTextureLocations = new int[4];
        private readonly int[] _lightPositionLocations = new int[8];
        private readonly int[] _lightColorLocations = new int[8];
        private readonly int[] _lightParamsLocations = new int[8];
        private readonly int[] _spotPositionLocations = new int[2];
        private readonly int[] _spotColorLocations = new int[2];
        private readonly int[] _spotDirectionLocations = new int[2];
        private readonly int[] _spotParamsLocations = new int[2];
        private readonly int[] _spotExtraLocations = new int[2];
        private readonly int[] _spotMatrixLocations = new int[2];
        private readonly int[] _spotTextureLocations = new int[2];
        private readonly int[] _probePositionLocations = new int[4];
        private readonly int[] _probeParamsLocations = new int[4];
        private readonly int[] _probeAxisXLocations = new int[2];
        private readonly int[] _probeAxisYLocations = new int[2];
        private readonly int[] _probeAxisZLocations = new int[2];
        private readonly int[] _probeBoxLocations = new int[2];
        private int _indexCount;
        private int _triangleCount;
        private int _visibleBatchCount;
        private readonly List<(WorldDrawBatch Batch, uint VertexArray, SkinPaletteBinding? Skin, float Depth, int Kind)> _transparentBatches = [];
        // LLDrawPoolAlpha splits alpha submissions into pre-water and post-water pools
        // (lldrawpoolalpha.cpp:592-596; pipeline.cpp:4165-4176): the pre pool is drawn before the
        // water pass so the refraction copy contains it, the post pool after. Reused across frames.
        private readonly List<(WorldDrawBatch Batch, uint VertexArray, SkinPaletteBinding? Skin, float Depth, int Kind)> _transparentPreWaterBatches = [];
        private readonly List<(WorldDrawBatch Batch, uint VertexArray, SkinPaletteBinding? Skin, float Depth, int Kind)> _transparentPostWaterBatches = [];
        // Last main-view draw breakdown. Kind indices: 0 static/cell, 1 self avatar, 2 remote avatar,
        // 3 flexible/dynamic prims. Material-feature counters count draw calls, not prims, so they show
        // what shader-permutation or instancing work would actually remove from the frame.
        private readonly int[] _drawKindBatches = new int[4];
        private readonly int[] _drawKindTriangles = new int[4];
        private readonly int[] _drawKindTransparentBatches = new int[4];
        private readonly int[] _drawKindTransparentTriangles = new int[4];
        private int _drawTransparentBatches;
        private int _drawTransparentTriangles;
        private int _drawTransparentPreWaterBatches;
        private int _drawTransparentPostWaterBatches;
        private int _drawOpaqueBatches;
        private int _drawOpaqueTriangles;
        private int _drawBatchesNormalMapped;
        private int _drawBatchesPbr;
        private int _drawBatchesEmissive;
        private int _drawBatchesGlow;
        private int _drawBatchesBump;
        private int _drawBatchesFullbright;
        private int _drawBatchesTerrain;
        // Submission counters for the last main pass: how much of the per-batch cost is real GL work
        // versus skipped by the material-uniform and texture-bind caches. This is the evidence that
        // decides whether a material UBO or other batching change is worth its complexity.
        private int _drawMaterialUniformCalls;
        private int _drawMaterialUniformSkips;
        private int _drawTextureBindCalls;
        private int _drawTextureBindSkips;
        // uModel and the water-exclusion mask flag are per-batch uniforms, but most static batches
        // share the identity transform and every normal-pass batch shares mask=0. Keeping the last
        // uploaded value removes hundreds of redundant ANGLE calls per frame.
        private Matrix4x4 _lastModelUniform = Matrix4x4.Identity;
        private bool _modelUniformDirty = true;
        private float? _lastWaterExclusionMaskUniform;
        private int _drawModelUniformCalls;
        private int _drawModelUniformSkips;
        private int _drawExclusionMaskUniformCalls;
        private int _drawExclusionMaskUniformSkips;
        // Most batches are single-sided, so consecutive runs can skip the cull-face enable call. Every
        // cull toggle in the viewport goes through SetCullFace, which keeps this tracked state exact
        // within a GL context; context (re)creation clears it.
        private bool? _cullFaceEnabled;
        private bool? _blendEnabledState;
        private bool? _depthMaskState;
        private uint _cachedBlendSource;
        private uint _cachedBlendDestination;
        private bool _hasCachedBlendFunc;
        private int _drawCullFaceCalls;
        private int _drawCullFaceSkips;
        // Shadow-pass submissions for the most recent main-view frame (cascades, spot slots and point
        // cube captures all funnel through DrawShadowBatches). The skipped counters show why casters
        // were dropped: blended materials, sub-texel batches, frustum/cone culling, or impostor cards.
        private int _shadowDrawBatches;
        private int _shadowDrawTriangles;
        private int _shadowSkippedBlend;
        private int _shadowBlendCasterBatches;
        // Opaque static casters are state-identical in the depth-only shadow program (no texture
        // alpha test, identity model), so contiguous runs merge into one draw. This counts how many
        // submissions were merged runs rather than per-material batches.
        private int _shadowMergedOpaqueRuns;
        private int _shadowSkippedSmall;
        private int _shadowSkippedCulled;
        private int _shadowSkippedImpostor;
        // Jelly dolls cast no shadow: LLDrawPoolAvatar::renderShadow returns for any non-normal
        // overall appearance (lldrawpoolavatar.cpp:379-385).
        private int _shadowSkippedJelly;
        private int _shadowSkippedInvisible;
        // Shadow casters are drawn back-to-back per cascade/light face, and most static casters share
        // the identity transform; cache the last uploaded uShadowModel value like the main pass.
        private Matrix4x4 _lastShadowModelUniform = Matrix4x4.Identity;
        private bool _shadowModelUniformDirty = true;
        private int _shadowModelUniformCalls;
        private int _shadowModelUniformSkips;
        // Value caches for the shadow program's per-material uniforms. A shadow capture repeats the
        // same caster sequence for each cascade and light face, so tracking the values currently
        // uploaded removes most of those calls (the main pass uses the same approach).
        private WorldTextureTransform? _shadowLastTextureTransform;
        private int? _shadowLastTextureCoordinateSet;
        private Vector4? _shadowLastTextureFlags;
        private float? _shadowLastAlphaCutoff;
        private float? _shadowLastMaterialAlpha;
        private int _shadowUniformCalls;
        private int _shadowUniformSkips;
        private string _shadowStatsPass = string.Empty;
        private readonly Dictionary<Guid, Matrix4x4> _modelTransforms = [];
        private readonly Dictionary<Guid, WorldParticleEmitter> _mergedParticleEmitters = [];
        private readonly List<WorldParticleEmitter> _mergedParticleEmitterList = [];
        private long _preparedRevision = -1;
        // Static-content revision of the last published build. QueueMeshBuild compares this instead
        // of the global scene revision so peer avatar/attachment streaming does not re-tessellate
        // and re-upload the whole region.
        private long _preparedStaticRevision = -1;

        /// <summary>Last static scene revision QueueMeshBuild observed, for the streaming rebuild backoff.</summary>
        private long _lastObservedRevision = -1;

        /// <summary>When the observed scene revision last advanced; a recent advance means streaming.</summary>
        private long _lastRevisionAdvanceTimestamp;
        private long _preparedTextureRevision = -1;
        private long _preparedGeneration = -1;
        private Vector3 _preparedCameraPosition = new(float.NaN);
        private CameraDragMode _cameraDragMode;
        private bool _cameraDragUsesModifiers;
        private bool _cameraDragForwardHeld;
        // LLToolCamera only starts moving the camera after a 4-pixel per-axis drag slop, so a modified
        // click that focuses a point does not nudge the view.
        private float _cameraDragAccumulatedX;
        private float _cameraDragAccumulatedY;
        private bool _cameraDragExceededSlop;
        // LLToolPie::startCameraSteering: a plain left drag on the world steers the camera around the
        // avatar once the pointer leaves DRAG_N_DROP_DISTANCE_THRESHOLD (llui.h:54, 3 px).
        private bool _cameraDragSteering;
        private Vector3 _cameraSteerTargetSl;
        private Point _pointerDownPosition;
        private Point _cameraSteerLastPosition;
        private bool _cameraSteerClockwise;
        private bool _cameraSteeringBegun;
        private const float DragNDropDistanceThreshold = 3f;

        /// <summary>
        /// A steering sample asking the agent body to turn by <paramref name="DeltaYaw"/> radians. The view
        /// model applies it to the local steering heading immediately and pushes to the simulator.
        /// </summary>
        public sealed record WorldCameraSteerRequest(float DeltaYaw);

        /// <summary>Raised on every steering sample after the slop threshold (LLToolPie::steerCameraWithMouse).</summary>
        public event EventHandler<WorldCameraSteerRequest>? CameraSteerRequested;

        /// <summary>Raised when a steering drag ends, so the local steering heading can converge and stop.</summary>
        public event EventHandler? CameraSteerEnded;

        /// <summary>Right mouse held during a camera drag pushes the avatar forward (LLToolFocus).</summary>
        public sealed record WorldCameraDragForwardRequest(bool Active);

        public event EventHandler<WorldCameraDragForwardRequest>? CameraDragForwardRequested;
        private Point _lastPointerPosition;
        // AI-first input observability: hover moves are throttled to one diagnostics record per second;
        // presses, releases and wheel notches are always recorded.
        private long _lastPointerHoverRecordTimestamp;
        private bool _animationFramePending;
        private long _animationFrameGeneration;
        private long _lastFrameTimestamp;
        private float _lastFrameMilliseconds;
        private double _dynamicRenderScale = 1.0;
        private double _dynamicFrameMilliseconds;
        private double _dynamicStageMilliseconds;
        private long _dynamicScaleAdjustments;
        private long _nextDynamicScaleAdjustmentTimestamp;
        private long _lastAnimationFrameRequestTimestamp;
        private long _lastProcessedAnimationTimestamp;
        private long _lastAnimationFrameCallbackTimestamp;
        private double _animationFrameLatencySeconds = 1.0 / 60.0;
        // Smoothed scheduling diagnostics: how long the animation-frame callback itself occupies the UI
        // thread, how much of that is the FrameUpdating handler, and how far apart callbacks actually
        // arrive. A 30 FPS lock with a modest GPU cost usually shows up as callbacks at ~30 Hz while the
        // render callback is short, which points at the UI-thread budget rather than at the GPU.
        private double _animationFrameIntervalSeconds;
        private double _animationFrameCallbackSeconds;
        private double _frameUpdatingSeconds;
        // Smoothed time between the end of one GL render callback and the start of the next. It fills the
        // part of the frame interval not covered by renderMs: compositor presentation/scheduling and
        // non-render UI work, as opposed to our GL submission. Measured in the callback itself, so it is
        // comparable with the per-frame interval.
        private long _lastRenderEndTimestamp;
        private double _renderGapSeconds;
        // Per-thread allocation attribution for the two halves of the loop: the animation-frame update
        // and the GL render callback. /status.runtime.window shows the process total; these split it.
        private double _frameUpdatingAllocatedBytes;
        private double _renderAllocatedBytesPerFrame;
        // Per-stage allocation attribution inside the render callback, so a busy-region GC hitch
        // can be traced to scene submission, mesh upload, particles or the HUD text pass.
        private long _sceneAllocatedBytes;
        private long _meshUploadAllocatedBytes;
        private long _particleAllocatedBytes;
        private long _hudAllocatedBytes;
        private long _staticUploadAllocatedBytes;
        private long _selfAvatarUploadAllocatedBytes;
        private long _remoteAvatarUploadAllocatedBytes;
        private long _flexibleUploadAllocatedBytes;
        private long _hudMeshUploadAllocatedBytes;
        private long _streamingUploadAllocatedBytes;
        private long _skinPaletteAllocatedBytes;
        private long _alphaModeAllocatedBytes;
        private bool _isAttached;
        private DispatcherTimer? _initializationWatchdog;
        private Matrix4x4? _renderedViewProjection;
        private long _renderedFrames;
        private long _renderTicks;
        private long _animationFrameCallbacks;
        private long _meshUploads;
        private readonly WorldFrameTimer _frameTimer = new();
        // Rolling per-frame timeline for GET /frames: interval, render cost, every CPU render stage,
        // upload splits, managed allocation, visible batches, moving objects and the process gen0 count
        // at that frame. Unlike the 600-frame percentiles this keeps the order, so an agent can see
        // periodic 33 ms frames, phase-locked hitches or collection clusters directly.
        private const int FrameTimelineCapacity = 240;
        private readonly Lock _frameTimelineGate = new();
        private readonly float[] _frameTimelineIntervals = new float[FrameTimelineCapacity];
        private readonly float[] _frameTimelineRenders = new float[FrameTimelineCapacity];
        private readonly float[] _frameTimelineScenes = new float[FrameTimelineCapacity];
        private readonly float[] _frameTimelineSceneCulls = new float[FrameTimelineCapacity];
        private readonly float[] _frameTimelineSceneOthers = new float[FrameTimelineCapacity];
        private readonly float[] _frameTimelineSceneDraws = new float[FrameTimelineCapacity];
        private readonly float[] _frameTimelineSceneSetups = new float[FrameTimelineCapacity];
        private readonly float[] _frameTimelineSceneSubmits = new float[FrameTimelineCapacity];
        private readonly float[] _frameTimelineSceneSorts = new float[FrameTimelineCapacity];
        private readonly float[] _frameTimelineSkies = new float[FrameTimelineCapacity];
        private readonly float[] _frameTimelineShadows = new float[FrameTimelineCapacity];
        private readonly float[] _frameTimelineParticles = new float[FrameTimelineCapacity];
        private readonly float[] _frameTimelinePosts = new float[FrameTimelineCapacity];
        private readonly float[] _frameTimelineHuds = new float[FrameTimelineCapacity];
        private readonly float[] _frameTimelineMeshUploads = new float[FrameTimelineCapacity];
        private readonly float[] _frameTimelineTextureUploads = new float[FrameTimelineCapacity];
        private readonly int[] _frameTimelineBatches = new int[FrameTimelineCapacity];
        private readonly int[] _frameTimelineMoving = new int[FrameTimelineCapacity];
        private readonly long[] _frameTimelineAllocated = new long[FrameTimelineCapacity];
        private readonly int[] _frameTimelineGen0 = new int[FrameTimelineCapacity];
        private int _frameTimelineNext;
        private int _frameTimelineCount;
        // Throttled hitch logging: one /events entry per second at most, with the GC and upload counters
        // that changed since the previous hitch. This lets an agent correlate a 33 ms frame with a
        // collection, an upload or a scheduler stall instead of guessing from a 600-frame average.
        private long _lastHitchReportTimestamp;
        private int _lastHitchGen0;
        private int _lastHitchGen1;
        private int _lastHitchGen2;
        private long _lastHitchAllocatedBytes;
        private WorldRenderStageTimings _stageTimings;
        // Sub-stage attribution for the main scene pass. Stopwatch overhead per batch is ~40 ns, far
        // below a frame; keeping it always-on makes /status.frameLoop and /frames directly actionable.
        private long _sceneDrawTicks;
        private long _sceneScanTicks;
        private long _sceneSubmitTicks;
        private long _sceneTransparentSortTicks;
        private bool _sceneTimingActive;
        private double _sceneCullMilliseconds;
        private double _sceneOtherMilliseconds;
        private double _sceneDrawMilliseconds;
        private double _sceneSetupMilliseconds;
        private double _sceneSubmitMilliseconds;
        private double _sceneTransparentSortMilliseconds;
        // Since the last performance-counter reset: stage sums and the number of sampled frames, so
        // agents can reset, run a scenario and read stable per-stage averages from /status.
        private WorldRenderStageTimings _stageTotals;
        private int _stageTotalSamples;
        private const int GpuTimingStageCount = 11;
        private const int GpuStageSky = 0;
        private const int GpuStageMeshUpload = 1;
        private const int GpuStageTextureUpload = 2;
        private const int GpuStageProbeCapture = 3;
        private const int GpuStageShadow = 4;
        private const int GpuStageSpotShadow = 5;
        private const int GpuStageMirror = 6;
        private const int GpuStageScene = 7;
        private const int GpuStageParticles = 8;
        private const int GpuStagePost = 9;
        private const int GpuStageHud = 10;
        // Two query objects per stage so a result can be read while the next frame issues the other slot.
        private readonly uint[] _gpuTimingQueries = new uint[GpuTimingStageCount * 2];
        private readonly bool[] _gpuTimingPending = new bool[GpuTimingStageCount * 2];
        private readonly bool[] _gpuTimingActive = new bool[GpuTimingStageCount];
        private readonly double[] _gpuStageMilliseconds = new double[GpuTimingStageCount];
        // Per-stage means since the last ResetFrameTiming; the instantaneous last sample is noisy
        // (scene streaming, occasional stalls), so agents should use gpuStagesAverage for A/Bs.
        private readonly double[] _gpuStageTotals = new double[GpuTimingStageCount];
        private readonly int[] _gpuStageSamples = new int[GpuTimingStageCount];
        private bool _gpuTimingSupported;
        private int _gpuTimingFrame;
        private bool _gpuTimingUsingExt;
        // Runtime toggle for the GPU timer queries. The diagnostics server flips this via the gpuTiming
        // action so a session can collect GPU numbers and then return to clean frame pacing without a
        // relaunch (query result reads stall ANGLE and inflate the frame interval).
        private bool _gpuTimingRequested = GpuTimingEnabled;
        private bool _gpuTimingEnabledState;
        private string _gpuTimingExtensions = string.Empty;
        private string _gpuTimingApiList = string.Empty;
        private long _gpuTimingBegins;
        private long _gpuTimingResults;
        private uint _gpuTimingGenError;
        private uint _gpuTimingFirstQuery;
        private long _lastReportedFrames;
        private long _lastReportedUploads;
        private DateTimeOffset _lastStatusUpdate = DateTimeOffset.UtcNow;
        private string _backendName = "OpenGL initializing";
        private string _statusText = "3D initializing…";
        private string _selectedObjectText = string.Empty;
        private Guid _selectedObjectId;
        private long _meshBuildRevision = -1;
        private long _meshFailureRevision = -1;
        private string? _meshPreparationError;
        private long _staticMeshBuilds;
        private long _avatarMeshBuilds;
        private long _lastMeshBuildMilliseconds;
        private long _lastMeshBuildAllocationBytes;
        // Cumulative worker-thread allocations per build kind. The live process allocation window
        // includes decode churn; these counters attribute the geometry half of it over a whole run.
        private long _staticMeshBuildAllocatedBytes;
        private long _avatarMeshBuildAllocatedBytes;
        private long _remoteAvatarMeshBuildAllocatedBytes;
        private long _flexibleMeshBuildAllocatedBytes;
        private long _lastAvatarBuildMilliseconds;
        private long _lastAvatarBuildAllocationBytes;
        private long _lastRemoteAvatarBuildAllocationBytes;
        private long _lastFlexibleMeshBuildAllocationBytes;
        private long _lastMeshVertexCount;
        private long _lastMeshTriangleCount;
        private string _lastMeshBuildReason = string.Empty;
        private string _lastAvatarBuildReason = string.Empty;
        private string? _initializationError;
        private string? _failureDetail;
        private CaptureRequest? _pendingCapture;

        private sealed class CaptureRequest
        {
            public TaskCompletionSource<WorldViewportCapture?> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        // Diagnostics avatar bake: the self overlay is rendered into this small offscreen target with the
        // normal world program and skin palette, which is the same path billboard impostors use. The
        // main frame is unaffected; the capture exists to validate the bake pipeline visually. A bake
        // frames a 2 * ImpostorHalfHeight metre vertical span centred on the bake target, and the
        // billboard card samples that span back at the same world size.
        private const int ImpostorBakeSize = 256;
        private const float ImpostorHalfHeight = 1.5f;
        private ImpostorBakeRequest? _pendingImpostorBake;
        private uint _impostorFramebuffer;
        private uint _impostorColorTexture;
        private uint _impostorDepthTexture;
        private readonly List<WorldDrawBatch> _impostorBakeBlends = [];

        private sealed class ImpostorBakeRequest
        {
            /// <summary>Empty bakes the self overlay; otherwise the avatar must be in the remote overlay.</summary>
            public Guid AvatarId { get; init; }

            public TaskCompletionSource<byte[]?> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        // A crowded remote-avatar overlay packs to ~30 MB of skinned vertices; pooling those arrays
        // removes a large-object-heap allocation per overlay rebuild.
        private const int MaximumPooledMeshBytes = 64 * 1024 * 1024;

        /// <summary>
        /// Packed mesh data prepared on a build worker. The packed bytes are rented from the shared
        /// ArrayPool when small enough and returned to it after the GPU upload, which keeps frequent
        /// avatar/overlay rebuilds from allocating large-object-heap arrays every frame.
        /// </summary>
        private sealed record PreparedMesh(WorldMesh Mesh, byte[] VertexData, int VertexDataLength, bool Pooled)
        {
            private bool _released;

            public void ReleaseVertexData()
            {
                if (Pooled == false || _released == true)
                {
                    return;
                }

                _released = true;
                ArrayPool<byte>.Shared.Return(VertexData);
            }
        }

        /// <summary>One changed static cell packed on the build worker for GPU upload.</summary>
        private sealed record PreparedStaticCell(
            WorldStaticCellLayout Layout,
            WorldDrawBatch[] Batches,
            byte[] VertexData,
            int VertexDataLength,
            bool Pooled,
            uint[] Indices)
        {
            private bool _released;

            public void ReleaseVertexData()
            {
                if (Pooled == false || _released == true)
                {
                    return;
                }

                _released = true;
                ArrayPool<byte>.Shared.Return(VertexData);
            }
        }

        /// <summary>
        /// A completed static build. Cell builds carry only the cells that changed; the merged CPU mesh is
        /// still used for picking and scene metadata.
        /// </summary>
        private sealed record PreparedStaticBuild(
            WorldMesh Mesh,
            List<PreparedStaticCell> Cells,
            PreparedMesh? WholeMesh);

        private sealed class GpuStaticCell(
            WorldStaticCellLayout layout,
            WorldDrawBatch[] batches,
            uint vertexArray,
            uint vertexBuffer,
            uint indexBuffer,
            int indexCount)
        {
            public WorldStaticCellLayout Layout { get; } = layout;

            public WorldDrawBatch[] Batches { get; } = batches;

            public uint VertexArray { get; } = vertexArray;

            public uint VertexBuffer { get; } = vertexBuffer;

            public uint IndexBuffer { get; } = indexBuffer;

            public int IndexCount { get; } = indexCount;
        }

        /// <summary>One cell's occlusion query and the previous frame's result.</summary>
        private sealed class StaticCellOcclusionState
        {
            public uint Query { get; init; }

            /// <summary>A query for this cell is in flight; its result must be read before reissuing.</summary>
            public bool Pending { get; set; }

            /// <summary>A result has been read at least once.</summary>
            public bool HasResult { get; set; }

            /// <summary>The cell's proxy passed at least one sample last time it was tested.</summary>
            public bool Visible { get; set; } = true;
        }

        /// <summary>
        /// Quantized probe-capture key. It replaces a formatted string so a static scene's per-frame probe check
        /// does not allocate interpolated strings.
        /// </summary>
        private readonly record struct ProbeCaptureKey(
            bool HasValue,
            long X,
            long Y,
            long Z,
            int Ambiance,
            int ClipDistance,
            long TimeBucket,
            long EnvironmentRevision)
        {
            public static ProbeCaptureKey FromProbe(WorldReflectionProbe probe, long environmentRevision)
            {
                var dynamic = (probe.Flags & 0x2) != 0;
                return new ProbeCaptureKey(
                    true,
                    (long)MathF.Round(probe.Position.X * 100f),
                    (long)MathF.Round(probe.Position.Y * 100f),
                    (long)MathF.Round(probe.Position.Z * 100f),
                    (int)MathF.Round(probe.Ambiance * 100f),
                    (int)MathF.Round(probe.ClipDistance * 10f),
                    dynamic ? System.Environment.TickCount64 / 2000 : 0,
                    environmentRevision);
            }
        }

        private enum CameraDragMode
        {
            None,
            Orbit,
            Pan,
            Zoom,
        }

        private sealed record AvatarMeshBuildResult(
            PreparedMesh Mesh,
            long GeometryVersion,
            long Revision,
            long TextureRevision,
            long Generation);

        private sealed record RemoteAvatarMeshBuildResult(
            PreparedMesh Mesh,
            long Revision,
            long TextureRevision,
            long Generation);

        private sealed record FlexibleMeshBuildResult(
            PreparedMesh Prepared,
            WorldVertex[] PrimaryVertices,
            uint[] PrimaryIndices,
            WorldVertex[] ProxyVertices,
            uint[] ProxyIndices,
            WorldVertex[]? MergedVertices,
            uint[]? MergedIndices);

        public WorldViewport()
        {
            // The viewport owns the WASD/E movement keys while the World tab is selected.
            Focusable = true;
            // DispatcherTimer defaults to Background priority in Avalonia 12, which is below
            // Input, Default and Render. Under a streaming region or a continuously compositing
            // world view the background timer never runs, which stalls the animation-frame
            // scheduling chain and leaves the viewport rendering only when something else
            // invalidates it.
            _renderTimer = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(250),
            };
            _renderTimer.Tick += OnRenderTick;
            // Optional pacing experiment: invalidate every display-rate interval instead of relying on
            // the animation-frame callback to re-arm the render. Avalonia's animation timer is 16 ms
            // (not 16.67), so it beats against a 60 Hz vsync and the cadence can lock at 30 FPS for
            // stretches. A steady invalidation gives the compositor a dirty control every tick. Gated
            // off while unfocused/hidden by the tick itself.
            _renderPumpTimer = new DispatcherTimer(DispatcherPriority.Default)
            {
                Interval = TimeSpan.FromMilliseconds(16),
            };
            _renderPumpTimer.Tick += (_, _) =>
            {
                if (_renderPumpEnabled == false
                    || _isAttached == false
                    || IsEffectivelyVisible == false
                    || InitializationError is not null)
                {
                    return;
                }

                if (global::Avalonia.Controls.TopLevel.GetTopLevel(this) is global::Avalonia.Controls.Window window
                    && window.IsActive == false)
                {
                    return;
                }

                RequestNextFrameRendering();
            };
            EffectiveViewportChanged += (_, _) => UpdateFrameScheduling();
            EnvironmentLightingProperty.Changed.AddClassHandler<WorldViewport>(
                (control, _) => control.ApplyEnvironmentLighting(control.EnvironmentLighting));
        }

        public WorldScene? Scene
        {
            get => GetValue(SceneProperty);
            set => SetValue(SceneProperty, value);
        }

        public WorldCamera? Camera
        {
            get => GetValue(CameraProperty);
            set => SetValue(CameraProperty, value);
        }

        private WorldCameraInput _cameraInput;

        /// <summary>
        /// Held keyboard camera controls (official third-person Alt bindings). The render loop applies them
        /// to <see cref="Camera"/> at the official per-second rates.
        /// </summary>
        public void SetCameraInput(WorldCameraInput input)
        {
            _cameraInput = input;
        }

        /// <summary>AI-facing camera snapshot: pose, orbit, modes, focus tracking and held camera keys.</summary>
        public sealed record WorldCameraState(
            WorldCameraPose Pose,
            Vector3 AvatarPosition,
            Vector3 Heading,
            float OrbitYaw,
            float OrbitPitch,
            float Distance,
            bool FollowingAvatar,
            bool Mouselook,
            bool ViewportMouselook,
            bool Flycam,
            Guid FocusObjectId,
            WorldCameraInput HeldInput,
            WorldFlycamInput HeldFlycamInput,
            Vector4? ConstraintPlane,
            float Roll,
            float FocusHeightOffset,
            float CameraHeightOffset,
            float MouselookEyeHeight);

        /// <summary>Captures the live camera state for the diagnostics CAMERA endpoint.</summary>
        public WorldCameraState CaptureCameraState()
        {
            var camera = Camera ?? throw new InvalidOperationException("The world camera is not available.");
            var pose = camera.CapturePose();
            var view = camera.CaptureView();
            return new WorldCameraState(
                pose,
                view.Position,
                view.Heading,
                view.OrbitYaw,
                view.OrbitPitch,
                view.Distance,
                camera.IsFollowingAvatar,
                camera.Mouselook,
                _mouselookMode,
                camera.Flycam,
                _focusObjectId,
                _cameraInput,
                _flycamInput,
                camera.ConstraintPlane,
                camera.RollAngle,
                camera.FocusHeightOffset,
                camera.CameraHeightOffset,
                camera.MouselookEyeHeight);
        }

        private bool _mouselookMode;
        private bool _mouselookAltGrabHeld;
        private bool _mouselookAltGrabSession;
        private Point? _mouselookLastPoint;
        private IPointer? _mouselookPointer;
        // Physical cursor position after the last processed move (Windows raw-delta path); the cursor is
        // recentred after every move so the invisible pointer never stalls at a screen edge.
        private MouselookPointer.ScreenPoint? _mouselookCursorOrigin;
        // Third-person camera drags and active object grabs hide the cursor and recenter it, then read
        // the raw cursor delta like the official LLToolCamera/LLToolGrab (which hide the cursor and
        // call moveCursorToCenter). _dragCursorOrigin is the screen point we warped to.
        private bool _dragCursorLocked;
        private MouselookPointer.ScreenPoint _dragCursorOrigin;
        private long _lastLockedDragDeltaRecordTimestamp;
        // Injected pointer moves supply their own logical positions; they must not consume the physical
        // cursor deltas a locked drag would use, or automation could never move a grab/camera drag.
        private bool _syntheticPointerMove;
        private bool _flycamMode;
        private Point? _flycamLastPoint;
        private WorldFlycamInput _flycamInput;
        // Alt/Ctrl-focus on a moving object keeps it centred like the official mTrackFocusObject.
        private Guid _focusObjectId;
        private Vector3 _focusObjectLastPosition;

        /// <summary>
        /// First-person mode: pointer movement over the viewport raises <see cref="MouselookLookRequested"/>
        /// (the cursor is hidden and the pointer captured, matching the official mouselook) instead of
        /// hovering or dragging the camera.
        /// </summary>
        public bool MouselookMode
        {
            get => _mouselookMode;
            set
            {
                if (_mouselookMode == value)
                {
                    return;
                }

                _mouselookMode = value;
                _mouselookLastPoint = null;
                _mouselookCursorOrigin = null;
                _mouselookAltGrabHeld = false;
                _mouselookAltGrabSession = false;
                if (value == true)
                {
                    // First person has no object focus tracking and no hover tooltip.
                    _focusObjectId = Guid.Empty;
                    ClearHoverTarget();
                }

                UpdateLookCursor();
                if (value == false)
                {
                    _mouselookPointer?.Capture(null);
                    _mouselookPointer = null;
                }
            }
        }

        /// <summary>
        /// Diagnostics: Alt is held in mouselook, so LLToolCompGun has switched from the gun to the
        /// grab tool (the view stops turning and the pointer is free to aim the grab).
        /// </summary>
        internal bool MouselookAltGrab => _mouselookAltGrabHeld;

        /// <summary>
        /// Free-fly camera mode: pointer motion raises <see cref="FlycamLookRequested"/> and the held
        /// collision-free camera keys are aggregated by the shell; the avatar does not move.
        /// </summary>
        public bool FlycamMode
        {
            get => _flycamMode;
            set
            {
                if (_flycamMode == value)
                {
                    return;
                }

                _flycamMode = value;
                _flycamLastPoint = null;
                if (value == true)
                {
                    ClearHoverTarget();
                }

                UpdateLookCursor();
            }
        }

        private void UpdateLookCursor()
        {
            // Looking or a locked tool drag hides the cursor; otherwise restore the last hover feedback
            // kind (arrow by default).
            Cursor = _mouselookMode || _flycamMode || _dragCursorLocked
                ? new Cursor(StandardCursorType.None)
                : new Cursor(_hoverCursor);
        }

        /// <summary>True while a grab or camera drag owns the hidden, recentered cursor.</summary>
        public bool DragCursorLocked => _dragCursorLocked;

        /// <summary>
        /// Hides the cursor and recenters it for a captured drag (LLToolCamera::handleMouseDown and
        /// LLToolGrab's GRAB_ACTIVE_CENTER paths call hideCursor/moveCursorToCenter). The warp target is
        /// the viewport centre in physical screen pixels. Returns false on platforms without the
        /// cursor interop; the drag then keeps using the absolute pointer position.
        /// </summary>
        private bool TryLockDragCursor()
        {
            if (_dragCursorLocked)
            {
                return true;
            }

            if (_mouselookMode || _flycamMode)
            {
                // Already hidden and recentered by the look mode.
                return false;
            }

            if (MouselookPointer.IsSupported == false
                || TryGetMouselookWarpTarget(out var center) == false
                || MouselookPointer.Warp(center) == false)
            {
                return false;
            }

            _dragCursorLocked = true;
            _dragCursorOrigin = center;
            _lastLockedDragDeltaRecordTimestamp = 0;
            UpdateLookCursor();
            DiagnosticsHub.Record("pointer", "Drag cursor locked.", new { x = center.X, y = center.Y });
            return true;
        }

        /// <summary>Shows the cursor again when a locked drag ends and restores hover feedback.</summary>
        private void UnlockDragCursor()
        {
            if (_dragCursorLocked == false)
            {
                return;
            }

            _dragCursorLocked = false;
            DiagnosticsHub.Record("pointer", "Drag cursor released.", new
            {
                x = _dragCursorOrigin.X,
                y = _dragCursorOrigin.Y,
            });
            UpdateLookCursor();
        }

        /// <summary>
        /// Reads the raw cursor delta since the last recenter, in viewport (DIP) pixels, and recenters
        /// again. The recenter event itself reads as a zero delta because the origin is the exact screen
        /// point we warped to, so the cursor can never run into a screen edge mid-drag.
        /// </summary>
        private bool TryReadLockedDragDelta(out float deltaX, out float deltaY)
        {
            deltaX = 0f;
            deltaY = 0f;
            if (_dragCursorLocked == false
                || _syntheticPointerMove
                || MouselookPointer.TryGetCursorPosition(out var cursor) == false)
            {
                return false;
            }

            // Physical screen pixels to DIP so the drag sensitivities keep the values they had with
            // Avalonia's logical pointer positions.
            var renderScaling = global::Avalonia.Controls.TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
            if (double.IsFinite(renderScaling) == false || renderScaling <= 0)
            {
                renderScaling = 1.0;
            }

            deltaX = (float)((cursor.X - _dragCursorOrigin.X) / renderScaling);
            deltaY = (float)((cursor.Y - _dragCursorOrigin.Y) / renderScaling);
            var now = Stopwatch.GetTimestamp();
            if ((deltaX != 0f || deltaY != 0f)
                && Stopwatch.GetElapsedTime(_lastLockedDragDeltaRecordTimestamp, now).TotalMilliseconds >= 100)
            {
                // Live feedback for diagnostics: this is the raw motion a hidden drag consumed.
                _lastLockedDragDeltaRecordTimestamp = now;
                DiagnosticsHub.Record("pointer", "Locked cursor delta.", new
                {
                    dx = deltaX,
                    dy = deltaY,
                    renderScaling,
                });
            }

            if (TryGetMouselookWarpTarget(out var center) && MouselookPointer.Warp(center))
            {
                _dragCursorOrigin = center;
            }
            else
            {
                _dragCursorOrigin = cursor;
            }

            return true;
        }

        /// <summary>
        /// The viewport centre in virtual-screen pixels, the mouselook recenter target. Avalonia client
        /// coordinates are device-independent while ClientToScreen and SetCursorPos use physical pixels,
        /// so the point is scaled by the window's render scaling before the conversion.
        /// </summary>
        private bool TryGetMouselookWarpTarget(out MouselookPointer.ScreenPoint target)
        {
            target = default;
            if (global::Avalonia.Controls.TopLevel.GetTopLevel(this) is not { } top
                || top.TryGetPlatformHandle() is not { Handle: var handle }
                || handle == IntPtr.Zero
                || top.RenderScaling <= 0)
            {
                return false;
            }

            var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
            if (this.TranslatePoint(center, top) is not { } topPoint)
            {
                return false;
            }

            return MouselookPointer.TryClientToScreen(
                handle,
                (int)Math.Round(topPoint.X * top.RenderScaling),
                (int)Math.Round(topPoint.Y * top.RenderScaling),
                out target);
        }

        /// <summary>Held free-fly camera controls applied by the render loop (LLFlycam).</summary>
        public void SetFlycamInput(WorldFlycamInput input)
        {
            _flycamInput = input;
        }

        /// <summary>Relative pointer motion in free-fly mode.</summary>
        public event EventHandler<WorldMouselookLookRequest>? FlycamLookRequested;

        /// <summary>Relative pointer motion in mouselook; the shell turns it into avatar yaw and pitch.</summary>
        public sealed record WorldMouselookLookRequest(float DeltaX, float DeltaY);

        public event EventHandler<WorldMouselookLookRequest>? MouselookLookRequested;

        /// <summary>
        /// The wheel was turned in while the third-person camera was already at its minimum distance;
        /// the shell enters mouselook, as LLAgentCamera::scrollCamera does at MIN_ZOOM_FRACTION.
        /// </summary>
        public event EventHandler? MouselookZoomInRequested;

        /// <summary>
        /// Asked on every unmodified left press/release with the current camera mode: true when a script
        /// took the left mouse button for that mode (LLAgent::leftButtonGrabbed, llagent.cpp:3493-3501).
        /// The shell answers from the session's script-control counts.
        /// </summary>
        public Func<bool, bool>? ScriptLeftButtonGrabbed { get; set; }

        /// <summary>
        /// One script-grabbed left-click edge, sent as AGENT_CONTROL_ML_LBUTTON_DOWN/UP in mouselook or
        /// AGENT_CONTROL_LBUTTON_DOWN/UP otherwise, matching script_trigger_lbutton and LLToolCompGun.
        /// </summary>
        public sealed record WorldScriptMouseButtonRequest(bool Down);

        public event EventHandler<WorldScriptMouseButtonRequest>? ScriptMouseButtonRequested;

        private bool _scriptMouseButtonDown;

        public event EventHandler? FrameUpdating;

        /// <summary>
        /// Raised on right mouse down, as the official viewer spawns its object pie menu on right mouse down
        /// (LLToolPie::handleRightMouseDown in indra/newview/lltoolpie.cpp). The request reports the picked
        /// object, or an empty id for a ground/sky pick, and the shell shows the menu.
        /// </summary>
        public event EventHandler<WorldObjectContextRequest>? ObjectContextRequested;

        /// <summary>
        /// A right-click result: the picked object (empty for ground), the point to zoom toward, whether the
        /// target is an avatar or a worn attachment, the sibling prim and the touched surface for Touch.
        /// </summary>
        public sealed record WorldObjectContextRequest(
            Guid ObjectId,
            Vector3? FocusPosition,
            bool IsAvatar = false,
            bool IsAttachment = false,
            byte AttachmentPoint = 0,
            WorldObjectContextSurface? Surface = null,
            bool IsTransientSelection = true,
            Guid ParticleOwnerId = default,
            IReadOnlyList<Guid>? SelectedRootIds = null,
            // A worn attachment owned by the agent opens the attachment-self menu; ObjectId stays the
            // wearer (self) so the shared self tail works, while AttachmentObjectId drives Touch/Detach.
            Guid AttachmentObjectId = default,
            bool IsSelfAttachment = false);

        /// <summary>The face and texture coordinates carried into the context menu's Touch action.</summary>
        public readonly record struct WorldObjectContextSurface(
            int FaceIndex,
            Vector2 StCoordinate,
            Vector2 UvCoordinate);

        /// <summary>Diagnostics: what a real click at a viewport point would hit, without selecting it.</summary>
        internal readonly record struct WorldPickResult(
            bool Available,
            bool Hit,
            Guid ObjectId,
            bool IsHud,
            Vector3 Position,
            float? Distance,
            int FaceIndex,
            Vector2 StCoordinate,
            Vector2 UvCoordinate,
            WorldPickMeshHit? StaticMesh,
            WorldPickMeshHit? AvatarSurface,
            WorldPickMeshHit? AvatarHull,
            WorldPickMeshHit? RemoteAvatar,
            WorldPickMeshHit? FlexibleMesh);

        /// <summary>Diagnostics: one mesh's own nearest hit under a pick ray, before the scene merge.</summary>
        internal readonly record struct WorldPickMeshHit(Guid ObjectId, float Distance);

        /// <summary>
        /// Raised when an unmodified left click lands on a screen-space HUD prim. The official viewer sends the HUD
        /// a touch (ObjectGrab/ObjectDeGrab) carrying the picked face and texture coordinates so scripts reading
        /// llDetectedTouchFace/ST act on the click; the shell forwards this to the session. The normal left-click
        /// selection still runs. The object id is the clicked child prim, not the HUD linkset root.
        /// </summary>
        public event EventHandler<WorldObjectTouchRequest>? ObjectTouchRequested;

        /// <summary>The clicked HUD child prim, its face, the surface coordinate (ST) and texture coordinate (UV) under the pointer.</summary>
        public sealed record WorldObjectTouchRequest(Guid ObjectId, int FaceIndex, Vector2 StCoordinate, Vector2 UvCoordinate);

        /// <summary>
        /// Points the camera at a Second Life region position, used by the context menu's Zoom In action.
        /// </summary>
        public void FocusCameraAt(Vector3 position)
        {
            Camera?.FocusAt(position);
            RequestNextFrameRendering();
        }

        /// <summary>
        /// final_click_action's Zoom: frames the clicked object the way LLToolPie's CLICK_ACTION_ZOOM does
        /// (lltoolpie.cpp:364-386). The object's resolved world transform gives the bounding-box centre and
        /// its world-axis extent; the camera moves to the official framing distance along the current view
        /// direction. Falls back to pointing at the click position when the object is unknown.
        /// </summary>
        public void FrameObjectAt(Guid objectId, Vector3 fallbackFocusSl)
        {
            EnsureUiThread();
            var camera = Camera;
            if (camera is null)
            {
                return;
            }

            if (objectId == Guid.Empty
                || Scene is not { } scene
                || scene.TryGetObject(objectId, out var worldObject) == false
                || worldObject is null)
            {
                camera.FocusAt(fallbackFocusSl);
                RequestNextFrameRendering();
                return;
            }

            var snapshot = scene.Capture();
            var byLocalId = new Dictionary<uint, WorldSceneObject>();
            foreach (var candidate in snapshot.Objects)
            {
                if (candidate.LocalId != 0)
                {
                    byLocalId.TryAdd(candidate.LocalId, candidate);
                }
            }

            var transform = SecondLifeCoordinates.ResolveObjectTransform(worldObject, byLocalId);
            if (Matrix4x4.Decompose(transform, out var scale, out var rotation, out var translation) == false)
            {
                camera.FocusAt(fallbackFocusSl);
                RequestNextFrameRendering();
                return;
            }

            // The pick already resolved the part; the resolved transform gives its region-space centre.
            var extent = WorldObjectFraming.WorldAxisExtent(scale, rotation);
            var aspect = MathF.Max(0.01f, (float)Bounds.Width / MathF.Max(1f, (float)Bounds.Height));
            var fieldOfView = WorldCamera.FieldOfViewForAspect(camera.CaptureFieldOfView(), aspect);
            var distance = WorldObjectFraming.Distance(extent, aspect, fieldOfView);
            camera.FrameAt(translation, distance);
            RequestNextFrameRendering();
        }

        /// <summary>
        /// menu_viewer.xml's Focus (H): points the camera at the current world selection's pivot.
        /// Returns false when nothing is selected so the key can fall through.
        /// </summary>
        public bool FocusSelection()
        {
            EnsureUiThread();
            if (Camera is not { } camera || _selectionRoots.Count == 0 || Scene is not { } scene)
            {
                return false;
            }

            var pivots = new List<(Vector3 Position, Vector3 Scale)>(_selectionRoots.Count);
            foreach (var root in _selectionRoots.Values)
            {
                var position = root.Position;
                var scale = root.Scale;
                if (scene.TryGetObject(root.Id, out var live) && live is not null)
                {
                    position = live.Position;
                    scale = live.Scale;
                }

                // Render axes are (SL X, SL Z, SL Y); scale magnitudes follow the same permutation.
                pivots.Add((
                    SecondLifeCoordinates.ToRenderPosition(position),
                    new Vector3(scale.X, scale.Z, scale.Y)));
            }

            var pivot = WorldManipulatorMath.SelectionPivot(pivots);
            camera.FocusAt(SecondLifeCoordinates.ToSecondLifePosition(pivot));
            RequestNextFrameRendering();
            return true;
        }

        /// <summary>
        /// menu_viewer.xml's Zoom to selection (Shift+H): frames the focused selected object at the
        /// official click-action zoom distance. Returns false when there is no selection.
        /// </summary>
        public bool FrameSelection()
        {
            EnsureUiThread();
            if (_selectedObjectId == Guid.Empty || _selectionRoots.Count == 0)
            {
                return false;
            }

            var fallback = _selectionRoots.TryGetValue(_selectedObjectId, out var selected)
                ? selected.Position
                : _selectionRoots.Values.First().Position;
            FrameObjectAt(_selectedObjectId, fallback);
            return true;
        }

        /// <summary>
        /// Diagnostics: places the camera eye and focus at region-space positions, bypassing the avatar
        /// follow and orbit smoothing. Use it for repeatable captures from viewpoints the UI cannot reach,
        /// for example looking sideways at a crowd or at an object from above.
        /// </summary>
        public void SetCameraPose(Vector3 eye, Vector3 focus)
        {
            Camera?.SetPose(eye, focus);
            RequestNextFrameRendering();
        }

        /// <summary>The main camera's requested vertical field of view, in degrees.</summary>
        public float FieldOfViewDegrees => (Camera?.FieldOfView ?? WorldCamera.DefaultFieldOfView) * (180f / MathF.PI);

        /// <summary>
        /// The vertical field of view the last main pass actually used, in degrees, after the
        /// aspect-ratio clamp. It is the value every overlay and post pass shares.
        /// </summary>
        public float EffectiveFieldOfViewDegrees => _currentFieldOfView * (180f / MathF.PI);

        /// <summary>
        /// View.ZoomIn/View.ZoomOut: scales the main camera's field of view and redraws the viewport.
        /// The effective angle can additionally be clamped by the viewport's aspect ratio.
        /// </summary>
        public void ZoomFieldOfView(float multiplier)
        {
            Camera?.ZoomFieldOfView(multiplier);
            RequestNextFrameRendering();
        }

        /// <summary>View.ZoomDefault: restores the main camera's 60 degree field of view.</summary>
        public void ResetFieldOfView()
        {
            Camera?.ResetFieldOfView();
            RequestNextFrameRendering();
        }

        /// <summary>Diagnostics: sets the main camera's field of view explicitly, in degrees.</summary>
        public void SetFieldOfViewDegrees(float degrees)
        {
            if (Camera is { } camera)
            {
                camera.FieldOfView = degrees * (MathF.PI / 180f);
                RequestNextFrameRendering();
            }
        }

        /// <summary>Diagnostics: sets the free-fly camera's field of view explicitly, in degrees.</summary>
        public void SetFlycamFieldOfViewDegrees(float degrees)
        {
            if (Camera is { } camera)
            {
                camera.FlycamFieldOfView = degrees * (MathF.PI / 180f);
                RequestNextFrameRendering();
            }
        }

        /// <summary>The flycam's requested vertical field of view, in degrees.</summary>
        public float FlycamFieldOfViewDegrees => (Camera?.FlycamFieldOfView ?? WorldCamera.DefaultFieldOfView) * (180f / MathF.PI);

        /// <summary>
        /// Diagnostics only: forces the next frame to rebuild both avatar overlays, bypassing the remote
        /// overlay's paced cadence. Debug filters change what the overlay builder emits but not any
        /// avatar's own revision, so without this an A/B capture could wait for unrelated motion.
        /// </summary>
        public void RequestImmediateAvatarOverlayRebuild()
        {
            _preparedAvatarGeometryVersion = -1;
            _preparedRemoteAvatarGeometryVersion = -1;
            _preparedRemoteIncludedRevisions = null;
            _preparedRemoteAvatarCount = -1;
            _lastRemoteAvatarBuildCompletedTimestamp = 0;
            RequestNextFrameRendering();
        }

        public int QualityLevel
        {
            get => GetValue(QualityLevelProperty);
            set => SetValue(QualityLevelProperty, value);
        }

        public bool ShowPerformanceDetails
        {
            get => GetValue(ShowPerformanceDetailsProperty);
            set => SetValue(ShowPerformanceDetailsProperty, value);
        }

        public bool AutoQuality
        {
            get => GetValue(AutoQualityProperty);
            set => SetValue(AutoQualityProperty, value);
        }

        public bool AvatarImpostors
        {
            get => GetValue(AvatarImpostorsProperty);
            set => SetValue(AvatarImpostorsProperty, value);
        }

        public bool Tonemap
        {
            get => GetValue(TonemapProperty);
            set => SetValue(TonemapProperty, value);
        }

        public int AntiAliasingMode
        {
            get => GetValue(AntiAliasingModeProperty);
            set => SetValue(AntiAliasingModeProperty, Math.Clamp(value, 0, 2));
        }

        public bool DepthOfField
        {
            get => GetValue(DepthOfFieldProperty);
            set => SetValue(DepthOfFieldProperty, value);
        }

        public double CasSharpness
        {
            get => GetValue(CasSharpnessProperty);
            set => SetValue(CasSharpnessProperty, Math.Clamp(value, 0.0, 1.0));
        }

        public IReadOnlyDictionary<Guid, Vector4>? JellyAvatars
        {
            get => GetValue(JellyAvatarsProperty);
            set => SetValue(JellyAvatarsProperty, value);
        }

        public IReadOnlySet<Guid>? HiddenAvatars
        {
            get => GetValue(HiddenAvatarsProperty);
            set => SetValue(HiddenAvatarsProperty, value);
        }

        public IReadOnlySet<Guid>? HiddenObjects
        {
            get => GetValue(HiddenObjectsProperty);
            set => SetValue(HiddenObjectsProperty, value);
        }

        public double VolumeLodFactor
        {
            get => GetValue(VolumeLodFactorProperty);
            set => SetValue(VolumeLodFactorProperty, value);
        }

        /// <summary>
        /// Diagnostics switch: when true, a 16 ms dispatcher timer invalidates the viewport at display
        /// rate instead of letting the animation-frame callback alone re-arm rendering. Avalonia's
        /// animation timer runs at 16 ms while a 60 Hz vsync is 16.67 ms, so the loop can beat against
        /// the display and lock at 30 FPS for stretches; a steady invalidation gives the compositor a
        /// dirty control every tick. Exposed as the <c>renderPump</c> input action for pacing A/B runs.
        /// </summary>
        public bool RenderPumpEnabled
        {
            get => _renderPumpEnabled;
            private set
            {
                if (_renderPumpEnabled == value)
                {
                    return;
                }

                _renderPumpEnabled = value;
                if (value)
                {
                    _renderPumpTimer.Start();
                }
                else
                {
                    _renderPumpTimer.Stop();
                }

                RequestNextFrameRendering();
            }
        }

        /// <summary>
        /// Manual control for the diagnostics <c>renderPump</c> action. The pump is a diagnostic A/B probe,
        /// not an automatic recovery path: a live test showed it can break a 30 Hz compositor cadence lock,
        /// but automatic engage/release oscillated as the compositor relocked within a few hundred
        /// milliseconds, so pacing decisions stay manual. <paramref name="milliseconds"/> sets the
        /// invalidation interval (1–33 ms; 16 ms by default), so an agent can test whether an interval
        /// below Avalonia's 16 ms animation timer catches the 16.67 ms display frame more reliably.
        /// </summary>
        public void SetRenderPump(bool enabled, int milliseconds = 16)
        {
            _renderPumpTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(milliseconds, 1, 33));
            RenderPumpEnabled = enabled;
        }

        private string _rendererName = string.Empty;
        private GraphicsMemoryInfo? _graphicsMemory;
        private bool _anisotropicFilteringSupported;

        /// <summary>The GL_RENDERER string reported by the context, used by the automatic quality preset.</summary>
        public string RendererName => _rendererName;

        /// <summary>
        /// Adapter memory reported by DXGI (Windows) for the renderer's adapter, or null when the
        /// host exposes no total. The automatic preset uses it to demote sub-2 GB discrete parts.
        /// </summary>
        public GraphicsMemoryInfo? GraphicsMemory => _graphicsMemory;

        /// <summary>
        /// Debug: replace every base-material texture with a UV checkerboard (red U axis, green V axis,
        /// nearest-filtered, repeating). The material's texture-entry transform still applies, so the
        /// image shows exactly which texture-space region each surface samples — the fastest way to
        /// spot a transposed/mis-scaled sculpt or prim UV mapping. Toggled by the diagnostics
        /// <c>avatarDebug</c> action's <c>uvChecker</c> flag.
        /// </summary>
        public bool DebugUvChecker { get; set; }

        /// <summary>
        /// Diagnostics render override for the main scene shader: 0 = normal shading, 1 = world-space
        /// vertex normals as RGB, 2 = unlit base texture colour. Set by the <c>debugView</c> diagnostics
        /// action; world/sky/water passes all use the same program, so the override applies to the whole
        /// main view and is not stateful per material.
        /// </summary>
        public int DebugView
        {
            get => _debugView;
            set
            {
                var clamped = Math.Clamp(value, 0, 2);
                if (_debugView == clamped)
                {
                    return;
                }

                _debugView = clamped;
                RequestNextFrameRendering();
            }
        }

        /// <summary>
        /// Picks a quality tier from GL_RENDERER. Software/WARP renderers and Intel HD/UHD parts get Low,
        /// other integrated GPUs get Balanced, and discrete NVIDIA/AMD parts get High. A discrete part
        /// whose VRAM budget is below 2 GB drops to Balanced, mirroring the official VRAMLT2GB feature
        /// mask (llfeaturemanager.cpp:865-868); unknown memory keeps the name-based tier. Unknown names
        /// keep the Balanced default.
        /// </summary>
        public static int SelectAutoQuality(string? rendererName, long? vramBudgetBytes = null)
        {
            if (string.IsNullOrWhiteSpace(rendererName) == true)
            {
                return 1;
            }

            var name = rendererName.ToUpperInvariant();
            if (name.Contains("LLVMPIPE", StringComparison.Ordinal)
                || name.Contains("SOFTWARE", StringComparison.Ordinal)
                || name.Contains("SWIFTSHADER", StringComparison.Ordinal)
                || name.Contains("BASIC RENDER", StringComparison.Ordinal)
                || name.Contains("WARP", StringComparison.Ordinal))
            {
                return 0;
            }

            if (name.Contains("INTEL", StringComparison.Ordinal))
            {
                return name.Contains("HD GRAPHICS", StringComparison.Ordinal)
                    || name.Contains("UHD GRAPHICS", StringComparison.Ordinal)
                    ? 0
                    : 1;
            }

            if (name.Contains("NVIDIA", StringComparison.Ordinal)
                || name.Contains("GEFORCE", StringComparison.Ordinal)
                || name.Contains("RTX", StringComparison.Ordinal)
                || name.Contains("RADEON", StringComparison.Ordinal)
                || name.Contains("AMD", StringComparison.Ordinal))
            {
                return vramBudgetBytes is { } budget && budget < 2L * 1024 * 1024 * 1024 ? 1 : 2;
            }

            return 1;
        }

        private string _performanceText = string.Empty;

        public string PerformanceText
        {
            get => _performanceText;
            private set => SetAndRaise(PerformanceTextProperty, ref _performanceText, value);
        }

        public int DrawDistance
        {
            get => GetValue(DrawDistanceProperty);
            set => SetValue(DrawDistanceProperty, value);
        }

        public int MaximumFrameRate
        {
            get => GetValue(MaximumFrameRateProperty);
            set => SetValue(MaximumFrameRateProperty, value);
        }

        public double RenderResolutionScale
        {
            get => GetValue(RenderResolutionScaleProperty);
            set => SetValue(RenderResolutionScaleProperty, value);
        }

        public bool DynamicRenderResolution
        {
            get => GetValue(DynamicRenderResolutionProperty);
            set => SetValue(DynamicRenderResolutionProperty, value);
        }

        public bool IsSettling
        {
            get => GetValue(IsSettlingProperty);
            set => SetValue(IsSettlingProperty, value);
        }

        public string? InitializationError
        {
            get => _initializationError;
            private set
            {
                if (SetAndRaise(InitializationErrorProperty, ref _initializationError, value) == true)
                {
                    RaisePropertyChanged(HasInitializationErrorProperty, value is null, value is not null);
                }
            }
        }

        public bool HasInitializationError => InitializationError is not null;

        public string StatusText
        {
            get => _statusText;
            private set => SetAndRaise(StatusTextProperty, ref _statusText, value);
        }

        public string? FailureDetail
        {
            get => _failureDetail;
            private set => SetAndRaise(FailureDetailProperty, ref _failureDetail, value);
        }

        public string SelectedObjectText
        {
            get => _selectedObjectText;
            private set => SetAndRaise(SelectedObjectTextProperty, ref _selectedObjectText, value);
        }

        public bool HasSelectedObject => _selectedObjectId != Guid.Empty;

        public Guid? SelectedObjectId => _selectedObjectId == Guid.Empty ? null : _selectedObjectId;

        internal long RenderedFrameCount => Interlocked.Read(ref _renderedFrames);

        internal long MeshUploadCount => Interlocked.Read(ref _meshUploads);

        internal long StaticMeshBuildCount => Interlocked.Read(ref _staticMeshBuilds);

        internal bool OfficialCloudModelEnabled => _cloudModelMode != 0;

        internal int CloudModelMode => _cloudModelMode;

        internal long AvatarMeshBuildCount => Interlocked.Read(ref _avatarMeshBuilds);

        internal object MeshBuildDiagnostics => new
        {
            staticBuilds = Interlocked.Read(ref _staticMeshBuilds),
            avatarBuilds = Interlocked.Read(ref _avatarMeshBuilds),
            lastStaticMs = Interlocked.Read(ref _lastMeshBuildMilliseconds),
            lastStaticAllocBytes = Interlocked.Read(ref _lastMeshBuildAllocationBytes),
            staticBuildAllocatedBytes = Interlocked.Read(ref _staticMeshBuildAllocatedBytes),
            lastAvatarMs = Interlocked.Read(ref _lastAvatarBuildMilliseconds),
            lastAvatarAllocBytes = Interlocked.Read(ref _lastAvatarBuildAllocationBytes),
            avatarBuildAllocatedBytes = Interlocked.Read(ref _avatarMeshBuildAllocatedBytes),
            lastVertices = Interlocked.Read(ref _lastMeshVertexCount),
            lastTriangles = Interlocked.Read(ref _lastMeshTriangleCount),
            lastStaticTerrainMs = WorldMeshBuilder.LastTerrainPhaseMilliseconds,
            lastStaticObjectMs = WorldMeshBuilder.LastObjectPhaseMilliseconds,
            lastStaticBatchMs = WorldMeshBuilder.LastBatchPhaseMilliseconds,
            lastCellPartitionAllocBytes = WorldMeshBuilder.LastCellPartitionAllocBytes,
            lastCellTessellationAllocBytes = WorldMeshBuilder.LastCellTessellationAllocBytes,
            lastCellBatchAllocBytes = WorldMeshBuilder.LastCellBatchAllocBytes,
            lastStaticPartitionMs = WorldMeshBuilder.LastCellPartitionMilliseconds,
            lastStaticCellLoopMs = WorldMeshBuilder.LastCellLoopMilliseconds,
            staticCellsReusedLastBuild = WorldMeshBuilder.LastCellsReused,
            staticCellsRebuiltLastBuild = WorldMeshBuilder.LastCellsRebuilt,
            staticCellsContentReusedLastBuild = WorldMeshBuilder.LastCellsContentReused,
            contentReuseNoPrevious = WorldMeshBuilder.LastContentReuseNoPrevious,
            contentReuseAlphaMismatch = WorldMeshBuilder.LastContentReuseAlphaMismatch,
            contentReuseCameraMismatch = WorldMeshBuilder.LastContentReuseCameraMismatch,
            contentReuseFragmentMismatch = WorldMeshBuilder.LastContentReuseFragmentMismatch,
            objectsReusedLastBuild = WorldMeshBuilder.LastObjectsReused,
            objectsTessellatedLastBuild = WorldMeshBuilder.LastObjectsTessellated,
            lastStaticObjectLoopMs = WorldMeshBuilder.LastCellObjectLoopMilliseconds,
            lastStaticBatchBuildMs = WorldMeshBuilder.LastCellBatchMilliseconds,
            lastStaticPackMs = WorldMeshBuilder.LastCellPackMilliseconds,
            lastStaticAssembleCopyMs = WorldMeshBuilder.LastAssembleCopyMilliseconds,
            lastStaticAssembleMaterialMs = WorldMeshBuilder.LastAssembleMaterialMilliseconds,
            lastStaticAssembleGroupMs = WorldMeshBuilder.LastAssembleGroupMilliseconds,
            lastStaticAssembleSortMs = WorldMeshBuilder.LastAssembleSortMilliseconds,
            lastStaticAssemblePickMs = WorldMeshBuilder.LastAssemblePickMilliseconds,
            lastStaticAssembleMaterialAllocBytes = WorldMeshBuilder.LastAssembleMaterialAllocBytes,
            lastStaticAssembleMaterialGcPauseMs = WorldMeshBuilder.LastAssembleMaterialGcPauseMilliseconds,
            lastStaticAssembleMaterialCount = WorldMeshBuilder.LastAssembleMaterialCount,
            // Trees tessellated per LOD in the last static build; LOD 0 is the 10-slice cylinder and
            // LOD 3 the 3-slice one (LLVOTree::idleUpdate). Reused cells are not tessellated again.
            treeLods = new[]
            {
                WorldMeshBuilder.GetLastTreeLodCount(0),
                WorldMeshBuilder.GetLastTreeLodCount(1),
                WorldMeshBuilder.GetLastTreeLodCount(2),
                WorldMeshBuilder.GetLastTreeLodCount(3),
            },
            // Grass objects and blades tessellated in the last static build; LLVOGrass::updateLOD
            // reduces the blade count from 32 to as low as 1 with projected size.
            grassObjects = WorldMeshBuilder.LastGrassObjectCount,
            grassBlades = WorldMeshBuilder.LastGrassBladeCount,
            lastStaticReason = _lastMeshBuildReason,
            staticRevision = Scene?.StaticRevision ?? -1,
            preparedStaticRevision = _preparedStaticRevision,
            lastAvatarReason = _lastAvatarBuildReason,
            terrainCacheHits = _terrainCache.Hits,
            terrainCacheMisses = _terrainCache.Misses,
            terrainCachePatches = _terrainCache.PatchCount,
            staticCellCacheHits = _staticCellCache.Hits,
            staticCellCacheMisses = _staticCellCache.Misses,
            staticCellCacheCells = _staticCellCache.CachedCells,
            primitiveTemplates = WorldVolumeMeshBuilder.PrimitiveTemplateCount,
            primitiveTemplateHits = WorldVolumeMeshBuilder.PrimitiveTemplateHits,
            primitiveTemplateMisses = WorldVolumeMeshBuilder.PrimitiveTemplateMisses,
            activeVertices = _activeMesh?.EffectiveVertexCount ?? 0,
            activeTriangles = _triangleCount,
            activeAvatarVertices = _activeAvatarMesh?.Vertices.Length ?? 0,
            activeAvatarTriangles = _avatarTriangleCount,
            activeRemoteAvatarVertices = _activeRemoteAvatarMesh?.Vertices.Length ?? 0,
            activeRemoteAvatarTriangles = _remoteAvatarTriangleCount,
            remoteAvatarBuilds = Interlocked.Read(ref _remoteAvatarMeshBuilds),
            flexibleBuilds = Interlocked.Read(ref _flexibleMeshBuilds),
            lastFlexibleMs = Interlocked.Read(ref _lastFlexibleMeshBuildMilliseconds),
            lastFlexibleAllocBytes = Interlocked.Read(ref _lastFlexibleMeshBuildAllocationBytes),
            flexibleBuildAllocatedBytes = Interlocked.Read(ref _flexibleMeshBuildAllocatedBytes),
            activeFlexibleVertices = _activeFlexibleMesh?.Vertices.Length ?? 0,
            activeFlexibleTriangles = _flexibleTriangleCount,
            flexibleBatches = _activeFlexibleMesh?.Batches.Count ?? 0,
            modelBatches = CountModelBatches(_activeMesh) + CountModelBatches(_activeFlexibleMesh),
            movingPrims = WorldMeshBuilder.LastMovingPrimCount,
            dormantMovingPrims = WorldMeshBuilder.LastDormantMovingPrimCount,
            lastRemoteAvatarMs = Interlocked.Read(ref _lastRemoteAvatarBuildMilliseconds),
            lastRemoteAvatarAllocBytes = Interlocked.Read(ref _lastRemoteAvatarBuildAllocationBytes),
            remoteAvatarBuildAllocatedBytes = Interlocked.Read(ref _remoteAvatarMeshBuildAllocatedBytes),
            remoteAvatarFragmentsBuilt = _remoteAvatarFragments.FragmentsBuilt,
            remoteAvatarFragmentsReused = _remoteAvatarFragments.FragmentsReused,
            remoteAvatarFragmentsCached = _remoteAvatarFragments.CachedFragments,
            animatedObjects = _activeMesh?.HasAnimatedObjects ?? false,
            staticBatches = _activeMesh?.Batches.Count ?? 0,
            activeStaticCells = _gpuStaticCells.Count,
            pendingStaticCellUploads = _pendingStaticCellParts.Count,
            staticCellsReused = _activeMesh?.StaticCells.Count(layout => layout.Reused) ?? 0,
            avatarBatches = _activeAvatarMesh?.Batches.Count ?? 0,
            remoteAvatarBatches = _activeRemoteAvatarMesh?.Batches.Count ?? 0,
            hudBatches = _activeHudMesh?.Batches.Count ?? 0,
            hudVertices = _activeHudMesh?.Vertices.Length ?? 0,
            hudVisible = HudVisible,
            debugView = DebugView,
            visibleBatches = _visibleBatchCount,
            drawStats = new
            {
                staticBatches = _drawKindBatches[0],
                staticTriangles = _drawKindTriangles[0],
                avatarBatches = _drawKindBatches[1],
                avatarTriangles = _drawKindTriangles[1],
                remoteAvatarBatches = _drawKindBatches[2],
                remoteAvatarTriangles = _drawKindTriangles[2],
                flexibleBatches = _drawKindBatches[3],
                flexibleTriangles = _drawKindTriangles[3],
                opaqueBatches = _drawOpaqueBatches,
                opaqueTriangles = _drawOpaqueTriangles,
                transparentBatches = _drawTransparentBatches,
                transparentTriangles = _drawTransparentTriangles,
                // LLDrawPoolAlpha pre/post-water split: pre entries were submitted before the
                // refraction copy, post entries (including the water surface) after it.
                transparentPreWaterBatches = _drawTransparentPreWaterBatches,
                transparentPostWaterBatches = _drawTransparentPostWaterBatches,
                transparentStaticBatches = _drawKindTransparentBatches[0],
                transparentStaticTriangles = _drawKindTransparentTriangles[0],
                transparentAvatarBatches = _drawKindTransparentBatches[1],
                transparentAvatarTriangles = _drawKindTransparentTriangles[1],
                transparentRemoteAvatarBatches = _drawKindTransparentBatches[2],
                transparentRemoteAvatarTriangles = _drawKindTransparentTriangles[2],
                transparentFlexibleBatches = _drawKindTransparentBatches[3],
                transparentFlexibleTriangles = _drawKindTransparentTriangles[3],
                normalMappedBatches = _drawBatchesNormalMapped,
                // Classic hair/skirt use LLViewerJoint's transparent sequence; these count batches
                // drawn through the three-pass and inside/outside paths in the last main pass.
                avatarTransparentThreePassBatches = _avatarTransparentThreePassBatches,
                avatarTransparentTwoPassBatches = _avatarTransparentTwoPassBatches,
                legacyBumpOverride = _debugForceLegacyBump,
                pbrBatches = _drawBatchesPbr,
                emissiveBatches = _drawBatchesEmissive,
                glowBatches = _drawBatchesGlow,
                bumpBatches = _drawBatchesBump,
                fullbrightBatches = _drawBatchesFullbright,
                terrainBatches = _drawBatchesTerrain,
                // Submission accounting for the last main pass. High skip counts mean the existing
                // per-slot uniform and per-unit bind caches already collapse most of the batch cost,
                // so a material UBO or further batching would remove little GL work.
                materialUniformCalls = _drawMaterialUniformCalls,
                materialUniformSkips = _drawMaterialUniformSkips,
                textureBindCalls = _drawTextureBindCalls,
                textureBindSkips = _drawTextureBindSkips,
                modelUniformCalls = _drawModelUniformCalls,
                modelUniformSkips = _drawModelUniformSkips,
                exclusionMaskUniformCalls = _drawExclusionMaskUniformCalls,
                exclusionMaskUniformSkips = _drawExclusionMaskUniformSkips,
                cullFaceCalls = _drawCullFaceCalls,
                cullFaceSkips = _drawCullFaceSkips,
            },
            // Shadow caster submissions for this frame, across cascades and the spot/point captures.
            // The skipped counters explain why casters were dropped; use them when evaluating coarser
            // shadow LOD or additional caster culling.
            shadowDrawStats = new
            {
                pass = _shadowStatsPass,
                // World-shader PCF samples per shadow lookup: quality tier default is 9 taps on
                // High/Ultra and 5 on Balanced/Low; tapOverride > 0 forces 1/2/3 for an A/B.
                tapCount = _shadowTapCountOverride > 0 ? _shadowTapCountOverride : QualityLevel >= 2 ? 3 : 2,
                tapOverride = _shadowTapCountOverride,
                batches = _shadowDrawBatches,
                triangles = _shadowDrawTriangles,
                skippedBlend = _shadowSkippedBlend,
                blendCasters = _shadowBlendCasterBatches,
                mergedOpaqueRuns = _shadowMergedOpaqueRuns,
                skippedSmall = _shadowSkippedSmall,
                skippedCulled = _shadowSkippedCulled,
                skippedImpostor = _shadowSkippedImpostor,
                skippedJelly = _shadowSkippedJelly,
                skippedInvisible = _shadowSkippedInvisible,
                modelUniformCalls = _shadowModelUniformCalls,
                modelUniformSkips = _shadowModelUniformSkips,
                uniformCalls = _shadowUniformCalls,
                uniformSkips = _shadowUniformSkips,
            },
            materialChannels = new
            {
                normalDisabled = _debugDisableNormalMaps,
                specularDisabled = _debugDisableSpecularMaps,
                emissiveDisabled = _debugDisableEmissiveMaps,
                occlusionDisabled = _debugDisableOcclusionMaps,
                pbrTinted = _debugTintPbr,
            },
            impostors = new
            {
                enabled = _impostorsEnabled,
                cards = _impostorCards.Count,
                active = _impostorActive.Count,
                limit = _impostorLimit,
                minimumDistance = _impostorMinimumDistance,
                bakes = Interlocked.Read(ref _impostorBakesCompleted),
                lastBakeMs = _lastImpostorBakeMilliseconds,
                skippedBatches = _impostorBatchesSkipped,
                drawnCards = _impostorCardsDrawn,
            },
            waterRefraction = new
            {
                enabled = _waterRefractionEnabled,
                supported = _waterRefractionSupported,
                active = _waterRefractionActive,
                copies = Interlocked.Read(ref _waterRefractionCopies),
                lastCopyMs = _lastWaterRefractionMilliseconds,
                width = _waterRefractionWidth,
                height = _waterRefractionHeight,
                depthSupported = _waterDepthSupported,
                depthEnabled = _waterShorelineEnabled,
                depthActive = _waterDepthActive,
                depthCopies = Interlocked.Read(ref _waterDepthCopies),
                lastDepthCopyMs = _lastWaterDepthCopyMilliseconds,
                refractionBlur = _waterRefractionBlurEnabled,
                fogEnabled = _waterFogEnabled,
                fresnelOfficial = _waterFresnelOfficial,
                exclusionEnabled = _waterExclusionEnabled,
                exclusionDebug = _waterExclusionDebugEnabled,
                exclusionBatchesSeen = _waterExclusionBatchesSeen,
                exclusionBatchesVisible = _waterExclusionBatchesVisible,
                exclusionMaskValid = _waterExclusionMaskValid,
                exclusionMaskDraws = _waterExclusionMaskDraws,
                exclusionMaskTriangles = _waterExclusionMaskTriangles,
                exclusionMaskPasses = Interlocked.Read(ref _waterExclusionMaskPasses),
                reflectionEnabled = _waterReflectionEnabled,
                reflectionDebug = _waterReflectionDebugEnabled,
                reflectionSupported = _waterReflectionReady,
                reflectionCaptured = _waterReflectionCaptured,
                reflectionCaptures = Interlocked.Read(ref _waterReflectionCaptures),
                reflectionBatches = _waterReflectionBatches,
                lastReflectionMs = _lastWaterReflectionMilliseconds,
                reflectionSize = WaterReflectionMapSize,
                // Gate inputs for the reflection pass: it only runs while water was visible last
                // frame, a water height is known and the camera is above it.
                waterVisibleLastFrame = _waterVisibleLastFrame,
                waterHeight = WaterHeight,
                qualityLevel = QualityLevel,
            },
            occlusionCulling = _occlusionCullingSupported,
            ssao = new
            {
                enabled = _ssaoEnabled,
                debug = _ssaoDebugEnabled,
                active = _ssaoActive,
                width = _ssaoWidth,
                height = _ssaoHeight,
                lastMs = _lastSsaoMilliseconds,
            },
            antiAliasing = new
            {
                mode = ((WorldAntiAliasing)_antiAliasingMode).ToString(),
                value = _antiAliasingMode,
                smaaAvailable = _smaaUnavailable == false,
                smaaProgramsCompiled = _smaaEdgeProgram != 0,
                debugMode = _smaaDebugMode switch { 1 => "edges", 2 => "blend", _ => "off" },
            },
            shadowsEnabled = new
            {
                directional = _directionalShadowsEnabled,
                spot = _spotShadowsEnabled,
                point = _pointShadowsEnabled,
            },
            occludedStaticCells = _frameOccludedStaticCells,
            occludedStaticCellsTotal = Interlocked.Read(ref _occludedStaticCells),
        };

        private static int CountModelBatches(WorldMesh? mesh)
        {
            if (mesh is null)
            {
                return 0;
            }

            var count = 0;
            foreach (var batch in mesh.Batches)
            {
                if (batch.ModelObjectId != Guid.Empty)
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// Diagnostics: the uploaded GPU resource for a texture, or null when it is not resident. Must be
        /// called on the UI thread; the GPU cache is created and evicted there.
        /// </summary>
        internal WorldGpuTexture? GetResidentTexture(Guid textureId)
        {
            return _gpuTextures.TryGetValue(textureId, out var texture) ? texture : null;
        }

        internal object TextureCacheDiagnostics => new
        {
            gpuTextures = _gpuTextures.Count,
            gpuTextureBytes = _gpuTextureBytes,
            gpuTextureByteLimit = _gpuTextureByteLimit,
            gpuTextureEvictions = _gpuTextureEvictions,
            gpuTextureResolutionReductions = _gpuTextureResolutionReductions,
            gpuTextureUploadFailures = _gpuTextureUploadFailures,
            lastGpuTextureUploadError = _lastGpuTextureUploadError,
            deferredUploads = _textureUploadRetryAfter.Keys.Count(ActiveTextureIds().Contains),
            activeTextures = ActiveTextureIds().Count,
            activeTexturesResident = ActiveTextureIds().Count(_gpuTextures.ContainsKey),
            compressedTextures = _gpuTextures.Values.Count(texture => texture.Compressed),
            compressedTextureBytes = _gpuTextures.Values.Where(texture => texture.Compressed).Sum(texture => texture.ByteCount),
            compressedTexturesSupported = WorldTextureCompressionSupport.BcAvailable,
            anisotropicFiltering = _anisotropicFilteringSupported,
            anisotropyLevel = _anisotropicFilteringSupported ? AnisotropyLevel : 0,
            discardDivisor = _maximumGpuTextureDimension / _gpuTextureDimensionLimit,
            queuedUploads = _textureUploads.Count,
            sceneTextures = _activeMesh?.Textures.Count ?? 0,
            hudTextures = _activeHudTextureIds.Count,
            hudTexturesResident = _activeHudTextureIds.Count(id => _gpuTextures.ContainsKey(id)),
            particles = _particles.ParticleCount,
            particleEmitters = _particles.EmitterCount,
        };

        internal WorldFrameTiming FrameTiming => _frameTimer.Capture();

        /// <summary>
        /// Shadow/spot/probe render-target sizes for the active quality tier, with readiness flags so a
        /// tier switch can be verified from /status without watching the scene.
        /// </summary>
        internal object QualityResourceDiagnostics => new
        {
            qualityLevel = QualityLevel,
            shadowMapSize = _shadowMapSize,
            shadowAtlasWidth = _shadowMapSize * 2,
            spotShadowSize = _spotShadowMapSize,
            pointShadowFaceSize = _pointShadowFaceSize,
            probeCaptureSize = _probeCaptureSize,
            shadowsReady = _shadowReady,
            spotShadowsReady = _spotShadowFramebuffer != 0,
            probesReady = _probeFramebuffer != 0,
            recreationPending = _qualityTargetsPending,
            // VRAM detection: GLES has no portable total, so this is the DXGI adapter the automatic
            // preset used (see GraphicsMemoryQuery). Nulls mean the host exposed no memory information
            // and the preset stayed on its name-based tier.
            gpuAdapter = _graphicsMemory?.AdapterName,
            gpuVendorId = _graphicsMemory?.VendorId,
            vramDedicatedMb = _graphicsMemory?.DedicatedMegabytes,
            vramSharedMb = _graphicsMemory?.SharedMegabytes,
            vramBudgetMb = _graphicsMemory?.BudgetMegabytes,
            physicalMemoryMb = _graphicsMemory?.PhysicalMegabytes,
            vramQuery = GraphicsMemoryQuery.LastResult,
        };

        /// <summary>
        /// Managed memory retained by the renderer's mesh and cache structures. The scene texture
        /// cache and the decoded-asset service are reported separately by /memory; this block covers
        /// the mesh side. Call on the UI thread.
        /// </summary>
        internal object CaptureRenderMemoryDiagnostics()
        {
            return new
            {
                activeStaticMeshBytes = MeshBytes(_activeMesh),
                pendingStaticBuildBytes = _pendingStaticBuild is { } pending ? MeshBytes(pending.Mesh) : 0,
                activeSelfAvatarBytes = MeshBytes(_activeAvatarMesh),
                activeRemoteAvatarBytes = MeshBytes(_activeRemoteAvatarMesh),
                activeFlexibleBytes = MeshBytes(_activeFlexibleMesh),
                staticCellCacheBytes = _staticCellCache.CachedBytes,
                staticObjectCacheBytes = _staticCellCache.ObjectCacheBytes,
                terrainCachePatches = _terrainCache.PatchCount,
                terrainCacheBytes = _terrainCache.CachedBytes,
                avatarFragments = _remoteAvatarFragments.CachedFragments,
                avatarFragmentBytes = _remoteAvatarFragments.CachedBytes,
                gpuTextures = _gpuTextures.Count,
                gpuTextureBytes = _gpuTextureBytes,
            };

            static long MeshBytes(WorldMesh? mesh)
            {
                if (mesh is null)
                {
                    return 0;
                }

                long bytes = (mesh.Vertices.LongLength * Unsafe.SizeOf<WorldVertex>())
                    + (mesh.Indices.LongLength * sizeof(uint));
                foreach (var cell in mesh.StaticCells)
                {
                    bytes += cell.PackedVertices?.LongLength ?? 0;
                    bytes += cell.Vertices.LongLength * Unsafe.SizeOf<WorldVertex>();
                    bytes += cell.LocalIndices.LongLength * sizeof(uint);
                    bytes += (cell.PickTable?.Indices.LongLength ?? 0) * sizeof(uint);
                    bytes += (cell.PickTags?.LongLength ?? 0) * sizeof(uint);
                }

                return bytes;
            }
        }

        /// <summary>
        /// Static-cell storage inspector for /cells: per-cell packed vertex bytes, pick tags, index and
        /// batch counts, cache-reuse state and material/pick-object counts, plus totals. Static-builder
        /// cells keep GPU-packed vertices (WorldVertexPacker.Stride) instead of WorldVertex arrays, so
        /// this is the quickest way to audit the retained memory and the camera-tolerance reuse.
        /// </summary>
        internal object StaticCellDiagnostics
        {
            get
            {
                var mesh = _activeMesh;
                var cells = mesh?.StaticCells ?? (IReadOnlyList<WorldStaticCellLayout>)Array.Empty<WorldStaticCellLayout>();
                long vertices = 0;
                long indices = 0;
                long batchCount = 0;
                long packedBytes = 0;
                long pickTags = 0;
                long legacyVertices = 0;
                long pickObjectCount = 0;
                var reused = 0;
                var rows = new List<object>(cells.Count);
                foreach (var cell in cells)
                {
                    var packed = cell.PackedVertices?.Length ?? 0;
                    var tags = cell.PickTags?.Length ?? 0;
                    var objects = cell.PickVertexObjects?.Count ?? 0;
                    vertices += cell.VertexCount;
                    indices += cell.IndexCount;
                    batchCount += cell.BatchCount;
                    packedBytes += packed;
                    pickTags += tags;
                    legacyVertices += cell.Vertices.Length;
                    pickObjectCount += objects;
                    if (cell.Reused)
                    {
                        reused++;
                    }

                    rows.Add(new
                    {
                        index = cell.CellIndex,
                        vertices = cell.VertexCount,
                        packedBytes = packed,
                        pickTags = tags,
                        legacyVertices = cell.Vertices.Length,
                        pickObjects = objects,
                        indices = cell.IndexCount,
                        batches = cell.BatchCount,
                        reused = cell.Reused,
                        center = new[] { cell.Center.X, cell.Center.Y, cell.Center.Z },
                        boundsRadius = cell.BoundsRadius,
                    });
                }

                return new
                {
                    available = mesh is not null,
                    cells = cells.Count,
                    reused,
                    vertices,
                    indices,
                    batches = batchCount,
                    packedVertexBytes = packedBytes,
                    pickTagBytes = pickTags * sizeof(uint),
                    legacyVertices,
                    pickObjects = pickObjectCount,
                    effectiveVertexCount = mesh?.EffectiveVertexCount ?? 0,
                    rows,
                };
            }
        }

        internal WorldRenderStageTimings StageTimings => _stageTimings;
        /// <summary>Mean CPU stage timings since the last <see cref="ResetFrameTiming"/> call.</summary>
        internal WorldRenderStageTimings StageAverages => _stageTotalSamples == 0
            ? default
            : DivideStages(_stageTotals, _stageTotalSamples);

        /// <summary>Frame count behind <see cref="StageAverages"/> since the last reset.</summary>
        internal int StageSampleCount => _stageTotalSamples;

        internal WorldGpuStageTimings GpuStageTimings => new(
            _gpuTimingSupported,
            GpuStageMilliseconds(GpuStageSky),
            GpuStageMilliseconds(GpuStageMeshUpload),
            GpuStageMilliseconds(GpuStageTextureUpload),
            GpuStageMilliseconds(GpuStageProbeCapture),
            GpuStageMilliseconds(GpuStageShadow),
            GpuStageMilliseconds(GpuStageSpotShadow),
            GpuStageMilliseconds(GpuStageMirror),
            GpuStageMilliseconds(GpuStageScene),
            GpuStageMilliseconds(GpuStageParticles),
            GpuStageMilliseconds(GpuStagePost),
            GpuStageMilliseconds(GpuStageHud));

        /// <summary>
        /// Mean GPU stage timings since the last <see cref="ResetFrameTiming"/> call. Unlike
        /// <see cref="GpuStageTimings"/> (the last available sample), this is stable enough for
        /// effect-by-effect A/B comparisons while the GPU timer queries are enabled.
        /// </summary>
        internal WorldGpuStageTimings GpuStageAverages => new(
            _gpuTimingSupported,
            GpuStageAverage(GpuStageSky),
            GpuStageAverage(GpuStageMeshUpload),
            GpuStageAverage(GpuStageTextureUpload),
            GpuStageAverage(GpuStageProbeCapture),
            GpuStageAverage(GpuStageShadow),
            GpuStageAverage(GpuStageSpotShadow),
            GpuStageAverage(GpuStageMirror),
            GpuStageAverage(GpuStageScene),
            GpuStageAverage(GpuStageParticles),
            GpuStageAverage(GpuStagePost),
            GpuStageAverage(GpuStageHud));

        internal object GpuTimingDiagnostics => new
        {
            supported = _gpuTimingSupported,
            usingExt = _gpuTimingUsingExt,
            apis = _gpuTimingApiList,
            begins = Interlocked.Read(ref _gpuTimingBegins),
            results = Interlocked.Read(ref _gpuTimingResults),
            genError = _gpuTimingGenError,
            firstQuery = _gpuTimingFirstQuery,
            samples = _gpuStageSamples.ToArray(),
        };

        private double? GpuStageMilliseconds(int stage)
        {
            var milliseconds = _gpuStageMilliseconds[stage];
            return milliseconds < 0 ? null : Math.Round(milliseconds, 3);
        }

        private double? GpuStageAverage(int stage)
        {
            var samples = _gpuStageSamples[stage];
            return samples == 0 ? null : Math.Round(_gpuStageTotals[stage] / samples, 3);
        }

        internal object FrameLoopDiagnostics => new
        {
            renderTicks = Interlocked.Read(ref _renderTicks),
            animationFrameCallbacks = Interlocked.Read(ref _animationFrameCallbacks),
            animationFramePending = _animationFramePending,
            animationFrameGeneration = _animationFrameGeneration,
            frameRateCap = MaximumFrameRate,
            timeFrozen = _timeFrozen,
            particlesEnabled = _particlesEnabled,
            shaderTimeSeconds = Math.Round(_shaderTimeSeconds, 3),
            gpuTimingEnabled = _gpuTimingSupported,
            renderPumpEnabled = _renderPumpEnabled,
            renderPumpIntervalMs = _renderPumpTimer.Interval.TotalMilliseconds,
            renderResolutionScale = DynamicRenderResolution == true ? _dynamicRenderScale : RenderResolutionScale,
            dynamicRenderResolution = DynamicRenderResolution,
            dynamicRenderStageMilliseconds = Math.Round(_dynamicStageMilliseconds, 2),
            dynamicRenderScaleAdjustments = Interlocked.Read(ref _dynamicScaleAdjustments),
            // Last main scene pass split: DrawBatch submission, transparent depth sort, the batch
            // cull/collection scan, and everything else (pass setup, land owners, water copy,
            // occlusion queries). Sums to the scene stage apart from sampling overhead.
            sceneCullMilliseconds = Math.Round(_sceneCullMilliseconds, 3),
            sceneOtherMilliseconds = Math.Round(_sceneOtherMilliseconds, 3),
            sceneDrawMilliseconds = Math.Round(_sceneDrawMilliseconds, 3),
            sceneSetupMilliseconds = Math.Round(_sceneSetupMilliseconds, 3),
            sceneSubmitMilliseconds = Math.Round(_sceneSubmitMilliseconds, 3),
            sceneTransparentSortMilliseconds = Math.Round(_sceneTransparentSortMilliseconds, 3),
            animationFrameLatencyMilliseconds = _animationFrameLatencySeconds * 1000.0,
            // Smoothed end-of-render to start-of-next-render gap. Together with render ms it accounts
            // for the frame interval: a large gap with a short render means the UI thread was busy
            // outside the callback or the compositor could not schedule sooner.
            renderGapMilliseconds = Math.Round(_renderGapSeconds * 1000.0, 2),
            animationFrameIntervalMilliseconds = _animationFrameIntervalSeconds * 1000.0,
            animationFrameCallbackMilliseconds = _animationFrameCallbackSeconds * 1000.0,
            frameUpdatingMilliseconds = _frameUpdatingSeconds * 1000.0,
            frameUpdatingAllocatedBytes = Math.Round(_frameUpdatingAllocatedBytes, 1),
            particleUpdateMilliseconds = Math.Round(_particleUpdateMilliseconds, 3),
            particleDrawMilliseconds = Math.Round(_particleDrawMilliseconds, 3),
            // HDR scene target and tonemap state: requested by the `tonemap` action; sceneActive is
            // false when the GPU refused RGBA16F and the LDR target is in use.
            hdrTonemapRequested = _hdrTonemapRequested,
            hdrSceneActive = _hdrSceneActive,
            autoExposureActive = _autoExposureActive,
            tonemapMode = _tonemapMode,
            tonemapExposure = _tonemapExposure,
            tonemapMix = _tonemapMix,
            // Contrast-adaptive sharpening: 0 is off, matching the shipped preference; the official
            // RenderCASSharpness default is 0.4. Active only while the HDR path is in use.
            casSharpness = _casSharpness,
            casActive = _casActive,
            particleCaptureMilliseconds = Math.Round(_particleCaptureMilliseconds, 3),
            // Split of the capture: grouping the live particles, depth sorting, and building the
            // billboard/beam/ribbon vertices.
            particleCollectMilliseconds = Math.Round(_particleCollectMilliseconds, 3),
            particleSortMilliseconds = Math.Round(_particleSortMilliseconds, 3),
            particleVertexMilliseconds = Math.Round(_particleVertexMilliseconds, 3),
            particleStagingMilliseconds = Math.Round(_particleStagingMilliseconds, 3),
            particleSubmitMilliseconds = Math.Round(_particleSubmitMilliseconds, 3),
            renderAllocatedBytesPerFrame = Math.Round(_renderAllocatedBytesPerFrame, 1),
            // Last-frame allocation split inside the render callback (bytes, current thread).
            sceneAllocatedBytesLastFrame = _sceneAllocatedBytes,
            meshUploadAllocatedBytesLastFrame = _meshUploadAllocatedBytes,
            particleAllocatedBytesLastFrame = _particleAllocatedBytes,
            hudAllocatedBytesLastFrame = _hudAllocatedBytes,
            staticUploadAllocatedBytesLastFrame = _staticUploadAllocatedBytes,
            selfAvatarUploadAllocatedBytesLastFrame = _selfAvatarUploadAllocatedBytes,
            remoteAvatarUploadAllocatedBytesLastFrame = _remoteAvatarUploadAllocatedBytes,
            flexibleUploadAllocatedBytesLastFrame = _flexibleUploadAllocatedBytes,
            hudMeshUploadAllocatedBytesLastFrame = _hudMeshUploadAllocatedBytes,
            streamingUploadAllocatedBytesLastFrame = _streamingUploadAllocatedBytes,
            skinPaletteAllocatedBytesLastFrame = _skinPaletteAllocatedBytes,
            alphaModeAllocatedBytesLastFrame = _alphaModeAllocatedBytes,
            attached = _isAttached,
            visible = IsEffectivelyVisible,
            // Initialization diagnosis: the OpenGL surface can fail to attach or produce frames when the
            // desktop session suspends composition (locked screen, remote desktop, driver update). This
            // tells an agent where the render loop stopped instead of only "3D initializing".
            renderedFrames = RenderedFrameCount,
            renderTimerRunning = _renderTimer.IsEnabled,
            topLevelKind = global::Avalonia.Controls.TopLevel.GetTopLevel(this)?.GetType().Name,
            topLevelHandlePresent = global::Avalonia.Controls.TopLevel.GetTopLevel(this)?.TryGetPlatformHandle() is not null,
            userInteractive = Environment.UserInteractive,
            beamReady = _beamProgram != 0,
            beamVertices = _beamLastVertexCount,
            beamSource = new[] { _beamLastSourceSl.X, _beamLastSourceSl.Y, _beamLastSourceSl.Z },
            beamTarget = new[] { _beamLastTargetSl.X, _beamLastTargetSl.Y, _beamLastTargetSl.Z },
            // Received ViewerEffect trails (teleport spirals, inventory/texture beams).
            viewerEffectReady = _viewerEffectProgram != 0,
            viewerEffectCount = ViewerEffects?.Count ?? 0,
            viewerEffectParticles = _viewerEffectParticleCount,
            viewerEffectVertices = _viewerEffectLastVertexCount,
            // Parcel collision walls: visible inside the ten-second window with a vertex count above
            // zero; segments is the boundary-edge count of the last rebuild.
            banLineReady = _banLineProgram != 0,
            banLineVisible = _banLineLastVisible,
            banLineBanned = BanLines?.Banned == true,
            banLineSegments = _banLineLastSegmentCount,
            banLineVertices = _banLineLastVertexCount,
            // Debug beacons: active (non-expired) markers and the last uploaded ribbon vertex count.
            debugBeaconReady = _selectionProgram != 0,
            debugBeaconCount = DebugBeaconCount,
            debugBeaconVertices = DebugBeaconVertexCount,
            debugBeaconDrawGroups = DebugBeaconDrawGroupCount,
            debugBeaconBuildMs = DebugBeaconBuildMilliseconds,
            debugBeaconDrawMs = DebugBeaconDrawMilliseconds,
            debugBeaconCulledByDistance = DebugBeaconCulledByDistance,
            debugBeaconCulledByFrustum = DebugBeaconCulledByFrustum,
            categoryHighlightObjects = CategoryHighlightObjectCount,
            categoryHighlightIndices = CategoryHighlightIndexCount,
            categoryHighlightStaticExtractions = CategoryHighlightStaticExtractionCount,
            showSunBeacon = ShowSunBeacon,
            showMoonBeacon = ShowMoonBeacon,
            skyBeaconEnabled = SkyBeaconEnabled,
            skyBeaconVertices = SkyBeaconVertexCount,
            skyBeaconGroups = SkyBeaconGroupCount,
            skyBeaconSunDirection = new[] { _environmentSunDirection.X, _environmentSunDirection.Y, _environmentSunDirection.Z },
            skyBeaconMoonDirection = new[] { _environmentMoonDirection.X, _environmentMoonDirection.Y, _environmentMoonDirection.Z },
            debugBeaconRenderedCount = DebugBeaconRenderedCount,
            debugBeaconDroppedCount = DebugBeaconDroppedCount,
            debugBeaconMin = new[] { DebugBeaconMin.X, DebugBeaconMin.Y, DebugBeaconMin.Z },
            debugBeaconMax = new[] { DebugBeaconMax.X, DebugBeaconMax.Y, DebugBeaconMax.Z },
            debugBeaconCrispNdcMin = new[] { DebugBeaconCrispNdcMin.X, DebugBeaconCrispNdcMin.Y },
            debugBeaconCrispNdcMax = new[] { DebugBeaconCrispNdcMax.X, DebugBeaconCrispNdcMax.Y },
            navigateMarkerActive = _navigateMarkerTargetSl is not null,
            navigateMarkerTarget = _navigateMarkerTargetSl is { } navigateMarkerTarget
                ? new[] { navigateMarkerTarget.X, navigateMarkerTarget.Y, navigateMarkerTarget.Z }
                : null,
            navigateMarkerVertices = _navigateMarkerLastVertexCount,
            // Build move axes: enabled/visible state, the hovered/dragged axis and the uploaded vertex count.
            manipulatorEnabled = ManipulatorEnabled,
            manipulatorVisible = _manipulatorVisible,
            manipulatorCanMove = _manipulatorCanMove,
            manipulatorHoverAxis = _manipulatorHoverAxis,
            manipulatorDragAxis = _manipulatorDragAxis,
            manipulatorDragActive = _manipulatorDragActive,
            manipulatorMode = IsRotateManipulator ? "Rotate" : (IsStretchManipulator ? "Stretch" : "Translate"),
            manipulatorSnap = ManipulatorSnapEnabled,
            manipulatorHoverPlane = _manipulatorHoverPlane,
            manipulatorDragPlane = _manipulatorDragPlane,
            manipulatorHoverCorner = _manipulatorHoverCorner,
            manipulatorDragCorner = _manipulatorDragCorner,
            manipulatorScaleFactor = _manipulatorStretchDrag ? _manipulatorScaleFactor : 1f,
            manipulatorRingRadius = _manipulatorRingRadiusMeters,
            manipulatorRotationDegrees = _manipulatorRotationDrag
                ? _manipulatorRotationAccumulated * (180f / MathF.PI)
                : 0,
            manipulatorVertices = _manipulatorVertexCount,
            // Hover feedback for agents: the cursor priority and the last hover target.
            hoverCursor = _hoverCursor.ToString(),
            hoverObjectId = _lastHoverObjectId == Guid.Empty ? null : (Guid?)_lastHoverObjectId,
            hoverIsLand = _lastHoverIsLand,
            grabAutoRotateDegrees = _grabAutoRotateRadians * (180f / MathF.PI),
            grabSuppressedUpdates = Interlocked.Read(ref _grabSuppressedUpdateCount),
            grabPointScreenX = _grabPointScreenX,
            grabPointScreenY = _grabPointScreenY,
            grabPointScreenProjected = _grabPointScreenProjected,
            grabProjectionAvailable = _grabProjectionAvailable,
            grabProjectionCamera = _grabProjectionCamera,
            grabProjectionWidth = _grabProjectionWidth,
            grabProjectionHeight = _grabProjectionHeight,
            grabTarget = _objectGrabActive
                ? new[] { _grabTargetSl.X, _grabTargetSl.Y, _grabTargetSl.Z }
                : null,
            // Mouse camera steering (LLToolPie::steerCameraWithMouse): active once the drag passes the
            // 3 px threshold, with the steering pick and mClockwise direction for state comparison.
            cameraSteeringActive = _cameraSteeringBegun,
            cameraSteerTarget = _cameraSteeringBegun
                ? new[] { _cameraSteerTargetSl.X, _cameraSteerTargetSl.Y, _cameraSteerTargetSl.Z }
                : null,
            cameraSteerClockwise = _cameraSteerClockwise,
            // Reflection-probe cubemap capture is incremental; the regression harness waits for
            // probeCapturesPending to reach zero after forcing a frozen-clock recapture.
            probeCaptureCount = _capturedProbeCount,
            probeCapturesPending = _probeCapturesPending,
            // Camera-following default probe: enabled by QualityLevel > 0, captured once per 16 m
            // camera cell/environment change, one face per frame.
            defaultProbe = new
            {
                enabled = _defaultProbeEnabled,
                ready = _defaultProbeReady,
                mipReady = _defaultProbeMipReady,
                face = _defaultProbeFace,
                captures = _defaultProbeCaptureCount,
                pending = _defaultProbeCaptured == false || _defaultProbeTargetKey != _defaultProbeCapturedKey,
            },
            probeIrradiance = new
            {
                enabled = _probeIrradianceEnabled,
                available = _probeIrradianceUnavailable == false,
                programCompiled = _probeIrradianceProgram != 0,
                updates = _probeIrradianceUpdates,
                lastMs = _probeIrradianceLastMilliseconds,
            },
            dof = new
            {
                enabled = _depthOfFieldEnabled,
                available = _dofUnavailable == false,
                autoFocus = _dofAutoFocus,
                focusDistance = Math.Round(_dofSubjectDistance, 3),
                fNumber = _dofFNumber,
                focalLength = _dofFocalLength,
                maxCof = _dofMaxCof,
                resScale = _dofResScale,
                debug = _dofDebug,
                frames = _dofFrames,
                lastMs = _dofLastMilliseconds,
            },
            // Directional-shadow state: the two-state render investigation found that turning
            // directional shadows off makes otherwise differing sessions bit-identical, so the cascade
            // count, split, capture centre and light direction are reported for state comparison.
            shadowCascadeCount = HasDirectionalShadowLight(_environmentLightDirection) && _directionalShadowsEnabled && QualityLevel > 0
                ? (_shadowCascadeCaptured[0] == true ? (_shadowCascadeCaptured[1] == true ? 2 : 1) : 0)
                : 0,
            // Spot/point atlas captures: a slot recaptures when its light moves, the static mesh swaps,
            // or a dynamic caster is inside the light's influence. The cumulative counters and slot
            // state show how much of the spot-shadow stage is re-rendering versus reusing a map.
            spotShadowCaptures = _spotShadowCaptureCount,
            pointShadowCaptures = _pointShadowCaptureCount,
            spotShadowSlots = _spotShadowCaptured.Select(captured => captured).ToArray(),
            spotShadowNeedsCapture = _spotShadowNeedsCapture.ToArray(),
            shadowNeedsCapture = _shadowNeedsCapture,
            shadowSplit = _shadowSplit,
            // NaN cannot be serialized by System.Text.Json (the initial captured centre is NaN until the
            // first cascade capture), so report null until it holds a real centre.
            shadowCentre = float.IsFinite(_shadowCapturedCenter.X)
                ? new[] { _shadowCapturedCenter.X, _shadowCapturedCenter.Y, _shadowCapturedCenter.Z }
                : null,
            shadowLightDirection = new[] { _environmentLightDirection.X, _environmentLightDirection.Y, _environmentLightDirection.Z },
            frameHasMovingObjects = _frameHasMovingObjects,
            movingInterpolatedObjects = _movingInterpolatedObjects,
            // Which probe occupies each captured cubemap slot (render-space position, quantized like the
            // capture key), so a slot-order change is visible without guessing from the reflected image.
            probeSlots = _capturedProbeKeys
                .Select(key => key.HasValue
                    ? new[] { key.X / 100f, key.Y / 100f, key.Z / 100f }
                    : null)
                .ToArray(),
            autoQuality = AutoQuality,
            qualityLevel = QualityLevel,
            rendererName = _rendererName,
        };

        internal void ResetFrameTiming()
        {
            _frameTimer.Reset();
            _stageTotals = default;
            _stageTotalSamples = 0;
            Array.Clear(_gpuStageMilliseconds);
            Array.Clear(_gpuStageTotals);
            Array.Clear(_gpuStageSamples);
            lock (_frameTimelineGate)
            {
                _frameTimelineCount = 0;
                _frameTimelineNext = 0;
            }
        }

        /// <summary>
        /// Delivers a pointer press without an OS input event. The diagnostics server uses this to exercise
        /// selection and orbit paths that synthetic Windows input cannot reach.
        /// </summary>
        public void InjectPointerPressed(double x, double y, string button = "left", KeyModifiers modifiers = KeyModifiers.None, int clickCount = 1)
        {
            EnsureUiThread();
            if (clickCount >= 2
                && string.Equals(button, "left", StringComparison.OrdinalIgnoreCase)
                && TryHandleDoubleClickNavigation(new Point(x, y), modifiers))
            {
                RequestNextFrameRendering();
                return;
            }

            BeginPointerInteraction(new Point(x, y), button, modifiers);
            RequestNextFrameRendering();
        }

        public void InjectPointerMoved(double x, double y, KeyModifiers modifiers = KeyModifiers.None)
        {
            EnsureUiThread();
            // Locked grab/camera drags read raw OS deltas; an injected move carries its own logical
            // position and must take the absolute-delta path so automation keeps working.
            _syntheticPointerMove = true;
            try
            {
                InjectPointerMovedCore(x, y, modifiers);
            }
            finally
            {
                _syntheticPointerMove = false;
            }
        }

        private void InjectPointerMovedCore(double x, double y, KeyModifiers modifiers)
        {
            if (_mouselookMode)
            {
                // Injected mouselook moves follow LLToolCompGun's gun/grab switch: Alt freezes the
                // view and lets an active grab consume logical pointer deltas; without Alt the gun
                // would consume them as look input, which injection does not simulate.
                _mouselookAltGrabHeld = (modifiers & KeyModifiers.Alt) != 0;
                if (_objectGrabActive && (_mouselookAltGrabHeld || _mouselookAltGrabSession))
                {
                    var deltaX = (float)(x - _grabLastPointer.X);
                    var deltaY = (float)(y - _grabLastPointer.Y);
                    if (deltaX != 0 || deltaY != 0)
                    {
                        ApplyObjectGrabDelta(deltaX, deltaY);
                    }

                    _grabLastPointer = new Point(x, y);
                }

                RequestNextFrameRendering();
                return;
            }

            if (UpdateRectangleSelection(new Point(x, y), modifiers))
            {
                RequestNextFrameRendering();
                return;
            }

            if (_manipulatorDragActive)
            {
                UpdateManipulatorDrag(new Point(x, y));
                RequestNextFrameRendering();
                return;
            }

            if (_objectGrabActive && _mouselookMode == false)
            {
                // Injected moves must follow the same third-person grab path as a real pointer;
                // otherwise diagnostics can arm a grab but never move the object or reach the
                // screen-edge auto-rotation.
                UpdateObjectGrab(new Point(x, y));
                RequestNextFrameRendering();
                return;
            }

            DragCameraTo(new Point(x, y), modifiers);
            // A plain move (no camera drag) also runs the real hover path so diagnostics can verify
            // the hover cursor and tooltip without OS input.
            if (_cameraDragMode == CameraDragMode.None && _mouselookMode == false && _flycamMode == false)
            {
                if (_grabFailureCursorShown)
                {
                    RequestNextFrameRendering();
                    return;
                }

                if (ManipulatorEnabled && UpdateManipulatorHover(new Point(x, y)))
                {
                    RequestNextFrameRendering();
                    return;
                }

                UpdateHoverCursor(new Point(x, y));
            }
        }

        public void InjectPointerReleased(
            MouseButton button = MouseButton.Left,
            KeyModifiers modifiers = KeyModifiers.None,
            double? x = null,
            double? y = null)
        {
            EnsureUiThread();
            // Run the same release path as a real pointer so injected grabs/script clicks end correctly.
            var position = x is { } releaseX && y is { } releaseY
                ? new Point(releaseX, releaseY)
                : _rectSelectCurrent;
            HandlePointerRelease(button, position, modifiers);
            RequestNextFrameRendering();
        }

        public void InjectWheel(double deltaY)
        {
            EnsureUiThread();
            // Route through the real handler so diagnostics exercise the same per-mode wheel paths
            // (flycam FOV, Shift/Ctrl offsets, third-person follow distance, mouselook no-op).
            HandleWheel(deltaY, KeyModifiers.None);
        }

        /// <summary>Turns the nearest point light's shadow cube on or off for diagnostics and A/B captures.</summary>
        public void SetPointShadowsEnabled(bool enabled)
        {            EnsureUiThread();
            _pointShadowsEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>Turns the two scripted spot/projector shadow maps on or off for diagnostics and A/B captures.</summary>
        public void SetSpotShadowsEnabled(bool enabled)
        {
            EnsureUiThread();
            _spotShadowsEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>Turns the directional sunlight cascades on or off for diagnostics and A/B captures.</summary>
        public void SetDirectionalShadowsEnabled(bool enabled)
        {
            EnsureUiThread();
            _directionalShadowsEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics: paints every fragment with its directional-shadow factor (white = lit by the
        /// sun, black = fully shadowed by the cascades), the exact value the direct lighting multiplies.
        /// A stale, misaligned or wrongly-centred shadow map is then visible directly. The
        /// <c>shadowDebug</c> input action sets it.
        /// </summary>
        public void SetShadowDebugEnabled(bool enabled)
        {
            EnsureUiThread();
            _debugShadowEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics A/B: uses the EEP atmospheric radiance, tonemapped with the Khronos Neutral
        /// curve at <paramref name="exposure"/>, as the sky gradient instead of the authored
        /// legacy_haze palette. Recomputes the active environment immediately.
        /// </summary>
        public void SetAtmosphereGradient(bool enabled, float exposure = 0.5f)
        {
            EnsureUiThread();
            _atmosphereGradientEnabled = enabled;
            _atmosphereGradientExposure = Math.Clamp(exposure, 0.05f, 4f);
            ApplyEnvironmentLighting(EnvironmentLighting);
            // The reflection probes capture the sky; a gradient A/B must recapture them too.
            Scene?.MarkProbesStale();
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics: forces every reflection-probe cubemap to recapture in the current frame state.
        /// The capture is incremental (six faces per probe, one face per frame), so callers poll
        /// <c>frameLoop.probeCapturesPending</c> until it reaches zero. The render-regression harness uses
        /// this on a frozen clock, so the cubemaps reflected by the water and env-mapped materials do not
        /// depend on start-up frame timing (the effect render clock keeps animating textures/sky while
        /// the first frames upload meshes and compile shaders).
        /// </summary>
        public void RecaptureReflectionProbes()
        {
            EnsureUiThread();
            Scene?.MarkProbesStale();
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics A/B: switches world fragments between the EEP atmospheric fog
        /// (atmosphericsFuncs.glsl calcAtmosphericVars and the deferred atmosFragLighting model)
        /// and the legacy square-exponential distance fog. The atmospheric path needs a resolved
        /// environment; the fixture keeps the legacy fog either way.
        /// </summary>
        public void SetAtmosphereFog(bool enabled)
        {
            EnsureUiThread();
            _atmosFogEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics A/B: toggles the official water fog applied to submerged fragments
        /// (waterFogF.glsl getWaterFogViewNoClip, with the LLSettingsWater underwater density modifier).
        /// The water surface and HUD are unaffected.
        /// </summary>
        public void SetWaterFogEnabled(bool enabled)
        {
            EnsureUiThread();
            _waterFogEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics A/B: selects the official waterF.glsl Fresnel factors (default) or the legacy
        /// Schlick curve. The official model uses the water track's fresnel_scale/fresnel_offset over
        /// the three ripple layers and scales the reflected radiance by df2.y.
        /// </summary>
        public void SetWaterFresnelOfficial(bool official)
        {
            EnsureUiThread();
            _waterFresnelOfficial = official;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics A/B: switches the cloud shading model between the default authored cloud_id
        /// smoothstep (0), the official cloudsF.glsl density model on the sky box's per-face UVs (1),
        /// and the density model with a perspective ground-plane UV (2).
        /// </summary>
        public void SetCloudModel(int mode)
        {
            EnsureUiThread();
            _cloudModelMode = Math.Clamp(mode, 0, 2);
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics: freezes the render clock so water ripples, cloud drift, texture animation and
        /// the particle simulation stop advancing. A/B captures taken minutes apart then differ only
        /// in camera, avatars/flexible prims (see the <c>avatarAnimation</c> toggle) and EEP lighting
        /// (pin it with <c>environmentPosition</c>). <paramref name="timeSeconds"/> sets the frozen
        /// shader time; omit it to freeze at the current elapsed time.
        /// </summary>
        public void SetTimeFrozen(bool frozen, float? timeSeconds = null)
        {
            EnsureUiThread();
            if (frozen == true)
            {
                _frozenTimeSeconds = timeSeconds is { } time && float.IsFinite(time) == true
                    ? MathF.Max(0f, time)
                    : (float)Stopwatch.GetElapsedTime(_renderStartTimestamp).TotalSeconds;
                // Reset the flexible chains and rebuild once so prims settle to a canonical rest
                // pose instead of freezing at an arbitrary bend from the previous wall-clock run.
                _flexibleSimulator.Clear();
                _flexibleRebuildAfterFreeze = true;
            }

            _timeFrozen = frozen;
            RequestNextFrameRendering();
        }

        /// <summary>Diagnostics state for /status: whether the render clock is frozen and the current shader time.</summary>
        public bool TimeFrozen => _timeFrozen;

        /// <summary>
        /// Diagnostics: stops the particle simulator and draw and clears live particles, so a deterministic
        /// capture contains no particle geometry. Re-enabling resumes emission from the next update.
        /// </summary>
        public void SetParticlesEnabled(bool enabled)
        {
            EnsureUiThread();
            _particlesEnabled = enabled;
            if (enabled == false)
            {
                _particles.Clear();
            }

            RequestNextFrameRendering();
        }

        /// <summary>
        /// Applies one resolved region environment sample. The direct light follows the official sun/moon
        /// switch: the sunlight hue scaled by daylight while the sun is up, otherwise a dim moonlight fill
        /// from the moon's EEP direction. The legacy haze colors become the sky gradient and are dimmed
        /// toward a moonlit floor at night.
        /// </summary>
        private void ApplyEnvironmentLighting(WorldEnvironmentLighting? lighting)
        {
            _environmentLighting = lighting;
            if (lighting is null)
            {
                // No environment (capability absent or a region transition): fall back to the fixed daylight.
                _environmentLightDirection = new Vector3(0.4f, 0.8f, 0.7f);
                _environmentLightColor = new Vector3(0.9f, 0.88f, 0.82f);
                _environmentSunDirection = new Vector3(0.4f, 0.8f, 0.7f);
                _environmentMoonDirection = -Vector3.UnitZ;
                _environmentSunDiscColor = new Vector3(1f, 0.92f, 0.75f);
                _environmentMoonDiscColor = new Vector3(0.8f, 0.85f, 1f);
                _environmentHorizonColor = new Vector3(0.58f, 0.72f, 0.86f);
                _environmentSunHorizonColor = new Vector3(0.58f, 0.72f, 0.86f);
                _environmentZenithColor = new Vector3(0.18f, 0.38f, 0.68f);
                _environmentAtmosphereHorizonColor = _environmentHorizonColor;
                _environmentAtmosphereSunHorizonColor = _environmentSunHorizonColor;
                _environmentAtmosphereZenithColor = _environmentZenithColor;
                _environmentWaterColor = new Vector3(0.016f, 0.149f, 0.251f);
                _environmentWaterFogColor = new Vector3(0.0156f, 0.149f, 0.2509f);
                _environmentWaterFogMod = 0.25f;
                _environmentWaterFogDensity = 2f;
                _environmentWaterFresnelScale = 0.3999f;
                _environmentWaterFresnelOffset = 0.5f;
                _environmentWaterRefractionScale = 0.0299f;
                _environmentWaterRefractionScaleBelow = 0.2f;
                _environmentDaylight = 1f;
                _environmentStarBrightness = 0f;
                _environmentCloudTextureId = Guid.Empty;
                _environmentCloudColor = new Vector3(0.4099f);
                _environmentCloudScale = 0.4199f;
                _environmentCloudPosDensity1 = new Vector4(1f, 0.526f, 1f, 0f);
                _environmentCloudPosDensity2 = new Vector4(1f, 0.526f, 1f, 0f);
                _environmentCloudScrollRate = new Vector2(0.2f, 0.01f);
                _environmentCloudVariance = 0f;
                _environmentCloudShadow = 0.2699f;
                _environmentMoonTextureId = Guid.Empty;
                _environmentSunTextureId = Guid.Empty;
                _environmentWaterNormalTextureId = Guid.Empty;
                _environmentRainbowTextureId = Guid.Empty;
                _environmentHaloTextureId = Guid.Empty;
                _environmentMoistureLevel = 0f;
                _environmentIceLevel = 0f;
                _environmentDropletRadius = 800f;
                _activeEnvironmentTextureIds = [];
                _activeTextureIdCache = null;
                _environmentAmbientScale = 0.45f;
                RequestNextFrameRendering();
                return;
            }

            var lightDirection = SecondLifeCoordinates.ToRenderDirection(lighting.LightDirection);
            _environmentLightDirection = lightDirection.LengthSquared() > 0.000001f
                ? Vector3.Normalize(lightDirection)
                : new Vector3(0.4f, 0.8f, 0.7f);
            // The official object lighting receives the atmosphere-attenuated sunlit colour, so the
            // direct light warms and dims toward the horizon; keep our LDR intensity below but take the
            // model's hue (calcAtmosphericVars:62-76, via WorldEnvironment.AttenuateSunlight).
            var lightColor = WorldEnvironment.AttenuateSunlight(lighting.LightColor, lighting);
            var luminance = 0.2126f * lightColor.X + 0.7152f * lightColor.Y + 0.0722f * lightColor.Z;
            var hue = luminance > 0.0001f && float.IsFinite(luminance)
                ? lightColor / luminance
                : Vector3.One;
            // The sun uses the full daylight intensity; the moon is a dim blue-white fill so night stays
            // readable without pretending to be day (LLSettingsSky::calculateLightSettings uses the
            // moonlight color times moon_brightness for the same switch).
            var intensity = lighting.SunIsUp
                ? 0.9f * lighting.Daylight
                : lighting.MoonIsUp
                    ? 0.9f * Math.Clamp(0.25f * lighting.MoonBrightness, 0.04f, 0.5f)
                    : 0f;
            _environmentLightColor = ClampEnvironmentColor(hue) * intensity;
            var sunDirection = SecondLifeCoordinates.ToRenderDirection(lighting.SunDirection);
            _environmentSunDirection = sunDirection.LengthSquared() > 0.000001f
                ? Vector3.Normalize(sunDirection)
                : new Vector3(0.4f, 0.8f, 0.7f);
            var sunLuminance = 0.2126f * lighting.SunlightColor.X + 0.7152f * lighting.SunlightColor.Y + 0.0722f * lighting.SunlightColor.Z;
            var sunHue = sunLuminance > 0.0001f && float.IsFinite(sunLuminance)
                ? lighting.SunlightColor / sunLuminance
                : Vector3.One;
            _environmentSunDiscColor = ClampEnvironmentColor(sunHue) * (0.8f + 0.7f * lighting.Daylight);
            var moonDirection = SecondLifeCoordinates.ToRenderDirection(lighting.MoonDirection);
            _environmentMoonDirection = moonDirection.LengthSquared() > 0.000001f
                ? Vector3.Normalize(moonDirection)
                : -Vector3.UnitZ;
            _environmentMoonDiscColor = new Vector3(0.82f, 0.88f, 1f)
                * Math.Clamp(0.4f + 0.6f * lighting.MoonBrightness, 0f, 1f);
            var brightness = 0.22f + 0.78f * lighting.Daylight;
            // The base gradient keeps the authored legacy_haze palette (dimmed toward the night
            // floor); the physically evaluated atmospheric color is used for the sun-ward horizon
            // glow, where the EEP model's haze glow and transmittance add information the raw
            // coefficients do not carry.
            _environmentHorizonColor = ClampEnvironmentColor(lighting.HorizonColor * brightness);
            _environmentSunHorizonColor = ClampEnvironmentColor(lighting.AtmosphericSunHorizonColor);
            _environmentZenithColor = ClampEnvironmentColor(lighting.ZenithColor * brightness);
            var atmosphereExposure = Math.Clamp(_atmosphereGradientExposure, 0.05f, 4f);
            _environmentAtmosphereHorizonColor = ClampEnvironmentColor(
                WorldEnvironment.TonemapNeutral(lighting.AtmosphericHorizonColor, atmosphereExposure));
            _environmentAtmosphereSunHorizonColor = ClampEnvironmentColor(
                WorldEnvironment.TonemapNeutral(lighting.AtmosphericSunHorizonColor, atmosphereExposure));
            _environmentAtmosphereZenithColor = ClampEnvironmentColor(
                WorldEnvironment.TonemapNeutral(lighting.AtmosphericZenithColor, atmosphereExposure));
            _environmentWaterColor = ClampEnvironmentColor(lighting.WaterColor) * (0.4f + 0.6f * lighting.Daylight);
            _environmentWaterFogColor = ClampEnvironmentColor(lighting.WaterColor);
            _environmentWaterFogMod = MathF.Max(0f, lighting.WaterFogMod);
            _environmentWaterFresnelScale = lighting.WaterFresnelScale;
            _environmentWaterFresnelOffset = lighting.WaterFresnelOffset;
            _environmentWaterFogDensity = lighting.WaterFogDensity;
            _environmentWaterRefractionScale = MathF.Max(0f, lighting.WaterRefractionScale);
            _environmentWaterRefractionScaleBelow = MathF.Max(0f, lighting.WaterRefractionScaleBelow);
            _environmentDaylight = lighting.Daylight;
            _environmentAmbientScale = 0.9f;
            _environmentStarBrightness = lighting.Daylight >= 0.5f
                ? 0f
                : Math.Clamp(lighting.StarBrightness / 500f, 0f, 1f) * 0.9f;
            _environmentCloudTextureId = lighting.CloudTextureId;
            _environmentCloudColor = ClampEnvironmentColor(lighting.CloudColor);
            _environmentCloudScale = MathF.Max(0.001f, lighting.CloudScale);
            _environmentCloudPosDensity1 = lighting.CloudPosDensity1;
            _environmentCloudPosDensity2 = lighting.CloudPosDensity2;
            _environmentCloudScrollRate = lighting.CloudScrollRate;
            _environmentCloudVariance = MathF.Max(0f, lighting.CloudVariance);
            _environmentCloudShadow = Math.Clamp(lighting.CloudShadow, 0f, 1f);
            _environmentMoonTextureId = lighting.MoonTextureId;
            _environmentSunTextureId = lighting.SunTextureId;
            _environmentWaterNormalTextureId = lighting.WaterNormalTextureId;
            _environmentRainbowTextureId = lighting.RainbowTextureId;
            _environmentHaloTextureId = lighting.HaloTextureId;
            // The viewer zeroes moisture/ice when neither sun nor moon is up (lldrawpoolwlsky.cpp:197-202).
            var opticsActive = lighting.SunIsUp || lighting.MoonIsUp;
            _environmentMoistureLevel = opticsActive ? Math.Clamp(lighting.MoistureLevel, 0f, 1f) : 0f;
            _environmentIceLevel = opticsActive ? Math.Clamp(lighting.IceLevel, 0f, 1f) : 0f;
            _environmentDropletRadius = Math.Clamp(lighting.DropletRadius, 5f, 1000f);
            _activeEnvironmentTextureIds = [];
            if (lighting.CloudTextureId != Guid.Empty)
            {
                _activeEnvironmentTextureIds.Add(lighting.CloudTextureId);
            }

            if (lighting.MoonTextureId != Guid.Empty)
            {
                _activeEnvironmentTextureIds.Add(lighting.MoonTextureId);
            }

            if (lighting.SunTextureId != Guid.Empty)
            {
                _activeEnvironmentTextureIds.Add(lighting.SunTextureId);
            }

            if (lighting.WaterNormalTextureId != Guid.Empty)
            {
                _activeEnvironmentTextureIds.Add(lighting.WaterNormalTextureId);
            }

            if (lighting.RainbowTextureId != Guid.Empty)
            {
                _activeEnvironmentTextureIds.Add(lighting.RainbowTextureId);
            }

            if (lighting.HaloTextureId != Guid.Empty)
            {
                _activeEnvironmentTextureIds.Add(lighting.HaloTextureId);
            }

            _activeTextureIdCache = null;
            RequestNextFrameRendering();
        }

        private static Vector3 ClampEnvironmentColor(Vector3 color)
        {
            // Legacy haze colors are authored coefficients; keep the shader in a sane range even if a
            // grid sends an extreme or non-finite frame.
            return new Vector3(
                Math.Clamp(float.IsFinite(color.X) ? color.X : 0, 0, 1),
                Math.Clamp(float.IsFinite(color.Y) ? color.Y : 0, 0, 1),
                Math.Clamp(float.IsFinite(color.Z) ? color.Z : 0, 0, 1));
        }

        /// <summary>Renders the terrain composition band as red/green for diagnostics.</summary>
        public void SetTerrainDebugEnabled(bool enabled)
        {
            EnsureUiThread();
            _terrainDebugEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Tests the animated avatar overlay alone. Diagnostics use this to tell an avatar hit apart from an
        /// attachment or transparent object that intercepted the normal nearest-hit selection.
        /// </summary>
        public bool TryPickAvatarAt(double x, double y, out Guid avatarId)
        {
            EnsureUiThread();
            avatarId = Guid.Empty;
            var viewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            if ((_activeAvatarMesh is null && _activeRemoteAvatarMesh is null)
                || viewportSize.X <= 0
                || viewportSize.Y <= 0
                || _renderedViewProjection is not { } viewProjection)
            {
                return false;
            }

            if (WorldMeshPicker.TryCreateRay(new Vector2((float)x, (float)y), viewportSize, viewProjection, out var ray) == false)
            {
                return false;
            }

            if (_activeAvatarMesh is not null && WorldMeshPicker.TryPick(ResolveSkinned(_activeAvatarMesh, _selfSkin), ray, out avatarId) == true)
            {
                return true;
            }

            return _activeRemoteAvatarMesh is not null && WorldMeshPicker.TryPick(ResolveSkinned(_activeRemoteAvatarMesh, _remoteSkin), ray, out avatarId);
        }

        /// <summary>Reads the current OpenGL framebuffer. Must be called on the UI thread.</summary>
        public async Task<WorldViewportCapture?> CaptureFrameAsync(
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            EnsureUiThread();
            var request = new CaptureRequest();
            var previous = Interlocked.Exchange(ref _pendingCapture, request);
            previous?.Completion.TrySetResult(null);
            RequestNextFrameRendering();
            try
            {
                return await request.Completion.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Interlocked.CompareExchange(ref _pendingCapture, null, request);
                return null;
            }
        }

        /// <summary>
        /// Diagnostics: bakes one avatar overlay into an offscreen RGBA target and returns it as a PNG. The overlay
        /// is drawn with the normal world program, avatar VAO and skin palette into a 256x256 FBO, which is the
        /// same render path billboard impostors will use; the presented frame is unchanged. <paramref name="avatarId"/>
        /// selects an avatar in the remote overlay; <see cref="Guid.Empty"/> bakes the self overlay.
        /// Must be called on the UI thread.
        /// </summary>
        public async Task<byte[]?> BakeAvatarAsync(
            Guid avatarId,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            EnsureUiThread();
            var request = new ImpostorBakeRequest { AvatarId = avatarId };
            var previous = Interlocked.Exchange(ref _pendingImpostorBake, request);
            previous?.Completion.TrySetResult(null);
            RequestNextFrameRendering();
            try
            {
                return await request.Completion.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Interlocked.CompareExchange(ref _pendingImpostorBake, null, request);
                return null;
            }
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == QualityLevelProperty)
            {
                ResetGpuTextureBudget();
                // Shadow, spot and probe render targets only exist once the GL context is up;
                // their recreation is deferred to the render thread.
                if (_glResourcesInitialized
                    && (SelectQualityShadowMapSize(QualityLevel) != _shadowMapSize
                        || SelectQualitySpotShadowMapSize(QualityLevel) != _spotShadowMapSize
                        || SelectQualityProbeCaptureSize(QualityLevel) != _probeCaptureSize))
                {
                    _qualityTargetsPending = true;
                    RequestNextFrameRendering();
                }
            }
            if (change.Property == AutoQualityProperty
                && AutoQuality == true
                && _rendererName.Length > 0)
            {
                QualityLevel = SelectAutoQuality(_rendererName, _graphicsMemory?.BudgetBytes);
            }
            if (change.Property == QualityLevelProperty || change.Property == DrawDistanceProperty || change.Property == VolumeLodFactorProperty)
            {
                _staticCellCache.Reset();
                _preparedRevision = -1;
                _lastObservedRevision = -1;
                _lastRevisionAdvanceTimestamp = 0;
                _preparedTextureRevision = -1;
                _lastMeshBuildCompletedTimestamp = 0;
                _preparedCameraPosition = new Vector3(float.NaN);
                _lastFlexibleMeshBuildCompletedTimestamp = 0;
                _preparedFlexibleRevision = -1;
                _preparedFlexibleJellyRevision = -1;
                _preparedFlexibleCameraPosition = new Vector3(float.NaN);
            }
            if (change.Property == RenderResolutionScaleProperty)
            {
                RequestNextFrameRendering();
            }
            if (change.Property == ManipulatorEnabledProperty)
            {
                if (ManipulatorEnabled == false)
                {
                    CancelManipulatorDrag("disabled");
                    _manipulatorHoverAxis = -1;
                    _manipulatorHoverPlane = -1;
                    _manipulatorVisible = false;
                    ManipulatorForceDrag = false;
                    PublishManipulatorReadout(string.Empty, false);
                }

                RequestNextFrameRendering();
            }
            if (change.Property == ManipulatorModeIndexProperty)
            {
                CancelManipulatorDrag("mode-changed");
                _manipulatorHoverAxis = -1;
                _manipulatorHoverPlane = -1;
                RequestNextFrameRendering();
            }
            if (change.Property == ManipulatorSnapEnabledProperty)
            {
                RequestNextFrameRendering();
            }
            if (change.Property == EditLinkedPartsProperty)
            {
                // Selection topology changes with the tool: clear so a mixed root/part selection can
                // never be expanded with the wrong rule (the official viewer keeps its object list).
                CancelManipulatorDrag("edit-linked-parts");
                _manipulatorHoverAxis = -1;
                _manipulatorHoverPlane = -1;
                ClearSelection("edit-linked-parts");
                DiagnosticsHub.Record("selection", "Edit linked parts changed.", new
                {
                    enabled = EditLinkedParts,
                });
                RequestNextFrameRendering();
            }
            if (change.Property == FaceSelectionEnabledProperty)
            {
                // Leaving the face tool drops the TE-level selection; the object selection stays, as
                // LLToolFace::handleDeselect only clears setTEMode.
                if (FaceSelectionEnabled == false)
                {
                    ClearSelectedFaces();
                }

                DiagnosticsHub.Record("selection", "Select face mode changed.", new
                {
                    enabled = FaceSelectionEnabled,
                });
                RequestNextFrameRendering();
            }
            if (change.Property == ShowParcelPropertyLinesProperty)
            {
                InvalidateParcelPropertyLineGeometry();
                DiagnosticsHub.Record("renderer", "Property lines changed.", new
                {
                    enabled = ShowParcelPropertyLines,
                });
            }
            if (change.Property == ShowParcelOwnersProperty)
            {
                DiagnosticsHub.Record("renderer", "Land owners tint changed.", new
                {
                    enabled = ShowParcelOwners,
                });
                RequestNextFrameRendering();
            }
            if (change.Property == ShowSelectionOutlinesProperty || change.Property == ShowSelectionBeamProperty)
            {
                DiagnosticsHub.Record("renderer", "Selection overlay changed.", new
                {
                    outlines = ShowSelectionOutlines,
                    beam = ShowSelectionBeam,
                });
                RequestNextFrameRendering();
            }
            if (change.Property == ShowReflectionProbeVolumesProperty)
            {
                DiagnosticsHub.Record("renderer", "Reflection probe volumes changed.", new
                {
                    enabled = ShowReflectionProbeVolumes,
                });
                RequestNextFrameRendering();
            }
            if (change.Property == ShowLightRadiusProperty)
            {
                DiagnosticsHub.Record("renderer", "Selection light radius changed.", new
                {
                    enabled = ShowLightRadius,
                });
                RequestNextFrameRendering();
            }
            if (change.Property == HighlightTransparentProperty)
            {
                DiagnosticsHub.Record("renderer", "Highlight transparent changed.", new
                {
                    enabled = HighlightTransparent,
                });
                RequestNextFrameRendering();
            }
            if (change.Property == ShowSunBeaconProperty || change.Property == ShowMoonBeaconProperty)
            {
                DiagnosticsHub.Record("renderer", "Sky beacon changed.", new
                {
                    sun = ShowSunBeacon,
                    moon = ShowMoonBeacon,
                });
                RequestNextFrameRendering();
            }
            if (change.Property == ShowHiddenSelectionProperty)
            {
                DiagnosticsHub.Record("renderer", "Hidden selection pass changed.", new
                {
                    enabled = ShowHiddenSelection,
                });
                RequestNextFrameRendering();
            }
            if (change.Property == AvatarImpostorsProperty)
            {
                SetImpostors(AvatarImpostors, DefaultImpostorLimit, DefaultImpostorMinimumDistance);
                RequestNextFrameRendering();
            }
            if (change.Property == TonemapProperty)
            {
                SetTonemap(Tonemap, 1, 1f, 0.7f);
                RequestNextFrameRendering();
            }
            if (change.Property == AntiAliasingModeProperty)
            {
                _antiAliasingMode = Math.Clamp(AntiAliasingMode, 0, 2);
                DiagnosticsHub.Record("renderer", "Anti-aliasing mode changed.", new
                {
                    mode = (WorldAntiAliasing)_antiAliasingMode,
                });
                RequestNextFrameRendering();
            }
            if (change.Property == DepthOfFieldProperty)
            {
                SetDepthOfFieldEnabled(DepthOfField);
            }
            if (change.Property == CasSharpnessProperty)
            {
                SetCasSharpness((float)CasSharpness);
            }
            if (change.Property == JellyAvatarsProperty)
            {
                // The jelly set changes the avatar fragments themselves (attachments hidden, flat body),
                // so the remote overlay must rebuild; the fragment cache's filter revision folds in
                // _jellyAvatarsRevision and drops the stale fragments on the next build.
                _jellyAvatarsRevision++;
                RequestNextFrameRendering();
            }
            if (change.Property == HiddenAvatarsProperty)
            {
                // Blocked residents disappear from the overlay/proxy/dynamic meshes; share the avatar
                // filter revision so fragments and both mesh gates rebuild.
                _jellyAvatarsRevision++;
                RequestNextFrameRendering();
            }
            if (change.Property == HiddenObjectsProperty)
            {
                // Derender changes which prims the static/dynamic builders may include. The per-cell
                // cache keys do not include the hidden set, so drop it and cancel any in-flight build
                // that could otherwise land with the old set and mark the revision fresh.
                _staticCellCache.Reset();
                CancelMeshBuild();
                if (HiddenObjects is { } hiddenObjects)
                {
                    RemoveSelectedRoots("derendered", hiddenObjects.Contains);
                }

                RequestNextFrameRendering();
            }
            if (change.Property == ShowNameTagsProperty || change.Property == NameTagDirectoryProperty)
            {
                // Apply the preference and name edits immediately instead of on the next roster tick.
                RequestNextFrameRendering();
            }
            if (change.Property == DynamicRenderResolutionProperty)
            {
                _dynamicRenderScale = 1.0;
                _dynamicFrameMilliseconds = 0;
                _dynamicStageMilliseconds = 0;
                _nextDynamicScaleAdjustmentTimestamp = 0;
                RequestNextFrameRendering();
            }
            if (change.Property == SceneProperty
                || change.Property == CameraProperty
                || change.Property == QualityLevelProperty
                || change.Property == DrawDistanceProperty
                || change.Property == VolumeLodFactorProperty)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    QueueMeshBuild();
                    QueueFlexibleMeshBuild();
                    QueueAvatarMeshBuild();
                    QueueRemoteAvatarMeshBuild();
                    RequestNextFrameRendering();
                });
            }
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _isAttached = true;
            _animationFrameGeneration++;
            _animationFramePending = false;
            _renderTimer.Start();
            if (_renderPumpEnabled == true)
            {
                _renderPumpTimer.Start();
            }

            // Diagnose a never-attaching OpenGL surface (locked/remote desktop, driver restart): the
            // status line only says "3D initializing", so record the render-loop state once after 10 s.
            if (_initializationWatchdog is null)
            {
                _initializationWatchdog = new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromSeconds(10),
                };
                _initializationWatchdog.Tick += (_, _) =>
                {
                    _initializationWatchdog?.Stop();
                    if (RenderedFrameCount == 0)
                    {
                        DiagnosticsHub.Record("renderer", "The OpenGL surface has not rendered a frame.", FrameLoopDiagnostics);
                    }
                };
            }

            _initializationWatchdog.Start();
            Dispatcher.UIThread.Post(UpdateFrameScheduling, DispatcherPriority.Loaded);
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _renderTimer.Stop();
            _renderPumpTimer.Stop();
            _initializationWatchdog?.Stop();
            _isAttached = false;
            _animationFrameGeneration++;
            _animationFramePending = false;
            EndCameraDrag();
            CancelMeshBuild();
            base.OnDetachedFromVisualTree(e);
        }

        bool ICustomHitTest.HitTest(Point point)
        {
            // Avalonia's composition hit testing is draw-list driven. OpenGL content is rendered through a
            // child composition surface, so this control has no draw list of its own and every press used to
            // fall through to the tab's background grid: real mouse clicks, drags and wheel input never
            // reached the viewport (synthetic diagnostics input bypassed hit testing, which hid the bug).
            // Claiming the full bounds restores normal mouse interaction.
            return new Rect(Bounds.Size).Contains(point);
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var point = e.GetCurrentPoint(this);
            DiagnosticPointer("Pointer press.", point.Position, e);
            Focus();
            var button = point.Properties.PointerUpdateKind switch
            {
                PointerUpdateKind.LeftButtonPressed => "left",
                PointerUpdateKind.RightButtonPressed => "right",
                PointerUpdateKind.MiddleButtonPressed => "middle",
                _ => null,
            };
            if (button is null)
            {
                return;
            }

            if (string.Equals(button, "left", StringComparison.Ordinal)
                && e.ClickCount >= 2
                && TryHandleDoubleClickNavigation(point.Position, e.KeyModifiers))
            {
                // walk_to/teleport_to consume the second click (LLViewerInput::handleMouse's
                // double_click_sp branch); the first click already ran its normal action.
                e.Handled = true;
                return;
            }

            BeginPointerInteraction(point.Position, button, e.KeyModifiers);
            if (_cameraDragMode != CameraDragMode.None || _scriptMouseButtonDown || _objectGrabActive || _manipulatorDragActive || _rectSelectTracking)
            {
                // The script click, the grab, the manipulator drag and the rectangle drag have no
                // camera drag; capture so the release edge arrives even when the cursor leaves the
                // viewport before the button is let go.
                e.Pointer.Capture(this);
            }
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (UpdateRectangleSelection(e.GetPosition(this), e.KeyModifiers))
            {
                // The build select drag owns the pointer: no hover cursor, manipulator hover or
                // camera steering while the rectangle is up.
                e.Handled = true;
                return;
            }

            if (_manipulatorDragActive)
            {
                UpdateManipulatorDrag(e.GetPosition(this));
                e.Handled = true;
                return;
            }

            if (_objectGrabActive && _mouselookMode == false)
            {
                // Third-person grab: the object follows the pointer; the camera stays put.
                if (ReferenceEquals(e.Pointer.Captured, this) == false)
                {
                    e.Pointer.Capture(this);
                }

                UpdateObjectGrab(e.GetPosition(this));
                e.Handled = true;
                return;
            }

            if (_mouselookMode)
            {
                var altHeld = (e.KeyModifiers & KeyModifiers.Alt) != 0;
                if (altHeld != _mouselookAltGrabHeld)
                {
                    _mouselookAltGrabHeld = altHeld;
                    DiagnosticsHub.Record("pointer",
                        altHeld ? "Mouselook Alt grab armed." : "Mouselook Alt grab released.",
                        new { mouselook = true });
                }

                if (altHeld || (_mouselookAltGrabSession && _objectGrabActive))
                {
                    // The grab tool replaces the gun's view rotation while Alt is held
                    // (LLToolCompGun::handleHover): the pointer aims freely, and only an active grab
                    // consumes deltas (LLToolGrabBase recentres the hidden cursor each update).
                    if (ReferenceEquals(e.Pointer.Captured, this) == false)
                    {
                        e.Pointer.Capture(this);
                        _mouselookPointer = e.Pointer;
                    }

                    if (_objectGrabActive)
                    {
                        if (MouselookPointer.IsSupported && MouselookPointer.TryGetCursorPosition(out var grabCursor))
                        {
                            if (_mouselookCursorOrigin is { } origin)
                            {
                                var grabDx = (float)(grabCursor.X - origin.X);
                                var grabDy = (float)(grabCursor.Y - origin.Y);
                                if (grabDx != 0 || grabDy != 0)
                                {
                                    ApplyObjectGrabDelta(grabDx, grabDy);
                                }
                            }

                            _mouselookCursorOrigin = grabCursor;
                            _mouselookLastPoint = null;
                            if (TryGetMouselookWarpTarget(out var grabCenter) && MouselookPointer.Warp(grabCenter))
                            {
                                _mouselookCursorOrigin = grabCenter;
                            }
                        }
                        else
                        {
                            var grabPosition = e.GetPosition(this);
                            if (_mouselookLastPoint is { } grabLast)
                            {
                                var grabDx = (float)(grabPosition.X - grabLast.X);
                                var grabDy = (float)(grabPosition.Y - grabLast.Y);
                                if (grabDx != 0 || grabDy != 0)
                                {
                                    ApplyObjectGrabDelta(grabDx, grabDy);
                                }
                            }

                            _mouselookLastPoint = grabPosition;
                        }
                    }
                    else
                    {
                        // Drop the look baseline so resuming the gun re-seeds it and recentres,
                        // instead of jumping by the distance the pointer travelled while aiming.
                        _mouselookCursorOrigin = null;
                        _mouselookLastPoint = null;
                    }

                    e.Handled = true;
                    return;
                }

                var lookPosition = e.GetPosition(this);
                if (ReferenceEquals(e.Pointer.Captured, this) == false)
                {
                    // Keep receiving motion when the hidden cursor leaves the window bounds.
                    e.Pointer.Capture(this);
                    _mouselookPointer = e.Pointer;
                }

                if (MouselookPointer.IsSupported && MouselookPointer.TryGetCursorPosition(out var cursor))
                {
                    // Windows path: read the physical cursor so the look never stalls at a screen edge.
                    // The official viewer consumes raw WM_INPUT deltas and recentres the cursor
                    // (llviewerwindow.cpp:3548-3585, 4151-4170); here the recenter event itself reads as
                    // a zero delta because the origin is the exact screen point we warped to.
                    if (_mouselookCursorOrigin is { } origin)
                    {
                        var rawDx = (float)(cursor.X - origin.X);
                        var rawDy = (float)(cursor.Y - origin.Y);
                        if (rawDx != 0 || rawDy != 0)
                        {
                            MouselookLookRequested?.Invoke(this, new WorldMouselookLookRequest(rawDx, rawDy));
                            if (_objectGrabActive)
                            {
                                // The mouselook grab tool uses the same raw motion that turns the view.
                                ApplyObjectGrabDelta(rawDx, rawDy);
                            }
                        }
                    }

                    _mouselookCursorOrigin = cursor;
                    _mouselookLastPoint = null;
                    if (TryGetMouselookWarpTarget(out var center) && MouselookPointer.Warp(center))
                    {
                        _mouselookCursorOrigin = center;
                    }

                    e.Handled = true;
                    return;
                }

                if (_mouselookLastPoint is { } lastLook)
                {
                    var dx = (float)(lookPosition.X - lastLook.X);
                    var dy = (float)(lookPosition.Y - lastLook.Y);
                    if (dx != 0 || dy != 0)
                    {
                        MouselookLookRequested?.Invoke(this, new WorldMouselookLookRequest(dx, dy));
                        if (_objectGrabActive)
                        {
                            ApplyObjectGrabDelta(dx, dy);
                        }
                    }
                }

                _mouselookLastPoint = lookPosition;
                e.Handled = true;
                return;
            }

            if (_flycamMode)
            {
                var lookPosition = e.GetPosition(this);
                if (ReferenceEquals(e.Pointer.Captured, this) == false)
                {
                    e.Pointer.Capture(this);
                }

                if (_flycamLastPoint is { } lastLook)
                {
                    var dx = (float)(lookPosition.X - lastLook.X);
                    var dy = (float)(lookPosition.Y - lastLook.Y);
                    if (dx != 0 || dy != 0)
                    {
                        FlycamLookRequested?.Invoke(this, new WorldMouselookLookRequest(dx, dy));
                    }
                }

                _flycamLastPoint = lookPosition;
                e.Handled = true;
                return;
            }

            if (_cameraDragMode == CameraDragMode.None)
            {
                if (_grabFailureCursorShown)
                {
                    // The grab tool still owns the pointer until release and keeps the NO cursor.
                    e.Handled = true;
                    return;
                }

                // The move axes own the hover while the pointer is over one of their hotspots.
                if (ManipulatorEnabled && UpdateManipulatorHover(e.GetPosition(this)))
                {
                    e.Handled = true;
                    return;
                }

                // The viewer's hover feedback: hand over touchable/click-action objects, grab over
                // physical movable ones (LLToolPie::handleHover).
                UpdateHoverCursor(e.GetPosition(this));
                // A hovering mouse proves the viewport's hit testing works; record a throttled sample so
                // input-routing problems can be told apart from picking problems.
                var now = Environment.TickCount64;
                if (now - _lastPointerHoverRecordTimestamp >= 1000)
                {
                    _lastPointerHoverRecordTimestamp = now;
                    DiagnosticPointer("Pointer hover.", e.GetPosition(this), e);
                }

                return;
            }

            DragCameraTo(e.GetPosition(this), e.KeyModifiers);
            e.Handled = true;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            DiagnosticPointer("Pointer release.", e.GetPosition(this), e);
            if (HandlePointerRelease(e.InitialPressMouseButton, e.GetPosition(this), e.KeyModifiers))
            {
                e.Pointer.Capture(null);
                e.Handled = true;
            }
        }

        /// <summary>
        /// Shared release handling for real and diagnostics-injected releases: ends a rectangle drag,
        /// ends a grab (ObjectDeGrab is raised through <see cref="ObjectGrabEnded"/>), completes a
        /// script click and ends a camera drag. Returns true when the release was consumed.
        /// </summary>
        private bool HandlePointerRelease(
            MouseButton initialPressButton,
            Point? position = null,
            KeyModifiers modifiers = KeyModifiers.None)
        {
            if (initialPressButton == MouseButton.Left && _rectSelectTracking)
            {
                EndRectangleSelection(position ?? _rectSelectCurrent, modifiers);
                return true;
            }

            if (initialPressButton == MouseButton.Right && _cameraDragForwardHeld)
            {
                _cameraDragForwardHeld = false;
                CameraDragForwardRequested?.Invoke(this, new WorldCameraDragForwardRequest(false));
                DiagnosticsHub.Record("pointer", "Camera drag forward released.", new { active = false });
                return true;
            }

            if (_manipulatorDragActive)
            {
                return EndManipulatorDrag();
            }

            if (_objectGrabActive)
            {
                // This release is the touch: ObjectDeGrab ends the grab and tells scripts they were clicked.
                EndObjectGrabInteraction();
                return true;
            }

            if (_scriptMouseButtonDown && initialPressButton == MouseButton.Left)
            {
                _scriptMouseButtonDown = false;
                // The official key-up handler asks leftButtonGrabbed() again, so a script that dropped the
                // control mid-click receives no up edge from the viewer either (llviewerinput.cpp:952-961).
                if (ScriptLeftButtonGrabbed?.Invoke(_mouselookMode) == true)
                {
                    ScriptMouseButtonRequested?.Invoke(this, new WorldScriptMouseButtonRequest(false));
                }

                return true;
            }

            if (_grabFailureCursorShown)
            {
                _grabFailureCursorShown = false;
                _hoverCursor = StandardCursorType.Arrow;
                UpdateLookCursor();
                return true;
            }

            if (_cameraDragMode == CameraDragMode.None)
            {
                return false;
            }

            EndCameraDrag();
            return true;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            // A capture lost before the release (window deactivated, pointer stolen) never delivers the
            // physical button-up; drop the click/grab state instead of holding a phantom press.
            _scriptMouseButtonDown = false;
            _grabFailureCursorShown = false;
            CancelRectangleSelection();
            CancelManipulatorDrag("pointer-capture-lost");
            EndObjectGrabInteraction();
            if (_mouselookMode)
            {
                // The hidden cursor left the window; the next motion event recaptures and restarts from
                // a fresh reference point instead of applying a large jump.
                _mouselookPointer = null;
                _mouselookLastPoint = null;
                _mouselookCursorOrigin = null;
                _mouselookAltGrabHeld = false;
                _mouselookAltGrabSession = false;
            }

            if (_flycamMode)
            {
                _flycamLastPoint = null;
            }

            EndCameraDrag();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key == Key.Escape)
            {
                CancelRectangleSelection();
                EndCameraDrag();
                _focusObjectId = Guid.Empty;
                Camera?.ResetView();
                RequestNextFrameRendering();
                e.Handled = true;
            }
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            DiagnosticPointer("Pointer wheel.", e.GetPosition(this), e, e.Delta.ToString());
            HandleWheel(e.Delta.Y, e.KeyModifiers);
            e.Handled = true;
        }

        /// <summary>
        /// Applies a wheel notch in every camera mode. Shift/Ctrl+wheel tweak the rear-view vertical
        /// offsets (llagentcamera.cpp:2190-2202); otherwise each notch scales the follow distance by
        /// 2^0.25, wheel-up zooms in, and turning in at the minimum distance enters mouselook
        /// (llagentcamera.cpp:1021-1025). The flycam instead changes its own field of view, and
        /// mouselook has no wheel action at all.
        /// </summary>
        private void HandleWheel(double deltaY, KeyModifiers modifiers)
        {
            var notches = (float)deltaY;
            if (_mouselookMode)
            {
                // The official mouselook has no wheel zoom or offset tweaks.
            }
            else if (_flycamMode)
            {
                // Flycam preempts the third-person zoom paths: the wheel changes the flycam's own
                // view angle instead (llagentcamera.cpp:2165-2180; 0.9 per scroll-up notch).
                if (notches != 0f && Camera is { } flycamCamera)
                {
                    flycamCamera.ZoomFlycamFieldOfView(MathF.Pow(0.9f, notches));
                    DiagnosticsHub.Record("viewer", "Flycam wheel zoom.", new
                    {
                        notches,
                        fieldOfViewDegrees = flycamCamera.FlycamFieldOfView * (180f / MathF.PI),
                    });
                }
            }
            else if ((modifiers & KeyModifiers.Shift) != 0)
            {
                Camera?.AdjustFocusHeight(-0.1f * notches);
            }
            else if ((modifiers & KeyModifiers.Control) != 0)
            {
                Camera?.AdjustCameraHeight(-0.1f * notches);
            }
            else if (Camera?.WheelZoom(notches) == true)
            {
                MouselookZoomInRequested?.Invoke(this, EventArgs.Empty);
            }

            RequestNextFrameRendering();
        }

        /// <summary>
        /// Records a pointer event sample. Presses, releases and wheel notches are recorded unconditionally;
        /// hover moves are throttled by the caller. Seeing no records at all while clicking means the event
        /// never reached the viewport (hit testing or routing), not that picking failed.
        /// </summary>
        private void DiagnosticPointer(string message, Point position, PointerEventArgs e, string? detail = null)
        {
            DiagnosticsHub.Record("pointer", message, new
            {
                x = Math.Round(position.X, 1),
                y = Math.Round(position.Y, 1),
                pointerType = e.Pointer.Type.ToString(),
                source = e.Source?.GetType().Name,
                detail,
            });
        }

        protected override void OnOpenGlInit(GlInterface gl)
        {
            try
            {
                _api = new OpenGlApi(gl);
                // A fresh context has unknown state; the first SetCullFace must upload.
                _cullFaceEnabled = null;
                var extensions = _api.GetExtensions() ?? string.Empty;
                _anisotropicFilteringSupported = extensions.Contains("GL_EXT_texture_filter_anisotropic", StringComparison.Ordinal);
                if (_api.GetString is { } getString
                    && getString(OpenGlApi.Renderer) is var rendererPointer
                    && rendererPointer != IntPtr.Zero)
                {
                    _rendererName = Marshal.PtrToStringAnsi(rendererPointer) ?? string.Empty;
                }
                _graphicsMemory = GraphicsMemoryQuery.Query(_rendererName);
                if (AutoQuality == true)
                {
                    QualityLevel = SelectAutoQuality(_rendererName, _graphicsMemory?.BudgetBytes);
                }
                WorldTextureCompressionSupport.BcAvailable = _api.CompressedTexImage2D is not null
                    && (extensions.Contains("GL_EXT_texture_compression_s3tc", StringComparison.Ordinal)
                        || extensions.Contains("GL_NV_texture_compression_s3tc", StringComparison.Ordinal)
                        || extensions.Contains("GL_ANGLE_texture_compression_dxt5", StringComparison.Ordinal));
                InitializeGpuTiming(_api, extensions);
                InitializeResources(_api, gl);
                PostRendererReady($"OpenGL {GlVersion}");
                QueueMeshBuild();
                QueueFlexibleMeshBuild();
                QueueAvatarMeshBuild();
                QueueRemoteAvatarMeshBuild();
                RequestNextFrameRendering();
            }
            catch (Exception exception)
            {
                WorldTextureCompressionSupport.BcAvailable = false;
                PostRendererFailure("3D unavailable", $"OpenGL initialization failed: {exception.Message}");
                Trace.TraceError($"3D initialization failed: {exception}");
            }
        }

        protected override void OnOpenGlRender(GlInterface gl, int framebuffer)
        {
            try
            {
                OnOpenGlRenderCore(gl, framebuffer);
            }
            catch (Exception exception)
            {
                // Avalonia stops calling the render callback after an exception; surface the cause
                // through the diagnostics event stream and the trace log instead of a silent freeze.
                DiagnosticsHub.Record("renderer", "OpenGL render failed.", new
                {
                    exception = exception.GetType().Name,
                    message = exception.Message,
                    stack = exception.StackTrace,
                });
                Trace.TraceError($"OpenGL render failed: {exception}");
                throw;
            }
        }

        private void OnOpenGlRenderCore(GlInterface gl, int framebuffer)
        {
            var api = _api;
            if (api is null || InitializationError is not null)
            {
                return;
            }

            ApplyGpuTimingRequest(api);
            ApplyPendingQualityTargetSizes(api);
            _gpuTimingFrame ^= 1;
            var renderAllocationStart = GC.GetAllocatedBytesForCurrentThread();
            var frameTimestamp = Stopwatch.GetTimestamp();
            if (_lastRenderEndTimestamp != 0)
            {
                var renderGapSeconds = Stopwatch.GetElapsedTime(_lastRenderEndTimestamp, frameTimestamp).TotalSeconds;
                if (renderGapSeconds >= 0 && renderGapSeconds < 5)
                {
                    _renderGapSeconds = (_renderGapSeconds * 0.8) + (renderGapSeconds * 0.2);
                }
            }
            var frameDelta = _lastFrameTimestamp == 0 ? 0 : (float)Stopwatch.GetElapsedTime(_lastFrameTimestamp, frameTimestamp).TotalSeconds;
            _lastFrameTimestamp = frameTimestamp;
            _lastFrameMilliseconds = frameDelta * 1000f;
            AdaptDynamicRenderScale(frameDelta, frameTimestamp);
            TrackFocusedObject();
            if (_flycamInput != WorldFlycamInput.None)
            {
                Camera?.ApplyFlycamInput(_flycamInput, frameDelta);
            }

            if (_cameraInput != WorldCameraInput.None)
            {
                Camera?.ApplyCameraInput(_cameraInput, frameDelta);
            }

            Camera?.Advance(frameDelta);
            // Viewer-side dead reckoning for moving prims (LLViewerObject::idleUpdate): the dynamic
            // mesh resolves their model transforms per draw, so this needs no scene revision bump.
            _movingInterpolatedObjects = Scene?.AdvanceMovingObjectMotion(
                frameDelta,
                id => _selectionRoots.ContainsKey(id)) ?? 0;
            QueueMeshBuild();
            QueueFlexibleMeshBuild();
            QueueAvatarMeshBuild();
            QueueRemoteAvatarMeshBuild();
            _shaderTimeSeconds = _timeFrozen == true
                ? _frozenTimeSeconds
                : (float)Stopwatch.GetElapsedTime(_renderStartTimestamp).TotalSeconds;
            // The refraction copy is made only in this frame's main scene pass; earlier mirror and
            // probe passes must not inherit the previous frame's active flag.
            _waterRefractionActive = false;
            _waterExclusionMaskValid = false;
            _waterExclusionMaskDraws = 0;
            _waterExclusionMaskTriangles = 0;
            var renderScaling = global::Avalonia.Controls.TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            var outputWidth = Math.Max(1, checked((int)Math.Round(Bounds.Width * renderScaling)));
            var outputHeight = Math.Max(1, checked((int)Math.Round(Bounds.Height * renderScaling)));
            var resolutionScale = DynamicRenderResolution == true
                ? _dynamicRenderScale
                : Math.Clamp(RenderResolutionScale, 0.5, 1.0);
            var pixelWidth = Math.Max(1, checked((int)Math.Round(outputWidth * resolutionScale)));
            var pixelHeight = Math.Max(1, checked((int)Math.Round(outputHeight * resolutionScale)));
            // Low quality renders straight to the backbuffer unless a reduced-resolution target is needed
            // for upscaling; the scene target exists for FXAA, bloom and resolution scaling.
            var needsSceneTarget = QualityLevel > 0 || resolutionScale < 0.999;
            var antiAliased = needsSceneTarget && EnsureSceneTarget(api, pixelWidth, pixelHeight);
            if (antiAliased == false && resolutionScale < 0.999)
            {
                // No scene target available: render at full output size rather than a corner viewport.
                pixelWidth = outputWidth;
                pixelHeight = outputHeight;
            }

            var renderFramebuffer = antiAliased == true ? checked((int)_sceneFramebuffer) : framebuffer;
            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)renderFramebuffer));
            api.Viewport(0, 0, pixelWidth, pixelHeight);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, 0);
            var cameraPose = Camera?.CapturePose()
                ?? WorldCamera.CalculateViewPose((new Vector3(128, 128, 25), Vector3.UnitX, 0, 0.27f, 15f));
            var frameAspectRatio = pixelWidth / (float)Math.Max(1, pixelHeight);
            _currentFieldOfView = WorldCamera.FieldOfViewForAspect(
                Camera?.CaptureFieldOfView() ?? WorldCamera.DefaultFieldOfView,
                frameAspectRatio);
            _underwater = WaterHeight is { } waterHeight && cameraPose.Eye.Z < waterHeight;
            api.ClearColor(
                _underwater ? _environmentWaterColor.X : 0.42f,
                _underwater ? _environmentWaterColor.Y : 0.62f,
                _underwater ? _environmentWaterColor.Z : 0.82f,
                1f);
            api.DepthMask(true);
            api.Clear(OpenGlApi.ColorBufferBit | OpenGlApi.DepthBufferBit);
            var renderCameraPosition = SecondLifeCoordinates.ToRenderPosition(cameraPose.Eye);
            var renderCameraFocus = SecondLifeCoordinates.ToRenderPosition(cameraPose.Focus);
            // Shadow and probe passes run before the main scene pass; they use this to decide whether a
            // remote avatar is currently represented by a billboard card from the main camera's view.
            _mainRenderCameraPosition = renderCameraPosition;
            _stageTimings = default;
            _modelTransforms.Clear();
            var stageStart = Stopwatch.GetTimestamp();
            BeginGpuStage(api, GpuStageSky);
            DrawSky(
                api,
                renderCameraPosition,
                renderCameraFocus,
                SecondLifeCoordinates.ToRenderPosition(cameraPose.Up),
                frameAspectRatio,
                _currentFieldOfView);
            EndGpuStage(api, GpuStageSky);
            _stageTimings = _stageTimings with { SkyMilliseconds = ElapsedStageMilliseconds(stageStart) };

            stageStart = Stopwatch.GetTimestamp();
            var meshUploadAllocStart = GC.GetAllocatedBytesForCurrentThread();
            BeginGpuStage(api, GpuStageMeshUpload);
            var staticBuild = _staticUpload is null ? Interlocked.Exchange(ref _pendingStaticBuild, null) : null;
            var staticUploadAllocStart = GC.GetAllocatedBytesForCurrentThread();
            if (staticBuild is not null)
            {
                if (staticBuild.WholeMesh is { } wholeMesh)
                {
                    BeginUploadMesh(api, wholeMesh);
                }
                else
                {
                    ApplyStaticBuild(api, staticBuild);
                }
            }
            _staticUploadAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - staticUploadAllocStart;
            var streamingUploadAllocStart = GC.GetAllocatedBytesForCurrentThread();
            ProcessUploadMesh(api);
            ProcessStaticCellUploads(api);
            _streamingUploadAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - streamingUploadAllocStart;
            var avatarMesh = Interlocked.Exchange(ref _pendingAvatarMesh, null);
            var selfAvatarUploadAllocStart = GC.GetAllocatedBytesForCurrentThread();
            if (avatarMesh is not null)
            {
                UploadAvatarMesh(api, avatarMesh);
            }
            _selfAvatarUploadAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - selfAvatarUploadAllocStart;
            var remoteAvatarMesh = Interlocked.Exchange(ref _pendingRemoteAvatarMesh, null);
            var remoteAvatarUploadAllocStart = GC.GetAllocatedBytesForCurrentThread();
            if (remoteAvatarMesh is not null)
            {
                UploadRemoteAvatarMesh(api, remoteAvatarMesh);
            }
            _remoteAvatarUploadAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - remoteAvatarUploadAllocStart;
            var flexibleMesh = Interlocked.Exchange(ref _pendingFlexibleMesh, null);
            var flexibleUploadAllocStart = GC.GetAllocatedBytesForCurrentThread();
            if (flexibleMesh is not null
                && (_frameHasFlexibleObjects
                    || _frameHasMovingObjects
                    || _frameHasAnimatedWornObjects))
            {
                UploadFlexibleMesh(api, flexibleMesh);
            }
            _flexibleUploadAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - flexibleUploadAllocStart;
            var skinPaletteAllocStart = GC.GetAllocatedBytesForCurrentThread();
            AdvanceSkinPalettes(api);
            _skinPaletteAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - skinPaletteAllocStart;
            var alphaModeAllocStart = GC.GetAllocatedBytesForCurrentThread();
            RefreshActiveBatchAlphaModes();
            _alphaModeAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - alphaModeAllocStart;
            var hudUploadAllocStart = GC.GetAllocatedBytesForCurrentThread();
            UpdateHudMesh(api, pixelWidth, pixelHeight);
            _hudMeshUploadAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - hudUploadAllocStart;
            EndGpuStage(api, GpuStageMeshUpload);
            _stageTimings = _stageTimings with { MeshUploadMilliseconds = ElapsedStageMilliseconds(stageStart) };
            _meshUploadAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - meshUploadAllocStart;

            stageStart = Stopwatch.GetTimestamp();
            BeginGpuStage(api, GpuStageTextureUpload);
            UploadPendingTextures(api);
            EndGpuStage(api, GpuStageTextureUpload);
            _stageTimings = _stageTimings with { TextureUploadMilliseconds = ElapsedStageMilliseconds(stageStart) };
            if ((_indexCount == 0 || _activeMesh is null)
                && _avatarIndexCount == 0
                && _remoteAvatarIndexCount == 0
                && _flexibleIndexCount == 0)
            {
                _visibleBatchCount = 0;
                Interlocked.Increment(ref _renderedFrames);
                stageStart = Stopwatch.GetTimestamp();
                BeginGpuStage(api, GpuStagePost);
                CompleteFrame(api, framebuffer, renderFramebuffer, antiAliased, pixelWidth, pixelHeight, outputWidth, outputHeight);
                EndGpuStage(api, GpuStagePost);
                _stageTimings = _stageTimings with { PostMilliseconds = ElapsedStageMilliseconds(stageStart) };
                stageStart = Stopwatch.GetTimestamp();
                BeginGpuStage(api, GpuStageHud);
                DrawHud(api, framebuffer, outputWidth, outputHeight);
                DrawNameTags(api, framebuffer, outputWidth, outputHeight, antiAliased);
                EndGpuStage(api, GpuStageHud);
                _stageTimings = _stageTimings with { HudMilliseconds = ElapsedStageMilliseconds(stageStart) };
                // Capture last: the diagnostics screenshot should show what the window shows,
                // including HUDs drawn over the resolved scene.
                CompletePendingCapture(api, framebuffer, outputWidth, outputHeight);
                RecordFrameTiming(frameDelta, frameTimestamp);
                return;
            }

            if (IsSettling == true)
            {
                // The settling cover hides the world anyway. Keep mesh builds, texture uploads and
                // animation running, but skip the several-hundred-millisecond draw/shadow passes so
                // loading gets the whole CPU and GPU.
                _visibleBatchCount = 0;
                Interlocked.Increment(ref _renderedFrames);
                stageStart = Stopwatch.GetTimestamp();
                BeginGpuStage(api, GpuStagePost);
                CompleteFrame(api, framebuffer, renderFramebuffer, antiAliased, pixelWidth, pixelHeight, outputWidth, outputHeight);
                EndGpuStage(api, GpuStagePost);
                _stageTimings = _stageTimings with { PostMilliseconds = ElapsedStageMilliseconds(stageStart) };
                CompletePendingCapture(api, framebuffer, outputWidth, outputHeight);
                RecordFrameTiming(frameDelta, frameTimestamp);
                return;
            }

            var drawDistance = GetDrawDistance();
            var effectsEnabled = QualityLevel > 0;
            if (Scene is { } sceneState)
            {
                var sceneFlags = sceneState.CaptureDynamicFlags();
                _frameHasMovingObjects = sceneFlags.HasMovingObjects;
                _frameHasFlexibleObjects = sceneFlags.HasFlexibleObjects;
                _frameHasAnimatedWornObjects = sceneFlags.HasAnimatedWornObjects;
            }
            else
            {
                _frameHasMovingObjects = false;
                _frameHasFlexibleObjects = false;
                _frameHasAnimatedWornObjects = false;
            }
            // Balanced captures one probe cubemap; High captures the pair. Low disables probes entirely.
            var maximumProbes = QualityLevel >= 2 ? 2 : 1;
            var viewProjection = CreateViewProjection(
                cameraPose,
                frameAspectRatio,
                drawDistance + 64f,
                _currentFieldOfView);
            _lastDrawDistance = drawDistance;
            _renderedViewProjection = viewProjection;
            // The camera's focus point (alt-zoom target / avatar focus) is the DoF subject distance;
            // DrawDepthOfField smooths it over the official 0.5 s transition.
            UpdateDepthOfFieldFocus(Vector3.Distance(renderCameraPosition, renderCameraFocus));
            var frustum = WorldFrustum.FromViewProjection(viewProjection);
            if (_activeMesh is not null && effectsEnabled)
            {
                stageStart = Stopwatch.GetTimestamp();
                BeginGpuStage(api, GpuStageProbeCapture);
                TryCaptureProbes(api, renderFramebuffer, pixelWidth, pixelHeight, drawDistance, _activeMesh.ReflectionProbes, maximumProbes);
                TryCaptureDefaultProbe(api, renderFramebuffer, pixelWidth, pixelHeight, drawDistance, renderCameraPosition);
                EndGpuStage(api, GpuStageProbeCapture);
                _stageTimings = _stageTimings with { ProbeCaptureMilliseconds = ElapsedStageMilliseconds(stageStart) };
                stageStart = Stopwatch.GetTimestamp();
                BeginGpuStage(api, GpuStageShadow);
                UpdateShadowMap(api, renderFramebuffer, pixelWidth, pixelHeight, drawDistance, renderCameraFocus);
                EndGpuStage(api, GpuStageShadow);
                _stageTimings = _stageTimings with { ShadowMilliseconds = ElapsedStageMilliseconds(stageStart) };
                stageStart = Stopwatch.GetTimestamp();
                BeginGpuStage(api, GpuStageSpotShadow);
                UpdateSpotShadowMaps(api, renderFramebuffer, pixelWidth, pixelHeight);
                EndGpuStage(api, GpuStageSpotShadow);
                _stageTimings = _stageTimings with { SpotShadowMilliseconds = ElapsedStageMilliseconds(stageStart) };
                if (QualityLevel >= 2)
                {
                    // Mirror probes re-render the scene into a reflection target; keep them on the High tier only.
                    stageStart = Stopwatch.GetTimestamp();
                    BeginGpuStage(api, GpuStageMirror);
                    UpdateMirrorReflection(
                        api,
                        renderFramebuffer,
                        pixelWidth,
                        pixelHeight,
                        renderCameraPosition,
                        renderCameraFocus,
                        SecondLifeCoordinates.ToRenderPosition(cameraPose.Up),
                        drawDistance,
                        _activeMesh.ReflectionProbes);
                    // Whole-scene planar water reflection shares the reflection stage window;
                    // it re-renders the above-water scene from a camera mirrored across the plane.
                    UpdateWaterReflection(
                        api,
                        renderFramebuffer,
                        pixelWidth,
                        pixelHeight,
                        renderCameraPosition,
                        renderCameraFocus,
                        drawDistance);
                    EndGpuStage(api, GpuStageMirror);
                    _stageTimings = _stageTimings with { MirrorMilliseconds = ElapsedStageMilliseconds(stageStart) };
                }
            }

            stageStart = Stopwatch.GetTimestamp();
            var sceneAllocStart = GC.GetAllocatedBytesForCurrentThread();
            BeginGpuStage(api, GpuStageScene);
            api.UseProgram(_program);
            api.Uniform1i(_debugViewLocation, _debugView);
            api.UniformMatrix4fv(_viewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.Uniform2f(_waterScreenTexelSizeLocation, 1f / Math.Max(pixelWidth, 1), 1f / Math.Max(pixelHeight, 1));
            api.Uniform2f(_waterClipLocation, 0f, 0f);
            api.Uniform2f(_cameraNearFarLocation, 0.1f, drawDistance + 64f);
            api.Uniform3f(_cameraPositionLocation, renderCameraPosition.X, renderCameraPosition.Y, renderCameraPosition.Z);
            SetAtmosphereUniforms(api, drawDistance);
            SetLightUniforms(api, _activeMesh?.Lights ?? Array.Empty<WorldPointLight>());
            SetSpotLightUniforms(api, _activeMesh?.SpotLights ?? Array.Empty<WorldSpotLight>());
            SetProbeUniforms(
                api,
                effectsEnabled ? _activeMesh?.ReflectionProbes ?? Array.Empty<WorldReflectionProbe>() : Array.Empty<WorldReflectionProbe>(),
                maximumProbes);
            SetEnvironmentMaps(api);
            SetShadowUniforms(api);
            SetSpotShadowUniforms(api);
            SetMirrorUniforms(api);
            CompletePendingImpostorBake(api, renderCameraPosition, renderCameraFocus, renderFramebuffer, pixelWidth, pixelHeight);
            UpdateImpostorBakes(api, renderCameraPosition, renderCameraFocus, renderFramebuffer, pixelWidth, pixelHeight);
            // Both bake paths bind the world program and upload their own framed projection; put the
            // main view projection back before the scene pass draws with it.
            api.UniformMatrix4fv(_viewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            _visibleBatchCount = DrawSceneBatches(
                api,
                renderCameraPosition,
                renderCameraFocus - renderCameraPosition,
                viewProjection,
                frustum,
                mainView: true,
                mainFramebuffer: renderFramebuffer,
                mainWidth: pixelWidth,
                mainHeight: pixelHeight);
            DrawImpostorBillboards(api, viewProjection, renderCameraPosition, renderCameraFocus);
            EndGpuStage(api, GpuStageScene);
            _stageTimings = _stageTimings with { SceneMilliseconds = ElapsedStageMilliseconds(stageStart) };
            _sceneAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - sceneAllocStart;

            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            SetCullFace(api, true);
            stageStart = Stopwatch.GetTimestamp();
            var particleAllocStart = GC.GetAllocatedBytesForCurrentThread();
            BeginGpuStage(api, GpuStageParticles);
            var now = Stopwatch.GetTimestamp();
            var particleDelta = _timeFrozen == true
                ? 0
                : _lastParticleTimestamp == 0
                    ? 0
                    : (float)Stopwatch.GetElapsedTime(_lastParticleTimestamp, now).TotalSeconds;
            _lastParticleTimestamp = now;
            var particleUpdateStart = Stopwatch.GetTimestamp();
            if (_particlesEnabled == true)
            {
                _particles.Update(particleDelta, Scene?.GetWind() ?? WorldWindField.Default, Scene?.GetRegionWinds());
                var particleUpdateEnd = Stopwatch.GetTimestamp();
                _particleUpdateMilliseconds = Stopwatch.GetElapsedTime(particleUpdateStart, particleUpdateEnd).TotalMilliseconds;
                DrawParticles(api, renderCameraPosition, renderCameraFocus, drawDistance + 32f);
                _particleDrawMilliseconds = Stopwatch.GetElapsedTime(particleUpdateEnd).TotalMilliseconds;
                // Received ViewerEffect trails share the particle stage and draw distance; the frozen
                // clock passes delta 0 so a deterministic capture keeps them static.
                DrawViewerEffects(api, viewProjection, renderCameraPosition, drawDistance + 32f, particleDelta);
            }
            else
            {
                _particleUpdateMilliseconds = 0;
                _particleDrawMilliseconds = 0;
            }

            EndGpuStage(api, GpuStageParticles);
            _stageTimings = _stageTimings with { ParticleMilliseconds = ElapsedStageMilliseconds(stageStart) };
            _particleAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - particleAllocStart;
            // Parcel ban/pass lines draw on the scene depth buffer after the world and particles,
            // like LLViewerParcelMgr::renderCollisionSegments in the main pipeline pass.
            var banLineAgent = Scene?.CaptureSelfAvatarPresentation().Pose?.Position
                ?? SecondLifeCoordinates.ToSecondLifePosition(renderCameraPosition);
            DrawBanLines(api, viewProjection, banLineAgent);
            // Parcel boundary ribbons (ShowPropertyLines) follow the terrain and are depth-tested by
            // the finished scene, like LLViewerParcelOverlay::renderPropertyLines.
            DrawParcelPropertyLines(api, viewProjection, renderCameraPosition, renderCameraFocus);
            // Selection silhouettes draw on the finished depth buffer, after the scene and particles.
            DrawSelectionHighlight(api, viewProjection, renderCameraPosition);
            // Selected prims with a local light show its radius while the build tool is active.
            DrawSelectionLightRadius(api, viewProjection);
            // The in-progress rectangle highlight uses its own cached mesh and the official light-blue
            // (red while subtracting) silhouette colour.
            DrawRectangleSelectionHighlight(api, viewProjection, renderCameraPosition);
            // Beacons-window Highlights mode fills matching faces with the official 50%-alpha red.
            DrawCategoryHighlights(api, viewProjection, renderCameraPosition);
            // Select Face fills the selected texture entries with the official 50%-alpha white.
            DrawFaceHighlights(api, viewProjection);
            // The build move axes sit above the selection silhouette.
            DrawMoveManipulator(api, viewProjection, renderCameraPosition);
            // The grab tractor beam streams from the hand to the grabbed object on the same depth buffer.
            DrawSelectionBeam(api, viewProjection, renderCameraPosition, renderCameraFocus);
            // Debug beacons (pathfinding/Beacons overlays) draw on the scene depth like
            // LLViewerObjectList::renderObjectBeacons: a faint depth-disabled long cross plus the
            // depth-tested crisp cross and cube.
            DrawDebugBeacons(api, viewProjection, renderCameraPosition, pixelHeight, drawDistance);
            // Beacons window "Show direction to: Sun/Moon" markers (LLSky::addSunMoonBeacons).
            DrawSkyBeacons(api, viewProjection, renderCameraPosition, pixelHeight);
            // View > Show Reflection Probe Volumes: oriented influence boxes (RenderReflectionProbeVolumes).
            DrawReflectionProbeVolumes(api, viewProjection, renderCameraPosition, pixelHeight);
            // The walk_to destination dot is a HUD overlay: pixel-sized, depth test off (LLHUDObject).
            DrawNavigateMarker(api, viewProjection, renderCameraPosition, renderCameraFocus, pixelHeight);
            Interlocked.Increment(ref _renderedFrames);
            stageStart = Stopwatch.GetTimestamp();
            BeginGpuStage(api, GpuStagePost);
            CompleteFrame(api, framebuffer, renderFramebuffer, antiAliased, pixelWidth, pixelHeight, outputWidth, outputHeight);
            EndGpuStage(api, GpuStagePost);
            _stageTimings = _stageTimings with { PostMilliseconds = ElapsedStageMilliseconds(stageStart) };
            stageStart = Stopwatch.GetTimestamp();
            var hudAllocStart = GC.GetAllocatedBytesForCurrentThread();
            BeginGpuStage(api, GpuStageHud);
            DrawHud(api, framebuffer, outputWidth, outputHeight);
            DrawNameTags(api, framebuffer, outputWidth, outputHeight, antiAliased);
            // The selection rectangle is a UI overlay drawn last, like LLToolSelectRect::draw.
            DrawRectangleSelectionOverlay(api, framebuffer, outputWidth, outputHeight);
            EndGpuStage(api, GpuStageHud);
            _stageTimings = _stageTimings with { HudMilliseconds = ElapsedStageMilliseconds(stageStart) };
            _hudAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - hudAllocStart;
            // Capture last so the diagnostics screenshot includes the HUD pass.
            CompletePendingCapture(api, framebuffer, outputWidth, outputHeight);
            var renderAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - renderAllocationStart;
            RecordFrameTiming(frameDelta, frameTimestamp, renderAllocatedBytes);
            _renderAllocatedBytesPerFrame = (_renderAllocatedBytesPerFrame * 0.9) + (renderAllocatedBytes * 0.1);
        }

        private static double ElapsedStageMilliseconds(long startTimestamp)
        {
            return Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
        }

        /// <summary>
        /// Rebuild cadence for an animated avatar overlay. Animation close to the camera keeps 20 Hz; flexible
        /// attachments that are only present farther away rebuild at 10 or 5 Hz. The flexible simulator clamps
        /// its frame step to 0.2 s, so even the slowest tier keeps the simulation stable.
        /// </summary>
        public static double SelectAnimatedOverlayRebuildSeconds(bool hasAnimatedObjects, float nearestAnimatedDistance)
        {
            if (hasAnimatedObjects == false || nearestAnimatedDistance <= 8f)
            {
                return AvatarFlexibleRebuildSeconds;
            }

            return nearestAnimatedDistance <= 24f ? 0.1 : 0.2;
        }

        /// <summary>
        /// GPU timer queries can serialize some drivers, so they stay off unless explicitly requested by a
        /// benchmark or profiling run.
        /// </summary>
        private static bool GpuTimingEnabled =>
            string.Equals(Environment.GetEnvironmentVariable("LIBFOPSLOP_GPU_TIMING"), "1", StringComparison.Ordinal);

        private void InitializeGpuTiming(OpenGlApi api, string extensions)
        {
            _gpuTimingExtensions = extensions;
            _gpuTimingEnabledState = _gpuTimingRequested;
            DeleteGpuTimingQueries(api);
            Array.Fill(_gpuStageMilliseconds, -1);
            _gpuTimingSupported = _gpuTimingRequested
                && api.QueryGen is not null
                && api.QueryDelete is not null
                && api.QueryBegin is not null
                && api.QueryEnd is not null
                && api.QueryResultRead is not null
                && extensions.Contains("EXT_disjoint_timer_query", StringComparison.Ordinal);
            _gpuTimingUsingExt = api.GenQueriesExt is not null
                && api.BeginQueryExt is not null
                && api.EndQueryExt is not null
                && api.GetQueryObjectuivExt is not null;
            _gpuTimingApiList = $"gen={(api.GenQueries is not null)}/ext{(api.GenQueriesExt is not null)},"
                + $"begin={(api.BeginQuery is not null)}/ext{(api.BeginQueryExt is not null)},"
                + $"end={(api.EndQuery is not null)}/ext{(api.EndQueryExt is not null)},"
                + $"read={(api.GetQueryObjectuiv is not null)}/ext{(api.GetQueryObjectuivExt is not null)}";
            Interlocked.Exchange(ref _gpuTimingBegins, 0);
            Interlocked.Exchange(ref _gpuTimingResults, 0);
            _gpuTimingGenError = 0;
            _gpuTimingFirstQuery = 0;
            if (_gpuTimingSupported == false)
            {
                return;
            }

            try
            {
                for (var index = 0; index < _gpuTimingQueries.Length; index++)
                {
                    api.QueryGen!(1, out var query);
                    if (index == 0)
                    {
                        _gpuTimingFirstQuery = query;
                    }

                    _gpuTimingQueries[index] = query;
                }

                if (api.GetError is not null)
                {
                    _gpuTimingGenError = api.GetError();
                }
            }
            catch (Exception exception) when (exception is NotSupportedException or EntryPointNotFoundException)
            {
                DeleteGpuTimingQueries(api);
                _gpuTimingSupported = false;
            }
        }

        private void DeleteGpuTimingQueries(OpenGlApi api)
        {
            _gpuTimingSupported = false;
            Array.Clear(_gpuTimingPending);
            Array.Clear(_gpuTimingActive);
            if (api.QueryDelete is null)
            {
                return;
            }

            for (var index = 0; index < _gpuTimingQueries.Length; index++)
            {
                if (_gpuTimingQueries[index] == 0)
                {
                    continue;
                }

                var query = _gpuTimingQueries[index];
                api.QueryDelete(1, ref query);
                _gpuTimingQueries[index] = 0;
            }
        }

        /// <summary>
        /// Applies a runtime GPU-timing toggle at the start of a render pass, where the GL context is
        /// current. Query objects cannot be created or deleted from the diagnostics thread.
        /// </summary>
        private void ApplyGpuTimingRequest(OpenGlApi api)
        {
            if (_gpuTimingRequested == _gpuTimingEnabledState)
            {
                return;
            }

            if (_gpuTimingRequested)
            {
                InitializeGpuTiming(api, _gpuTimingExtensions);
            }
            else
            {
                _gpuTimingEnabledState = false;
                DeleteGpuTimingQueries(api);
                Array.Fill(_gpuStageMilliseconds, -1);
            }
        }

        /// <summary>
        /// Starts a GPU timer for a stage. Each stage has two query objects; if the previous use of this
        /// slot has not produced a result yet, the stage is left untimed for this frame rather than stalling.
        /// </summary>
        private void BeginGpuStage(OpenGlApi api, int stage)
        {
            if (_gpuTimingSupported == false || _gpuTimingActive[stage] == true)
            {
                return;
            }

            var index = (stage * 2) + _gpuTimingFrame;
            if (_gpuTimingPending[index] == true)
            {
                api.QueryResultRead!(_gpuTimingQueries[index], OpenGlApi.QueryResultAvailable, out var available);
                if (available == 0)
                {
                    return;
                }

                api.QueryResultRead!(_gpuTimingQueries[index], OpenGlApi.QueryResult, out var nanoseconds);
                var milliseconds = nanoseconds / 1_000_000.0;
                _gpuStageMilliseconds[stage] = milliseconds;
                _gpuStageTotals[stage] += milliseconds;
                _gpuStageSamples[stage]++;
                _gpuTimingPending[index] = false;
                Interlocked.Increment(ref _gpuTimingResults);
            }

            api.QueryBegin!(OpenGlApi.TimeElapsed, _gpuTimingQueries[index]);
            Interlocked.Increment(ref _gpuTimingBegins);
            _gpuTimingPending[index] = true;
            _gpuTimingActive[stage] = true;
        }

        private void EndGpuStage(OpenGlApi api, int stage)
        {
            if (_gpuTimingActive[stage] == false)
            {
                return;
            }

            _gpuTimingActive[stage] = false;
            api.QueryEnd!(OpenGlApi.TimeElapsed);
        }

        private void RecordFrameTiming(float frameDelta, long frameTimestamp, long allocatedBytes = 0)
        {
            var renderMilliseconds = Stopwatch.GetElapsedTime(frameTimestamp).TotalMilliseconds;
            var frameMilliseconds = frameDelta * 1000.0;
            _frameTimer.Record(frameMilliseconds, renderMilliseconds);
            RecordFrameTimeline(frameMilliseconds, renderMilliseconds, allocatedBytes);
            _stageTotals = AddStages(_stageTotals, _stageTimings);
            _stageTotalSamples = Math.Min(_stageTotalSamples + 1, 1_000_000);
            RecordFrameHitch(frameMilliseconds, renderMilliseconds, frameTimestamp);
            // All render-callback exit paths funnel through here, including the no-geometry and
            // settling frames, so the gap diagnostic never spans skipped frames.
            _lastRenderEndTimestamp = Stopwatch.GetTimestamp();
        }

        private void RecordFrameTimeline(double frameMilliseconds, double renderMilliseconds, long allocatedBytes)
        {
            lock (_frameTimelineGate)
            {
                var slot = _frameTimelineNext;
                _frameTimelineIntervals[slot] = (float)frameMilliseconds;
                _frameTimelineRenders[slot] = (float)renderMilliseconds;
                _frameTimelineScenes[slot] = (float)_stageTimings.SceneMilliseconds;
                _frameTimelineSceneCulls[slot] = (float)_sceneCullMilliseconds;
                _frameTimelineSceneOthers[slot] = (float)_sceneOtherMilliseconds;
                _frameTimelineSceneDraws[slot] = (float)_sceneDrawMilliseconds;
                _frameTimelineSceneSetups[slot] = (float)_sceneSetupMilliseconds;
                _frameTimelineSceneSubmits[slot] = (float)_sceneSubmitMilliseconds;
                _frameTimelineSceneSorts[slot] = (float)_sceneTransparentSortMilliseconds;
                _frameTimelineSkies[slot] = (float)_stageTimings.SkyMilliseconds;
                _frameTimelineShadows[slot] = (float)(_stageTimings.ShadowMilliseconds + _stageTimings.SpotShadowMilliseconds);
                _frameTimelineParticles[slot] = (float)_stageTimings.ParticleMilliseconds;
                _frameTimelinePosts[slot] = (float)_stageTimings.PostMilliseconds;
                _frameTimelineHuds[slot] = (float)_stageTimings.HudMilliseconds;
                _frameTimelineMeshUploads[slot] = (float)_stageTimings.MeshUploadMilliseconds;
                _frameTimelineTextureUploads[slot] = (float)_stageTimings.TextureUploadMilliseconds;
                _frameTimelineBatches[slot] = _visibleBatchCount;
                _frameTimelineMoving[slot] = _movingInterpolatedObjects;
                _frameTimelineAllocated[slot] = allocatedBytes;
                _frameTimelineGen0[slot] = GC.CollectionCount(0);
                _frameTimelineNext = (slot + 1) % FrameTimelineCapacity;
                _frameTimelineCount = Math.Min(_frameTimelineCount + 1, FrameTimelineCapacity);
            }
        }

        /// <summary>
        /// Returns the most recent <paramref name="count"/> rendered frames in chronological order. Kept out of
        /// /status because the ordered data is much larger than the percentiles; call it only when diagnosing.
        /// </summary>
        internal object DescribeFrameTimeline(int count)
        {
            lock (_frameTimelineGate)
            {
                var take = Math.Min(Math.Clamp(count, 1, FrameTimelineCapacity), _frameTimelineCount);
                var frames = new object[Math.Max(take, 0)];
                var start = take == 0
                    ? _frameTimelineNext
                    : (_frameTimelineNext - take + FrameTimelineCapacity) % FrameTimelineCapacity;
                for (var index = 0; index < take; index++)
                {
                    var slot = (start + index) % FrameTimelineCapacity;
                    frames[index] = new
                    {
                        intervalMs = Math.Round(_frameTimelineIntervals[slot], 2),
                        renderMs = Math.Round(_frameTimelineRenders[slot], 2),
                        sceneMs = Math.Round(_frameTimelineScenes[slot], 2),
                        sceneCullMs = Math.Round(_frameTimelineSceneCulls[slot], 2),
                        sceneOtherMs = Math.Round(_frameTimelineSceneOthers[slot], 2),
                        sceneDrawMs = Math.Round(_frameTimelineSceneDraws[slot], 2),
                        sceneSetupMs = Math.Round(_frameTimelineSceneSetups[slot], 2),
                        sceneSubmitMs = Math.Round(_frameTimelineSceneSubmits[slot], 2),
                        sceneSortMs = Math.Round(_frameTimelineSceneSorts[slot], 2),
                        skyMs = Math.Round(_frameTimelineSkies[slot], 2),
                        shadowMs = Math.Round(_frameTimelineShadows[slot], 2),
                        particleMs = Math.Round(_frameTimelineParticles[slot], 2),
                        meshUploadMs = Math.Round(_frameTimelineMeshUploads[slot], 2),
                        textureUploadMs = Math.Round(_frameTimelineTextureUploads[slot], 2),
                        uploadMs = Math.Round(
                            _frameTimelineMeshUploads[slot] + _frameTimelineTextureUploads[slot],
                            2),
                        postMs = Math.Round(_frameTimelinePosts[slot], 2),
                        hudMs = Math.Round(_frameTimelineHuds[slot], 2),
                        allocatedBytes = _frameTimelineAllocated[slot],
                        visibleBatches = _frameTimelineBatches[slot],
                        movingObjects = _frameTimelineMoving[slot],
                        gen0 = _frameTimelineGen0[slot],
                    };
                }

                return new
                {
                    capacity = FrameTimelineCapacity,
                    samples = _frameTimelineCount,
                    frames,
                };
            }
        }

        /// <summary>
        /// Emits at most one /events entry per second for a frame that missed vsync, with the GC and
        /// upload counters accumulated since the previous reported hitch. It turns the 600-frame
        /// hitch count into a timeline an agent can correlate with other diagnostics events.
        /// </summary>
        private void RecordFrameHitch(double frameMilliseconds, double renderMilliseconds, long frameTimestamp)
        {
            if (frameMilliseconds < 25)
            {
                return;
            }

            var secondsSinceReport = _lastHitchReportTimestamp == 0
                ? double.PositiveInfinity
                : Stopwatch.GetElapsedTime(_lastHitchReportTimestamp, frameTimestamp).TotalSeconds;
            if (secondsSinceReport < 1)
            {
                return;
            }

            _lastHitchReportTimestamp = frameTimestamp;
            var gen0 = GC.CollectionCount(0);
            var gen1 = GC.CollectionCount(1);
            var gen2 = GC.CollectionCount(2);
            var allocatedBytes = GC.GetTotalAllocatedBytes(precise: false);
            DiagnosticsHub.Record("frame-hitch", $"Frame interval {frameMilliseconds:0.0} ms.", new
            {
                intervalMs = Math.Round(frameMilliseconds, 1),
                renderMs = Math.Round(renderMilliseconds, 1),
                sceneMs = Math.Round(_stageTimings.SceneMilliseconds, 1),
                skyMs = Math.Round(_stageTimings.SkyMilliseconds, 1),
                uploadMs = Math.Round(_stageTimings.MeshUploadMilliseconds + _stageTimings.TextureUploadMilliseconds, 1),
                gen0 = gen0 - _lastHitchGen0,
                gen1 = gen1 - _lastHitchGen1,
                gen2 = gen2 - _lastHitchGen2,
                allocatedBytes = allocatedBytes - _lastHitchAllocatedBytes,
                visibleBatches = _visibleBatchCount,
                gpuTextures = _gpuTextures.Count,
                meshUploads = Interlocked.Read(ref _meshUploads),
                pendingStaticCellUploads = _pendingStaticCellParts.Count,
                animationFrameLatencyMs = Math.Round(_animationFrameLatencySeconds * 1000.0, 1),
                gpuTimingEnabled = _gpuTimingSupported,
            });
            _lastHitchGen0 = gen0;
            _lastHitchGen1 = gen1;
            _lastHitchGen2 = gen2;
            _lastHitchAllocatedBytes = allocatedBytes;
        }

        private static WorldRenderStageTimings AddStages(WorldRenderStageTimings sum, WorldRenderStageTimings frame)
        {
            return new WorldRenderStageTimings(
                sum.SkyMilliseconds + frame.SkyMilliseconds,
                sum.MeshUploadMilliseconds + frame.MeshUploadMilliseconds,
                sum.TextureUploadMilliseconds + frame.TextureUploadMilliseconds,
                sum.ProbeCaptureMilliseconds + frame.ProbeCaptureMilliseconds,
                sum.ShadowMilliseconds + frame.ShadowMilliseconds,
                sum.SpotShadowMilliseconds + frame.SpotShadowMilliseconds,
                sum.MirrorMilliseconds + frame.MirrorMilliseconds,
                sum.SceneMilliseconds + frame.SceneMilliseconds,
                sum.ParticleMilliseconds + frame.ParticleMilliseconds,
                sum.PostMilliseconds + frame.PostMilliseconds,
                sum.HudMilliseconds + frame.HudMilliseconds);
        }

        private static WorldRenderStageTimings DivideStages(WorldRenderStageTimings sum, int samples)
        {
            var divisor = Math.Max(samples, 1);
            return new WorldRenderStageTimings(
                sum.SkyMilliseconds / divisor,
                sum.MeshUploadMilliseconds / divisor,
                sum.TextureUploadMilliseconds / divisor,
                sum.ProbeCaptureMilliseconds / divisor,
                sum.ShadowMilliseconds / divisor,
                sum.SpotShadowMilliseconds / divisor,
                sum.MirrorMilliseconds / divisor,
                sum.SceneMilliseconds / divisor,
                sum.ParticleMilliseconds / divisor,
                sum.PostMilliseconds / divisor,
                sum.HudMilliseconds / divisor);
        }

        /// <summary>
        /// Adjusts the render scale toward the target frame time when dynamic resolution is selected. The scale
        /// steps once per second with hysteresis, bounded to 0.5–1.0, and is skipped while settling or unfocused.
        /// </summary>
        private void AdaptDynamicRenderScale(float frameDelta, long frameTimestamp)
        {
            if (DynamicRenderResolution == false)
            {
                _dynamicRenderScale = 1.0;
                _dynamicFrameMilliseconds = 0;
                _dynamicStageMilliseconds = 0;
                return;
            }

            if (frameDelta <= 0 || IsSettling == true)
            {
                return;
            }

            var topLevel = global::Avalonia.Controls.TopLevel.GetTopLevel(this);
            if (topLevel is global::Avalonia.Controls.Window window && window.IsActive == false)
            {
                return;
            }

            var milliseconds = frameDelta * 1000.0;
            _dynamicFrameMilliseconds = _dynamicFrameMilliseconds <= 0
                ? milliseconds
                : (_dynamicFrameMilliseconds * 0.9) + (milliseconds * 0.1);
            if (frameTimestamp < _nextDynamicScaleAdjustmentTimestamp)
            {
                return;
            }

            _nextDynamicScaleAdjustmentTimestamp = frameTimestamp + Stopwatch.Frequency;
            var targetMilliseconds = MaximumFrameRate > 0 ? 1000.0 / MaximumFrameRate : 1000.0 / 60.0;
            var stageMilliseconds =
                _stageTimings.SkyMilliseconds
                + _stageTimings.MeshUploadMilliseconds
                + _stageTimings.TextureUploadMilliseconds
                + _stageTimings.ProbeCaptureMilliseconds
                + _stageTimings.ShadowMilliseconds
                + _stageTimings.SpotShadowMilliseconds
                + _stageTimings.MirrorMilliseconds
                + _stageTimings.SceneMilliseconds
                + _stageTimings.ParticleMilliseconds
                + _stageTimings.PostMilliseconds
                + _stageTimings.HudMilliseconds;
            _dynamicStageMilliseconds = _dynamicStageMilliseconds <= 0
                ? stageMilliseconds
                : (_dynamicStageMilliseconds * 0.9) + (stageMilliseconds * 0.1);
            // The compositor can lock at 2x the display period while the render callback is only
            // 2-3 ms, so the frame interval alone must not lower the render scale. The measured
            // render-stage cost decides; a long interval only adds pressure when the stage cost is
            // already a substantial fraction of the target.
            if (ShouldLowerDynamicRenderScale(
                _dynamicRenderScale,
                _dynamicStageMilliseconds,
                _dynamicFrameMilliseconds,
                targetMilliseconds))
            {
                _dynamicRenderScale = Math.Max(0.5, _dynamicRenderScale - 0.1);
                Interlocked.Increment(ref _dynamicScaleAdjustments);
                RequestNextFrameRendering();
            }
            else if (ShouldRaiseDynamicRenderScale(_dynamicRenderScale, _dynamicStageMilliseconds, targetMilliseconds))
            {
                _dynamicRenderScale = Math.Min(1.0, _dynamicRenderScale + 0.05);
                Interlocked.Increment(ref _dynamicScaleAdjustments);
                RequestNextFrameRendering();
            }
        }

        /// <summary>
        /// Dynamic-resolution lowering decision. The frame interval is not sufficient evidence on
        /// its own: Avalonia's compositor cadence can lock at 2x the display period (33.3 ms) while
        /// the render callback takes 2-3 ms. Lower only when the render-stage cost is near/above the
        /// target, or when a long interval is paired with a substantial stage cost.
        /// </summary>
        internal static bool ShouldLowerDynamicRenderScale(
            double scale,
            double stageMilliseconds,
            double frameMilliseconds,
            double targetMilliseconds)
        {
            if (scale <= 0.5)
            {
                return false;
            }

            return stageMilliseconds > targetMilliseconds
                || (frameMilliseconds > targetMilliseconds * 1.5
                    && stageMilliseconds > targetMilliseconds * 0.75);
        }

        /// <summary>Raise the scale back toward full only when the measured render cost is comfortably low.</summary>
        internal static bool ShouldRaiseDynamicRenderScale(double scale, double stageMilliseconds, double targetMilliseconds)
        {
            return scale < 1.0 && stageMilliseconds < targetMilliseconds * 0.6;
        }

        /// <summary>
        /// Refreshes both avatar palettes for this frame: slot matrices when a new animation tick arrived, and every avatar
        /// root from its presented (dead-reckoned and damped) placement. Worn particle sources follow their roots too.
        /// </summary>
        private void AdvanceSkinPalettes(OpenGlApi api)
        {
            var now = Stopwatch.GetTimestamp();
            var frameSeconds = _lastSkinTimestamp == 0 ? 0 : Stopwatch.GetElapsedTime(_lastSkinTimestamp, now).TotalSeconds;
            _lastSkinTimestamp = now;
            var scene = Scene;
            var presentation = scene?.CaptureSelfAvatarPresentation() ?? default;
            var frame = WorldAvatarSkinFrame.Empty;
            if (scene is null)
            {
                AdvanceState(_selfSkin);
                AdvanceState(_remoteSkin);
            }
            else
            {
                // The animation tick reuses two attachment-local-transform dictionaries; hold the
                // scene handshake lock while consuming frame.AttachmentTransforms so the next tick
                // cannot overwrite the buffer this frame is reading. GL uploads stay outside the lock.
                lock (scene.AvatarSkinFrameLock)
                {
                    frame = scene.CaptureAvatarSkinFrame();
                    AdvanceState(_selfSkin);
                    AdvanceState(_remoteSkin);
                }
            }

            UploadSkinPalette(api, _selfSkin);
            UploadSkinPalette(api, _remoteSkin);
            UpdateMouselookEyeHeight();

            void AdvanceState(SkinPaletteBinding binding)
            {
                if (binding.State.Layout is not { } layout)
                {
                    return;
                }

                binding.State.Advance(frame, presentation.AvatarId, presentation.Pose, now, frameSeconds);
                foreach (var pair in layout.EmitterRoots)
                {
                    if (frame.AttachmentTransforms.TryGetValue(pair.Key, out var local) == false)
                    {
                        continue;
                    }

                    var world = local * binding.State.GetRootMatrix(pair.Value);
                    var rotation = Matrix4x4.Decompose(world, out _, out var decomposed, out _) == true ? decomposed : Quaternion.Identity;
                    _particles.MoveEmitter(pair.Key, world.Translation, rotation);
                }
            }
        }

        private const double MouselookEyeMeasureSeconds = 0.05;
        private const float ClassicMouselookEyeHeight = 1.65f;

        /// <summary>
        /// Feeds the first-person eye height from the self avatar's posed head. LLAgentCamera places the
        /// mouselook eye at the animated eye joint's world position (llagentcamera.cpp:1862-1898;
        /// LLVOAvatar::updateHeadOffset reads mEyeLeftp), smoothed over HEAD_MOVEMENT_AVG_TIME. The
        /// closest posed source this renderer already resolves is the rigid head-attachment height the
        /// name tags measure, so small/chibi and mesh-body avatars whose head sits far below the classic
        /// height get a correct eye. The classic 1.65 m is a ceiling: a hat or hair attachment at the
        /// skull point must not lift the eye above the classic eye level, and it remains the fallback for
        /// avatars whose head geometry is only a rigged mesh.
        /// </summary>
        private void UpdateMouselookEyeHeight()
        {
            var scene = Scene;
            var camera = Camera;
            if (_mouselookMode == false || scene is null || camera is null)
            {
                _hasMouselookEyeHeight = false;
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (_lastSelfHeadMeasureTimestamp != 0
                && Stopwatch.GetElapsedTime(_lastSelfHeadMeasureTimestamp, now).TotalSeconds < MouselookEyeMeasureSeconds)
            {
                camera.MouselookEyeHeight = _mouselookEyeHeightSmoothed;
                return;
            }

            _lastSelfHeadMeasureTimestamp = now;
            var target = ClassicMouselookEyeHeight;
            if (_selfSkin.State.Layout is { } layout)
            {
                if (ReferenceEquals(layout, _selfHeadRigidSlotLayout) == false)
                {
                    WorldAvatarNameTagAnchorResolver.BuildRigidSlotIndex(layout, _selfHeadRigidSlots);
                    _selfHeadRigidSlotLayout = layout;
                }

                if (_selfHeadRigidSlots.Count > 0)
                {
                    var selfId = scene.CaptureSelfAvatarPresentation().AvatarId;
                    scene.CaptureAvatarForest(_selfHeadForest);
                    WorldAvatarNameTagAnchorResolver.ResolveHeadHeights(
                        _selfHeadForest,
                        _selfSkin.State,
                        _selfHeadRigidSlots,
                        _selfHeadHeights);
                    if (selfId != Guid.Empty
                        && _selfHeadHeights.TryGetValue(selfId, out var measured)
                        && measured > 0.1f)
                    {
                        target = MathF.Min(measured, ClassicMouselookEyeHeight);
                    }
                }
            }

            // The official head offset eases toward the new pose with HEAD_MOVEMENT_AVG_TIME (llvoavatar.cpp:5117):
            // at the 20 Hz measurement rate a 0.7 retention is the same ~0.12 s time constant.
            _mouselookEyeHeightSmoothed = _hasMouselookEyeHeight
                ? target + ((_mouselookEyeHeightSmoothed - target) * 0.7f)
                : target;
            _hasMouselookEyeHeight = true;
            camera.MouselookEyeHeight = _mouselookEyeHeightSmoothed;
        }

        private void UploadSkinPalette(OpenGlApi api, SkinPaletteBinding binding)
        {
            if (binding.State.Layout is not { } layout || binding.State.Data.Length == 0)
            {
                return;
            }

            var rows = WorldSkinPalette.RowsFor(layout.MatrixCount);
            var data = System.Runtime.InteropServices.GCHandle.Alloc(binding.State.Data, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                if (_activeMaterialTextureUnit != SkinPaletteTextureUnit)
                {
                    api.ActiveTexture(OpenGlApi.Texture0 + (uint)SkinPaletteTextureUnit);
                    _activeMaterialTextureUnit = SkinPaletteTextureUnit;
                }

                if (binding.Texture == 0)
                {
                    api.GenTextures(1, out var handle);
                    binding.Texture = handle;
                    binding.Rows = 0;
                }

                api.BindTexture(OpenGlApi.Texture2D, binding.Texture);
                _boundMaterialTextureHandles[SkinPaletteTextureUnit] = binding.Texture;
                if (binding.Rows != rows)
                {
                    api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
                    api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
                    api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
                    api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
                    api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba32F, WorldSkinPalette.TexelsPerRow, rows, 0, OpenGlApi.Rgba, OpenGlApi.Float, data.AddrOfPinnedObject());
                    binding.Rows = rows;
                }
                else
                {
                    // Slots change once per animation tick; between ticks only the root rows are re-sent.
                    var uploadRows = binding.State.SlotsDirty ? rows : Math.Min(rows, WorldSkinPalette.RowsFor(layout.Roots.Count));
                    api.TexSubImage2D(OpenGlApi.Texture2D, 0, 0, 0, WorldSkinPalette.TexelsPerRow, uploadRows, OpenGlApi.Rgba, OpenGlApi.Float, data.AddrOfPinnedObject());
                }

                binding.State.MarkUploaded();
            }
            finally
            {
                data.Free();
                api.ActiveTexture(OpenGlApi.Texture0);
                _activeMaterialTextureUnit = 0;
            }
        }

        /// <summary>
        /// Batch centre in the space it is drawn in. Skinned batches are culled around their avatar's presented root, so held
        /// items and clothing are not culled while the avatar walks away from where the overlay was built.
        /// </summary>
        private static Vector3 BatchCenter(WorldDrawBatch batch, SkinPaletteBinding? skin)
        {
            return skin is not null && batch.SkinRoot > 0
                ? skin.State.GetRootRenderPosition(batch.SkinRoot)
                : batch.SortCenter;
        }

        private Vector3 BatchDrawCenter(WorldDrawBatch batch, SkinPaletteBinding? skin)
        {
            var center = BatchCenter(batch, skin);
            return batch.ModelObjectId == Guid.Empty
                ? center
                : Vector3.Transform(center, GetModelTransform(batch.ModelObjectId));
        }

        private Matrix4x4 GetModelTransform(WorldDrawBatch batch)
        {
            return batch.ModelObjectId == Guid.Empty
                ? Matrix4x4.Identity
                : GetModelTransform(batch.ModelObjectId);
        }

        private Matrix4x4 GetModelTransform(Guid objectId)
        {
            if (objectId == Guid.Empty)
            {
                return Matrix4x4.Identity;
            }

            if (_modelTransforms.TryGetValue(objectId, out var cached) == true)
            {
                return cached;
            }

            // The dynamic prim mesh carries worn flexible/glTF-animated attachments with the avatar id
            // as their model object. Use the presented (dead-reckoned and damped) root the skinned
            // body uses, so the attachment does not lag the avatar between terse simulator updates.
            Matrix4x4 transform;
            if (_selfSkin.State.TryGetRootMatrix(objectId, out var presentedRoot) == true
                || _remoteSkin.State.TryGetRootMatrix(objectId, out presentedRoot) == true)
            {
                transform = SecondLifeCoordinates.ToRenderSpaceTransform(presentedRoot);
            }
            else
            {
                transform = Scene?.TryGetRigidRenderTransform(objectId, out var found) == true
                    ? SecondLifeCoordinates.ToRenderSpaceTransform(found)
                    : Matrix4x4.Identity;
            }

            _modelTransforms[objectId] = transform;
            return transform;
        }

        /// <summary>Points the active program's skinning uniforms at a batch's palette range, or disables skinning.</summary>
        private void SetSkinUniforms(OpenGlApi api, SkinLocations locations, WorldDrawBatch batch, SkinPaletteBinding? skin)
        {
            if (skin is null || batch.SkinRoot < 0 || skin.Texture == 0)
            {
                if (locations.EnabledValue != 0f)
                {
                    api.Uniform1f(locations.Enabled, 0);
                    locations.EnabledValue = 0f;
                }

                return;
            }

            // The palette texture stays bound on its own texture unit across material binds, so
            // repeated skinned batches (same avatar's material batches, alternating with material
            // unit binds) only need to switch units/bind when the palette texture actually changes.
            if (_boundMaterialTextureHandles[SkinPaletteTextureUnit] != skin.Texture)
            {
                if (_activeMaterialTextureUnit != SkinPaletteTextureUnit)
                {
                    api.ActiveTexture(OpenGlApi.Texture0 + (uint)SkinPaletteTextureUnit);
                    _activeMaterialTextureUnit = SkinPaletteTextureUnit;
                }

                api.BindTexture(OpenGlApi.Texture2D, skin.Texture);
                _boundMaterialTextureHandles[SkinPaletteTextureUnit] = skin.Texture;
            }

            var rows = (float)Math.Max(1, skin.Rows);
            if (locations.PaletteSizeRows != rows)
            {
                api.Uniform2f(locations.PaletteSize, WorldSkinPalette.TexelsPerRow, rows);
                locations.PaletteSizeRows = rows;
            }

            if (locations.EnabledValue != 1f)
            {
                api.Uniform1f(locations.Enabled, 1);
                locations.EnabledValue = 1f;
            }

            var baseValue = batch.SkinBase;
            if (locations.BaseValue != baseValue)
            {
                api.Uniform1f(locations.Base, baseValue);
                locations.BaseValue = baseValue;
            }

            var rootValue = batch.SkinRoot;
            if (locations.RootValue != rootValue)
            {
                api.Uniform1f(locations.Root, rootValue);
                locations.RootValue = rootValue;
            }
        }

        private void CompleteFrame(
            OpenGlApi api,
            int framebuffer,
            int renderFramebuffer,
            bool antiAliased,
            int renderWidth,
            int renderHeight,
            int outputWidth,
            int outputHeight)
        {
            if (antiAliased == true)
            {
                DrawPostProcess(api, framebuffer, renderWidth, renderHeight, outputWidth, outputHeight);
            }
        }

        protected override void OnOpenGlDeinit(GlInterface gl)
        {
            _cullFaceEnabled = null;
            CancelMeshBuild();
            WorldTextureCompressionSupport.BcAvailable = false;
            var api = _api;
            if (api is null)
            {
                ResetOpenGlHandles();
                return;
            }

            foreach (var texture in _gpuTextures.Values)
            {
                var handle = texture.Handle;
                api.DeleteTextures(1, ref handle);
            }
            _gpuTextures.Clear();
            _textureUploads.Clear();
            _queuedTextureUploads.Clear();
            _gpuTextureBytes = 0;
            DeleteAllGpuStaticCells(api);
            if (_checkerTexture != 0)
            {
                api.DeleteTextures(1, ref _checkerTexture);
            }
            if (_uvDebugCheckerTexture != 0)
            {
                api.DeleteTextures(1, ref _uvDebugCheckerTexture);
            }
            DeleteProbeCaptureResources(api);
            DeleteShadowResources(api);
            DeleteSpotShadowResources(api);
            DeleteMirrorResources(api);
            DeleteWaterReflectionResources(api);
            DeleteNameTagResources(api);
            DeleteImpostorResources(api);
            DeleteWaterRefractionResources(api);
            DeletePostResources(api);
            DeleteSelectionResources(api);
            DeleteDebugBeaconResources(api);
            DeleteSkyBeaconResources(api);
            DeleteProbeVolumeResources(api);
            DeleteCategoryHighlightResources(api);
            DeleteFaceHighlightResources(api);
            DeleteLightSphereResources(api);
            DeleteManipulatorResources(api);
            DeleteBeamResources(api);
            DeleteBanLineResources(api);
            DeletePropertyLineResources(api);
            DeleteParcelOwnersResources(api);
            DeleteViewerEffectResources(api);
            DeleteNavigateMarkerResources(api);
            DeleteAllStaticCellOcclusion(api);
            if (_occlusionProgram != 0)
            {
                api.DeleteProgram(_occlusionProgram);
                _occlusionProgram = 0;
            }
            if (_occlusionVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _occlusionVertexBuffer);
            }
            if (_occlusionVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _occlusionVertexArray);
            }
            if (_program != 0)
            {
                api.DeleteProgram(_program);
                _program = 0;
            }
            if (_skyProgram != 0)
            {
                api.DeleteProgram(_skyProgram);
                _skyProgram = 0;
            }
            if (_skyVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _skyVertexBuffer);
            }
            if (_skyVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _skyVertexArray);
            }
            if (_indexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _indexBuffer);
            }
            if (_avatarIndexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _avatarIndexBuffer);
            }
            if (_avatarVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _avatarVertexBuffer);
            }
            if (_avatarVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _avatarVertexArray);
            }
            if (_remoteAvatarIndexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _remoteAvatarIndexBuffer);
            }
            if (_remoteAvatarVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _remoteAvatarVertexBuffer);
            }
            if (_remoteAvatarVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _remoteAvatarVertexArray);
            }
            if (_flexibleIndexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _flexibleIndexBuffer);
            }
            if (_flexibleVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _flexibleVertexBuffer);
            }
            if (_flexibleVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _flexibleVertexArray);
            }
            foreach (var skin in new[] { _selfSkin, _remoteSkin })
            {
                if (skin.Texture != 0)
                {
                    var texture = skin.Texture;
                    api.DeleteTextures(1, ref texture);
                }

                skin.Reset();
            }
            if (_particleVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _particleVertexBuffer);
                _particleVertexBufferCapacityBytes = 0;
            }
            if (_vertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _vertexBuffer);
            }
            if (_particleVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _particleVertexArray);
            }
            if (_vertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _vertexArray);
            }
            if (_standbyIndexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _standbyIndexBuffer);
            }
            if (_standbyVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _standbyVertexBuffer);
            }
            if (_standbyVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _standbyVertexArray);
            }
            DeleteGpuTimingQueries(api);
            _particles.Clear();

            _api = null;
            ResetOpenGlHandles();
        }

        protected override void OnOpenGlLost()
        {
            CancelMeshBuild();
            WorldTextureCompressionSupport.BcAvailable = false;
            _api = null;
            ResetOpenGlHandles();
            PostRendererFailure("3D unavailable", "The Avalonia OpenGL context was lost.");
            Trace.TraceError("3D rendering stopped because the Avalonia OpenGL context was lost.");
        }

        private void OnRenderTick(object? sender, EventArgs e)
        {
            Interlocked.Increment(ref _renderTicks);
            UpdateFrameScheduling();
            if (IsEffectivelyVisible == false || InitializationError is not null)
            {
                return;
            }

            UpdateStatusText();
        }

        private void UpdateFrameScheduling()
        {
            if (_isAttached == false || IsEffectivelyVisible == false || InitializationError is not null)
            {
                _animationFrameGeneration++;
                _animationFramePending = false;
                _lastFrameTimestamp = 0;
                return;
            }

            ScheduleAnimationFrame();
        }

        private void ScheduleAnimationFrame()
        {
            if (_isAttached == false || IsEffectivelyVisible == false || InitializationError is not null || _animationFramePending)
            {
                return;
            }

            var topLevel = global::Avalonia.Controls.TopLevel.GetTopLevel(this);
            if (topLevel is null)
            {
                return;
            }

            _animationFramePending = true;
            var generation = _animationFrameGeneration;
            // Invalidate before waiting for the animation-frame callback. On-demand compositors do
            // not render unless something is dirty; without this the callback that re-arms the
            // loop may never arrive and the viewport only renders when unrelated updates mark it.
            _lastAnimationFrameRequestTimestamp = Stopwatch.GetTimestamp();
            RequestNextFrameRendering();
            topLevel.RequestAnimationFrame(_ =>
            {
                Interlocked.Increment(ref _animationFrameCallbacks);
                if (generation != _animationFrameGeneration)
                {
                    return;
                }

                _animationFramePending = false;
                if (_isAttached == false || IsEffectivelyVisible == false || InitializationError is not null)
                {
                    _lastFrameTimestamp = 0;
                    return;
                }

                var callbackTimestamp = Stopwatch.GetTimestamp();
                if (_lastAnimationFrameCallbackTimestamp != 0)
                {
                    var callbackInterval = Stopwatch.GetElapsedTime(_lastAnimationFrameCallbackTimestamp, callbackTimestamp).TotalSeconds;
                    _animationFrameIntervalSeconds = (_animationFrameIntervalSeconds * 0.8) + (callbackInterval * 0.2);
                }

                _lastAnimationFrameCallbackTimestamp = callbackTimestamp;
                if (_lastAnimationFrameRequestTimestamp != 0)
                {
                    // Track the invalidate-to-callback latency so the frame-rate cap can schedule the next
                    // invalidation just early enough that the following callback lands on the target interval.
                    var latency = Stopwatch.GetElapsedTime(_lastAnimationFrameRequestTimestamp, callbackTimestamp).TotalSeconds;
                    _animationFrameLatencySeconds = (_animationFrameLatencySeconds * 0.8) + (latency * 0.2);
                }

                var maximumFrameRate = MaximumFrameRate;
                var frameInterval = maximumFrameRate > 0 ? 1.0 / maximumFrameRate : 0.0;
                if (frameInterval > 0 && _lastProcessedAnimationTimestamp != 0)
                {
                    var elapsed = Stopwatch.GetElapsedTime(_lastProcessedAnimationTimestamp, callbackTimestamp).TotalSeconds;
                    if (elapsed + 0.001 < frameInterval)
                    {
                        ScheduleDelayedAnimationFrame(frameInterval - elapsed - _animationFrameLatencySeconds);
                        return;
                    }
                }

                _lastProcessedAnimationTimestamp = callbackTimestamp;
                var updateStartTimestamp = Stopwatch.GetTimestamp();
                var updateAllocationStart = GC.GetAllocatedBytesForCurrentThread();
                FrameUpdating?.Invoke(this, EventArgs.Empty);
                var updateAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - updateAllocationStart;
                _frameUpdatingAllocatedBytes = (_frameUpdatingAllocatedBytes * 0.9) + (updateAllocatedBytes * 0.1);
                var updateSeconds = Stopwatch.GetElapsedTime(updateStartTimestamp).TotalSeconds;
                _frameUpdatingSeconds = (_frameUpdatingSeconds * 0.8) + (updateSeconds * 0.2);
                RequestNextFrameRendering();
                var callbackSeconds = Stopwatch.GetElapsedTime(callbackTimestamp).TotalSeconds;
                _animationFrameCallbackSeconds = (_animationFrameCallbackSeconds * 0.8) + (callbackSeconds * 0.2);
                if (topLevel is global::Avalonia.Controls.Window window && window.IsActive == false)
                {
                    // An unfocused viewer does not need display-rate frames. Rendering at 4 FPS while
                    // backgrounded keeps streaming, animation and uploads progressing without burning
                    // a core on frames nobody is looking at; focus resumes the animation-frame loop.
                    DispatcherTimer.RunOnce(ScheduleAnimationFrame, TimeSpan.FromMilliseconds(250), DispatcherPriority.Background);
                    return;
                }

                if (frameInterval > 0 && DelayedAnimationFrame(frameInterval - _animationFrameLatencySeconds, ScheduleAnimationFrame) == true)
                {
                    return;
                }

                ScheduleAnimationFrame();
            });
        }

        /// <summary>Schedules the next animation frame without invalidating before the delay elapses.</summary>
        private void ScheduleDelayedAnimationFrame(double seconds)
        {
            if (DelayedAnimationFrame(seconds, ScheduleAnimationFrame) == false)
            {
                ScheduleAnimationFrame();
            }
        }

        private static bool DelayedAnimationFrame(double seconds, Action action)
        {
            if (seconds <= 0.001)
            {
                return false;
            }

            DispatcherTimer.RunOnce(action, TimeSpan.FromSeconds(seconds), DispatcherPriority.Normal);
            return true;
        }

        /// <summary>
        /// Clock for wind-driven flexible prim curvature. The diagnostics freezeTime clock pins water,
        /// cloud, texture and particle animation; flexible prims swayed with the real clock otherwise,
        /// which made the reflection-probe cubemaps (captured with the scene's flexible geometry) and
        /// any capture that frames a flexible prim vary between otherwise identical runs.
        /// </summary>
        private float FlexibleAnimationTime(long now)
        {
            return _timeFrozen == true
                ? _frozenTimeSeconds
                : (float)Stopwatch.GetElapsedTime(_renderStartTimestamp, now).TotalSeconds;
        }

        private void QueueMeshBuild()
        {
            var scene = Scene;
            var camera = Camera;
            if (scene is null || camera is null || _meshBuild is { IsCompleted: false } || Volatile.Read(ref _pendingMesh) is not null || _staticUpload is not null)
            {
                return;
            }

            var version = scene.CaptureVersion();
            var staticRevision = scene.StaticRevision;
            var failedRevision = Interlocked.Read(ref _meshFailureRevision);
            if (failedRevision == version.Revision)
            {
                return;
            }
            if (failedRevision != -1)
            {
                Interlocked.Exchange(ref _meshFailureRevision, -1);
                Volatile.Write(ref _meshPreparationError, null);
            }
            if (_meshBuild is { IsFaulted: true } failedBuild && _meshBuildRevision == version.Revision)
            {
                var exception = failedBuild.Exception?.GetBaseException();
                if (exception is not null)
                {
                    RecordMeshBuildFailure(version.Revision, exception);
                }

                return;
            }

            var cameraPosition = camera.CapturePose().Eye;
            var volumeLodFactor = (float)VolumeLodFactor;
            var cameraMoved = float.IsFinite(_preparedCameraPosition.X) == false
                || Vector2.DistanceSquared(
                    new Vector2(cameraPosition.X, cameraPosition.Y),
                    new Vector2(_preparedCameraPosition.X, _preparedCameraPosition.Y)) >= StaticRebuildMargin * StaticRebuildMargin;
            var now = Stopwatch.GetTimestamp();
            var flexibleDue = _activeMesh?.HasAnimatedObjects == true
                && Stopwatch.GetElapsedTime(_lastFlexibleRebuildTimestamp, now).TotalSeconds >= FlexibleRebuildSeconds;
            var structureChanged = staticRevision != _preparedStaticRevision || version.Generation != _preparedGeneration;
            if (staticRevision != _lastObservedRevision)
            {
                // The first observation after a reset is a baseline, not an advance; only a revision
                // that moves while already tracking counts as streaming.
                _lastRevisionAdvanceTimestamp = _lastObservedRevision < 0 ? 0 : now;
                _lastObservedRevision = staticRevision;
            }
            var revisionAdvancing = _lastRevisionAdvanceTimestamp != 0
                && Stopwatch.GetElapsedTime(_lastRevisionAdvanceTimestamp, now).TotalSeconds < 2.0;
            var animeshPalettes = AnimeshPalettes;
            var animeshRevision = AnimeshPaletteRevision;
            var hiddenObjects = HiddenObjects;
            var animeshChanged = animeshRevision != _preparedStaticAnimeshRevision;
            structureChanged |= animeshChanged;
            var textureChanged = version.TextureRevision != _preparedTextureRevision;
            if (structureChanged == false
                && textureChanged == false
                && cameraMoved == false
                && flexibleDue == false)
            {
                return;
            }

            var lastBuildSeconds = Interlocked.Read(ref _lastMeshBuildMilliseconds) / 1000.0;
            var stationaryInterval = Math.Clamp(
                lastBuildSeconds * 3.0,
                MinimumStationaryRebuildSeconds,
                10.0);
            var rebuildInterval = animeshChanged
                ? 0.0
                : structureChanged || flexibleDue || cameraMoved
                    ? stationaryInterval
                    : TextureRebuildSeconds;
            if (animeshChanged == false && structureChanged == true && lastBuildSeconds >= 0.5)
            {
                // A streaming login changes huge static cells faster than a full build finishes. Each
                // build allocates hundreds of MB and a 10 s cadence kept the LOH at several GB, so
                // while revisions are still advancing hold the expensive rebuild off; once the scene
                // goes quiet (no revision advance for 2 s) publish the final state promptly. Builds
                // over 0.5 s arm this hold (previously 1 s): a 15k-object Ahern load still runs
                // 0.6-0.8 s builds while its objects stream in.
                rebuildInterval = revisionAdvancing
                    ? Math.Max(rebuildInterval, 20.0)
                    : Math.Min(rebuildInterval, MinimumStationaryRebuildSeconds);
            }
            // Camera moves used to bypass this gate entirely: a 2-3 s region rebuild then ran
            // back-to-back for as long as the camera kept moving, pinning the render thread. Apply
            // the same completion-anchored interval (scaled by the last build cost) to camera LOD
            // refreshes; the 48 m margin already prevents most walks from reaching this path.
            if (animeshChanged == false
                && _preparedRevision >= 0
                && Stopwatch.GetElapsedTime(_lastMeshBuildCompletedTimestamp, now).TotalSeconds < rebuildInterval)
            {
                return;
            }

            // The static mesh build skips worn objects entirely, so it does not need the attachment-state copies.
            var snapshot = scene.Capture(includeAttachmentState: false);
            var token = _meshLifetime.Token;
            var drawDistance = GetDrawDistance();
            var flexibleTime = FlexibleAnimationTime(now);
            var flexibleSimulator = _flexibleSimulator;
            _meshBuildRevision = snapshot.Revision;
            _preparedStaticAnimeshRevision = animeshRevision;
            _lastMeshBuildReason = cameraMoved ? "camera" : flexibleDue ? "flexible" : structureChanged ? "revision" : "texture";

            _meshBuild = Task.Run(
                    () =>
                    {
                        var started = Stopwatch.GetTimestamp();
                        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                        var prepared = PrepareStaticBuild(WorldMeshBuilder.Build(
                            snapshot,
                            cameraPosition,
                            drawDistance,
                            includeAvatars: false,
                            flexibleSimulator,
                            flexibleTime,
                            _terrainCache,
                            WorldGeometryFilter.Static,
                            drawDistance + StaticRebuildMargin,
                            staticCellCache: _staticCellCache,
                            // Camera-triggered rebuilds reuse cells whose projected LOD is unchanged;
                            // quality/draw-distance changes reset the cache instead. Animesh
                            // membership is folded into each cell's cache serial, so palettes do
                            // not disable reuse.
                            reuseStaticCells: true,
                            volumeLodFactor: volumeLodFactor,
                            animeshPalettes: animeshPalettes,
                            hiddenObjects: hiddenObjects));
                        Interlocked.Exchange(ref _lastMeshBuildMilliseconds, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                        var staticBuildAllocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                        Interlocked.Exchange(ref _lastMeshBuildAllocationBytes, staticBuildAllocated);
                        Interlocked.Add(ref _staticMeshBuildAllocatedBytes, staticBuildAllocated);
                        Interlocked.Exchange(ref _lastMeshVertexCount, prepared.Mesh.EffectiveVertexCount);
                        Interlocked.Exchange(ref _lastMeshTriangleCount, prepared.Mesh.EffectiveIndexCount / 3);
                        Interlocked.Increment(ref _staticMeshBuilds);
                        return prepared;
                    },
                    token)
                .ContinueWith(task =>
                {
                    if (task.IsCompletedSuccessfully == false || token.IsCancellationRequested == true)
                    {
                        if (task.Exception is not null && scene.IsCurrentGeneration(snapshot.Generation) == true)
                        {
                            RecordMeshBuildFailure(snapshot.Revision, task.Exception.GetBaseException());
                        }

                        return;
                    }
                    // Accept a build from the same scene generation even when newer revisions arrived while it
                    // ran; strict revision matching starves the upload under continuous terse object updates.
                    if (scene.IsCurrentGeneration(snapshot.Generation) != true)
                    {
                        return;
                    }

                    Volatile.Write(ref _meshPreparationError, null);
                    Interlocked.Exchange(ref _meshFailureRevision, -1);
                    Interlocked.Exchange(ref _pendingStaticBuild, task.Result);
                    _lastMeshBuildCompletedTimestamp = Stopwatch.GetTimestamp();
                    _preparedRevision = snapshot.Revision;
                    _preparedStaticRevision = staticRevision;
                    _preparedTextureRevision = snapshot.TextureRevision;
                    _preparedGeneration = snapshot.Generation;
                    _preparedCameraPosition = cameraPosition;
                    Dispatcher.UIThread.Post(RequestNextFrameRendering);
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private void QueueAvatarMeshBuild()
        {
            var scene = Scene;
            var camera = Camera;
            if (scene is null || camera is null || _avatarMeshBuild is { IsCompleted: false } || Volatile.Read(ref _pendingAvatarMesh) is not null)
            {
                return;
            }

            var version = scene.CaptureVersion();
            var geometryVersion = version.AvatarGeometryVersion;
            var selfAvatarId = scene.CaptureSelfAvatarPresentation().AvatarId;
            // The self overlay only depends on the self avatar's geometry. AvatarGeometryVersion is
            // global, so a peer's appearance or LOD update used to rebuild and re-upload the
            // self-only mesh (hundreds of builds in a busy session) for no visible change.
            var selfRevisionKnown = false;
            var selfRevision = -1L;
            var selfRevisionEpoch = -1L;
            if (selfAvatarId != Guid.Empty)
            {
                selfRevisionKnown = scene.TryGetAvatarRevision(selfAvatarId, out selfRevisionEpoch, out selfRevision);
            }
            // First person hides the entire world avatar (body, hair, attachments) unless
            // FirstPersonAvatarVisible is enabled (llagent.cpp needsRenderAvatar). Passing an empty id
            // to the SelfOnly overlay makes it emit nothing; the effective id is tracked so toggling
            // mouselook rebuilds the overlay.
            var overlaySelfId = _mouselookMode ? Guid.Empty : selfAvatarId;
            var cameraPosition = camera.CapturePose().Eye;
            var cameraMoved = float.IsFinite(_preparedAvatarCameraPosition.X) == false
                || Vector2.DistanceSquared(
                    new Vector2(cameraPosition.X, cameraPosition.Y),
                    new Vector2(_preparedAvatarCameraPosition.X, _preparedAvatarCameraPosition.Y)) >= 64f;
            var now = Stopwatch.GetTimestamp();
            var animatedSeconds = SelectAnimatedOverlayRebuildSeconds(
                _activeAvatarMesh?.HasAnimatedObjects == true,
                _activeAvatarMesh?.NearestAnimatedDistance ?? float.PositiveInfinity);
            var flexibleDue = _activeAvatarMesh?.HasAnimatedObjects == true
                && Stopwatch.GetElapsedTime(_lastAvatarFlexibleRebuildTimestamp, now).TotalSeconds >= animatedSeconds;
            // An animated mesh attachment leaves or re-enters this bind-pose overlay when its
            // ObjectAnimation palette appears or disappears.
            var animeshPalettes = AnimeshPalettes;
            var animeshRevision = AnimeshPaletteRevision;
            var structureChanged = (selfRevisionKnown
                    ? selfRevision != _preparedSelfAvatarRevision
                        || selfRevisionEpoch != _preparedSelfAvatarRevisionEpoch
                    : geometryVersion != _preparedAvatarGeometryVersion)
                || version.Generation != _preparedAvatarGeneration
                || overlaySelfId != _preparedSelfAvatarId
                || animeshRevision != _preparedAvatarAnimeshRevision;
            // Camera-only rebuilds refresh sculpt LOD and texture demand. An orbit or walk otherwise
            // rebuilds the whole overlay every ~1.2 s (a ~43 ms background build plus upload) and the
            // resulting hitches dominate the frame time; delay them by at least a second.
            if (structureChanged == false
                && flexibleDue == false
                && (cameraMoved == false
                    || Stopwatch.GetElapsedTime(_lastAvatarFlexibleRebuildTimestamp, now).TotalSeconds < 1.0))
            {
                return;
            }

            var snapshot = scene.CaptureAvatarOverlay();
            var geometries = scene.CaptureAvatarGeometry();
            var token = _meshLifetime.Token;
            var drawDistance = GetDrawDistance();
            var flexibleTime = FlexibleAnimationTime(now);
            var flexibleSimulator = _flexibleSimulator;
            _lastAvatarFlexibleRebuildTimestamp = now;
            _lastAvatarBuildReason = cameraMoved ? "camera" : flexibleDue ? "flexible" : structureChanged ? "structure" : "texture";
            var reuseBuffers = _retiredAvatarBuffers;
            _retiredAvatarBuffers = null;
            var build = Task.Run(
                () =>
                {
                    var started = Stopwatch.GetTimestamp();
                    var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                    var prepared = PrepareMesh(WorldAvatarOverlayBuilder.Build(
                        snapshot,
                        geometries,
                        cameraPosition,
                        drawDistance,
                        flexibleSimulator,
                        flexibleTime,
                        overlaySelfId,
                        AvatarOverlayFilter.SelfOnly,
                        animeshPalettes: animeshPalettes,
                        animeshRevision: animeshRevision,
                        reuseBuffers: reuseBuffers));
                    Interlocked.Exchange(ref _lastAvatarBuildMilliseconds, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    var avatarBuildAllocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                    Interlocked.Exchange(ref _lastAvatarBuildAllocationBytes, avatarBuildAllocated);
                    Interlocked.Add(ref _avatarMeshBuildAllocatedBytes, avatarBuildAllocated);
                    Interlocked.Increment(ref _avatarMeshBuilds);
                    return new AvatarMeshBuildResult(
                        prepared,
                        geometryVersion,
                        snapshot.Revision,
                        snapshot.TextureRevision,
                        snapshot.Generation);
                },
                token);
            _avatarMeshBuild = build;
            _ = build.ContinueWith(
                task =>
                {
                    if (task.IsCompletedSuccessfully == false || token.IsCancellationRequested == true)
                    {
                        return;
                    }

                    var result = task.Result;
                    if (scene.IsCurrentGeneration(result.Generation) != true)
                    {
                        return;
                    }

                    Interlocked.Exchange(ref _pendingAvatarMesh, result.Mesh);
                    _preparedAvatarGeometryVersion = result.GeometryVersion;
                    _preparedAvatarRevision = result.Revision;
                    _preparedAvatarTextureRevision = result.TextureRevision;
                    _preparedAvatarGeneration = result.Generation;
                    _preparedAvatarCameraPosition = cameraPosition;
                    _preparedSelfAvatarId = overlaySelfId;
                    _preparedSelfAvatarRevision = selfRevision;
                    _preparedSelfAvatarRevisionEpoch = selfRevisionEpoch;
                    _preparedAvatarAnimeshRevision = animeshRevision;
                    Dispatcher.UIThread.Post(RequestNextFrameRendering);
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        /// <summary>
        /// Rebuilds the remote-avatar overlay separately from the local avatar. Peers can update at
        /// a lower rate, keeping the self animation smooth in crowded regions.
        /// </summary>
        private void QueueRemoteAvatarMeshBuild()
        {
            var scene = Scene;
            var camera = Camera;
            if (scene is null
                || camera is null
                || _remoteAvatarMeshBuild is { IsCompleted: false }
                || Volatile.Read(ref _pendingRemoteAvatarMesh) is not null)
            {
                return;
            }

            var version = scene.CaptureVersion();
            var selfAvatarId = scene.CaptureSelfAvatarPresentation().AvatarId;
            var cameraPosition = camera.CapturePose().Eye;
            var avatarCount = scene.AvatarCount;
            var cameraMoved = float.IsFinite(_preparedRemoteAvatarCameraPosition.X) == false
                || Vector2.DistanceSquared(
                    new Vector2(cameraPosition.X, cameraPosition.Y),
                    new Vector2(_preparedRemoteAvatarCameraPosition.X, _preparedRemoteAvatarCameraPosition.Y)) >= 16f;
            var now = Stopwatch.GetTimestamp();
            var animatedSeconds = SelectAnimatedOverlayRebuildSeconds(
                _activeRemoteAvatarMesh?.HasAnimatedObjects == true,
                _activeRemoteAvatarMesh?.NearestAnimatedDistance ?? float.PositiveInfinity);
            var flexibleDue = _activeRemoteAvatarMesh?.HasAnimatedObjects == true
                && Stopwatch.GetElapsedTime(_lastRemoteAvatarFlexibleRebuildTimestamp, now).TotalSeconds >= animatedSeconds;
            var jellyAvatars = JellyAvatars;
            var jellyRevision = Volatile.Read(ref _jellyAvatarsRevision);
            var hiddenAvatars = HiddenAvatars;
            var animeshPalettes = AnimeshPalettes;
            var animeshRevision = AnimeshPaletteRevision;
            WorldAvatarRevisionSet? pendingRevisions = null;
            if (version.Generation == _preparedRemoteAvatarGeneration
                && selfAvatarId == _preparedRemoteSelfAvatarId
                && cameraMoved == false
                && flexibleDue == false
                && jellyRevision == _preparedRemoteAvatarJellyRevision
                && animeshRevision == _preparedRemoteAvatarAnimeshRevision)
            {
                if (version.AvatarGeometryVersion == _preparedRemoteAvatarGeometryVersion)
                {
                    return;
                }

                // Capture the revision map only when something actually changed; doing it before
                // these checks allocated a dictionary on every rendered frame.
                pendingRevisions = scene.CaptureAvatarRevisions();
                if (RemoteIncludedAvatarsChanged(pendingRevisions, avatarCount) == false)
                {
                    // The version may have moved only for avatars this overlay does not draw; the cached
                    // fragments would produce an identical mesh, so the merge/pack can be skipped.
                    return;
                }
            }

            // In a crowded region the remote overlay can take seconds to build. Anchor the cadence
            // to the completion time and scale it with the build cost; the previous start-anchored
            // 2 s cap made the build run back-to-back forever, burning a core and drowning the
            // renderer in allocations and GC pauses.
            var buildSeconds = Interlocked.Read(ref _lastRemoteAvatarBuildMilliseconds) / 1000.0;
            var minimumInterval = Math.Clamp(buildSeconds * 3.0, 0.15, 10.0);
            // Flexible prims in the overlay used to bypass this throttle, so a crowd whose hair and
            // skirts animate rebuilt the entire remote mesh back-to-back forever (1.1M vertices and
            // gigabytes of allocation per build at a busy region). Peers animate at the same paced
            // cadence instead. Camera movement used to bypass the gate too: walking 4 m re-armed a
            // 328 ms/171 MB build immediately after the previous one completed, producing a
            // continuous build/upload/GC loop. Camera-driven LOD refreshes now share the cadence.
            if (_preparedRemoteAvatarGeometryVersion >= 0
                && animeshRevision == _preparedRemoteAvatarAnimeshRevision
                && Stopwatch.GetElapsedTime(_lastRemoteAvatarBuildCompletedTimestamp, now).TotalSeconds < minimumInterval)
            {
                return;
            }

            var avatarRevisions = pendingRevisions ?? scene.CaptureAvatarRevisions();
            var snapshot = scene.CaptureAvatarOverlay();
            var geometries = scene.CaptureAvatarGeometry();
            var token = _meshLifetime.Token;
            var drawDistance = GetDrawDistance();
            var flexibleTime = FlexibleAnimationTime(now);
            var flexibleSimulator = _flexibleSimulator;
            _lastRemoteAvatarFlexibleRebuildTimestamp = now;
            var reuseBuffers = _retiredRemoteAvatarBuffers;
            _retiredRemoteAvatarBuffers = null;
            var build = Task.Run(
                () =>
                {
                    var started = Stopwatch.GetTimestamp();
                    var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                    var prepared = PrepareMesh(WorldAvatarOverlayBuilder.Build(
                        snapshot,
                        geometries,
                        cameraPosition,
                        drawDistance,
                        flexibleSimulator,
                        flexibleTime,
                        selfAvatarId,
                        AvatarOverlayFilter.RemoteOnly,
                        MaximumFullRemoteAvatars,
                        avatarRevisions,
                        _remoteAvatarFragments,
                        jellyAvatars,
                        jellyRevision,
                        hiddenAvatars,
                        animeshPalettes: animeshPalettes,
                        animeshRevision: animeshRevision,
                        reuseBuffers: reuseBuffers));
                    _remoteAvatarFragments.PruneNotIncluded();
                    Interlocked.Exchange(ref _lastRemoteAvatarBuildMilliseconds, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    var remoteBuildAllocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                    Interlocked.Exchange(ref _lastRemoteAvatarBuildAllocationBytes, remoteBuildAllocated);
                    Interlocked.Add(ref _remoteAvatarMeshBuildAllocatedBytes, remoteBuildAllocated);
                    Interlocked.Increment(ref _remoteAvatarMeshBuilds);
                    return new RemoteAvatarMeshBuildResult(
                        prepared,
                        snapshot.Revision,
                        snapshot.TextureRevision,
                        snapshot.Generation);
                },
                token);
            _remoteAvatarMeshBuild = build;
            _ = build.ContinueWith(
                task =>
                {
                    if (task.IsCompletedSuccessfully == false || token.IsCancellationRequested == true)
                    {
                        return;
                    }

                    var result = task.Result;
                    if (scene.IsCurrentGeneration(result.Generation) != true)
                    {
                        return;
                    }

                    // Publish the included set before the pending-mesh exchange (a full fence), so the
                    // render thread that consumes the mesh also sees the revision snapshot.
                    var includedIds = _remoteAvatarFragments.IncludedAvatarIds;
                    var includedRevisions = new Dictionary<Guid, long>(includedIds.Count);
                    foreach (var includedId in includedIds)
                    {
                        if (avatarRevisions.Revisions.TryGetValue(includedId, out var includedRevision))
                        {
                            includedRevisions[includedId] = includedRevision;
                        }
                    }

                    _preparedRemoteIncludedRevisions = includedRevisions;
                    _preparedRemoteAvatarCount = avatarCount;
                    Interlocked.Exchange(ref _pendingRemoteAvatarMesh, result.Mesh);
                    _lastRemoteAvatarBuildCompletedTimestamp = Stopwatch.GetTimestamp();
                    _preparedRemoteAvatarGeometryVersion = version.AvatarGeometryVersion;
                    _preparedRemoteAvatarRevision = result.Revision;
                    _preparedRemoteAvatarTextureRevision = result.TextureRevision;
                    _preparedRemoteAvatarGeneration = result.Generation;
                    _preparedRemoteAvatarJellyRevision = jellyRevision;
                    _preparedRemoteAvatarAnimeshRevision = animeshRevision;
                    _preparedRemoteAvatarCameraPosition = cameraPosition;
                    _preparedRemoteSelfAvatarId = selfAvatarId;
                    Dispatcher.UIThread.Post(RequestNextFrameRendering);
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        /// <summary>
        /// True when an avatar the last remote overlay included has a new per-avatar revision, or the
        /// scene's avatar count changed. A change to a peer outside the overlay (distant, proxy or
        /// impostor tier) leaves the merged overlay identical and does not need a rebuild.
        /// </summary>
        private bool RemoteIncludedAvatarsChanged(WorldAvatarRevisionSet revisions, int avatarCount)
        {
            if (_preparedRemoteIncludedRevisions is null || avatarCount != _preparedRemoteAvatarCount)
            {
                return true;
            }

            foreach (var pair in _preparedRemoteIncludedRevisions)
            {
                if (revisions.Revisions.TryGetValue(pair.Key, out var current) == false
                    || current != pair.Value)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Rebuilds only the flexible-path prims into their own mesh. These prims simulate on a fixed cadence;
        /// keeping them out of the static mesh means that cadence no longer re-tessellates and re-uploads the
        /// whole region.
        /// </summary>
        private void QueueFlexibleMeshBuild()
        {
            var scene = Scene;
            var camera = Camera;
            if (scene is null
                || camera is null
                || _flexibleMeshBuild is { IsCompleted: false }
                || Volatile.Read(ref _pendingFlexibleMesh) is not null)
            {
                return;
            }

            if (_timeFrozen == true && _activeFlexibleMesh is not null && _flexibleRebuildAfterFreeze == false)
            {
                // The flexible simulator advances on wall time and would bend prims between
                // deterministic captures; the current mesh stays until the clock is unfrozen.
                return;
            }

            // This mesh also carries low-poly proxy bodies for remote avatars beyond the full-overlay limit,
            // and the flexible/glTF-animated worn linksets kept out of the bind-pose avatar overlay.
            var hasAnimatedWorn = scene.HasAnimatedWornObjects;
            var animeshPalettes = AnimeshPalettes;
            var animeshRevision = AnimeshPaletteRevision;
            var hasDynamicPrims = scene.HasFlexibleObjects
                || scene.HasMovingObjects
                || hasAnimatedWorn
                || animeshPalettes.Count > 0;
            var hasMovingOnlyDynamic = scene.HasMovingObjects && scene.HasFlexibleObjects == false && hasAnimatedWorn == false;
            var hasProxyAvatars = scene.AvatarCount > MaximumFullRemoteAvatars + 1;
            if (hasDynamicPrims == false && hasProxyAvatars == false)
            {
                _activeFlexibleMesh = null;
                _flexiblePrimaryVertices = null;
                _flexiblePrimaryIndices = null;
                _flexibleProxyVertices = null;
                _flexibleProxyIndices = null;
                _mergedFlexibleVertices = null;
                _mergedFlexibleIndices = null;
                _flexibleIndexCount = 0;
                _flexibleTriangleCount = 0;
                return;
            }

            var version = scene.CaptureVersion();
            if (IsSettling == true
                && _preparedFlexibleRevision >= 0
                && version.Generation == _preparedFlexibleGeneration)
            {
                // The settling cover hides the world and the object stream is still arriving: every new
                // prim bumps the scene revision, so rebuilding the dynamic mesh behind the cover
                // re-tessellated and reallocated the growing flexible mesh dozens of times during
                // region entry. Keep the first settling build (or a scene generation change), then wait
                // for the reveal.
                return;
            }

            var cameraPosition = camera.CapturePose().Eye;
            var volumeLodFactor = (float)VolumeLodFactor;
            var selfAvatarId = scene.CaptureSelfAvatarPresentation().AvatarId;
            var cameraMoved = float.IsFinite(_preparedFlexibleCameraPosition.X) == false
                || Vector2.DistanceSquared(
                    new Vector2(cameraPosition.X, cameraPosition.Y),
                    new Vector2(_preparedFlexibleCameraPosition.X, _preparedFlexibleCameraPosition.Y)) >= 16f;
            var now = Stopwatch.GetTimestamp();
            var jellyAvatars = JellyAvatars;
            var jellyRevision = Volatile.Read(ref _jellyAvatarsRevision);
            var hiddenAvatars = HiddenAvatars;
            var hiddenObjects = HiddenObjects;
            var excludeWornAvatarId = _mouselookMode ? selfAvatarId : Guid.Empty;
            var structureChanged = version.Revision != _preparedFlexibleRevision
                || version.Generation != _preparedFlexibleGeneration
                || jellyRevision != _preparedFlexibleJellyRevision
                || animeshRevision != _preparedAnimeshRevision
                || excludeWornAvatarId != _preparedFlexibleExcludeWornAvatarId;
            var dynamicRebuildSeconds = animeshPalettes.Count > 0
                ? AvatarFlexibleRebuildSeconds
                : hasMovingOnlyDynamic == true && hasProxyAvatars == false
                    ? double.PositiveInfinity
                    : hasAnimatedWorn == true
                        ? Math.Min(
                            FlexibleRebuildSeconds,
                            SelectAnimatedOverlayRebuildSeconds(true, _activeFlexibleMesh?.NearestAvatarAnimatedDistance ?? 0f))
                        : FlexibleRebuildSeconds;
            // A 0.05 s animesh cadence cannot be met by a 129 ms build, and camera moves bypassed
            // the cadence entirely, so the flexible mesh ran back-to-back during movement. Anchor
            // every rebuild (camera, structure or animation) to the completion time and the last
            // build cost; palette changes (animeshRevision) may still refresh immediately.
            var flexibleBuildSeconds = Interlocked.Read(ref _lastFlexibleMeshBuildMilliseconds) / 1000.0;
            var minimumRebuildInterval = Math.Clamp(flexibleBuildSeconds * 3.0, 0.1, 2.0);
            dynamicRebuildSeconds = Math.Max(dynamicRebuildSeconds, minimumRebuildInterval);
            var flexibleDue = _flexibleRebuildAfterFreeze
                || (_preparedFlexibleRevision >= 0
                    && Stopwatch.GetElapsedTime(_lastFlexibleMeshRebuildTimestamp, now).TotalSeconds >= dynamicRebuildSeconds);
            var sinceCompletion = Stopwatch.GetElapsedTime(_lastFlexibleMeshBuildCompletedTimestamp, now).TotalSeconds;
            if (_preparedFlexibleRevision >= 0
                && _preparedFlexibleGeneration == version.Generation
                && animeshRevision == _preparedAnimeshRevision
                && sinceCompletion < minimumRebuildInterval)
            {
                return;
            }
            if (structureChanged == false && cameraMoved == false && flexibleDue == false)
            {
                return;
            }

            _flexibleRebuildAfterFreeze = false;
            _lastFlexibleMeshRebuildTimestamp = now;
            // Worn dynamic attachments are placed by their live joint-following transforms, so only
            // capture the attachment dictionaries when such objects exist; otherwise keep the cheap
            // shared static snapshot.
            var snapshot = hasAnimatedWorn || animeshPalettes.Count > 0
                ? scene.CaptureDynamicBuild(animeshPalettes)
                : scene.Capture(includeAttachmentState: false);
            var token = _meshLifetime.Token;
            var drawDistance = GetDrawDistance();
            var flexibleTime = FlexibleAnimationTime(now);
            var flexibleSimulator = _flexibleSimulator;
            var reuseVertices = _flexiblePrimaryVertices;
            var reuseIndices = _flexiblePrimaryIndices;
            var reuseProxyVertices = _flexibleProxyVertices;
            var reuseProxyIndices = _flexibleProxyIndices;
            var reuseMergedVertices = _mergedFlexibleVertices;
            var reuseMergedIndices = _mergedFlexibleIndices;
            var build = Task.Run(
                () =>
                {
                    var started = Stopwatch.GetTimestamp();
                    var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                    var flexibleMesh = hasDynamicPrims
                        ? WorldMeshBuilder.Build(
                            snapshot,
                            cameraPosition,
                            drawDistance,
                            includeAvatars: false,
                            flexibleSimulator,
                            flexibleTime,
                            _terrainCache,
                            WorldGeometryFilter.Flexible,
                            publishedStaticRevision: _preparedRevision,
                            volumeLodFactor: volumeLodFactor,
                            jellyAvatars: jellyAvatars,
                            hiddenAvatars: hiddenAvatars,
                            animeshPalettes: animeshPalettes,
                            excludeWornAvatarId: excludeWornAvatarId,
                            hiddenObjects: hiddenObjects,
                            reuseVertices: reuseVertices,
                            reuseIndices: reuseIndices)
                        : null;
                    var proxyMesh = hasProxyAvatars
                        ? WorldAvatarProxyBuilder.Build(
                            snapshot,
                            cameraPosition,
                            drawDistance,
                            selfAvatarId,
                            MaximumFullRemoteAvatars,
                            hiddenAvatars,
                            reuseProxyVertices,
                            reuseProxyIndices)
                        : null;
                    var mergedVertices = reuseMergedVertices;
                    var mergedIndices = reuseMergedIndices;
                    var prepared = PrepareMesh(MergeDynamicMeshes(
                        flexibleMesh,
                        proxyMesh,
                        snapshot.Generation,
                        snapshot.Textures,
                        ref mergedVertices,
                        ref mergedIndices));
                    Interlocked.Exchange(ref _lastFlexibleMeshBuildMilliseconds, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    var flexibleBuildAllocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                    Interlocked.Exchange(ref _lastFlexibleMeshBuildAllocationBytes, flexibleBuildAllocated);
                    Interlocked.Add(ref _flexibleMeshBuildAllocatedBytes, flexibleBuildAllocated);
                    Interlocked.Increment(ref _flexibleMeshBuilds);
                    return new FlexibleMeshBuildResult(
                        prepared,
                        flexibleMesh?.Vertices ?? Array.Empty<WorldVertex>(),
                        flexibleMesh?.Indices ?? Array.Empty<uint>(),
                        proxyMesh?.Vertices ?? Array.Empty<WorldVertex>(),
                        proxyMesh?.Indices ?? Array.Empty<uint>(),
                        mergedVertices,
                        mergedIndices);
                },
                token);
            _flexibleMeshBuild = build;
            _ = build.ContinueWith(
                task =>
                {
                    if (task.IsCompletedSuccessfully == false || token.IsCancellationRequested == true)
                    {
                        return;
                    }

                    if (scene.IsCurrentGeneration(snapshot.Generation) != true)
                    {
                        return;
                    }

                    Interlocked.Exchange(ref _pendingFlexibleMesh, task.Result);
                    _lastFlexibleMeshBuildCompletedTimestamp = Stopwatch.GetTimestamp();
                    _preparedFlexibleRevision = snapshot.Revision;
                    _preparedFlexibleGeneration = snapshot.Generation;
                    _preparedFlexibleJellyRevision = jellyRevision;
                    _preparedAnimeshRevision = animeshRevision;
                    _preparedFlexibleExcludeWornAvatarId = excludeWornAvatarId;
                    _preparedFlexibleCameraPosition = cameraPosition;
                    Dispatcher.UIThread.Post(RequestNextFrameRendering);
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        /// <summary>Concatenates the flexible-prim mesh and the avatar-proxy mesh into one dynamic draw mesh.</summary>
        private static WorldMesh MergeDynamicMeshes(
            WorldMesh? primary,
            WorldMesh? secondary,
            long generation,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures,
            ref WorldVertex[]? mergedVertices,
            ref uint[]? mergedIndices)
        {
            if (primary is null && secondary is null)
            {
                mergedVertices = null;
                mergedIndices = null;
                return new WorldMesh([], [], [], textures, generation) { HasDynamicPrims = true };
            }

            if (primary is null)
            {
                mergedVertices = null;
                mergedIndices = null;
                return secondary!;
            }

            if (secondary is null)
            {
                mergedVertices = null;
                mergedIndices = null;
                return primary;
            }

            // Every element is written below; skip zero-filling multi-megabyte vertex/index buffers.
            // Reuse the previous merged buffers when the combined topology is unchanged.
            var vertexCount = primary.Vertices.Length + secondary.Vertices.Length;
            var vertices = mergedVertices is not null && mergedVertices.Length == vertexCount
                ? mergedVertices
                : GC.AllocateUninitializedArray<WorldVertex>(vertexCount);
            mergedVertices = vertices;
            primary.Vertices.AsSpan().CopyTo(vertices);
            // Both meshes number their material slots from zero, but picks resolve a face through the
            // merged mesh's slot table, so give the secondary mesh a disjoint slot range and carry a
            // combined slot -> texture-entry map. MaterialSlot is CPU-only (never uploaded).
            var primarySlotCount = primary.MaterialFaceIndices.Count;
            foreach (var vertex in primary.Vertices)
            {
                primarySlotCount = Math.Max(primarySlotCount, vertex.MaterialSlot + 1);
            }

            var secondarySlotCount = secondary.MaterialFaceIndices.Count;
            foreach (var vertex in secondary.Vertices)
            {
                secondarySlotCount = Math.Max(secondarySlotCount, vertex.MaterialSlot + 1);
            }

            for (var index = 0; index < secondary.Vertices.Length; index++)
            {
                var vertex = secondary.Vertices[index];
                vertices[primary.Vertices.Length + index] = vertex with
                {
                    MaterialSlot = vertex.MaterialSlot + primarySlotCount,
                };
            }

            var materialFaceIndices = new int[primarySlotCount + secondarySlotCount];
            for (var index = 0; index < primarySlotCount; index++)
            {
                materialFaceIndices[index] = index < primary.MaterialFaceIndices.Count
                    ? primary.MaterialFaceIndices[index]
                    : -1;
            }

            for (var index = 0; index < secondarySlotCount; index++)
            {
                // Avatar proxy slots already use the texture-entry index directly.
                materialFaceIndices[primarySlotCount + index] =
                    index < secondary.MaterialFaceIndices.Count
                    && secondary.MaterialFaceIndices[index] >= 0
                        ? secondary.MaterialFaceIndices[index]
                        : index;
            }

            var indexCount = primary.Indices.Length + secondary.Indices.Length;
            var indices = mergedIndices is not null && mergedIndices.Length == indexCount
                ? mergedIndices
                : GC.AllocateUninitializedArray<uint>(indexCount);
            mergedIndices = indices;
            primary.Indices.AsSpan().CopyTo(indices);
            var vertexOffset = (uint)primary.Vertices.Length;
            for (var index = 0; index < secondary.Indices.Length; index++)
            {
                indices[primary.Indices.Length + index] = secondary.Indices[index] + vertexOffset;
            }

            var batches = new List<WorldDrawBatch>(primary.Batches.Count + secondary.Batches.Count);
            batches.AddRange(primary.Batches);
            foreach (var batch in secondary.Batches)
            {
                batches.Add(batch with { StartIndex = batch.StartIndex + primary.Indices.Length });
            }

            return new WorldMesh(vertices, indices, batches, primary.Textures, generation)
            {
                HasDynamicPrims = true,
                MaterialFaceIndices = materialFaceIndices,
            };
        }

        private float GetDrawDistance()
        {
            if (DrawDistance > 0)
            {
                return DrawDistance;
            }

            return SelectQualityDrawDistance(QualityLevel);
        }

        /// <summary>Quality-preset draw distance: Low 64 m, Balanced 96 m, High 160 m, Ultra 256 m.</summary>
        public static float SelectQualityDrawDistance(int qualityLevel)
        {
            return qualityLevel switch
            {
                0 => 64f,
                2 => 160f,
                3 => 256f,
                _ => 96f,
            };
        }

        /// <summary>Minimum projected batch radius in pixels; Ultra keeps the smallest details.</summary>
        public static float SelectQualityMinimumPixelRadius(int qualityLevel)
        {
            return qualityLevel switch
            {
                0 => 1.5f,
                2 => 0.5f,
                3 => 0.25f,
                _ => MinimumBatchPixelRadius,
            };
        }

        /// <summary>Directional shadow resolution per cascade: Ultra doubles the Balanced/High map.</summary>
        internal static int SelectQualityShadowMapSize(int qualityLevel)
        {
            return qualityLevel >= 3 ? UltraShadowMapSize : BalancedShadowMapSize;
        }

        /// <summary>Spot/point shadow atlas half-size: Ultra doubles the Balanced/High slots.</summary>
        internal static int SelectQualitySpotShadowMapSize(int qualityLevel)
        {
            return qualityLevel >= 3 ? UltraSpotShadowMapSize : BalancedSpotShadowMapSize;
        }

        /// <summary>Reflection-probe cube face size: Ultra doubles the Balanced/High cubes.</summary>
        internal static int SelectQualityProbeCaptureSize(int qualityLevel)
        {
            return qualityLevel >= 3 ? UltraProbeCaptureSize : BalancedProbeCaptureSize;
        }

        /// <summary>
        /// Points the shadow/spot/probe size fields at the current preset. Resource objects are not
        /// touched here; callers delete and recreate them when the size actually changes.
        /// </summary>
        private void ApplyQualityPresetSizes()
        {
            _shadowMapSize = SelectQualityShadowMapSize(QualityLevel);
            _spotShadowMapSize = SelectQualitySpotShadowMapSize(QualityLevel);
            _pointShadowFaceSize = _spotShadowMapSize / 2;
            _probeCaptureSize = SelectQualityProbeCaptureSize(QualityLevel);
        }

        /// <summary>
        /// Recreates the shadow, spot-shadow and reflection-probe targets after a quality change altered
        /// their resolutions. Runs with the GL context current; a failed probe/resource recreate clears
        /// the affected state through the existing Create* failure paths.
        /// </summary>
        private void ApplyPendingQualityTargetSizes(OpenGlApi api)
        {
            if (_qualityTargetsPending == false || _glResourcesInitialized == false)
            {
                return;
            }

            _qualityTargetsPending = false;
            ApplyQualityPresetSizes();
            // Order matches InitializeResources: probes first, then the shadow atlases. Probe creation
            // failure also tears down the shadow resources, so those are recreated unconditionally after.
            DeleteProbeCaptureResources(api);
            DeleteShadowResources(api);
            DeleteSpotShadowResources(api);
            CreateProbeCaptureResources(api);
            CreateShadowResources(api, _glProfileType);
            CreateSpotShadowResources(api);
            RequestNextFrameRendering();
        }

        private void CancelMeshBuild()
        {
            _meshLifetime.Cancel();
            _meshLifetime.Dispose();
            _meshLifetime = new CancellationTokenSource();
            _meshBuild = null;
            _avatarMeshBuild = null;
            _remoteAvatarMeshBuild = null;
            _flexibleMeshBuild = null;
            Interlocked.Exchange(ref _pendingMesh, null);
            Interlocked.Exchange(ref _pendingAvatarMesh, null);
            Interlocked.Exchange(ref _pendingRemoteAvatarMesh, null);
            Interlocked.Exchange(ref _pendingFlexibleMesh, null);
            _preparedRevision = -1;
            _preparedStaticRevision = -1;
            _lastObservedRevision = -1;
            _lastRevisionAdvanceTimestamp = 0;
            _preparedTextureRevision = -1;
            _preparedGeneration = -1;
            _lastMeshBuildCompletedTimestamp = 0;
            _preparedCameraPosition = new Vector3(float.NaN);
            _lastFlexibleMeshBuildCompletedTimestamp = 0;
            _preparedFlexibleRevision = -1;
            _preparedFlexibleGeneration = -1;
            _preparedFlexibleJellyRevision = -1;
            _preparedFlexibleCameraPosition = new Vector3(float.NaN);
            _preparedAvatarGeometryVersion = -1;
            _preparedAvatarRevision = -1;
            _preparedAvatarTextureRevision = -1;
            _preparedAvatarGeneration = -1;
            _preparedAvatarCameraPosition = new Vector3(float.NaN);
            _preparedRemoteAvatarGeometryVersion = -1;
            _preparedRemoteIncludedRevisions = null;
            _preparedRemoteAvatarCount = -1;
            _preparedRemoteAvatarRevision = -1;
            _preparedRemoteAvatarTextureRevision = -1;
            _preparedRemoteAvatarGeneration = -1;
            _preparedRemoteAvatarJellyRevision = -1;
            _preparedRemoteAvatarCameraPosition = new Vector3(float.NaN);
            _renderedViewProjection = null;
            _lastFrameTimestamp = 0;
        }

        private void ResetOpenGlHandles()
        {
            _glResourcesInitialized = false;
            _qualityTargetsPending = false;
            _vertexArray = 0;
            _vertexBuffer = 0;
            _indexBuffer = 0;
            _standbyVertexArray = 0;
            _standbyVertexBuffer = 0;
            _standbyIndexBuffer = 0;
            InvalidateMaterialTextureBindings();
            _staticUpload = null;
            _staticUploadVertexOffset = 0;
            _staticUploadIndexOffset = 0;
            _activeStaticTextureIds.Clear();
            _activeAvatarTextureIds.Clear();
            _activeRemoteAvatarTextureIds.Clear();
            _activeFlexibleTextureIds.Clear();
            _activeHudTextureIds.Clear();
            _activeTextureIdCache = null;
            ResetGpuTextureBudget();
            _gpuTextureEvictions = 0;
            _gpuTextureResolutionReductions = 0;
            _gpuTextureUploadFailures = 0;
            _lastGpuTextureUploadError = 0;
            _avatarVertexArray = 0;
            _avatarVertexBuffer = 0;
            _avatarIndexBuffer = 0;
            _activeAvatarMesh = null;
            _retiredAvatarBuffers = null;
            _pendingAvatarMesh = null;
            _avatarMeshBuild = null;
            _preparedAvatarGeometryVersion = -1;
            _preparedAvatarRevision = -1;
            _preparedAvatarTextureRevision = -1;
            _preparedAvatarGeneration = -1;
            _preparedAvatarCameraPosition = new Vector3(float.NaN);
            _avatarIndexCount = 0;
            _avatarTriangleCount = 0;
            _remoteAvatarVertexArray = 0;
            _remoteAvatarVertexBuffer = 0;
            _remoteAvatarIndexBuffer = 0;
            _activeRemoteAvatarMesh = null;
            _retiredRemoteAvatarBuffers = null;
            _pendingRemoteAvatarMesh = null;
            _remoteAvatarMeshBuild = null;
            _preparedRemoteAvatarGeometryVersion = -1;
            _preparedRemoteIncludedRevisions = null;
            _preparedRemoteAvatarCount = -1;
            _lastRemoteAvatarBuildCompletedTimestamp = 0;
            _preparedRemoteAvatarRevision = -1;
            _preparedRemoteAvatarTextureRevision = -1;
            _preparedRemoteAvatarGeneration = -1;
            _preparedRemoteAvatarCameraPosition = new Vector3(float.NaN);
            _remoteAvatarIndexCount = 0;
            _flexibleVertexArray = 0;
            _flexibleVertexBuffer = 0;
            _flexibleIndexBuffer = 0;
            _activeFlexibleMesh = null;
            _flexiblePrimaryVertices = null;
            _flexiblePrimaryIndices = null;
            _flexibleProxyVertices = null;
            _flexibleProxyIndices = null;
            _mergedFlexibleVertices = null;
            _mergedFlexibleIndices = null;
            _pendingFlexibleMesh = null;
            _flexibleMeshBuild = null;
            _lastFlexibleMeshBuildCompletedTimestamp = 0;
            _preparedFlexibleRevision = -1;
            _preparedFlexibleGeneration = -1;
            _preparedFlexibleJellyRevision = -1;
            _preparedFlexibleCameraPosition = new Vector3(float.NaN);
            _flexibleIndexCount = 0;
            _flexibleTriangleCount = 0;
            _hudVertexArray = 0;
            _hudVertexBuffer = 0;
            _hudIndexBuffer = 0;
            _activeHudMesh = null;
            _hudRevision = -1;
            _hudAvatarVersion = -1;
            _hudTextureRevision = -1;
            _hudGeneration = -1;
            _hudAspect = 0;
            _hudSelfId = Guid.Empty;
            _hudScanTimestamp = 0;
            ResetNameTagHandles();
            _remoteAvatarTriangleCount = 0;
            _selfSkin.Reset();
            _remoteSkin.Reset();
            _lastSkinTimestamp = 0;
            _particleVertexArray = 0;
            _particleVertexBuffer = 0;
            _particleVertexBufferCapacityBytes = 0;
            _program = 0;
            _skyProgram = 0;
            _skyVertexArray = 0;
            _skyVertexBuffer = 0;
            _postProgram = 0;
            _casProgram = 0;
            _casFramebuffer = 0;
            _casTexture = 0;
            _casWidth = 0;
            _casHeight = 0;
            _casActive = false;
            _casTargetUnavailable = false;
            _ssaoProgram = 0;
            _luminanceProgram = 0;
            _exposureProgram = 0;
            _luminanceFramebuffer = 0;
            _exposureFramebuffer = 0;
            _luminanceTexture = 0;
            _exposureTextureA = 0;
            _exposureTextureB = 0;
            _autoExposureTexture = 0;
            _autoExposureActive = false;
            _autoExposureTargetsUnavailable = false;
            _autoExposureHistoryValid = false;
            _lastAutoExposureTimestamp = 0;
            _ssaoFramebuffer = 0;
            _ssaoTexture = 0;
            _ssaoBlurFramebuffer = 0;
            _ssaoBlurTexture = 0;
            _ssaoWidth = 0;
            _ssaoHeight = 0;
            _sceneFramebuffer = 0;
            _sceneColorTexture = 0;
            _sceneDepthTexture = 0;
            _sceneWidth = 0;
            _sceneHeight = 0;
            _probeFramebuffer = 0;
            _probeDepthTexture = 0;
            Array.Clear(_probeCubeTextures);
            Array.Clear(_capturedProbeKeys);
            Array.Clear(_probeCaptureTargetKeys);
            Array.Clear(_probeCaptureFace);
            Array.Clear(_probeCapturedOnce);
            _capturedProbeCount = 0;
            _shadowFramebuffer = 0;
            _shadowDepthTexture = 0;
            _shadowColorTexture = 0;
            _shadowProgram = 0;
            _shadowReady = false;
            Array.Clear(_shadowCascadeCaptured);
            _shadowFrameCounter = 0;
            _shadowNeedsCapture = true;
            _shadowCapturedCenter = new Vector3(float.NaN);
            _shadowCapturedRevision = -1;
            _shadowCapturedLightDirection = new Vector3(float.NaN);
            _shadowNextCascade = 0;
            _shadowSplit = 0;
            _mirrorFramebuffer = 0;
            _mirrorColorTexture = 0;
            _mirrorDepthTexture = 0;
            _mirrorReady = false;
            _mirrorCaptured = false;
            _mirrorFrameCounter = 0;
            _mirrorProbe = null;
            _mirrorViewProjection = Matrix4x4.Identity;
            _waterReflectionFramebuffer = 0;
            _waterReflectionColorTexture = 0;
            _waterReflectionDepthTexture = 0;
            _waterReflectionReady = false;
            _waterReflectionCaptured = false;
            _waterReflectionFrameCounter = 0;
            _waterReflectionViewProjection = Matrix4x4.Identity;
            _spotShadowFramebuffer = 0;
            _spotShadowColorTexture = 0;
            _spotShadowDepthTexture = 0;
            Array.Clear(_spotShadowCaptured);
            _checkerTexture = 0;
            _uvDebugCheckerTexture = 0;
            _activeMesh = null;
            _gpuStaticCells.Clear();
            _gpuStaticCellsByIndex.Clear();
            _pendingStaticCellOrder.Clear();
            _pendingStaticCellParts.Clear();
            _pendingStaticBuild = null;
            _staticMeshUsesCells = false;
            _activeStaticGeneration = -1;
            _occlusionProgram = 0;
            _occlusionVertexArray = 0;
            _occlusionVertexBuffer = 0;
            _selectionProgram = 0;
            _selectionVertexArray = 0;
            _selectionVertexBuffer = 0;
            _selectionIndexBuffer = 0;
            _rectHighlightVertexArray = 0;
            _rectHighlightVertexBuffer = 0;
            _rectHighlightIndexBuffer = 0;
            _selectionLayer.Reset();
            _rectHighlightLayer.Reset();
            _rectSelectHighlightRoots.Clear();
            _rectSelectHighlightFamilySet.Clear();
            _rectSelectHighlightFamilyHash = 0;
            _occlusionCullingSupported = false;
            _staticCellOcclusion.Clear();
            _frameOccludedStaticCells = 0;
            _particles.Clear();
            _lastParticleTimestamp = 0;
            _lastFlexibleRebuildTimestamp = 0;
            _lastFlexibleMeshRebuildTimestamp = 0;
            _lastFlexibleMeshBuildCompletedTimestamp = 0;
            _lastAvatarFlexibleRebuildTimestamp = 0;
            _flexibleSimulator.Clear();
            _textureUploads.Clear();
            _queuedTextureUploads.Clear();
            _gpuTextures.Clear();
            _gpuTextureBytes = 0;
            _indexCount = 0;
            _triangleCount = 0;
            _visibleBatchCount = 0;
        }

        private void InitializeResources(OpenGlApi api, GlInterface gl)
        {
            api.GenVertexArrays(1, out _vertexArray);
            api.BindVertexArray(_vertexArray);
            api.GenBuffers(1, out _vertexBuffer);
            api.GenBuffers(1, out _indexBuffer);
            api.GenVertexArrays(1, out _standbyVertexArray);
            api.BindVertexArray(_standbyVertexArray);
            api.GenBuffers(1, out _standbyVertexBuffer);
            api.GenBuffers(1, out _standbyIndexBuffer);
            api.GenVertexArrays(1, out _avatarVertexArray);
            api.BindVertexArray(_avatarVertexArray);
            api.GenBuffers(1, out _avatarVertexBuffer);
            api.GenBuffers(1, out _avatarIndexBuffer);
            api.GenVertexArrays(1, out _remoteAvatarVertexArray);
            api.BindVertexArray(_remoteAvatarVertexArray);
            api.GenBuffers(1, out _remoteAvatarVertexBuffer);
            api.GenBuffers(1, out _remoteAvatarIndexBuffer);
            api.GenVertexArrays(1, out _flexibleVertexArray);
            api.BindVertexArray(_flexibleVertexArray);
            api.GenBuffers(1, out _flexibleVertexBuffer);
            api.GenBuffers(1, out _flexibleIndexBuffer);
            api.GenVertexArrays(1, out _particleVertexArray);
            api.BindVertexArray(_particleVertexArray);
            api.GenBuffers(1, out _particleVertexBuffer);

            var shaderErrors = new List<string>();
            foreach (var shaderSources in GetShaderSources(gl.ContextInfo.Version.Type))
            {
                try
                {
                    _program = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }
            if (_program == 0)
            {
                throw new NotSupportedException($"No compatible GLSL shader dialect compiled. {string.Join(" | ", shaderErrors)}");
            }

            _viewProjectionLocation = api.GetUniformLocation(_program, "uViewProjection");
            _modelLocation = api.GetUniformLocation(_program, "uModel");
            // A fresh program starts with zeroed uniforms; the cache must upload once before skipping.
            _modelUniformDirty = true;
            _lastWaterExclusionMaskUniform = null;
            api.UseProgram(_program);
            _skinLocations.Load(api, _program);
            _cameraPositionLocation = api.GetUniformLocation(_program, "uCameraPosition");
            _timeLocation = api.GetUniformLocation(_program, "uTime");
            _fogColorLocation = api.GetUniformLocation(_program, "uFogColor");
            _fogDensityLocation = api.GetUniformLocation(_program, "uFogDensity");
            _atmosFogEnabledLocation = api.GetUniformLocation(_program, "uAtmosFogEnabled");
            _atmosBlueDensityLocation = api.GetUniformLocation(_program, "uAtmosBlueDensity");
            _atmosBlueHorizonLocation = api.GetUniformLocation(_program, "uAtmosBlueHorizon");
            _atmosHazeDensityLocation = api.GetUniformLocation(_program, "uAtmosHazeDensity");
            _atmosHazeHorizonLocation = api.GetUniformLocation(_program, "uAtmosHazeHorizon");
            _atmosDensityMultiplierLocation = api.GetUniformLocation(_program, "uAtmosDensityMultiplier");
            _atmosDistanceMultiplierLocation = api.GetUniformLocation(_program, "uAtmosDistanceMultiplier");
            _atmosMaxYLocation = api.GetUniformLocation(_program, "uAtmosMaxY");
            _atmosGlowLocation = api.GetUniformLocation(_program, "uAtmosGlow");
            _atmosAmbientLocation = api.GetUniformLocation(_program, "uAtmosAmbient");
            _atmosSunlightLocation = api.GetUniformLocation(_program, "uAtmosSunlight");
            _atmosSunGlowFactorLocation = api.GetUniformLocation(_program, "uAtmosSunGlowFactor");
            _atmosCloudShadowLocation = api.GetUniformLocation(_program, "uAtmosCloudShadow");
            _textureLocation = api.GetUniformLocation(_program, "uBaseTexture");
            _normalTextureLocation = api.GetUniformLocation(_program, "uNormalTexture");
            _hdrSceneLocation = api.GetUniformLocation(_program, "uHdrScene");
            _specularTextureLocation = api.GetUniformLocation(_program, "uSpecularTexture");
            _emissiveTextureLocation = api.GetUniformLocation(_program, "uEmissiveTexture");
            _occlusionTextureLocation = api.GetUniformLocation(_program, "uOcclusionTexture");
            _textureScaleLocation = api.GetUniformLocation(_program, "uTextureScale");
            _textureOffsetLocation = api.GetUniformLocation(_program, "uTextureOffset");
            _textureRotationLocation = api.GetUniformLocation(_program, "uTextureRotation");
            _legacyTextureTransformsLocation = api.GetUniformLocation(_program, "uLegacyTextureTransforms");
            _linearColorFactorsLocation = api.GetUniformLocation(_program, "uLinearColorFactors");
            _alphaModeLocation = api.GetUniformLocation(_program, "uAlphaMode");
            _flipTextureVLocation = api.GetUniformLocation(_program, "uFlipTextureV");
            _flipTextureInputVLocation = api.GetUniformLocation(_program, "uFlipTextureInputV");
            _textureCoordinateSetLocation = api.GetUniformLocation(_program, "uTextureCoordinateSet");
            _normalTextureCoordinateSetLocation = api.GetUniformLocation(_program, "uNormalTextureCoordinateSet");
            _pbrTextureCoordinateSetLocation = api.GetUniformLocation(_program, "uPbrTextureCoordinateSet");
            _emissiveTextureCoordinateSetLocation = api.GetUniformLocation(_program, "uEmissiveTextureCoordinateSet");
            _occlusionTextureCoordinateSetLocation = api.GetUniformLocation(_program, "uOcclusionTextureCoordinateSet");
            _normalTextureTransformLocation = api.GetUniformLocation(_program, "uNormalTextureTransform");
            _normalTextureRotationLocation = api.GetUniformLocation(_program, "uNormalTextureRotation");
            _normalScaleLocation = api.GetUniformLocation(_program, "uNormalScale");
            _legacyBumpLocation = api.GetUniformLocation(_program, "uLegacyBump");
            _baseTexelLocation = api.GetUniformLocation(_program, "uBaseTexel");
            _pbrTextureTransformLocation = api.GetUniformLocation(_program, "uPbrTextureTransform");
            _pbrTextureRotationLocation = api.GetUniformLocation(_program, "uPbrTextureRotation");
            _emissiveTextureTransformLocation = api.GetUniformLocation(_program, "uEmissiveTextureTransform");
            _emissiveTextureRotationLocation = api.GetUniformLocation(_program, "uEmissiveTextureRotation");
            _occlusionTextureTransformLocation = api.GetUniformLocation(_program, "uOcclusionTextureTransform");
            _occlusionTextureRotationLocation = api.GetUniformLocation(_program, "uOcclusionTextureRotation");
            _occlusionTextureEnabledLocation = api.GetUniformLocation(_program, "uOcclusionTextureEnabled");
            _occlusionStrengthLocation = api.GetUniformLocation(_program, "uOcclusionStrength");
            _pbrFactorsLocation = api.GetUniformLocation(_program, "uPbrFactors");
            _emissiveTextureEnabledLocation = api.GetUniformLocation(_program, "uEmissiveTextureEnabled");
            _materialColorLocation = api.GetUniformLocation(_program, "uMaterialColor");
            _materialFlagsLocation = api.GetUniformLocation(_program, "uMaterialFlags");
            _unlitLocation = api.GetUniformLocation(_program, "uUnlit");
            _debugTintPbrLocation = api.GetUniformLocation(_program, "uDebugTintPbr");
            _debugViewLocation = api.GetUniformLocation(_program, "uDebugView");
            _glowLocation = api.GetUniformLocation(_program, "uGlow");
            _specularLocation = api.GetUniformLocation(_program, "uSpecular");
            _legacySpecularLocation = api.GetUniformLocation(_program, "uLegacySpecular");
            _emissiveLocation = api.GetUniformLocation(_program, "uEmissive");
            _alphaCutoffLocation = api.GetUniformLocation(_program, "uAlphaCutoff");
            _renderModeLocation = api.GetUniformLocation(_program, "uRenderMode");
            _terrainDebugLocation = api.GetUniformLocation(_program, "uTerrainDebug");
            _terrainPbrLocation = api.GetUniformLocation(_program, "uTerrainPbr");
            _terrainMetallicLocation = api.GetUniformLocation(_program, "uTerrainMetallic");
            _terrainRoughnessLocation = api.GetUniformLocation(_program, "uTerrainRoughness");
            _terrainMinimumAlphaLocation = api.GetUniformLocation(_program, "uTerrainMinimumAlpha");
            _terrainRotationLocation = api.GetUniformLocation(_program, "uTerrainRotation");
            _terrainCellSizeLocation = api.GetUniformLocation(_program, "uTerrainCellSize");
            for (var index = 0; index < _terrainBaseColorLocations.Length; index++)
            {
                _terrainBaseColorLocations[index] = api.GetUniformLocation(_program, $"uTerrainBaseColor{index}");
                _terrainEmissiveLocations[index] = api.GetUniformLocation(_program, $"uTerrainEmissive{index}");
                _terrainTransformLocations[index] = api.GetUniformLocation(_program, $"uTerrainTransform{index}");
            }
            _terrainHeightStartsLocation = api.GetUniformLocation(_program, "uTerrainHeightStarts");
            _terrainHeightRangesLocation = api.GetUniformLocation(_program, "uTerrainHeightRanges");
            for (var index = 0; index < _terrainTextureLocations.Length; index++)
            {
                _terrainTextureLocations[index] = api.GetUniformLocation(_program, $"uTerrain{index}");
            }
            _lightCountLocation = api.GetUniformLocation(_program, "uLightCount");
            for (var index = 0; index < _lightPositionLocations.Length; index++)
            {
                _lightPositionLocations[index] = api.GetUniformLocation(_program, $"uLightPosition{index}");
                _lightColorLocations[index] = api.GetUniformLocation(_program, $"uLightColor{index}");
                _lightParamsLocations[index] = api.GetUniformLocation(_program, $"uLightParams{index}");
            }
            _spotCountLocation = api.GetUniformLocation(_program, "uSpotCount");
            for (var index = 0; index < _spotPositionLocations.Length; index++)
            {
                _spotPositionLocations[index] = api.GetUniformLocation(_program, $"uSpotPosition{index}");
                _spotColorLocations[index] = api.GetUniformLocation(_program, $"uSpotColor{index}");
                _spotDirectionLocations[index] = api.GetUniformLocation(_program, $"uSpotDirection{index}");
                _spotParamsLocations[index] = api.GetUniformLocation(_program, $"uSpotParams{index}");
                _spotExtraLocations[index] = api.GetUniformLocation(_program, $"uSpotExtra{index}");
                _spotMatrixLocations[index] = api.GetUniformLocation(_program, $"uSpotMatrix{index}");
                _spotTextureLocations[index] = api.GetUniformLocation(_program, $"uSpotTexture{index}");
            }
            _probeCountLocation = api.GetUniformLocation(_program, "uProbeCount");
            for (var index = 0; index < _probePositionLocations.Length; index++)
            {
                _probePositionLocations[index] = api.GetUniformLocation(_program, $"uProbePosition{index}");
                _probeParamsLocations[index] = api.GetUniformLocation(_program, $"uProbeParams{index}");
            }
            for (var index = 0; index < _probeBoxLocations.Length; index++)
            {
                _probeAxisXLocations[index] = api.GetUniformLocation(_program, $"uProbeAxisX{index}");
                _probeAxisYLocations[index] = api.GetUniformLocation(_program, $"uProbeAxisY{index}");
                _probeAxisZLocations[index] = api.GetUniformLocation(_program, $"uProbeAxisZ{index}");
                _probeBoxLocations[index] = api.GetUniformLocation(_program, $"uProbeBox{index}");
            }
            for (var index = 0; index < _environmentMapLocations.Length; index++)
            {
                _environmentMapLocations[index] = api.GetUniformLocation(_program, $"uEnvironmentMap{index}");
            }
            _environmentMapCountLocation = api.GetUniformLocation(_program, "uEnvironmentMapCount");
            _environmentMaxLodLocation = api.GetUniformLocation(_program, "uEnvironmentMaxLod");
            _defaultEnvironmentEnabledLocation = api.GetUniformLocation(_program, "uDefaultEnvironmentEnabled");
            _defaultEnvironmentMaxLodLocation = api.GetUniformLocation(_program, "uDefaultEnvironmentMaxLod");
            _worldSunDirectionLocation = api.GetUniformLocation(_program, "uSunDirection");
            _worldSunColorLocation = api.GetUniformLocation(_program, "uSunColor");
            _worldSkyHorizonLocation = api.GetUniformLocation(_program, "uSkyHorizon");
            _worldSkyZenithLocation = api.GetUniformLocation(_program, "uSkyZenith");
            _waterColorLocation = api.GetUniformLocation(_program, "uWaterColor");
            _waterFogEnabledLocation = api.GetUniformLocation(_program, "uWaterFogEnabled");
            _waterPlaneLocation = api.GetUniformLocation(_program, "uWaterPlane");
            _waterFogColorLocation = api.GetUniformLocation(_program, "uWaterFogColor");
            _waterFogDensityLocation = api.GetUniformLocation(_program, "uWaterFogDensity");
            _waterFogKSLocation = api.GetUniformLocation(_program, "uWaterFogKS");
            _waterFresnelModelLocation = api.GetUniformLocation(_program, "uWaterFresnelModel");
            _waterFresnelScaleLocation = api.GetUniformLocation(_program, "uWaterFresnelScale");
            _waterFresnelOffsetLocation = api.GetUniformLocation(_program, "uWaterFresnelOffset");
            _waterScreenTexelSizeLocation = api.GetUniformLocation(_program, "uWaterScreenTexelSize");
            _waterRefractionScaleLocation = api.GetUniformLocation(_program, "uWaterRefractionScale");
            _waterRefractionEnabledLocation = api.GetUniformLocation(_program, "uWaterRefractionEnabled");
            _waterDepthEnabledLocation = api.GetUniformLocation(_program, "uWaterDepthEnabled");
            _waterDepthDebugLocation = api.GetUniformLocation(_program, "uWaterDepthDebug");
            _shadowDebugLocation = api.GetUniformLocation(_program, "uShadowDebug");
            _waterExclusionEnabledLocation = api.GetUniformLocation(_program, "uWaterExclusionEnabled");
            _waterExclusionMaskPassLocation = api.GetUniformLocation(_program, "uWaterExclusionMaskPass");
            _waterExclusionDebugLocation = api.GetUniformLocation(_program, "uWaterExclusionDebug");
            _waterRefractionBlurLocation = api.GetUniformLocation(_program, "uWaterRefractionBlur");
            _cameraNearFarLocation = api.GetUniformLocation(_program, "uCameraNearFar");
            _waterNormalTexturedLocation = api.GetUniformLocation(_program, "uWaterNormalTextured");
            _ambientScaleLocation = api.GetUniformLocation(_program, "uAmbientScale");
            _mirrorTextureLocation = api.GetUniformLocation(_program, "uMirrorTexture");
            _mirrorEnabledLocation = api.GetUniformLocation(_program, "uMirrorEnabled");
            _mirrorViewProjectionLocation = api.GetUniformLocation(_program, "uMirrorViewProjection");
            _waterReflectionEnabledLocation = api.GetUniformLocation(_program, "uWaterReflectionEnabled");
            _waterReflectionViewProjectionLocation = api.GetUniformLocation(_program, "uWaterReflectionViewProjection");
            _waterClipLocation = api.GetUniformLocation(_program, "uWaterClip");
            _mirrorPositionLocation = api.GetUniformLocation(_program, "uMirrorPosition");
            _mirrorAxisXLocation = api.GetUniformLocation(_program, "uMirrorAxisX");
            _mirrorAxisYLocation = api.GetUniformLocation(_program, "uMirrorAxisY");
            _mirrorAxisZLocation = api.GetUniformLocation(_program, "uMirrorAxisZ");
            _mirrorBoxLocation = api.GetUniformLocation(_program, "uMirrorBox");
            _mirrorParamsLocation = api.GetUniformLocation(_program, "uMirrorParams");
            _glProfileType = gl.ContextInfo.Version.Type;
            ApplyQualityPresetSizes();
            CreateProbeCaptureResources(api);
            CreateCheckerTexture(api);
            CreateSkyResources(api, _glProfileType);
            CreatePostResources(api, _glProfileType);
            CreateShadowResources(api, _glProfileType);
            CreateOcclusionResources(api, _glProfileType);
            CreateSelectionResources(api, _glProfileType);
            CreateManipulatorResources(api, _glProfileType);
            CreateBeamResources(api, _glProfileType);
            CreateViewerEffectResources(api, _glProfileType);
            CreateBanLineResources(api, _glProfileType);
            CreateNavigateMarkerResources(api, _glProfileType);
            CreateSpotShadowResources(api);
            CreateMirrorResources(api);
            CreateWaterReflectionResources(api);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            SetCullFace(api, true);
            api.SetCullFace(OpenGlApi.Back);
            _glResourcesInitialized = true;
        }

        /// <summary>Vertex attribute carrying four packed skin influences (joint + weight fraction), like the viewer's weight4.</summary>
        private const uint SkinWeightAttribute = 7;

        /// <summary>Texture unit of the avatar palette; units 0-4 and 8-12 hold material, shadow and probe textures.</summary>
        private const int SkinPaletteTextureUnit = 15;

        /// <summary>
        /// GPU skinning shared by the main and shadow vertex shaders, in the spirit of avatarSkinV.glsl: up to four palette
        /// matrices are blended by weight in avatar space, then the avatar root places the result in the region. Palette
        /// matrices are three RGBA32F texels each. The source avoids the words the GLSL 1.x conversions rewrite.
        /// </summary>
        private const string SkinningShaderSource = """
            uniform highp sampler2D uSkinPalette;
            uniform vec2 uSkinPaletteSize;
            uniform float uSkinEnabled;
            uniform float uSkinBase;
            uniform float uSkinRoot;
            vec3 skinNormalResult;
            vec4 paletteTexel(float matrixIndex, float column)
            {
                float row = floor((matrixIndex + 0.5) / 340.0);
                float x = (matrixIndex - row * 340.0) * 3.0 + column;
                return texture(uSkinPalette, vec2((x + 0.5) / uSkinPaletteSize.x, (row + 0.5) / uSkinPaletteSize.y));
            }
            vec3 skinPosition(vec3 position, vec3 normal)
            {
                skinNormalResult = normal;
                if (uSkinEnabled < 0.5)
                {
                    return position;
                }
                vec4 slPosition = vec4(position.x, -position.z, position.y, 1.0);
                vec4 slNormal = vec4(normal.x, -normal.z, normal.y, 0.0);
                vec4 column0 = vec4(0.0);
                vec4 column1 = vec4(0.0);
                vec4 column2 = vec4(0.0);
                float total = 0.0;
                for (int influence = 0; influence < 4; influence++)
                {
                    float packedWeight = aSkinWeight[influence];
                    float weight = fract(packedWeight);
                    if (weight > 0.0)
                    {
                        float joint = floor(packedWeight) + uSkinBase;
                        column0 += weight * paletteTexel(joint, 0.0);
                        column1 += weight * paletteTexel(joint, 1.0);
                        column2 += weight * paletteTexel(joint, 2.0);
                        total += weight;
                    }
                }
                if (total > 0.000001)
                {
                    column0 /= total;
                    column1 /= total;
                    column2 /= total;
                    slPosition = vec4(dot(column0, slPosition), dot(column1, slPosition), dot(column2, slPosition), 1.0);
                    slNormal = vec4(dot(column0, slNormal), dot(column1, slNormal), dot(column2, slNormal), 0.0);
                }
                vec4 root0 = paletteTexel(uSkinRoot, 0.0);
                vec4 root1 = paletteTexel(uSkinRoot, 1.0);
                vec4 root2 = paletteTexel(uSkinRoot, 2.0);
                vec3 placed = vec3(dot(root0, slPosition), dot(root1, slPosition), dot(root2, slPosition));
                vec3 placedNormal = vec3(dot(root0, slNormal), dot(root1, slNormal), dot(root2, slNormal));
                skinNormalResult = vec3(placedNormal.x, placedNormal.z, -placedNormal.y);
                return vec3(placed.x, placed.z, -placed.y);
            }
            """;

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetShaderSources(GlProfileType profileType)
        {
            var modernVertex = """
                in vec3 aPosition;
                in vec3 aNormal;
                in vec2 aTextureCoordinate;
                in vec2 aTextureCoordinate1;
                in vec2 aTextureCoordinate2;
                in vec2 aTextureCoordinate3;
                in vec4 aColor;
                in vec4 aSkinWeight;
                uniform mat4 uViewProjection;
                uniform mat4 uModel;
                SKINNING
                out vec3 vNormal;
                out vec3 vPosition;
                out vec2 vTextureCoordinate;
                out vec2 vTextureCoordinate1;
                out vec2 vTextureCoordinate2;
                out vec2 vTextureCoordinate3;
                out vec4 vColor;
                out float vHeight;
                void main()
                {
                    vec4 skinnedPosition = vec4(skinPosition(aPosition, aNormal), 1.0);
                    vec4 worldPosition = uModel * skinnedPosition;
                    gl_Position = uViewProjection * worldPosition;
                    vNormal = (uModel * vec4(skinNormalResult, 0.0)).xyz;
                    vPosition = worldPosition.xyz;
                    vTextureCoordinate = aTextureCoordinate;
                    vTextureCoordinate1 = aTextureCoordinate1;
                    vTextureCoordinate2 = aTextureCoordinate2;
                    vTextureCoordinate3 = aTextureCoordinate3;
                    vColor = aColor;
                    vHeight = worldPosition.y;
                }
                """;
            var fragmentBody = """
                uniform vec3 uCameraPosition;
                uniform float uTime;
                uniform vec3 uFogColor;
                uniform float uFogDensity;
                // EEP atmospheric fog: the legacy_haze coefficients feed atmosphericsFuncs.glsl's
                // calcAtmosphericVars (attenuation plus sun-ward haze glow) and the additive term is
                // applied exactly as the deferred pipeline's atmosFragLighting does. The simple
                // uFogColor path remains the fallback when no resolved sky exists (fixture, region
                // transitions) and for the underwater water fog.
                uniform float uAtmosFogEnabled;
                uniform vec3 uAtmosBlueDensity;
                uniform vec3 uAtmosBlueHorizon;
                uniform float uAtmosHazeDensity;
                uniform float uAtmosHazeHorizon;
                uniform float uAtmosDensityMultiplier;
                uniform float uAtmosDistanceMultiplier;
                uniform float uAtmosMaxY;
                uniform vec3 uAtmosGlow;
                uniform vec3 uAtmosAmbient;
                uniform vec3 uAtmosSunlight;
                uniform float uAtmosSunGlowFactor;
                uniform float uAtmosCloudShadow;
                uniform sampler2D uBaseTexture;
                uniform sampler2D uNormalTexture;
                uniform int uHdrScene;
                uniform sampler2D uSpecularTexture;
                uniform sampler2D uEmissiveTexture;
                uniform sampler2D uOcclusionTexture;
                uniform sampler2D uTerrain0;
                uniform sampler2D uTerrain1;
                uniform sampler2D uTerrain2;
                uniform sampler2D uTerrain3;
                uniform samplerCube uEnvironmentMap0;
                uniform samplerCube uEnvironmentMap1;
                uniform int uEnvironmentMapCount;
                // Highest mip available in every bound probe cube; roughness selects a LOD
                // (llreflectionmapmanager's radiance mip chain). Zero means sample level 0.
                uniform float uEnvironmentMaxLod;
                // Camera-following default probe: the environment/ambient fallback when no region
                // probe cube is bound (the official mDefaultProbe). It reuses uEnvironmentMap0's
                // sampler/texture unit, which is free while uEnvironmentMapCount is zero, keeping the
                // shader at the ES 3.0 16-sampler budget. Disabled while a probe face is being
                // captured so a probe never samples itself.
                uniform int uDefaultEnvironmentEnabled;
                uniform float uDefaultEnvironmentMaxLod;
                uniform sampler2D uMirrorTexture;
                uniform int uMirrorEnabled;
                uniform mat4 uMirrorViewProjection;
                uniform vec3 uMirrorPosition;
                uniform vec3 uMirrorAxisX;
                uniform vec3 uMirrorAxisY;
                uniform vec3 uMirrorAxisZ;
                uniform vec4 uMirrorBox;
                uniform vec4 uMirrorParams;
                // Whole-scene planar water reflection: rendered from a camera mirrored across the
                // water plane and sampled projectively with this matrix. The reflection image is
                // bound to the specular sampler unit, which water faces never use.
                uniform int uWaterReflectionEnabled;
                uniform mat4 uWaterReflectionViewProjection;
                // Capture-only clip: x = plane height (render Y), y = 1 while the reflection camera
                // renders; fragments below the water plane are discarded so the mirrored scene holds
                // only above-water content.
                uniform vec2 uWaterClip;
                uniform sampler2D uShadowMapAtlas;
                uniform mat4 uShadowMatrix0;
                uniform mat4 uShadowMatrix1;
                uniform int uShadowCascadeCount;
                uniform float uShadowDebug;
                uniform float uShadowSplit;
                uniform float uShadowTexelSize;
                // PCF taps per shadow lookup: 3 = 3x3 (9 taps, High/Ultra), 2 = 5-tap cross
                // (Balanced), 1 = single tap (diagnostics). Texture fetches are skipped for the
                // unused taps; the loop shape stays constant so the shader cost is just ALU.
                uniform int uShadowTapCount;
                uniform vec2 uTextureScale;
                uniform vec2 uTextureOffset;
                uniform float uTextureRotation;
                uniform bool uLegacyTextureTransforms;
                uniform bool uLinearColorFactors;
                uniform int uAlphaMode;
                uniform float uFlipTextureV;
                uniform bool uFlipTextureInputV;
                uniform int uTextureCoordinateSet;
                uniform int uNormalTextureCoordinateSet;
                uniform int uPbrTextureCoordinateSet;
                uniform int uEmissiveTextureCoordinateSet;
                uniform int uOcclusionTextureCoordinateSet;
                uniform vec4 uNormalTextureTransform;
                uniform float uNormalTextureRotation;
                uniform float uNormalScale;
                uniform float uLegacyBump;
                uniform vec2 uBaseTexel;
                uniform vec4 uPbrTextureTransform;
                uniform float uPbrTextureRotation;
                uniform vec4 uEmissiveTextureTransform;
                uniform float uEmissiveTextureRotation;
                uniform vec4 uOcclusionTextureTransform;
                uniform float uOcclusionTextureRotation;
                uniform float uOcclusionTextureEnabled;
                uniform float uOcclusionStrength;
                uniform vec3 uPbrFactors;
                uniform float uEmissiveTextureEnabled;
                uniform vec4 uMaterialColor;
                uniform vec4 uMaterialFlags;
                uniform bool uUnlit;
                uniform float uDebugTintPbr;
                // Diagnostics overlay: 1 = world-space normals, 2 = unlit base texture colour. Set
                // once per frame by the debugView diagnostics action, not per material.
                uniform int uDebugView;
                uniform float uGlow;
                uniform vec4 uSpecular;
                // Legacy LLMaterial: x = glossiness (specular exponent / 255), y = environment
                // intensity, z = 1 when the material is a legacy material.
                uniform vec3 uLegacySpecular;
                uniform vec3 uEmissive;
                uniform float uAlphaCutoff;
                uniform vec3 uSunDirection;
                uniform vec3 uSunColor;
                uniform vec3 uSkyHorizon;
                uniform vec3 uSkyZenith;
                uniform float uAmbientScale;
                uniform vec3 uWaterColor;
                // Screen-space water refraction: the opaque-scene colour copy is bound to the
                // occlusion sampler unit for water batches, and the texel size maps gl_FragCoord to UV.
                uniform vec2 uWaterScreenTexelSize;
                uniform float uWaterRefractionScale;
                uniform float uWaterRefractionEnabled;
                // Shoreline fade: the copied scene depth is bound to the normal sampler unit for
                // water, and the near/far pair reconstructs view distances from window depth.
                uniform float uWaterDepthEnabled;
                uniform float uWaterDepthDebug;
                // 1 when the main pass wrote the invisiprim/water-exclusion alpha mask into the
                // refraction copy; water then samples the mask from the copy's alpha channel.
                uniform float uWaterExclusionEnabled;
                // 1 while drawing the invisiprim/water-exclusion alpha mask itself: the fragment
                // is forced fully transparent so the mask pass only writes alpha.
                uniform float uWaterExclusionMaskPass;
                // Diagnostics: tint the sampled water-exclusion mask magenta (masked) / cyan (surface).
                uniform float uWaterExclusionDebug;
                // 1 when the half-resolution refraction copy is sampled with a 4-tap cross; the
                // per-pixel distortion jitter aliases at grazing angles otherwise.
                uniform float uWaterRefractionBlur;
                // Official water fog (waterFogF.glsl getWaterFogViewNoClip): submerged fragments are
                // tinted by the eye ray's path through the water plane. uWaterPlane is the world-space
                // plane (normal up, w = -height); the shader turns it into the official camera-relative
                // plane each pass, and uWaterFogKS = 1/max(light elevation, 0.3) (llsettingsvo.cpp:1123).
                uniform float uWaterFogEnabled;
                uniform vec4 uWaterPlane;
                uniform vec3 uWaterFogColor;
                uniform float uWaterFogDensity;
                uniform float uWaterFogKS;
                // waterF.glsl calculateFresnelFactors: each ripple layer contributes
                // clamp01(dot(view, wave) * fresnel_scale + fresnel_offset). uWaterFresnelModel
                // selects the official model (1) or the legacy Schlick curve (0) for A/B captures.
                uniform float uWaterFresnelModel;
                uniform float uWaterFresnelScale;
                uniform float uWaterFresnelOffset;
                uniform vec2 uCameraNearFar;
                uniform int uWaterNormalTextured;
                uniform int uLightCount;
                uniform vec3 uLightPosition0;
                uniform vec3 uLightPosition1;
                uniform vec3 uLightPosition2;
                uniform vec3 uLightPosition3;
                uniform vec3 uLightPosition4;
                uniform vec3 uLightPosition5;
                uniform vec3 uLightPosition6;
                uniform vec3 uLightPosition7;
                uniform vec3 uLightColor0;
                uniform vec3 uLightColor1;
                uniform vec3 uLightColor2;
                uniform vec3 uLightColor3;
                uniform vec3 uLightColor4;
                uniform vec3 uLightColor5;
                uniform vec3 uLightColor6;
                uniform vec3 uLightColor7;
                uniform vec4 uLightParams0;
                uniform vec4 uLightParams1;
                uniform vec4 uLightParams2;
                uniform vec4 uLightParams3;
                uniform vec4 uLightParams4;
                uniform vec4 uLightParams5;
                uniform vec4 uLightParams6;
                uniform vec4 uLightParams7;
                uniform int uSpotCount;
                uniform vec3 uSpotPosition0;
                uniform vec3 uSpotPosition1;
                uniform vec3 uSpotColor0;
                uniform vec3 uSpotColor1;
                uniform vec3 uSpotDirection0;
                uniform vec3 uSpotDirection1;
                uniform vec4 uSpotParams0;
                uniform vec4 uSpotParams1;
                uniform vec3 uSpotExtra0;
                uniform vec3 uSpotExtra1;
                uniform mat4 uSpotMatrix0;
                uniform mat4 uSpotMatrix1;
                uniform sampler2D uSpotTexture0;
                uniform sampler2D uSpotTexture1;
                uniform sampler2D uSpotShadowMap0;
                uniform mat4 uSpotShadowMatrix0;
                uniform mat4 uSpotShadowMatrix1;
                uniform float uSpotShadowEnabled0;
                uniform float uSpotShadowEnabled1;
                uniform float uSpotShadowTexelSize;
                uniform int uPointShadowEnabled;
                uniform vec3 uPointShadowLightPosition;
                uniform float uPointShadowTexelSize;
                uniform mat4 uPointShadowMatrix0;
                uniform mat4 uPointShadowMatrix1;
                uniform mat4 uPointShadowMatrix2;
                uniform mat4 uPointShadowMatrix3;
                uniform mat4 uPointShadowMatrix4;
                uniform mat4 uPointShadowMatrix5;
                uniform int uProbeCount;
                uniform vec3 uProbePosition0;
                uniform vec3 uProbePosition1;
                uniform vec3 uProbePosition2;
                uniform vec3 uProbePosition3;
                uniform vec4 uProbeParams0;
                uniform vec4 uProbeParams1;
                uniform vec4 uProbeParams2;
                uniform vec4 uProbeParams3;
                uniform vec3 uProbeAxisX0;
                uniform vec3 uProbeAxisY0;
                uniform vec3 uProbeAxisZ0;
                uniform vec3 uProbeAxisX1;
                uniform vec3 uProbeAxisY1;
                uniform vec3 uProbeAxisZ1;
                uniform vec4 uProbeBox0;
                uniform vec4 uProbeBox1;
                uniform int uRenderMode;
                uniform int uTerrainDebug;
                uniform vec4 uTerrainHeightStarts;
                uniform vec4 uTerrainHeightRanges;
                uniform int uTerrainPbr;
                uniform vec4 uTerrainBaseColor0;
                uniform vec4 uTerrainBaseColor1;
                uniform vec4 uTerrainBaseColor2;
                uniform vec4 uTerrainBaseColor3;
                uniform vec3 uTerrainEmissive0;
                uniform vec3 uTerrainEmissive1;
                uniform vec3 uTerrainEmissive2;
                uniform vec3 uTerrainEmissive3;
                uniform vec4 uTerrainTransform0;
                uniform vec4 uTerrainTransform1;
                uniform vec4 uTerrainTransform2;
                uniform vec4 uTerrainTransform3;
                uniform vec4 uTerrainRotation;
                uniform vec4 uTerrainMetallic;
                uniform vec4 uTerrainRoughness;
                uniform vec4 uTerrainMinimumAlpha;
                uniform float uTerrainCellSize;
                VARYING vec3 vNormal;
                VARYING vec3 vPosition;
                VARYING vec2 vTextureCoordinate;
                VARYING vec2 vTextureCoordinate1;
                VARYING vec2 vTextureCoordinate2;
                VARYING vec2 vTextureCoordinate3;
                VARYING vec4 vColor;
                VARYING float vHeight;
                #if __VERSION__ >= 120
                #define WORLD_HAS_DERIVATIVES
                #elif defined(GL_OES_standard_derivatives)
                #define WORLD_HAS_DERIVATIVES
                #endif
                vec2 selectTextureCoordinate(int coordinateSet)
                {
                    if (coordinateSet == 1)
                    {
                        return vTextureCoordinate1;
                    }
                    if (coordinateSet == 2)
                    {
                        return vTextureCoordinate2;
                    }
                    if (coordinateSet == 3)
                    {
                        return vTextureCoordinate3;
                    }

                    return vTextureCoordinate;
                }
                vec2 transformUv(vec2 coordinates, vec4 transformData, float rotation)
                {
                    if (uFlipTextureInputV)
                    {
                        coordinates.y = 1.0 - coordinates.y;
                    }
                    rotation = uLegacyTextureTransforms ? rotation : -rotation;
                    float sineRotation = sin(rotation);
                    float cosineRotation = cos(rotation);
                    vec2 sourceUv = uLegacyTextureTransforms ? coordinates : coordinates * transformData.xy;
                    vec2 rotatedUv = vec2(
                        sourceUv.x * cosineRotation - sourceUv.y * sineRotation,
                        sourceUv.x * sineRotation + sourceUv.y * cosineRotation);
                    return (uLegacyTextureTransforms ? rotatedUv * transformData.xy : rotatedUv) + transformData.zw;
                }
                // Decoded texture rows are top-down. glTF UVs use a top-left origin, so they sample
                // directly; OpenGL/SL UVs use a bottom-left origin and need V flipped here.
                vec4 sampleMaterialTexture(sampler2D map, vec2 coordinates)
                {
                    return TEX(map, uFlipTextureV > 0.5 ? vec2(coordinates.x, 1.0 - coordinates.y) : coordinates);
                }
                #ifdef WORLD_HAS_DERIVATIVES
                mat3 cotangentFrame(vec3 normal, vec3 position, vec2 coordinates)
                {
                    vec3 positionDx = dFdx(position);
                    vec3 positionDy = dFdy(position);
                    vec2 uvDx = dFdx(coordinates);
                    vec2 uvDy = dFdy(coordinates);
                    vec3 perpendicularDy = cross(positionDy, normal);
                    vec3 perpendicularDx = cross(normal, positionDx);
                    vec3 tangent = perpendicularDy * uvDx.x + perpendicularDx * uvDy.x;
                    vec3 bitangent = perpendicularDy * uvDx.y + perpendicularDx * uvDy.y;
                    float inverseLength = inversesqrt(max(max(dot(tangent, tangent), dot(bitangent, bitangent)), 1.0e-8));
                    return mat3(tangent * inverseLength, bitangent * inverseLength, normal);
                }
                #endif
                const float WorldPi = 3.14159265359;
                vec3 fresnelSchlick(float viewHalfAngle, vec3 reflectance)
                {
                    return reflectance + (vec3(1.0) - reflectance) * pow(1.0 - clamp(viewHalfAngle, 0.0, 1.0), 5.0);
                }
                float distributionGGX(vec3 normal, vec3 halfVector, float roughness)
                {
                    float alpha = roughness * roughness;
                    float alphaSquared = alpha * alpha;
                    float normalHalfAngle = max(dot(normal, halfVector), 0.0);
                    float denominator = normalHalfAngle * normalHalfAngle * (alphaSquared - 1.0) + 1.0;
                    return alphaSquared / max(WorldPi * denominator * denominator, 0.000001);
                }
                float geometrySchlickGGX(float normalViewAngle, float roughness)
                {
                    float remappedRoughness = roughness + 1.0;
                    float k = remappedRoughness * remappedRoughness / 8.0;
                    return normalViewAngle / max(normalViewAngle * (1.0 - k) + k, 0.000001);
                }
                float geometrySmith(vec3 normal, vec3 viewDirection, vec3 lightDirection, float roughness)
                {
                    float normalViewAngle = max(dot(normal, viewDirection), 0.0);
                    float normalLightAngle = max(dot(normal, lightDirection), 0.0);
                    return geometrySchlickGGX(normalViewAngle, roughness) * geometrySchlickGGX(normalLightAngle, roughness);
                }
                vec3 srgbToLinear(vec3 color)
                {
                    return pow(max(color, vec3(0.0)), vec3(2.2));
                }
                vec3 linearToSrgb(vec3 color)
                {
                    return pow(max(color, vec3(0.0)), vec3(1.0 / 2.2));
                }
                // Scene colour is sRGB in the LDR path and linear when the HDR tonemap scene target
                // is active. Captures, refraction copies and probe cubemaps follow the same flag.
                vec3 decodeSceneColor(vec3 color)
                {
                    return uHdrScene != 0 ? color : srgbToLinear(color);
                }
                // Port of atmosphericsFuncs.glsl calcAtmosphericVars + atmosphericsF.glsl
                // atmosFragLighting for the forward object pass. The official vertex shaders hand in
                // eye-space positions (camera at the origin, y up); our vPosition is world space in
                // the same y-up render frame, so the camera offset reproduces rel_pos exactly, and
                // uSunDirection is the active sun/moon light direction (lightnorm/sun_dir).
                vec3 atmosphereFog(vec3 color, vec3 position)
                {
                    vec3 relPos = position - uCameraPosition;
                    // (TERRAIN) limit altitude: vertices far above or below the camera keep a bounded
                    // vertical ray instead of an arbitrarily long haze integral (max_y).
                    if (abs(relPos.y) > uAtmosMaxY)
                    {
                        relPos *= uAtmosMaxY / relPos.y;
                    }

                    vec3 relPosNorm = normalize(relPos);
                    float relPosLen = length(relPos);
                    vec3 lightDirection = normalize(uSunDirection);
                    vec3 sunlight = uAtmosSunlight;
                    // Sunlight attenuation with altitude: haze absorbs 1/4 as strongly as the blue
                    // layer, and the above-horizon factor is roughly cosecant(sun elevation)
                    // (atmosphericsFuncs.glsl:66,74-76).
                    vec3 lightAttenuation = (uAtmosBlueDensity + vec3(uAtmosHazeDensity * 0.25))
                        * (uAtmosDensityMultiplier * uAtmosMaxY);
                    float aboveHorizon = 1.0 / max(1e-6, lightDirection.y);
                    sunlight *= exp(-lightAttenuation * aboveHorizon);
                    vec3 combinedHaze = max(uAtmosBlueDensity + vec3(uAtmosHazeDensity), vec3(1e-6));
                    vec3 blueWeight = uAtmosBlueDensity / combinedHaze;
                    vec3 hazeWeight = vec3(uAtmosHazeDensity) / combinedHaze;
                    // Main scattering line integral: per-channel transmittance over the eye ray.
                    vec3 transmittance = exp(-combinedHaze * (relPosLen * uAtmosDensityMultiplier * uAtmosDistanceMultiplier));
                    // Sun-ward haze glow. glow.x widens the hotspot, glow.z (negative) shapes the
                    // falloff; the anti-solar floor keeps the tower faces lit (atmosphericsFuncs.glsl:89-108).
                    float hazeGlow = dot(relPosNorm, lightDirection);
                    hazeGlow *= max(0.0, dot(lightDirection, relPosNorm));
                    hazeGlow = 1.0 - hazeGlow;
                    hazeGlow = max(hazeGlow, 0.001);
                    hazeGlow *= uAtmosGlow.x;
                    hazeGlow = clamp(pow(hazeGlow, uAtmosGlow.z), -100000.0, 100000.0);
                    hazeGlow += 0.25;
                    hazeGlow *= uAtmosSunGlowFactor;
                    // More cloud cover lifts the ambient term; cloud_shadow dims direct sunlight.
                    vec3 ambient = uAtmosAmbient + (vec3(1.0) - uAtmosAmbient) * uAtmosCloudShadow * 0.5;
                    vec3 sunlightShadowed = sunlight * (1.0 - uAtmosCloudShadow);
                    vec3 additive = (uAtmosBlueHorizon * blueWeight) * (sunlightShadowed + ambient)
                        + (uAtmosHazeHorizon * hazeWeight) * (sunlightShadowed * hazeGlow + ambient);
                    additive *= vec3(1.0) - transmittance;
                    additive = min(additive, vec3(10.0));
                    // atmosFragLighting: no per-channel light tint (official uses atten.r only), and
                    // the additive haze colour is authored in sRGB space then doubled into linear.
                    color *= transmittance.r;
                    color += srgbToLinear(additive * 2.0);
                    return color;
                }
                // Port of waterFogF.glsl getWaterFogViewNoClip: the part of the eye ray from the water
                // surface to the fragment picks up the exponential water colour, and the scene colour is
                // attenuated by 0.98^(length·density). The camera-relative plane gives es (the ray's
                // downward slope), the eye depth under water (e0) and the plane intersection.
                vec3 applyWaterFog(vec3 color, vec3 position)
                {
                    vec3 relPos = position - uCameraPosition;
                    vec3 view = normalize(relPos);
                    // Camera-relative plane offset, the official waterPlane.w: positive when the eye is
                    // above the surface.
                    float planeW = dot(uCameraPosition, uWaterPlane.xyz) + uWaterPlane.w;
                    float es = -dot(view, uWaterPlane.xyz);
                    float eyeDepth = max(-planeW, 0.0);
                    vec3 intersection = planeW > 0.0
                        ? view * (planeW / es)
                        : vec3(0.0);
                    float pathLength = max(length(relPos - intersection), 0.1);
                    float kd = max(uWaterFogDensity, 0.0);
                    float ks = uWaterFogKS;
                    const float F = 0.98;
                    float t1 = -kd * pow(F, ks * eyeDepth);
                    float t2 = kd + ks * es;
                    float t3 = pow(F, t2 * pathLength) - 1.0;
                    // The official evaluates pow(min(t1/t2*t3, 1), 1/1.7) directly; guard the
                    // negative ratio that an underwater upward view can produce (NaN on some GPUs).
                    float ratio = t2 != 0.0 ? t1 / t2 * t3 : 0.0;
                    float fog = ratio > 0.0 ? pow(min(ratio, 1.0), 1.0 / 1.7) : 0.0;
                    float transmit = pow(F, pathLength * kd);
                    return color * transmit + srgbToLinear(uWaterFogColor) * fog;
                }
                vec3 environmentColor(vec3 direction)
                {
                    vec3 horizon = uSkyHorizon;
                    vec3 zenith = uSkyZenith;
                    vec3 ground = uSkyHorizon * 0.24;
                    if (direction.y >= 0.0)
                    {
                        return srgbToLinear(mix(horizon, zenith, pow(clamp(direction.y, 0.0, 1.0), 0.8)));
                    }

                    return srgbToLinear(mix(horizon, ground, pow(clamp(-direction.y, 0.0, 1.0), 0.6)));
                }
                float probeInfluence(
                    vec3 position,
                    vec3 probePosition,
                    vec4 probeParams,
                    vec3 axisX,
                    vec3 axisY,
                    vec3 axisZ,
                    vec4 box)
                {
                    if (box.w > 0.5)
                    {
                        vec3 delta = position - probePosition;
                        vec3 local = vec3(dot(delta, axisX), dot(delta, axisY), dot(delta, axisZ));
                        vec3 normalized = abs(local) / max(box.xyz, vec3(0.001));
                        float outside = max(normalized.x, max(normalized.y, normalized.z));
                        if (outside >= 1.0)
                        {
                            return 0.0;
                        }

                        return clamp(probeParams.x, 0.0, 1.0) * (1.0 - outside);
                    }

                    float clipDistance = probeParams.y > 0.0 ? probeParams.y : 32.0;
                    float probeDistance = distance(position, probePosition);
                    if (probeDistance >= clipDistance)
                    {
                        return 0.0;
                    }

                    return clamp(probeParams.x, 0.0, 1.0) * (1.0 - probeDistance / clipDistance);
                }
                vec3 sampleEnvironment(vec3 direction, float roughness)
                {
                    if (uEnvironmentMapCount <= 0)
                    {
                        if (uDefaultEnvironmentEnabled != 0)
                        {
                            // Default probe fallback: a camera-following radiance cube supplies scene
                            // reflection and ambient where no region probe covers the point. Its mip
                            // chain gives the roughness blur (the official default probe's radiance
                            // map); level 0 is used until GenerateMipmap has run. uEnvironmentMap0 is
                            // the default cube while uEnvironmentMapCount is zero.
                            float defaultLod = clamp(roughness * uDefaultEnvironmentMaxLod, 0.0, uDefaultEnvironmentMaxLod);
                            #if __VERSION__ >= 130
                            return decodeSceneColor(textureLod(uEnvironmentMap0, direction, defaultLod).rgb);
                            #else
                            return decodeSceneColor(CUBE(uEnvironmentMap0, direction).rgb);
                            #endif
                        }

                        return environmentColor(direction);
                    }

                    // Roughness selects a probe mip (llreflectionmapmanager's radiance chain): the
                    // base level mirrors and rough metal blurs instead of dimming.
                    float lod = clamp(roughness * uEnvironmentMaxLod, 0.0, uEnvironmentMaxLod);
                    #if __VERSION__ >= 130
                    vec3 environment = decodeSceneColor(textureLod(uEnvironmentMap0, direction, lod).rgb);
                    #else
                    vec3 environment = decodeSceneColor(CUBE(uEnvironmentMap0, direction).rgb);
                    #endif
                    if (uEnvironmentMapCount > 1)
                    {
                        float firstInfluence = probeInfluence(vPosition, uProbePosition0, uProbeParams0, uProbeAxisX0, uProbeAxisY0, uProbeAxisZ0, uProbeBox0);
                        float secondInfluence = probeInfluence(vPosition, uProbePosition1, uProbeParams1, uProbeAxisX1, uProbeAxisY1, uProbeAxisZ1, uProbeBox1);
                        float blend = secondInfluence / max(firstInfluence + secondInfluence, 0.0001);
                        #if __VERSION__ >= 130
                        vec3 secondEnvironment = decodeSceneColor(textureLod(uEnvironmentMap1, direction, lod).rgb);
                        #else
                        vec3 secondEnvironment = decodeSceneColor(CUBE(uEnvironmentMap1, direction).rgb);
                        #endif
                        environment = mix(environment, secondEnvironment, clamp(blend, 0.0, 1.0));
                    }

                    return environment;
                }
                float shadowCascade0(vec3 position)
                {
                    vec4 shadowCoordinate = uShadowMatrix0 * vec4(position, 1.0);
                    vec3 coordinate = shadowCoordinate.xyz / max(shadowCoordinate.w, 0.0001);
                    if (coordinate.x < 0.0 || coordinate.x > 1.0
                        || coordinate.y < 0.0 || coordinate.y > 1.0
                        || coordinate.z > 1.0)
                    {
                        return 1.0;
                    }

                    float bias = 0.0015;
                    vec2 atlasCoordinate = vec2(coordinate.x * 0.5, coordinate.y);
                    float visible = 0.0;
                    for (int x = -1; x <= 1; x++)
                    {
                        for (int y = -1; y <= 1; y++)
                        {
                            if (uShadowTapCount == 1 && (x != 0 || y != 0)) { continue; }
                            if (uShadowTapCount == 2 && x != 0 && y != 0) { continue; }
                            vec2 sampleUv = atlasCoordinate + vec2(float(x) * uShadowTexelSize * 0.5, float(y) * uShadowTexelSize);
                            float depth = TEX(uShadowMapAtlas, sampleUv).r;
                            visible += coordinate.z - bias <= depth ? 1.0 : 0.0;
                        }
                    }

                    return visible / (uShadowTapCount == 3 ? 9.0 : (uShadowTapCount == 2 ? 5.0 : 1.0));
                }
                float shadowCascade1(vec3 position)
                {
                    vec4 shadowCoordinate = uShadowMatrix1 * vec4(position, 1.0);
                    vec3 coordinate = shadowCoordinate.xyz / max(shadowCoordinate.w, 0.0001);
                    if (coordinate.x < 0.0 || coordinate.x > 1.0
                        || coordinate.y < 0.0 || coordinate.y > 1.0
                        || coordinate.z > 1.0)
                    {
                        return 1.0;
                    }

                    float bias = 0.0025;
                    vec2 atlasCoordinate = vec2(coordinate.x * 0.5 + 0.5, coordinate.y);
                    float visible = 0.0;
                    for (int x = -1; x <= 1; x++)
                    {
                        for (int y = -1; y <= 1; y++)
                        {
                            if (uShadowTapCount == 1 && (x != 0 || y != 0)) { continue; }
                            if (uShadowTapCount == 2 && x != 0 && y != 0) { continue; }
                            vec2 sampleUv = atlasCoordinate + vec2(float(x) * uShadowTexelSize * 0.5, float(y) * uShadowTexelSize);
                            float depth = TEX(uShadowMapAtlas, sampleUv).r;
                            visible += coordinate.z - bias <= depth ? 1.0 : 0.0;
                        }
                    }

                    return visible / (uShadowTapCount == 3 ? 9.0 : (uShadowTapCount == 2 ? 5.0 : 1.0));
                }
                float shadowFactor(vec3 position, vec3 normal)
                {
                    if (uShadowCascadeCount <= 0)
                    {
                        return 1.0;
                    }

                    // shadowUtil.glsl sampleDirectionalShadow: offset the lookup along the light by
                    // (1 - N·L) * shadow_offset * 2 to move grazing surfaces away from their own
                    // shadow texels; RenderShadowOffset defaults to 0.01.
                    vec3 shadowLight = normalize(uSunDirection);
                    float shadowFacing = clamp(max(dot(normal, shadowLight), 0.0), 0.0, 1.0);
                    vec3 shadowPosition = position + shadowLight * ((1.0 - shadowFacing) * 0.02);
                    if (uShadowCascadeCount < 2)
                    {
                        return shadowCascade0(shadowPosition);
                    }

                    // Blend the two cascades across a transition band around the split, so a hard
                    // seam cannot appear where the cascade resolution changes (the official viewer
                    // blends up to four cascades the same way).
                    float cameraDistance = distance(position, uCameraPosition);
                    float transition = max(uShadowSplit * 0.15, 0.01);
                    if (cameraDistance <= uShadowSplit - transition)
                    {
                        return shadowCascade0(shadowPosition);
                    }
                    if (cameraDistance >= uShadowSplit + transition)
                    {
                        return shadowCascade1(shadowPosition);
                    }

                    float blend = (cameraDistance - (uShadowSplit - transition)) / (2.0 * transition);
                    return mix(shadowCascade0(shadowPosition), shadowCascade1(shadowPosition), clamp(blend, 0.0, 1.0));
                }
                float spotShadowFactor0(vec3 position, vec3 normal)
                {
                    if (uSpotShadowEnabled0 <= 0.5)
                    {
                        return 1.0;
                    }

                    // shadowUtil.glsl sampleSpotShadow: pos += norm * spot_shadow_offset
                    // (RenderSpotShadowOffset defaults to 0.04).
                    vec4 shadowCoordinate = uSpotShadowMatrix0 * vec4(position + normal * 0.04, 1.0);
                    vec3 coordinate = shadowCoordinate.xyz / max(shadowCoordinate.w, 0.0001);
                    if (coordinate.x < 0.0 || coordinate.x > 1.0
                        || coordinate.y < 0.0 || coordinate.y > 1.0
                        || coordinate.z > 1.0)
                    {
                        return 1.0;
                    }

                    vec2 atlasCoordinate = vec2(coordinate.x * 0.5, coordinate.y * 0.5);
                    float bias = 0.0015;
                    float visible = 0.0;
                    for (int x = -1; x <= 1; x++)
                    {
                        for (int y = -1; y <= 1; y++)
                        {
                            if (uShadowTapCount == 1 && (x != 0 || y != 0)) { continue; }
                            if (uShadowTapCount == 2 && x != 0 && y != 0) { continue; }
                            vec2 sampleUv = atlasCoordinate + vec2(float(x), float(y)) * uSpotShadowTexelSize;
                            visible += coordinate.z - bias <= TEX(uSpotShadowMap0, sampleUv).r ? 1.0 : 0.0;
                        }
                    }

                    return visible / (uShadowTapCount == 3 ? 9.0 : (uShadowTapCount == 2 ? 5.0 : 1.0));
                }
                float spotShadowFactor1(vec3 position, vec3 normal)
                {
                    if (uSpotShadowEnabled1 <= 0.5)
                    {
                        return 1.0;
                    }

                    vec4 shadowCoordinate = uSpotShadowMatrix1 * vec4(position + normal * 0.04, 1.0);
                    vec3 coordinate = shadowCoordinate.xyz / max(shadowCoordinate.w, 0.0001);
                    if (coordinate.x < 0.0 || coordinate.x > 1.0
                        || coordinate.y < 0.0 || coordinate.y > 1.0
                        || coordinate.z > 1.0)
                    {
                        return 1.0;
                    }

                    vec2 atlasCoordinate = vec2(coordinate.x * 0.5 + 0.5, coordinate.y * 0.5);
                    float bias = 0.0015;
                    float visible = 0.0;
                    for (int x = -1; x <= 1; x++)
                    {
                        for (int y = -1; y <= 1; y++)
                        {
                            if (uShadowTapCount == 1 && (x != 0 || y != 0)) { continue; }
                            if (uShadowTapCount == 2 && x != 0 && y != 0) { continue; }
                            vec2 sampleUv = atlasCoordinate + vec2(float(x), float(y)) * uSpotShadowTexelSize;
                            visible += coordinate.z - bias <= TEX(uSpotShadowMap0, sampleUv).r ? 1.0 : 0.0;
                        }
                    }

                    return visible / (uShadowTapCount == 3 ? 9.0 : (uShadowTapCount == 2 ? 5.0 : 1.0));
                }
                float pointShadowFactor(vec3 position)
                {
                    if (uPointShadowEnabled == 0 || uLightCount <= 0)
                    {
                        return 1.0;
                    }

                    vec3 delta = position - uPointShadowLightPosition;
                    vec3 absolute = abs(delta);
                    int face;
                    if (absolute.x >= absolute.y && absolute.x >= absolute.z)
                    {
                        face = delta.x >= 0.0 ? 0 : 1;
                    }
                    else if (absolute.y >= absolute.z)
                    {
                        face = delta.y >= 0.0 ? 2 : 3;
                    }
                    else
                    {
                        face = delta.z >= 0.0 ? 4 : 5;
                    }

                    mat4 matrix;
                    vec2 cell;
                    if (face == 0)
                    {
                        matrix = uPointShadowMatrix0;
                        cell = vec2(0.0, 0.5);
                    }
                    else if (face == 1)
                    {
                        matrix = uPointShadowMatrix1;
                        cell = vec2(0.25, 0.5);
                    }
                    else if (face == 2)
                    {
                        matrix = uPointShadowMatrix2;
                        cell = vec2(0.5, 0.5);
                    }
                    else if (face == 3)
                    {
                        matrix = uPointShadowMatrix3;
                        cell = vec2(0.75, 0.5);
                    }
                    else if (face == 4)
                    {
                        matrix = uPointShadowMatrix4;
                        cell = vec2(0.0, 0.75);
                    }
                    else
                    {
                        matrix = uPointShadowMatrix5;
                        cell = vec2(0.25, 0.75);
                    }

                    vec4 shadowCoordinate = matrix * vec4(position, 1.0);
                    vec3 coordinate = shadowCoordinate.xyz / max(shadowCoordinate.w, 0.0001);
                    if (coordinate.x < 0.0 || coordinate.x > 1.0
                        || coordinate.y < 0.0 || coordinate.y > 1.0
                        || coordinate.z > 1.0)
                    {
                        return 1.0;
                    }

                    vec2 atlasCoordinate = cell + coordinate.xy * 0.25;
                    float bias = 0.0015;
                    float visible = 0.0;
                    for (int x = -1; x <= 1; x++)
                    {
                        for (int y = -1; y <= 1; y++)
                        {
                            if (uShadowTapCount == 1 && (x != 0 || y != 0)) { continue; }
                            if (uShadowTapCount == 2 && x != 0 && y != 0) { continue; }
                            vec2 sampleUv = atlasCoordinate + vec2(float(x), float(y)) * uPointShadowTexelSize;
                            visible += coordinate.z - bias <= TEX(uSpotShadowMap0, sampleUv).r ? 1.0 : 0.0;
                        }
                    }

                    return visible / (uShadowTapCount == 3 ? 9.0 : (uShadowTapCount == 2 ? 5.0 : 1.0));
                }
                vec3 localLight(vec3 normal, vec3 position, vec3 viewDirection, vec3 baseColor,
                    float metallic, float roughness, vec3 lightPosition, vec3 lightColor, vec4 lightParams)
                {
                    vec3 toLight = lightPosition - position;
                    float distanceToLight = length(toLight);
                    if (lightParams.x <= 0.0 || distanceToLight >= lightParams.x)
                    {
                        return vec3(0.0);
                    }
                    if (lightParams.y > 0.0 && distanceToLight > lightParams.y)
                    {
                        return vec3(0.0);
                    }

                    float normalizedDistance = distanceToLight / lightParams.x;
                    float attenuation = 1.0 - clamp((normalizedDistance + lightParams.z) / (1.0 + lightParams.z), 0.0, 1.0);
                    attenuation *= attenuation * 2.0;
                    toLight /= max(distanceToLight, 0.0001);
                    float normalLightAngle = max(dot(normal, toLight), 0.0);
                    vec3 halfVector = normalize(toLight + viewDirection);
                    vec3 reflectance = mix(vec3(0.04), baseColor.rgb, metallic);
                    vec3 fresnel = fresnelSchlick(max(dot(halfVector, viewDirection), 0.0), reflectance);
                    float distribution = distributionGGX(normal, halfVector, roughness);
                    float geometry = geometrySmith(normal, viewDirection, toLight, roughness);
                    vec3 specular = distribution * geometry * fresnel / max(4.0 * max(dot(normal, viewDirection), 0.001) * max(normalLightAngle, 0.001), 0.001);
                    vec3 diffuse = (vec3(1.0) - fresnel) * (1.0 - metallic) * baseColor.rgb / WorldPi;
                    return (diffuse + specular) * lightColor * attenuation * normalLightAngle;
                }
                vec3 spotLightCore(vec3 normal, vec3 position, vec3 viewDirection, vec3 baseColor,
                    float metallic, float roughness, vec3 lightPosition, vec3 lightDirection, vec3 lightColor,
                    vec4 lightParams, vec3 extraParams, vec3 projectedColor, float shadowFactor)
                {
                    vec3 toLight = lightPosition - position;
                    float distanceToLight = length(toLight);
                    if (distanceToLight < 0.0001)
                    {
                        return vec3(0.0);
                    }

                    vec3 fromLight = -toLight / distanceToLight;
                    float cone = smoothstep(lightParams.w, min(lightParams.w + 0.15, 0.999), dot(fromLight, lightDirection));
                    if (cone <= 0.0)
                    {
                        return vec3(0.0);
                    }

                    cone = pow(cone, 1.0 + max(extraParams.x, 0.0));
                    vec3 contribution = localLight(normal, position, viewDirection, baseColor, metallic, roughness, lightPosition, lightColor, lightParams);
                    float ambiance = clamp(extraParams.y, 0.0, 1.0);
                    return contribution * cone * projectedColor * shadowFactor + baseColor * ambiance * 0.25 * cone;
                }
                float terrainHash(vec2 p)
                {
                    return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453);
                }
                float terrainNoise2(vec2 p)
                {
                    vec2 cell = floor(p);
                    vec2 fraction = fract(p);
                    vec2 weight = fraction * fraction * (3.0 - 2.0 * fraction);
                    float a = terrainHash(cell);
                    float b = terrainHash(cell + vec2(1.0, 0.0));
                    float c = terrainHash(cell + vec2(0.0, 1.0));
                    float d = terrainHash(cell + vec2(1.0, 1.0));
                    return mix(mix(a, b, weight.x), mix(c, d, weight.x), weight.y) * 2.0 - 1.0;
                }
                // PBR terrain (pbrterrainV/pbrterrainUtilF). Swatch UVs are region metres, origin southwest, run through
                // terrain_texture_transform: flip V, apply KHR_texture_transform, flip V back.
                vec2 terrainLayerUv(vec2 position, vec4 transformData, float rotation)
                {
                    float cosineRotation = cos(rotation);
                    float sineRotation = sin(rotation);
                    vec2 scaled = position * transformData.xy;
                    return vec2(
                        cosineRotation * scaled.x - sineRotation * scaled.y + transformData.z,
                        sineRotation * scaled.x + cosineRotation * scaled.y - transformData.w);
                }
                // Swatches live in 2x2 atlas cells. Wrapping happens per cell; the mip-scaled inset keeps
                // filtering inside each cell, whose mip chain was built separately on the CPU.
                vec4 terrainAtlasSample(sampler2D atlas, vec2 coordinates, vec2 cellOrigin, float lod)
                {
                    vec2 local = fract(vec2(coordinates.x, -coordinates.y));
                    float inset = 0.5 * exp2(lod) / uTerrainCellSize;
                    local = clamp(local, vec2(inset), vec2(1.0 - inset));
                    #if __VERSION__ >= 130
                    return textureLod(atlas, cellOrigin + local * 0.5, lod);
                    #else
                    return TEX(atlas, cellOrigin + local * 0.5);
                    #endif
                }
                void terrainPlaneFrame(vec3 normal, vec2 coordinates, out vec3 tangent, out vec3 bitangent, out float footprint)
                {
                    #ifdef WORLD_HAS_DERIVATIVES
                    vec3 positionDx = dFdx(vPosition);
                    vec3 positionDy = dFdy(vPosition);
                    vec2 uvDx = dFdx(coordinates);
                    vec2 uvDy = dFdy(coordinates);
                    vec3 perpendicularDy = cross(positionDy, normal);
                    vec3 perpendicularDx = cross(normal, positionDx);
                    tangent = perpendicularDy * uvDx.x + perpendicularDx * uvDy.x;
                    bitangent = perpendicularDy * uvDx.y + perpendicularDx * uvDy.y;
                    footprint = max(length(uvDx), length(uvDy));
                    #else
                    tangent = vec3(0.0);
                    bitangent = vec3(0.0);
                    footprint = 0.0;
                    #endif
                }
                void terrainPlaneSample(
                    vec2 coordinates, vec3 tangent, vec3 bitangent, float footprint, vec3 normal, float weight,
                    vec2 cellOrigin, vec4 transformData, float rotation,
                    inout vec4 color, inout vec3 orm, inout vec3 mappedNormal, inout vec3 emissive)
                {
                    vec2 layerUv = terrainLayerUv(coordinates, transformData, rotation);
                    float maximumLod = max(log2(uTerrainCellSize) - 2.0, 0.0);
                    float lod = clamp(log2(max(footprint * max(abs(transformData.x), abs(transformData.y)) * uTerrainCellSize, 1.0e-6)), 0.0, maximumLod);
                    vec4 colorSample = terrainAtlasSample(uTerrain0, layerUv, cellOrigin, lod);
                    color += weight * vec4(srgbToLinear(colorSample.rgb), colorSample.a);
                    orm += weight * terrainAtlasSample(uTerrain2, layerUv, cellOrigin, lod).rgb;
                    emissive += weight * srgbToLinear(terrainAtlasSample(uTerrain3, layerUv, cellOrigin, lod).rgb);
                    vec3 tangentNormal = terrainAtlasSample(uTerrain1, layerUv, cellOrigin, lod).xyz * 2.0 - 1.0;
                    // The swatch transform is affine, so the plane's cotangent vectors transform by its linear part.
                    float cosineRotation = cos(rotation);
                    float sineRotation = sin(rotation);
                    vec3 layerTangent = (cosineRotation * transformData.x) * tangent - (sineRotation * transformData.y) * bitangent;
                    vec3 layerBitangent = (sineRotation * transformData.x) * tangent + (cosineRotation * transformData.y) * bitangent;
                    float inverseLength = inversesqrt(max(max(dot(layerTangent, layerTangent), dot(layerBitangent, layerBitangent)), 1.0e-8));
                    mappedNormal += weight * normalize(mat3(layerTangent * inverseLength, layerBitangent * inverseLength, normal) * tangentNormal);
                }
                void terrainLayerSample(
                    vec2 cellOrigin, vec4 transformData, float rotation, vec3 normal, vec3 planeWeights,
                    vec2 planeX, vec3 tangentX, vec3 bitangentX, float footprintX,
                    vec2 planeY, vec3 tangentY, vec3 bitangentY, float footprintY,
                    vec2 planeZ, vec3 tangentZ, vec3 bitangentZ, float footprintZ,
                    out vec4 color, out vec3 orm, out vec3 mappedNormal, out vec3 emissive)
                {
                    color = vec4(0.0);
                    orm = vec3(0.0);
                    mappedNormal = vec3(0.0);
                    emissive = vec3(0.0);
                    if (planeWeights.x > 0.0)
                    {
                        terrainPlaneSample(planeX, tangentX, bitangentX, footprintX, normal, planeWeights.x, cellOrigin, transformData, rotation, color, orm, mappedNormal, emissive);
                    }
                    if (planeWeights.y > 0.0)
                    {
                        terrainPlaneSample(planeY, tangentY, bitangentY, footprintY, normal, planeWeights.y, cellOrigin, transformData, rotation, color, orm, mappedNormal, emissive);
                    }
                    if (planeWeights.z > 0.0)
                    {
                        terrainPlaneSample(planeZ, tangentZ, bitangentZ, footprintZ, normal, planeWeights.z, cellOrigin, transformData, rotation, color, orm, mappedNormal, emissive);
                    }
                }
                void main()
                {
                    if (uWaterClip.y > 0.5 && vPosition.y < uWaterClip.x)
                    {
                        // Only the water-reflection capture enables the clip; everything below the
                        // water plane must stay out of the mirrored scene.
                        discard;
                    }
                    vec2 uv = transformUv(selectTextureCoordinate(uTextureCoordinateSet), vec4(uTextureScale, uTextureOffset), uTextureRotation);
                    vec2 normalUv = transformUv(selectTextureCoordinate(uNormalTextureCoordinateSet), uNormalTextureTransform, uNormalTextureRotation);
                    vec2 pbrUv = transformUv(selectTextureCoordinate(uPbrTextureCoordinateSet), uPbrTextureTransform, uPbrTextureRotation);
                    vec2 emissiveUv = transformUv(selectTextureCoordinate(uEmissiveTextureCoordinateSet), uEmissiveTextureTransform, uEmissiveTextureRotation);
                    vec2 occlusionUv = transformUv(selectTextureCoordinate(uOcclusionTextureCoordinateSet), uOcclusionTextureTransform, uOcclusionTextureRotation);
                    vec4 sampled;
                    bool terrainPbrActive = false;
                    vec3 terrainPbrNormal = vec3(0.0);
                    vec3 terrainPbrOrm = vec3(1.0);
                    vec3 terrainPbrEmissive = vec3(0.0);
                    if (uRenderMode == 1)
                    {
                        vec2 regionPosition = clamp(vec2(vPosition.x, -vPosition.z) / 256.0, 0.0, 1.0);
                        float southStart = mix(uTerrainHeightStarts.x, uTerrainHeightStarts.y, regionPosition.x);
                        float northStart = mix(uTerrainHeightStarts.z, uTerrainHeightStarts.w, regionPosition.x);
                        float southRange = mix(uTerrainHeightRanges.x, uTerrainHeightRanges.y, regionPosition.x);
                        float northRange = mix(uTerrainHeightRanges.z, uTerrainHeightRanges.w, regionPosition.x);
                        float blendStart = mix(southStart, northStart, regionPosition.y);
                        float blendRange = max(mix(southRange, northRange, regionPosition.y), 0.001);
                        // LLVLComposition adds low-frequency noise plus two octaves of high-frequency
                        // turbulence to the height before mapping it onto four detail-texture slots.
                        // The composition value spans 0..3, so the height/range ratio is scaled by 4.
                        vec2 worldXZ = vec2(vPosition.x, -vPosition.z);
                        float twiddle = (
                            terrainNoise2(worldXZ * 0.0452) * 6.5
                            + (terrainNoise2(worldXZ * 0.4064) * 0.5 + terrainNoise2(worldXZ * 0.2032)) * 2.25
                        ) * 2.0;
                        float band = clamp((vHeight + twiddle - blendStart) * 4.0 / blendRange, 0.0, 2.999);
                        if (uTerrainDebug > 0)
                        {
                            OUTPUT = vec4(band / 3.0, fract(band), 0.0, 1.0);
                            return;
                        }
                        if (uTerrainPbr != 0)
                        {
                            // get_terrain_mix_weights: the ramp weights lose TERRAIN_RAMP_MIX_THRESHOLD and are rebalanced.
                            vec4 layerWeights = max(vec4(0.0), 1.0 - abs(vec4(band) - vec4(0.0, 1.0, 2.0, 3.0)));
                            layerWeights = max(layerWeights - 0.1, vec4(0.0));
                            layerWeights /= max(dot(layerWeights, vec4(1.0)), 0.0001);
                            vec3 surfaceNormal = normalize(vNormal);
                            vec3 regionNormal = vec3(surfaceNormal.x, -surfaceNormal.z, surfaceNormal.y);
                            vec3 regionPoint = vec3(vPosition.x, -vPosition.z, vPosition.y);
                            // _t_triplanar: sharpened axis weights with TERRAIN_TRIPLANAR_MIX_THRESHOLD removed.
                            vec3 planeWeights = pow(abs(regionNormal), vec3(8.0));
                            planeWeights /= max(planeWeights.x + planeWeights.y + planeWeights.z, 0.0001);
                            planeWeights = max(planeWeights - 0.01, vec3(0.0));
                            planeWeights /= max(planeWeights.x + planeWeights.y + planeWeights.z, 0.0001);
                            vec2 planeX = regionNormal.x > 0.0 ? regionPoint.yz : regionPoint.yz * vec2(-1.0, 1.0);
                            vec2 planeY = regionNormal.y > 0.0 ? regionPoint.xz * vec2(-1.0, 1.0) : regionPoint.xz;
                            vec2 planeZ = regionNormal.z > 0.0 ? regionPoint.xy : vec2(0.0);
                            vec3 tangentX;
                            vec3 bitangentX;
                            float footprintX;
                            vec3 tangentY;
                            vec3 bitangentY;
                            float footprintY;
                            vec3 tangentZ;
                            vec3 bitangentZ;
                            float footprintZ;
                            terrainPlaneFrame(surfaceNormal, planeX, tangentX, bitangentX, footprintX);
                            terrainPlaneFrame(surfaceNormal, planeY, tangentY, bitangentY, footprintY);
                            terrainPlaneFrame(surfaceNormal, planeZ, tangentZ, bitangentZ, footprintZ);
                            vec4 terrainColor = vec4(0.0);
                            vec3 terrainNormalSum = vec3(0.0);
                            vec3 terrainOrmSum = vec3(0.0);
                            vec4 layerColor;
                            vec3 layerOrm;
                            vec3 layerNormal;
                            vec3 layerEmissive;
                            if (layerWeights.x > 0.0)
                            {
                                terrainLayerSample(vec2(0.0, 0.0), uTerrainTransform0, uTerrainRotation.x, surfaceNormal, planeWeights,
                                    planeX, tangentX, bitangentX, footprintX, planeY, tangentY, bitangentY, footprintY, planeZ, tangentZ, bitangentZ, footprintZ,
                                    layerColor, layerOrm, layerNormal, layerEmissive);
                                terrainColor += layerWeights.x * vec4(layerColor.rgb * uTerrainBaseColor0.rgb, layerColor.a);
                                terrainOrmSum += layerWeights.x * layerOrm * vec3(1.0, uTerrainRoughness.x, uTerrainMetallic.x);
                                terrainNormalSum += layerWeights.x * layerNormal;
                                terrainPbrEmissive += layerWeights.x * layerEmissive * uTerrainEmissive0;
                            }
                            if (layerWeights.y > 0.0)
                            {
                                terrainLayerSample(vec2(0.5, 0.0), uTerrainTransform1, uTerrainRotation.y, surfaceNormal, planeWeights,
                                    planeX, tangentX, bitangentX, footprintX, planeY, tangentY, bitangentY, footprintY, planeZ, tangentZ, bitangentZ, footprintZ,
                                    layerColor, layerOrm, layerNormal, layerEmissive);
                                terrainColor += layerWeights.y * vec4(layerColor.rgb * uTerrainBaseColor1.rgb, layerColor.a);
                                terrainOrmSum += layerWeights.y * layerOrm * vec3(1.0, uTerrainRoughness.y, uTerrainMetallic.y);
                                terrainNormalSum += layerWeights.y * layerNormal;
                                terrainPbrEmissive += layerWeights.y * layerEmissive * uTerrainEmissive1;
                            }
                            if (layerWeights.z > 0.0)
                            {
                                terrainLayerSample(vec2(0.0, 0.5), uTerrainTransform2, uTerrainRotation.z, surfaceNormal, planeWeights,
                                    planeX, tangentX, bitangentX, footprintX, planeY, tangentY, bitangentY, footprintY, planeZ, tangentZ, bitangentZ, footprintZ,
                                    layerColor, layerOrm, layerNormal, layerEmissive);
                                terrainColor += layerWeights.z * vec4(layerColor.rgb * uTerrainBaseColor2.rgb, layerColor.a);
                                terrainOrmSum += layerWeights.z * layerOrm * vec3(1.0, uTerrainRoughness.z, uTerrainMetallic.z);
                                terrainNormalSum += layerWeights.z * layerNormal;
                                terrainPbrEmissive += layerWeights.z * layerEmissive * uTerrainEmissive2;
                            }
                            if (layerWeights.w > 0.0)
                            {
                                terrainLayerSample(vec2(0.5, 0.5), uTerrainTransform3, uTerrainRotation.w, surfaceNormal, planeWeights,
                                    planeX, tangentX, bitangentX, footprintX, planeY, tangentY, bitangentY, footprintY, planeZ, tangentZ, bitangentZ, footprintZ,
                                    layerColor, layerOrm, layerNormal, layerEmissive);
                                terrainColor += layerWeights.w * vec4(layerColor.rgb * uTerrainBaseColor3.rgb, layerColor.a);
                                terrainOrmSum += layerWeights.w * layerOrm * vec3(1.0, uTerrainRoughness.w, uTerrainMetallic.w);
                                terrainNormalSum += layerWeights.w * layerNormal;
                                terrainPbrEmissive += layerWeights.w * layerEmissive * uTerrainEmissive3;
                            }
                            // Minimum alphas are alpha cutoffs pre-divided by the factor alpha, so compare texture alpha.
                            if (terrainColor.a < dot(layerWeights, uTerrainMinimumAlpha))
                            {
                                discard;
                            }
                            terrainPbrActive = true;
                            terrainPbrNormal = dot(terrainNormalSum, terrainNormalSum) > 1.0e-8 ? normalize(terrainNormalSum) : surfaceNormal;
                            terrainPbrOrm = terrainOrmSum;
                            sampled = vec4(terrainColor.rgb, 1.0);
                        }
                        else
                        {
                            vec2 terrainUv = vec2(uv.x, 1.0 - uv.y);
                            vec4 first = band < 1.0 ? TEX(uTerrain0, terrainUv) : (band < 2.0 ? TEX(uTerrain1, terrainUv) : TEX(uTerrain2, terrainUv));
                            vec4 second = band < 1.0 ? TEX(uTerrain1, terrainUv) : (band < 2.0 ? TEX(uTerrain2, terrainUv) : TEX(uTerrain3, terrainUv));
                            vec4 terrainSample = mix(first, second, fract(band));
                            sampled = vec4(srgbToLinear(terrainSample.rgb), terrainSample.a);
                        }
                    }
                    else
                    {
                        sampled = uMaterialFlags.x > 0.5 ? sampleMaterialTexture(uBaseTexture, uv) : vec4(1.0);
                        sampled = vec4(srgbToLinear(sampled.rgb), sampled.a);
                    }
                    vec4 baseColor = vec4(
                        sampled.rgb * (uLinearColorFactors ? uMaterialColor.rgb : srgbToLinear(uMaterialColor.rgb))
                            * (uLinearColorFactors ? vColor.rgb : srgbToLinear(vColor.rgb)),
                        sampled.a * uMaterialColor.a * vColor.a);
                    vec3 normal = normalize(vNormal);
                    if (!gl_FrontFacing)
                    {
                        normal = -normal;
                    }
                    float normalMapAlpha = 1.0;
                    if (uMaterialFlags.y > 0.5)
                    {
                        vec4 normalSample = sampleMaterialTexture(uNormalTexture, normalUv);
                        // materialF.glsl:223-227 multiplies glossiness by the normal map's alpha.
                        normalMapAlpha = normalSample.a;
                        vec3 tangentNormal = normalSample.xyz * 2.0 - 1.0;
                        tangentNormal.xy *= uNormalScale;
                        tangentNormal = normalize(tangentNormal);
                        #ifdef WORLD_HAS_DERIVATIVES
                        normal = normalize(cotangentFrame(normal, vPosition, normalUv) * tangentNormal);
                        #else
                        baseColor.rgb *= 0.85 + 0.15 * max(tangentNormal.z, 0.0);
                        #endif
                    }
                    if (uMaterialFlags.y < 0.5 && uLegacyBump > 0.5 && uMaterialFlags.x > 0.5)
                    {
                        // Legacy TextureEntry emboss bump (LLDrawPoolBump): brightness/darkness maps
                        // generated from the diffuse texture perturb the tangent-space normal. Sample
                        // the luminance gradient on the already-transformed base UV; darkness (2)
                        // flips the polarity. Four samples cost one texel fetch each and replace the
                        // viewer's separate generated bump textures.
                        vec3 luminanceWeights = vec3(0.299, 0.587, 0.114);
                        float lumLeft = dot(srgbToLinear(sampleMaterialTexture(uBaseTexture, uv - vec2(uBaseTexel.x, 0.0)).rgb), luminanceWeights);
                        float lumRight = dot(srgbToLinear(sampleMaterialTexture(uBaseTexture, uv + vec2(uBaseTexel.x, 0.0)).rgb), luminanceWeights);
                        float lumDown = dot(srgbToLinear(sampleMaterialTexture(uBaseTexture, uv - vec2(0.0, uBaseTexel.y)).rgb), luminanceWeights);
                        float lumUp = dot(srgbToLinear(sampleMaterialTexture(uBaseTexture, uv + vec2(0.0, uBaseTexel.y)).rgb), luminanceWeights);
                        float polarity = (uLegacyBump > 1.5 && uLegacyBump < 2.5) ? -1.0 : 1.0;
                        float strength = uLegacyBump > 2.5 ? 3.0 : 4.0;
                        vec3 bumpNormal = normalize(vec3(
                            (lumLeft - lumRight) * polarity * strength,
                            (lumDown - lumUp) * polarity * strength,
                            1.0));
                        #ifdef WORLD_HAS_DERIVATIVES
                        normal = normalize(cotangentFrame(normal, vPosition, uv) * bumpNormal);
                        #endif
                    }
                    if (terrainPbrActive)
                    {
                        normal = terrainPbrNormal;
                    }
                    vec3 waterWave1 = normal;
                    vec3 waterWave2 = normal;
                    vec3 waterWave3 = normal;
                    if (uRenderMode == 2)
                    {
                        float rippleFade = clamp(1.0 - distance(vPosition, uCameraPosition) / 110.0, 0.2, 1.0);
                        vec2 waterPoint = vPosition.xz;
                        vec2 slopeA = vec2(0.0);
                        vec2 slopeB = vec2(0.0);
                        if (uWaterNormalTextured != 0)
                        {
                            // The region water track's normal_map: two tiled, scrolling layers at
                            // different scales so the authored ripple pattern does not visibly repeat.
                            vec2 scrollA = waterPoint * 0.035 + vec2(uTime * 0.012, uTime * 0.008);
                            vec2 scrollB = waterPoint * 0.071 - vec2(uTime * 0.006, uTime * 0.014);
                            // Water batches alias the water normal_map onto the emissive sampler:
                            // the world shader is at the 16-sampler budget and water faces have no
                            // emissive map, so the unit is free at draw time.
                            slopeA = TEX(uEmissiveTexture, scrollA).xy * 2.0 - 1.0;
                            slopeB = TEX(uEmissiveTexture, scrollB).xy * 2.0 - 1.0;
                        }
                        else
                        {
                            slopeA += vec2(0.9, 0.35) * cos(dot(waterPoint, vec2(0.9, 0.35)) + uTime * 1.1) * 0.045;
                            slopeA += vec2(-0.6, 1.2) * cos(dot(waterPoint, vec2(-0.6, 1.2)) + uTime * 0.8) * 0.034;
                            slopeA += vec2(1.7, -1.1) * cos(dot(waterPoint, vec2(1.7, -1.1)) + uTime * 1.7) * 0.022;
                            slopeB += vec2(-2.3, -1.9) * cos(dot(waterPoint, vec2(-2.3, -1.9)) + uTime * 2.3) * 0.016;
                            slopeB += vec2(3.1, 0.8) * cos(dot(waterPoint, vec2(3.1, 0.8)) + uTime * 3.1) * 0.01;
                        }
                        waterWave1 = normalize(vec3(slopeA.x * rippleFade, 1.0, slopeA.y * rippleFade));
                        waterWave3 = normalize(vec3(slopeB.x * rippleFade, 1.0, slopeB.y * rippleFade));
                        waterWave2 = normalize(vec3(
                            (slopeA.x + slopeB.x) * 0.5 * rippleFade,
                            1.0,
                            (slopeA.y + slopeB.y) * 0.5 * rippleFade));
                        // waterF.glsl:208: wavef = (wave1 + wave2*0.4 + wave3*0.6) * 0.5, normalized.
                        normal = normalize((waterWave1 + waterWave2 * 0.4 + waterWave3 * 0.6) * 0.5);
                    }
                    if (uAlphaMode == 1 && baseColor.a < uAlphaCutoff)
                    {
                        discard;
                    }
                    if (uAlphaMode != 2)
                    {
                        baseColor.a = 1.0;
                    }
                    float fullbright = uMaterialFlags.w;
                    float ambientOcclusion = 1.0;
                    if (uOcclusionTextureEnabled > 0.5 && uRenderMode != 2)
                    {
                        float sampledOcclusion = sampleMaterialTexture(uOcclusionTexture, occlusionUv).r;
                        ambientOcclusion = mix(1.0, sampledOcclusion, clamp(uOcclusionStrength, 0.0, 1.0));
                    }
                    float metallic = clamp(uPbrFactors.x, 0.0, 1.0);
                    float roughness = clamp(uPbrFactors.y, 0.045, 1.0);
                    vec4 specularMapSample = vec4(1.0);
                    if (uPbrFactors.z > 0.5 && uMaterialFlags.z > 0.5)
                    {
                        specularMapSample = sampleMaterialTexture(uSpecularTexture, pbrUv);
                        metallic = clamp(metallic * specularMapSample.b, 0.0, 1.0);
                        roughness = clamp(roughness * specularMapSample.g, 0.045, 1.0);
                    }
                    else if (uMaterialFlags.z > 0.5)
                    {
                        // Legacy LLMaterial specular map: its RGB is the specular colour, applied per
                        // channel as materialF.glsl does (spec.rgb = specularMap.rgb * specular_color.rgb),
                        // and its alpha multiplies the environment intensity (materialF.glsl:306).
                        specularMapSample = sampleMaterialTexture(uSpecularTexture, pbrUv);
                    }
                    vec3 specularSample = specularMapSample.rgb;
                    if (terrainPbrActive)
                    {
                        ambientOcclusion = clamp(terrainPbrOrm.r, 0.0, 1.0);
                        roughness = clamp(terrainPbrOrm.g, 0.045, 1.0);
                        metallic = clamp(terrainPbrOrm.b, 0.0, 1.0);
                    }
                    vec3 lightDirection = normalize(uSunDirection);
                    vec3 viewDirection = normalize(uCameraPosition - vPosition);
                    float reflectionProbeInfluence = 0.0;
                    float mirrorWeight = 0.0;
                    if (uProbeCount > 0)
                    {
                        reflectionProbeInfluence = max(reflectionProbeInfluence, probeInfluence(vPosition, uProbePosition0, uProbeParams0, uProbeAxisX0, uProbeAxisY0, uProbeAxisZ0, uProbeBox0));
                    }
                    if (uProbeCount > 1)
                    {
                        reflectionProbeInfluence = max(reflectionProbeInfluence, probeInfluence(vPosition, uProbePosition1, uProbeParams1, uProbeAxisX1, uProbeAxisY1, uProbeAxisZ1, uProbeBox1));
                    }
                    if (uProbeCount > 2)
                    {
                        reflectionProbeInfluence = max(reflectionProbeInfluence, probeInfluence(vPosition, uProbePosition2, uProbeParams2, vec3(0.0), vec3(0.0), vec3(0.0), vec4(0.0)));
                    }
                    if (uProbeCount > 3)
                    {
                        reflectionProbeInfluence = max(reflectionProbeInfluence, probeInfluence(vPosition, uProbePosition3, uProbeParams3, vec3(0.0), vec3(0.0), vec3(0.0), vec4(0.0)));
                    }
                    vec3 halfVector = normalize(lightDirection + viewDirection);
                    float normalLightAngle = max(dot(normal, lightDirection), 0.0);
                    float normalViewAngle = max(dot(normal, viewDirection), 0.001);
                    float normalHalfAngle = max(dot(normal, halfVector), 0.0);
                    float viewHalfAngle = max(dot(viewDirection, halfVector), 0.0001);
                    vec3 dielectricReflectance = clamp(vec3(0.04) * uSpecular.rgb * specularSample, vec3(0.0), vec3(1.0));
                    vec3 reflectance = mix(dielectricReflectance, baseColor.rgb, metallic);
                    vec3 fresnel = fresnelSchlick(viewHalfAngle, reflectance);
                    float distribution = distributionGGX(normal, halfVector, roughness);
                    float geometry = geometrySmith(normal, viewDirection, lightDirection, roughness);
                    vec3 specular = distribution * geometry * fresnel / max(4.0 * normalViewAngle * max(normalLightAngle, 0.001), 0.001);
                    // Legacy LLMaterial specular (materialF.glsl:367-386): a normalized Blinn-Phong
                    // highlight sampled from the lightFunc LUT. The LUT is generated analytically by
                    // pipeline.cpp:1464-1486 (RenderSpecularExponent = 368), so evaluate it here instead
                    // of spending one of the shader's 16 sampler units on a 1024x256 texture.
                    vec3 legacyHighlight = vec3(0.0);
                    bool legacyMaterial = uLegacySpecular.z > 0.5;
                    if (legacyMaterial)
                    {
                        specular = vec3(0.0);
                        float glossiness = clamp(uLegacySpecular.x * normalMapAlpha, 0.0, 1.0);
                        if (glossiness > 0.0 && normalHalfAngle > 0.0 && normalLightAngle > 0.0)
                        {
                            float exponent = glossiness * glossiness * glossiness * 368.0;
                            float normalization = ((exponent + 2.0) * (exponent + 4.0))
                                / (8.0 * WorldPi * (pow(2.0, -exponent * 0.5) + exponent));
                            float lut = pow(normalHalfAngle, exponent) * normalization;
                            float fresnelTerm = pow(1.0 - viewHalfAngle, 5.0) * 0.4 + 0.5;
                            float geometryNumerator = 2.0 * normalHalfAngle;
                            float geometryTerm = max(0.0, min(
                                geometryNumerator * normalViewAngle / viewHalfAngle,
                                geometryNumerator * normalLightAngle / viewHalfAngle));
                            float scale = shadowFactor(vPosition, normal) * fresnelTerm * lut * geometryTerm
                                / (normalHalfAngle * normalLightAngle);
                            legacyHighlight = vec3(min(normalLightAngle * 6.0, 1.0) * scale) * (uSpecular.rgb * specularSample);
                        }
                    }
                    vec3 diffuse = (vec3(1.0) - fresnel) * (1.0 - metallic) * baseColor.rgb / WorldPi;
                    // Shared directional-shadow factor; the shadowDebug view paints it directly.
                    float debugSunShadow = shadowFactor(vPosition, normal);
                    vec3 directLighting = (diffuse + specular) * uSunColor * normalLightAngle * debugSunShadow
                        + legacyHighlight * uSunColor;
                    vec3 ambientEnvironment = mix(environmentColor(normal), sampleEnvironment(normal, 0.9), 0.75);
                    vec3 ambientLighting = baseColor.rgb * (1.0 - metallic) * ambientEnvironment
                        * (uAmbientScale + reflectionProbeInfluence * 0.25) * ambientOcclusion;
                    float fresnelFactor = pow(1.0 - max(dot(normal, viewDirection), 0.0), 5.0);
                    vec3 environmentSpecular = sampleEnvironment(reflect(-viewDirection, normal), roughness)
                        * (0.04 + 0.96 * fresnelFactor)
                        * mix(0.04, 1.0, metallic)
                        * (1.0 - roughness * 0.85)
                        * (1.0 + reflectionProbeInfluence * 0.5);
                    if (legacyMaterial)
                    {
                        // Official legacy materials only add the environment reflection when the
                        // material's environment intensity (scaled by the specular map alpha) is
                        // nonzero (materialF.glsl:306,394-402).
                        environmentSpecular *= uLegacySpecular.y * specularMapSample.a;
                    }
                    if (uMirrorEnabled != 0)
                    {
                        float mirrorInfluence = probeInfluence(vPosition, uMirrorPosition, uMirrorParams,
                            uMirrorAxisX, uMirrorAxisY, uMirrorAxisZ, uMirrorBox);
                        if (mirrorInfluence > 0.0)
                        {
                            vec4 mirrorClip = uMirrorViewProjection * vec4(vPosition, 1.0);
                            vec2 mirrorUv = mirrorClip.xy / max(mirrorClip.w, 0.0001) * 0.5 + 0.5;
                            if (mirrorClip.w > 0.0
                                && mirrorUv.x >= 0.0 && mirrorUv.x <= 1.0
                                && mirrorUv.y >= 0.0 && mirrorUv.y <= 1.0)
                            {
                                vec3 mirrorColor = srgbToLinear(TEX(uMirrorTexture, mirrorUv).rgb);
                                mirrorWeight = clamp(mirrorInfluence * mix(0.45, 1.0, 1.0 - roughness), 0.0, 1.0);
                                environmentSpecular = mix(environmentSpecular, mirrorColor, mirrorWeight);
                            }
                        }
                    }
                    vec3 localLighting = vec3(0.0);
                    if (uLightCount > 0)
                    {
                        localLighting += localLight(normal, vPosition, viewDirection, baseColor.rgb, metallic, roughness, uLightPosition0, uLightColor0, uLightParams0)
                            * pointShadowFactor(vPosition);
                    }
                    if (uLightCount > 1)
                    {
                        localLighting += localLight(normal, vPosition, viewDirection, baseColor.rgb, metallic, roughness, uLightPosition1, uLightColor1, uLightParams1);
                    }
                    if (uLightCount > 2)
                    {
                        localLighting += localLight(normal, vPosition, viewDirection, baseColor.rgb, metallic, roughness, uLightPosition2, uLightColor2, uLightParams2);
                    }
                    if (uLightCount > 3)
                    {
                        localLighting += localLight(normal, vPosition, viewDirection, baseColor.rgb, metallic, roughness, uLightPosition3, uLightColor3, uLightParams3);
                    }
                    if (uLightCount > 4)
                    {
                        localLighting += localLight(normal, vPosition, viewDirection, baseColor.rgb, metallic, roughness, uLightPosition4, uLightColor4, uLightParams4);
                    }
                    if (uLightCount > 5)
                    {
                        localLighting += localLight(normal, vPosition, viewDirection, baseColor.rgb, metallic, roughness, uLightPosition5, uLightColor5, uLightParams5);
                    }
                    if (uLightCount > 6)
                    {
                        localLighting += localLight(normal, vPosition, viewDirection, baseColor.rgb, metallic, roughness, uLightPosition6, uLightColor6, uLightParams6);
                    }
                    if (uLightCount > 7)
                    {
                        localLighting += localLight(normal, vPosition, viewDirection, baseColor.rgb, metallic, roughness, uLightPosition7, uLightColor7, uLightParams7);
                    }
                    vec3 spotLighting = vec3(0.0);
                    if (uSpotCount > 0)
                    {
                        float inside0 = 1.0;
                        vec3 projectedColor0 = vec3(1.0);
                        if (uSpotExtra0.z > 0.5)
                        {
                            vec4 projected0 = uSpotMatrix0 * vec4(vPosition, 1.0);
                            vec2 projectedUv0 = projected0.xy / max(projected0.w, 0.0001);
                            inside0 = projected0.w > 0.0
                                && projectedUv0.x >= 0.0 && projectedUv0.x <= 1.0
                                && projectedUv0.y >= 0.0 && projectedUv0.y <= 1.0 ? 1.0 : 0.0;
                            projectedColor0 = TEX(uSpotTexture0, projectedUv0).rgb;
                        }

                        spotLighting += inside0 * spotLightCore(normal, vPosition, viewDirection, baseColor.rgb, metallic, roughness, uSpotPosition0, uSpotDirection0, uSpotColor0, uSpotParams0, uSpotExtra0, projectedColor0, spotShadowFactor0(vPosition, normal));
                    }
                    if (uSpotCount > 1)
                    {
                        float inside1 = 1.0;
                        vec3 projectedColor1 = vec3(1.0);
                        if (uSpotExtra1.z > 0.5)
                        {
                            vec4 projected1 = uSpotMatrix1 * vec4(vPosition, 1.0);
                            vec2 projectedUv1 = projected1.xy / max(projected1.w, 0.0001);
                            inside1 = projected1.w > 0.0
                                && projectedUv1.x >= 0.0 && projectedUv1.x <= 1.0
                                && projectedUv1.y >= 0.0 && projectedUv1.y <= 1.0 ? 1.0 : 0.0;
                            projectedColor1 = TEX(uSpotTexture1, projectedUv1).rgb;
                        }

                        spotLighting += inside1 * spotLightCore(normal, vPosition, viewDirection, baseColor.rgb, metallic, roughness, uSpotPosition1, uSpotDirection1, uSpotColor1, uSpotParams1, uSpotExtra1, projectedColor1, spotShadowFactor1(vPosition, normal));
                    }
                    vec3 litColor = mix(ambientLighting + directLighting + localLighting + spotLighting, baseColor.rgb, fullbright);
                    float waterMask = 1.0;
                    // Water-depth diagnostics values, hoisted so the final colour override below can
                    // replace the whole shaded result instead of just the water base term.
                    float debugSeabed = 0.0;
                    float debugFade = 0.0;
                    float debugStrength = 0.0;
                    if (uRenderMode == 2)
                    {
                        vec3 waterReflection = sampleEnvironment(reflect(-viewDirection, normal), 0.08);
                        if (uWaterReflectionEnabled != 0)
                        {
                            // The mirrored-camera pass renders the above-water scene; sampling it
                            // with its own view-projection gives the planar mirror image for this
                            // water fragment. Outside the rendered frustum the sky/probe sample
                            // above remains.
                            vec4 reflectionClip = uWaterReflectionViewProjection * vec4(vPosition, 1.0);
                            vec2 reflectionUv = reflectionClip.xy / max(reflectionClip.w, 0.0001) * 0.5 + 0.5;
                            if (reflectionClip.w > 0.0
                                && reflectionUv.x >= 0.0 && reflectionUv.x <= 1.0
                                && reflectionUv.y >= 0.0 && reflectionUv.y <= 1.0)
                            {
                                waterReflection = decodeSceneColor(TEX(uSpecularTexture, reflectionUv).rgb);
                            }
                        }
                        // waterF.glsl:162-179 calculateFresnelFactors: each ripple layer contributes
                        // clamp01(dot(view, wave) * fresnel_scale + fresnel_offset). df2.x is the mix
                        // weight (three layers, squared) and df2.y scales the reflected radiance.
                        // view is the eye-to-fragment direction in the official shader.
                        vec3 waterReflectionRadiance = waterReflection;
                        float waterFresnel;
                        if (uWaterFresnelModel > 0.5)
                        {
                            vec3 eyeToFragment = normalize(vPosition - uCameraPosition);
                            vec3 fresnelFactors = max(vec3(0.0), vec3(
                                dot(eyeToFragment, waterWave1),
                                dot(eyeToFragment, (waterWave2 + waterWave3) * 0.5),
                                dot(eyeToFragment, waterWave3)) * uWaterFresnelScale + uWaterFresnelOffset);
                            fresnelFactors *= fresnelFactors;
                            waterFresnel = clamp(fresnelFactors.x + fresnelFactors.y + fresnelFactors.z, 0.0, 1.0);
                            waterReflectionRadiance *= clamp(
                                dot(eyeToFragment, normal) * uWaterFresnelScale + uWaterFresnelOffset,
                                0.0,
                                1.0);
                        }
                        else
                        {
                            // Legacy diagnostic curve: standard Schlick Fresnel.
                            waterFresnel = 0.02 + 0.98 * pow(1.0 - max(dot(normal, viewDirection), 0.0), 5.0);
                        }
                        vec3 waterBase = uWaterColor;
                        float shorelineFade = 1.0;
                        if (uWaterRefractionEnabled > 0.5)
                        {
                            // waterF.glsl:244-280: the opaque scene is sampled at a screen position
                            // offset by the wave normal, scaled by scale_above and the inverse square
                            // root of distance. The copy is half resolution and linear-filtered.
                            vec2 screenUv = gl_FragCoord.xy * uWaterScreenTexelSize;
                            float distortionStrength = 1.0;
                            if (uWaterDepthEnabled > 0.5)
                            {
                                // waterF.glsl:258-270: the scene depth at the undistorted screen
                                // position gives the shoreline fade; view distances are reconstructed
                                // from window depth with the main projection's near/far pair.
                                float waterWindowDepth = gl_FragCoord.z;
                                float seabedWindowDepth = TEX(uNormalTexture, screenUv).r;
                                float nearPlane = uCameraNearFar.x;
                                float farPlane = uCameraNearFar.y;
                                float waterDistance = (2.0 * nearPlane * farPlane)
                                    / (farPlane + nearPlane - (waterWindowDepth * 2.0 - 1.0) * (farPlane - nearPlane));
                                float seabedDistance = (2.0 * nearPlane * farPlane)
                                    / (farPlane + nearPlane - (seabedWindowDepth * 2.0 - 1.0) * (farPlane - nearPlane));
                                shorelineFade = clamp((seabedDistance - waterDistance) / 10.0, 0.0, 1.0);
                                distortionStrength = min(1.0, shorelineFade * 10.0);
                                debugSeabed = seabedWindowDepth;
                                debugFade = shorelineFade;
                                debugStrength = distortionStrength;
                            }
                            float waterDistance = distance(vPosition, uCameraPosition);
                            float distortion = 6.0 * uWaterRefractionScale / max(sqrt(waterDistance), 1.0);
                            vec2 distortionUv = clamp(
                                screenUv + normal.xz * distortion * distortionStrength,
                                vec2(0.0),
                                vec2(0.999));
                            if (uWaterExclusionEnabled > 0.5)
                            {
                                // The main pass wrote invisiprim/water-exclusion faces into the scene
                                // alpha (1 everywhere else) before the refraction copy; the official
                                // water mask suppresses the surface at those pixels.
                                waterMask = TEX(uOcclusionTexture, distortionUv).a;
                            }
                            vec4 refractedSample = TEX(uOcclusionTexture, distortionUv);
                            if (uWaterRefractionBlur > 0.5)
                            {
                                // The copy is half the scene resolution and the distortion is
                                // per-pixel; a 4-tap cross at the copy's texel size removes the
                                // grazing-angle shimmer without visibly softening the seabed.
                                vec2 refractionTexel = uWaterScreenTexelSize * 2.0;
                                vec2 texelX = vec2(refractionTexel.x, 0.0);
                                vec2 texelY = vec2(0.0, refractionTexel.y);
                                refractedSample = (
                                    TEX(uOcclusionTexture, distortionUv + texelX * 0.5 + texelY * 0.5)
                                    + TEX(uOcclusionTexture, distortionUv - texelX * 0.5 + texelY * 0.5)
                                    + TEX(uOcclusionTexture, distortionUv + texelX * 0.5 - texelY * 0.5)
                                    + TEX(uOcclusionTexture, distortionUv - texelX * 0.5 - texelY * 0.5)) * 0.25;
                            }
                            vec3 refracted = decodeSceneColor(refractedSample.rgb);
                            // The refraction copy already contains the water fog applied to submerged
                            // geometry (applyWaterFog), so the surface takes the copied colour directly,
                            // as waterF.glsl does.
                            waterBase = refracted;
                        }
                        // underWaterF.glsl draws the surface seen from below as the wave-distorted
                        // screen image only (no reflection mix), then applies water fog over the
                        // distance to the surface.
                        float waterSurfacePlaneW = dot(uCameraPosition, uWaterPlane.xyz) + uWaterPlane.w;
                        bool underwaterCamera = waterSurfacePlaneW < 0.0;
                        // Diagnostics mode 2 shows the raw planar reflection, so its content and
                        // alignment are visible even where Fresnel would keep the surface dark.
                        vec3 waterColor = uWaterReflectionEnabled == 2
                            ? waterReflection
                            : (underwaterCamera
                                ? waterBase
                                : mix(waterBase, waterReflectionRadiance, clamp(waterFresnel, 0.0, 1.0)));
                        if (uWaterRefractionEnabled > 0.5 && uWaterDepthEnabled > 0.5)
                        {
                            // waterF.glsl:336-341: near the shore the surface dissolves into the
                            // unmodified scene colour instead of covering the wet shore.
                            vec3 shoreColor = decodeSceneColor(TEX(uOcclusionTexture, gl_FragCoord.xy * uWaterScreenTexelSize).rgb);
                            waterColor = mix(shoreColor, waterColor, min(1.0, shorelineFade * 60.0));
                        }
                        vec3 glintHalf = normalize(lightDirection + viewDirection);
                        float glint = pow(max(dot(normal, glintHalf), 0.0), 128.0) * normalLightAngle;
                        litColor = waterColor + uSunColor * glint * 0.6;
                    }
                    vec3 emissiveTexture = uEmissiveTextureEnabled > 0.5
                        ? srgbToLinear(sampleMaterialTexture(uEmissiveTexture, emissiveUv).rgb)
                        : vec3(1.0);
                    vec3 emissive = (uLinearColorFactors ? uEmissive : srgbToLinear(uEmissive)) * emissiveTexture;
                    vec3 rgb = uUnlit
                        ? baseColor.rgb + emissive
                        : litColor * (1.0 - mirrorWeight * 0.85)
                            + environmentSpecular * (1.0 - fullbright) + emissive + terrainPbrEmissive + baseColor.rgb * uGlow;
                    if (!uUnlit)
                    {
                        // waterFogF.glsl applySkyAndWaterFog: a fragment below the water plane is always
                        // fogged by the water it sits in, regardless of which side the eye is on; the
                        // water surface itself (render mode 2) is excluded because it is not submerged.
                        float waterPlaneW = dot(uCameraPosition, uWaterPlane.xyz) + uWaterPlane.w;
                        bool objectAboveWater = dot(vPosition - uCameraPosition, uWaterPlane.xyz) + waterPlaneW > 0.0;
                        // The water surface is fogged only when seen from below (underWaterF.glsl
                        // applies the water fog to the surface itself); above water it is excluded.
                        bool fogWaterSurface = uRenderMode == 2 && waterPlaneW < 0.0;
                        if (uWaterFogEnabled > 0.5 && (uRenderMode != 2 || fogWaterSurface) && !objectAboveWater)
                        {
                            rgb = applyWaterFog(rgb, vPosition);
                        }
                        else if (uAtmosFogEnabled > 0.5)
                        {
                            rgb = atmosphereFog(rgb, vPosition);
                        }
                        else
                        {
                            float fogDistance = distance(vPosition, uCameraPosition);
                            float fogFactor = 1.0 - exp(-pow(fogDistance * uFogDensity, 2.0));
                            rgb = mix(rgb, srgbToLinear(uFogColor), clamp(fogFactor, 0.0, 1.0));
                        }
                    }
                    if (uWaterDepthDebug > 0.5 && uRenderMode == 2)
                    {
                        // Diagnostics: red = depth-copy value at the undistorted screen UV,
                        // green = shoreline fade, blue = distortion strength. Applied last so the
                        // environment specular, glint and fog cannot mask the values.
                        rgb = vec3(debugSeabed, debugFade, debugStrength);
                    }
                    if (uShadowDebug > 0.5)
                    {
                        // Diagnostics: white = fully lit by the sun, black = fully shadowed by the
                        // directional cascades (the same factor the direct lighting multiplies).
                        rgb = vec3(debugSunShadow);
                    }
                    float outputAlpha = baseColor.a;
                    if (uWaterExclusionMaskPass > 0.5)
                    {
                        // The exclusion mask pass draws only invisiprim faces, with colour writes
                        // masked off; alpha 0 marks "no water surface here".
                        outputAlpha = 0.0;
                    }
                    else if (uRenderMode == 2 && uWaterRefractionEnabled > 0.5)
                    {
                        // The refracted colour already contains the opaque seabed; blending it over
                        // the same seabed at the material's translucency would double the scene. The
                        // exclusion mask removes the surface entirely over invisiprim faces.
                        outputAlpha = waterMask;
                    }
                    if (uWaterExclusionDebug > 0.5 && uRenderMode == 2 && uWaterRefractionEnabled > 0.5)
                    {
                        // Diagnostics A/B: the sampled mask replaces the shaded water so the masked
                        // region is unmistakable in a capture (magenta = no surface, cyan = surface).
                        rgb = mix(vec3(0.0, 1.0, 1.0), vec3(1.0, 0.0, 1.0), 1.0 - waterMask);
                        outputAlpha = 1.0;
                    }
                    if (uDebugTintPbr > 0.5 && uPbrFactors.z > 0.5)
                    {
                        // Material debug: make PBR faces unmistakable in a capture so an agent can find
                        // them even when their textures/factors look like ordinary prim shading.
                        rgb = vec3(1.0, 0.0, 1.0);
                    }
                    if (uDebugView == 1)
                    {
                        // Diagnostics: world-space vertex normal as RGB (n * 0.5 + 0.5), so inverted
                        // windings, mismatched normals or an unflipped normal map are unmistakable.
                        OUTPUT = vec4(normalize(vNormal) * 0.5 + 0.5, 1.0);
                    }
                    else if (uDebugView == 2)
                    {
                        // Diagnostics: unlit base texture colour, without lighting, fog or emissive.
                        OUTPUT = vec4(uHdrScene != 0 ? baseColor.rgb : linearToSrgb(baseColor.rgb), 1.0);
                    }
                    else
                    {
                        OUTPUT = uHdrScene != 0 ? vec4(rgb, outputAlpha) : vec4(linearToSrgb(rgb), outputAlpha);
                    }
                }
                """;
            modernVertex = modernVertex.Replace("SKINNING", SkinningShaderSource, StringComparison.Ordinal);
            var modernFragment = fragmentBody
                .Replace("VARYING", "in", StringComparison.Ordinal)
                .Replace("TEX", "texture", StringComparison.Ordinal)
                .Replace("CUBE", "texture", StringComparison.Ordinal)
                .Replace("OUTPUT", "outputColor", StringComparison.Ordinal);
            modernFragment = modernFragment.Replace("uniform sampler2D uBaseTexture;", "uniform sampler2D uBaseTexture;\nout vec4 outputColor;", StringComparison.Ordinal);
            var compatibilityVertex = modernVertex
                .Replace("in vec3", "attribute vec3", StringComparison.Ordinal)
                .Replace("in vec2", "attribute vec2", StringComparison.Ordinal)
                .Replace("in vec4", "attribute vec4", StringComparison.Ordinal)
                .Replace("out vec3", "varying vec3", StringComparison.Ordinal)
                .Replace("out vec2", "varying vec2", StringComparison.Ordinal)
                .Replace("out vec4", "varying vec4", StringComparison.Ordinal)
                .Replace("out float", "varying float", StringComparison.Ordinal)
                .Replace("texture(", "texture2D(", StringComparison.Ordinal);
            var compatibilityFragment = fragmentBody
                .Replace("VARYING", "varying", StringComparison.Ordinal)
                .Replace("TEX", "texture2D", StringComparison.Ordinal)
                .Replace("CUBE", "textureCube", StringComparison.Ordinal)
                .Replace("OUTPUT", "gl_FragColor", StringComparison.Ordinal);

            var shaderSources = new List<(string Name, string VertexShader, string FragmentShader)>();
            if (profileType == GlProfileType.OpenGLES)
            {
                shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + modernVertex, "#version 300 es\nprecision mediump float;\n" + modernFragment));
                shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + compatibilityVertex, "#version 100\n#extension GL_OES_standard_derivatives : warn\nprecision mediump float;\n" + compatibilityFragment));
                return shaderSources;
            }

            shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + modernVertex, "#version 300 es\nprecision mediump float;\n" + modernFragment));
            shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + compatibilityVertex, "#version 100\n#extension GL_OES_standard_derivatives : warn\nprecision mediump float;\n" + compatibilityFragment));
            shaderSources.Add(("GLSL 1.50", "#version 150\n" + modernVertex, "#version 150\n" + modernFragment));
            shaderSources.Add(("GLSL 1.20", "#version 120\n" + compatibilityVertex, "#version 120\n" + compatibilityFragment));
            return shaderSources;
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetSkyShaderSources(GlProfileType profileType)
        {
            var modernVertex = """
                in vec2 aPosition;
                out vec2 vNdc;
                void main()
                {
                    vNdc = aPosition;
                    gl_Position = vec4(aPosition, 0.0, 1.0);
                }
                """;
            var modernFragmentBody = """
                uniform vec3 uHorizonColor;
                uniform int uHdrScene;
                vec3 srgbToLinear(vec3 color)
                {
                    return pow(max(color, vec3(0.0)), vec3(2.2));
                }
                uniform vec3 uSunHorizonColor;
                uniform vec3 uZenithColor;
                uniform vec3 uAtmosphereHorizonColor;
                uniform vec3 uAtmosphereSunHorizonColor;
                uniform vec3 uAtmosphereZenithColor;
                uniform float uAtmosphereGradient;
                // The per-pixel skyF.glsl model below uses the raw legacy_haze coefficients; the
                // three pre-evaluated colors above remain for a possible cheap three-point fallback.
                uniform vec3 uAtmosphereBlueDensity;
                uniform vec3 uAtmosphereBlueHorizon;
                uniform float uAtmosphereHazeDensity;
                uniform float uAtmosphereHazeHorizon;
                uniform float uAtmosphereDensityMultiplier;
                uniform float uAtmosphereMaxY;
                uniform vec3 uAtmosphereGlow;
                uniform vec3 uAtmosphereAmbient;
                uniform vec3 uAtmosphereSunlight;
                uniform float uAtmosphereSunGlowFactor;
                uniform float uAtmosphereCloudShadow;
                uniform float uAtmosphereExposure;
                uniform vec3 uSunDirection;
                uniform vec3 uSunColor;
                uniform float uSunDiscRadius;
                uniform vec3 uMoonDirection;
                uniform vec3 uMoonColor;
                uniform float uMoonDiscRadius;
                uniform vec3 uSkyRight;
                uniform vec3 uSkyUp;
                uniform vec3 uSkyForward;
                uniform float uSkyTanHalfFov;
                uniform float uSkyAspect;
                uniform float uTime;
                uniform float uSkyBrightness;
                uniform float uStarBrightness;
                uniform sampler2D uCloudTexture;
                uniform int uCloudTextured;
                uniform vec3 uCloudColor;
                uniform float uCloudScale;
                uniform vec4 uCloudPosDensity1;
                uniform vec4 uCloudPosDensity2;
                uniform vec2 uCloudScrollRate;
                uniform float uCloudVariance;
                uniform float uCloudShadow;
                uniform int uCloudModel;
                uniform sampler2D uMoonTexture;
                uniform int uMoonTextured;
                uniform sampler2D uSunTexture;
                uniform int uSunTextured;
                uniform float uMoistureLevel;
                uniform float uDropletRadius;
                uniform float uIceLevel;
                uniform sampler2D uRainbowTexture;
                uniform int uRainbowTextured;
                uniform sampler2D uHaloTexture;
                uniform int uHaloTextured;
                in vec2 vNdc;
                out vec4 outputColor;
                float hash21(vec2 value)
                {
                    value = fract(value * vec2(123.34, 456.21));
                    value += dot(value, value + 45.32);
                    return fract(value.x * value.y);
                }
                float noise2(vec2 value)
                {
                    vec2 cell = floor(value);
                    vec2 local = fract(value);
                    local = local * local * (3.0 - 2.0 * local);
                    float bottom = mix(hash21(cell), hash21(cell + vec2(1.0, 0.0)), local.x);
                    float top = mix(hash21(cell + vec2(0.0, 1.0)), hash21(cell + vec2(1.0, 1.0)), local.x);
                    return mix(bottom, top, local.y);
                }
                float cloudNoise(vec2 value)
                {
                    float result = noise2(value) * 0.55;
                    result += noise2(value * 2.03 + vec2(17.1, 9.2)) * 0.3;
                    result += noise2(value * 4.07 + vec2(-7.3, 31.7)) * 0.15;
                    return result;
                }
                float cloudSample(vec2 value)
                {
                    // cloudsF.glsl reads the noise map's red channel; without the authored
                    // cloud_id texture the procedural noise is the fallback.
                    return uCloudTextured != 0 ? texture(uCloudTexture, value).x : cloudNoise(value);
                }
                // cloudsV.glsl: texcoord0 is the sky box face's own 0..1 UV, flipped in X ("SL-13084 EEP
                // added support for custom cloud textures -- flip them horizontally") and zoomed by
                // cloud_scale. llvosky.cpp updateGeometry builds a camera-centred box whose +-X faces map
                // U=(z/R+1)/2, V=(y/R+1)/2, +-Y faces U=(x/R+1)/2, V=(z/R+1)/2 and +-Z faces
                // U=(y/R+1)/2, V=(x/R+1)/2 in SL coordinates (Z up); after the flip the paired faces share
                // one projection. direction is render space (Y up), so convert before selecting the face.
                vec2 cloudCubeUv(vec3 direction, float cloudScale)
                {
                    vec3 d = normalize(vec3(direction.x, -direction.z, direction.y));
                    vec3 magnitude = abs(d);
                    vec2 uv;
                    if (magnitude.x >= magnitude.y && magnitude.x >= magnitude.z)
                    {
                        float reciprocal = 1.0 / max(magnitude.x, 0.0001);
                        uv = vec2((1.0 - d.z * reciprocal) * 0.5, (1.0 + d.y * reciprocal) * 0.5);
                    }
                    else if (magnitude.y >= magnitude.z)
                    {
                        float reciprocal = 1.0 / max(magnitude.y, 0.0001);
                        uv = vec2((1.0 - d.x * reciprocal) * 0.5, (1.0 + d.z * reciprocal) * 0.5);
                    }
                    else
                    {
                        float reciprocal = 1.0 / max(magnitude.z, 0.0001);
                        uv = vec2((1.0 - d.y * reciprocal) * 0.5, (1.0 + d.x * reciprocal) * 0.5);
                    }

                    return (uv - 0.5) / max(cloudScale, 0.001) + 0.5;
                }
                // LLVOSky::updateHeavenlyBodyGeometry: the body is a quad centred at bodyDirection*DIST
                // in the camera-facing plane (normal = camera at) and spanned by right/up, with
                // half-extents radius * enlargement. A view ray crosses that plane at
                // q = d * dot(bodyDirection, at) / dot(d, at); distances cancel, so the normalized quad
                // coordinates are scale-free. Outside the disc returns magnitudes above 1.
                vec2 heavenlyBodyOffset(vec3 direction, vec3 bodyDirection, vec3 right, vec3 up,
                    float radius, float horizontalEnlargement, float verticalEnlargement)
                {
                    vec3 at = normalize(uSkyForward);
                    float facing = dot(direction, at);
                    if (facing < 0.0001 || dot(direction, bodyDirection) <= 0.0)
                    {
                        return vec2(2.0);
                    }

                    vec2 point = vec2(dot(direction, right), dot(direction, up))
                        * (dot(bodyDirection, at) / facing);
                    vec2 center = vec2(dot(bodyDirection, right), dot(bodyDirection, up));
                    vec2 extent = vec2(radius * horizontalEnlargement, radius * verticalEnlargement);
                    return (point - center) / max(extent, vec2(0.00001));
                }
                float starField(vec3 direction)
                {
                    vec3 magnitude = abs(direction);
                    vec2 uv;
                    if (magnitude.x >= magnitude.y && magnitude.x >= magnitude.z)
                    {
                        uv = direction.zy / max(magnitude.x, 0.0001);
                    }
                    else if (magnitude.y >= magnitude.z)
                    {
                        uv = direction.xz / max(magnitude.y, 0.0001);
                    }
                    else
                    {
                        uv = direction.xy / max(magnitude.z, 0.0001);
                    }

                    uv *= 220.0;
                    vec2 cell = floor(uv);
                    float presence = step(0.992, hash21(cell));
                    vec2 offset = vec2(hash21(cell + vec2(3.1, 7.7)), hash21(cell + vec2(9.3, 1.7))) * 0.8 + 0.1;
                    float distanceToStar = length(fract(uv) - offset);
                    return presence * smoothstep(0.12, 0.0, distanceToStar) * (0.35 + 0.65 * hash21(cell + 5.5));
                }
                vec3 rainbowColor(float d)
                {
                    // skyF.glsl:79-96: remap the antisolar cosine so the coloured bow lands in the
                    // lower quarter of the texture and stretch the interior for gradation.
                    d = clamp(-0.575 - d, 0.0, 1.0);
                    float interiorCoord = max(0.0, d - 0.25) * 4.2857;
                    d = clamp(d, 0.0, 0.25) + interiorCoord;
                    float rad = (uDropletRadius - 5.0) / 1024.0;
                    return pow(texture(uRainbowTexture, vec2(rad + 0.5, d)).rgb, vec3(1.8)) * uMoistureLevel;
                }
                vec3 halo22(float d)
                {
                    // skyF.glsl:98-103: column 0 of the halo strip, v = sin(angle) from the light.
                    d = clamp(d, 0.1, 1.0);
                    float v = sqrt(clamp(1.0 - d * d, 0.0, 1.0));
                    return texture(uHaloTexture, vec2(0.0, v)).rgb * uIceLevel;
                }
                vec3 atmosphereColor(vec3 direction)
                {
                    // Per-fragment port of class1/deferred/skyF.glsl (the EEP atmospheric model),
                    // followed by the Khronos Neutral tonemap from tonemapUtilF.glsl. Our sky pass
                    // is LDR, so the raw radiance has to be exposed and tonemapped here instead of
                    // in the deferred post pass the official viewer uses.
                    vec3 rel = normalize(direction);
                    float up = rel.y;
                    float rayLength = up > 0.000001
                        ? uAtmosphereMaxY / up
                        : (up < -0.000001 ? 32000.0 / -up : 32000.0);
                    vec3 lightAtten = (uAtmosphereBlueDensity + vec3(uAtmosphereHazeDensity * 0.25))
                        * (uAtmosphereDensityMultiplier * uAtmosphereMaxY);
                    vec3 combinedHaze = max(
                        abs(uAtmosphereBlueDensity) + vec3(abs(uAtmosphereHazeDensity)),
                        vec3(0.000001));
                    vec3 blueWeight = uAtmosphereBlueDensity / combinedHaze;
                    vec3 hazeWeight = vec3(uAtmosphereHazeDensity) / combinedHaze;
                    vec3 sunDir = normalize(uSunDirection);
                    vec3 sunlight = uAtmosphereSunlight;
                    float offAxis = 1.0 / max(0.000001, max(0.0, up) + sunDir.y);
                    sunlight *= exp(-lightAtten * offAxis);
                    vec3 transmittance = exp(-combinedHaze * (rayLength * uAtmosphereDensityMultiplier));
                    float glow = 1.0 - dot(rel, sunDir);
                    glow = max(glow, 0.001);
                    glow *= uAtmosphereGlow.x;
                    glow = pow(glow, uAtmosphereGlow.z);
                    glow = uAtmosphereSunGlowFactor < 1.0 ? 0.0 : uAtmosphereSunGlowFactor * (glow + 0.25);
                    vec3 color = uAtmosphereBlueHorizon * blueWeight * (sunlight + uAtmosphereAmbient)
                        + vec3(uAtmosphereHazeHorizon) * hazeWeight * (sunlight * glow + uAtmosphereAmbient);
                    color *= vec3(1.0) - transmittance;
                    vec3 belowAmbient = uAtmosphereAmbient
                        + max(vec3(0.0), (vec3(1.0) - uAtmosphereAmbient) * uAtmosphereCloudShadow * 0.5);
                    vec3 belowSunlight = sunlight * max(0.0, 1.0 - uAtmosphereCloudShadow);
                    vec3 below = uAtmosphereBlueHorizon * blueWeight * (belowSunlight + belowAmbient)
                        + vec3(uAtmosphereHazeHorizon) * hazeWeight * (belowSunlight * glow + belowAmbient);
                    vec3 sqrtTransmittance = sqrt(max(transmittance, vec3(0.0)));
                    color += (below - color) * (vec3(1.0) - sqrtTransmittance);
                    color = clamp(color * 2.0, vec3(0.0), vec3(5.0));

                    vec3 exposed = max(color * uAtmosphereExposure, vec3(0.0));
                    float minimum = min(exposed.r, min(exposed.g, exposed.b));
                    float offset = minimum < 0.08 ? minimum - 6.25 * minimum * minimum : 0.04;
                    exposed -= vec3(offset);
                    float peak = max(exposed.r, max(exposed.g, exposed.b));
                    if (peak < 0.76)
                    {
                        return clamp(exposed, vec3(0.0), vec3(1.0));
                    }

                    float d = 1.0 - 0.76;
                    float newPeak = 1.0 - d * d / (peak + d - 0.76);
                    exposed *= newPeak / max(peak, 0.00001);
                    float blend = 1.0 - 1.0 / (0.15 * (peak - newPeak) + 1.0);
                    return clamp(mix(exposed, vec3(newPeak), blend), vec3(0.0), vec3(1.0));
                }
                void main()
                {
                    vec3 direction = normalize(
                        uSkyForward
                        + uSkyRight * (vNdc.x * uSkyTanHalfFov * uSkyAspect)
                        + uSkyUp * (vNdc.y * uSkyTanHalfFov));
                    // The authored legacy_haze palette by default; the diagnostics atmosphereGradient
                    // switch evaluates the full EEP atmospheric model per fragment instead.
                    bool atmospheric = uAtmosphereGradient > 0.5;
                    vec3 color;
                    if (atmospheric)
                    {
                        color = atmosphereColor(direction);
                        if (direction.y >= 0.0)
                        {
                            color += vec3(0.9, 0.95, 1.0) * starField(direction) * uStarBrightness
                                * smoothstep(0.0, 0.12, direction.y);
                        }
                    }
                    else if (direction.y >= 0.0)
                    {
                        // Blend the anti-sun horizon color toward the sun-ward atmospheric haze
                        // color near the horizon so the EEP glow follows the sun's azimuth.
                        vec2 sunHorizontal = uSunDirection.xz;
                        vec2 viewHorizontal = direction.xz;
                        float sunLength = length(sunHorizontal);
                        float viewLength = length(viewHorizontal);
                        float sunSide = sunLength > 0.0001 && viewLength > 0.0001
                            ? pow(max(dot(viewHorizontal / viewLength, sunHorizontal / sunLength), 0.0), 3.0)
                            : 0.0;
                        float horizonBand = smoothstep(0.0, 0.04, direction.y) * (1.0 - smoothstep(0.12, 0.55, direction.y));
                        vec3 horizon = mix(uHorizonColor, uSunHorizonColor, sunSide * horizonBand);
                        color = mix(horizon, uZenithColor, pow(clamp(direction.y, 0.0, 1.0), 0.8));
                        color += vec3(0.9, 0.95, 1.0) * starField(direction) * uStarBrightness * smoothstep(0.0, 0.12, direction.y);
                    }
                    else
                    {
                        color = mix(uHorizonColor, uHorizonColor * 0.55, pow(clamp(-direction.y, 0.0, 1.0), 0.6));
                    }

                    float cloudCoverage = 0.0;
                    if (direction.y > 0.0 && uCloudModel != 0)
                    {
                        // cloudsF.glsl density model. Mode 1 uses the official sky box's per-face UV
                        // (cloudsV.glsl, X-flipped and zoomed by cloud_scale); mode 2 uses a perspective
                        // ground-plane projection as a diagnostic comparison.
                        vec2 cloudDomeUv;
                        if (uCloudModel == 2)
                        {
                            cloudDomeUv = direction.xz / (direction.y + 0.18) * 0.35 + 0.5;
                        }
                        else
                        {
                            cloudDomeUv = cloudCubeUv(direction, uCloudScale);
                        }
                        vec3 cloudLight = uSunDirection.y >= 0.0
                            ? normalize(uSunDirection)
                            : normalize(uMoonDirection);
                        if (cloudLight.y < -0.1)
                        {
                            // getClampedLightNorm: keep the light slightly above the horizon.
                            cloudLight.y = -0.1;
                            cloudLight = normalize(cloudLight);
                        }

                        vec2 cloudUv1 = cloudDomeUv;
                        vec2 cloudUv2 = cloudDomeUv + cloudLight.xz * 0.0125;
                        vec2 cloudUv3 = cloudDomeUv * 16.0;
                        vec2 cloudUv4 = cloudUv2 * 16.0;
                        vec2 cloudScroll = uCloudScrollRate * (uTime * 0.01);
                        vec2 cloudOffset1 = uCloudPosDensity1.xy + vec2(-cloudScroll.x, cloudScroll.y);
                        vec2 cloudOffset2 = uCloudPosDensity2.xy;
                        float cloudSoftness = 1.0 - uCloudScale * 0.25;
                        vec2 cloudDisturbance = vec2(
                            cloudSample(cloudUv1 / 8.0),
                            cloudSample((cloudUv3 + cloudUv1) / 16.0)) * uCloudVariance * cloudSoftness;
                        vec2 cloudDisturbance2 = vec2(
                            cloudSample((cloudUv1 + cloudUv3) / 4.0),
                            cloudSample((cloudUv4 + cloudUv2) / 8.0)) * uCloudVariance * cloudSoftness;
                        cloudUv1 += cloudOffset1 + cloudDisturbance * 0.2;
                        cloudUv2 += cloudOffset1;
                        cloudUv3 += cloudOffset2;
                        cloudUv4 += cloudOffset2;
                        float cloudDensityVariance = min(
                            1.0,
                            (cloudDisturbance.x * 2.0 + cloudDisturbance.y * 2.0
                                + cloudDisturbance2.x + cloudDisturbance2.y) * 4.0);
                        float cloudDensity = 2.0 * (uCloudShadow - 0.25)
                            * (1.0 - cloudDensityVariance * cloudDensityVariance);

                        float cloudAlpha = (cloudSample(cloudUv1) - 0.5)
                            + (cloudSample(cloudUv3) - 0.5) * uCloudPosDensity2.z;
                        cloudAlpha = min(max(cloudAlpha + cloudDensity, 0.0) * 10.0 * uCloudPosDensity1.z, 1.0);
                        cloudAlpha = 1.0 - cloudAlpha * cloudAlpha;
                        cloudAlpha = 1.0 - cloudAlpha * cloudAlpha;
                        // The dome vertex sits 5000 units from the camera (15000 radius * the
                        // viewer's 1/3 scale); +50 translation and +512 horizon bias.
                        float cloudAltitude = clamp(
                            (5000.0 * direction.y + 562.0) / max(uAtmosphereMaxY, 1.0),
                            0.0,
                            1.0);
                        cloudAlpha = clamp(cloudAlpha * cloudAltitude, 0.0, 1.0);
                        if (uCloudModel == 2)
                        {
                            // The ground-plane UV diverges as the ray approaches the horizon.
                            cloudAlpha *= smoothstep(0.0, 0.06, direction.y);
                        }
                        float cloudSelfShadow = cloudSample(cloudUv2) - 0.5;
                        cloudSelfShadow = min(max(cloudSelfShadow + cloudDensity, 0.0) * 2.5 * uCloudPosDensity1.z, 1.0);
                        cloudSelfShadow = 1.0 - cloudSelfShadow;
                        cloudSelfShadow = 1.0 - cloudSelfShadow * cloudSelfShadow;

                        vec3 cloudLightAtten = (uAtmosphereBlueDensity + vec3(uAtmosphereHazeDensity * 0.25))
                            * (uAtmosphereDensityMultiplier * uAtmosphereMaxY);
                        vec3 cloudHaze = max(
                            abs(uAtmosphereBlueDensity) + vec3(abs(uAtmosphereHazeDensity)),
                            vec3(0.000001));
                        vec3 cloudSun = uAtmosphereSunlight
                            * exp(-cloudLightAtten * (1.0 / max(0.000001, cloudLight.y * 2.0)));
                        float cloudGlow = 1.0 - dot(direction, cloudLight);
                        cloudGlow = max(cloudGlow, 0.001) * uAtmosphereGlow.x;
                        cloudGlow = pow(cloudGlow, uAtmosphereGlow.z);
                        cloudGlow = uAtmosphereSunGlowFactor < 1.0
                            ? 0.0
                            : uAtmosphereSunGlowFactor * (cloudGlow + 0.25);
                        vec3 cloudAmbient = uAtmosphereAmbient
                            + max(vec3(0.0), (vec3(1.0) - uAtmosphereAmbient) * uCloudShadow * 0.5);
                        // cloudsF.glsl: the atmosphere attenuates the cloud lighting by
                        // sqrt(transmittance); the below-cloud haze color is added unattenuated and
                        // is not tinted by cloud_color. The below-cloud terms use the sunlight that
                        // was dimmed by cloud_shadow in skyF.glsl.
                        vec3 cloudHazeLinear = exp(
                            -cloudHaze * (uAtmosphereMaxY / max(direction.y, 0.0001)) * uAtmosphereDensityMultiplier);
                        vec3 cloudTransmittance = sqrt(max(cloudHazeLinear, vec3(0.0)));
                        vec3 cloudSunDimmed = cloudSun * max(0.0, 1.0 - uCloudShadow);
                        vec3 cloudBelow = uAtmosphereBlueHorizon * (uAtmosphereBlueDensity / cloudHaze)
                                * (cloudSunDimmed + cloudAmbient)
                            + vec3(uAtmosphereHazeHorizon) * (vec3(abs(uAtmosphereHazeDensity)) / cloudHaze)
                                * (cloudSunDimmed * cloudGlow + cloudAmbient);
                        cloudBelow *= vec3(1.0) - cloudHazeLinear;
                        vec3 cloudColor = clamp(
                            (cloudSun * cloudGlow * uCloudColor * cloudTransmittance * (1.0 - cloudSelfShadow))
                                + (cloudAmbient * uCloudColor * cloudTransmittance)
                                + cloudBelow,
                            vec3(0.0),
                            vec3(1.0)) * 2.0;
                        cloudCoverage = cloudAlpha;
                        color = mix(color, cloudColor, cloudAlpha);
                    }
                    else if (direction.y > 0.02)
                    {
                        vec2 cloudUv = direction.xz / (direction.y + 0.18) * 0.7;
                        float cloud;
                        if (uCloudTextured != 0)
                        {
                            // The region's EEP cloud_id map tiles a baked grayscale cloud field; it
                            // replaces the procedural noise fallback so the sky matches the estate.
                            // The official cloudsF.glsl density model is available through
                            // uCloudModel (the cloudModel diagnostics action).
                            float coverage = dot(texture(uCloudTexture, cloudUv * 0.5 + uTime * vec2(0.004, 0.0015)).rgb, vec3(0.299, 0.587, 0.114));
                            cloud = smoothstep(0.35, 0.72, coverage);
                        }
                        else
                        {
                            cloud = smoothstep(0.5, 0.78, cloudNoise(cloudUv * 1.4 + vec2(uTime * 0.004, uTime * 0.0015)));
                        }

                        cloud *= smoothstep(0.02, 0.2, direction.y)
                            * (1.0 - smoothstep(0.72, 1.0, direction.y) * 0.6);
                        cloudCoverage = cloud;
                        color = mix(color, vec3(0.94, 0.96, 1.0) * uSkyBrightness, cloud * 0.55);
                    }

                    // EEP atmospheric optics (skyF.glsl:204-209): a rainbow opposite the active
                    // light and a 22-degree halo around it. Clouds occlude the layers; the viewer
                    // draws the cloud pass after the sky with the same effect.
                    vec3 opticLight = uSunDirection.y >= 0.0 ? normalize(uSunDirection) : normalize(uMoonDirection);
                    float opticD = dot(direction, opticLight);
                    float opticVisibility = 1.0 - clamp(cloudCoverage, 0.0, 1.0) * 0.85;
                    if (uRainbowTextured != 0 && uMoistureLevel > 0.0)
                    {
                        color += rainbowColor(opticD) * opticVisibility;
                    }

                    if (uHaloTextured != 0 && uIceLevel > 0.0)
                    {
                        color += halo22(opticD) * opticVisibility;
                    }

                    float sunDot = max(dot(direction, normalize(uSunDirection)), 0.0);
                    // LLVOSky::updateHeavenlyBodyGeometry draws each body as a camera-aligned quad
                    // (right = at x worldUp, up = right x at) with half-extents
                    // 0.1 * scale * diskRadius, enlarged horizontally by 1+(1-z)*0.3 and vertically by
                    // 1+(1-z)*0.2 near the horizon (llvosky.cpp:1121-1135); the quad is only drawn when
                    // the body is up.
                    vec3 skyAt = normalize(uSkyForward);
                    vec3 bodyRight = cross(skyAt, vec3(0.0, 1.0, 0.0));
                    bodyRight = dot(bodyRight, bodyRight) < 0.000001 ? vec3(1.0, 0.0, 0.0) : normalize(bodyRight);
                    vec3 bodyUp = normalize(cross(bodyRight, skyAt));
                    if (uSunTextured != 0 && uSunDirection.y > 0.0)
                    {
                        // The frame's authored sun_id disc; sampled through the official billboard
                        // projection with the inner 90% of the texture.
                        vec3 sunDirection = normalize(uSunDirection);
                        float sunEnlargement = max(0.0, 1.0 - sunDirection.y);
                        vec2 sunOffset = heavenlyBodyOffset(
                            direction,
                            sunDirection,
                            bodyRight,
                            bodyUp,
                            uSunDiscRadius,
                            1.0 + sunEnlargement * 0.3,
                            1.0 + sunEnlargement * 0.2);
                        if (dot(sunOffset, sunOffset) <= 1.0)
                        {
                            vec4 sunSample = texture(uSunTexture, sunOffset * 0.45 + 0.5);
                            color += sunSample.rgb * sunSample.a * uSunColor * 1.5;
                        }
                    }
                    else if (uSunTextured == 0)
                    {
                        color += uSunColor * pow(sunDot, 256.0) * 1.5;
                    }

                    color += uSunColor * pow(sunDot, 12.0) * 0.12;
                    float moonDot = max(dot(direction, normalize(uMoonDirection)), 0.0);
                    if (uMoonTextured != 0 && uMoonDirection.y > 0.0)
                    {
                        // The authored moon disc replaces the procedural disc entirely when resident;
                        // drawing the procedural falloff outside the texture's clip circle would leave
                        // a dark seam between the two.
                        vec3 moonDirection = normalize(uMoonDirection);
                        float moonEnlargement = max(0.0, 1.0 - moonDirection.y);
                        vec2 moonOffset = heavenlyBodyOffset(
                            direction,
                            moonDirection,
                            bodyRight,
                            bodyUp,
                            uMoonDiscRadius,
                            1.0 + moonEnlargement * 0.3,
                            1.0 + moonEnlargement * 0.2);
                        if (dot(moonOffset, moonOffset) <= 1.0)
                        {
                            // Sample only the inner 90% of the texture: the moon image's disc is
                            // inscribed in the square, and sampling its transparent corners through
                            // mip filtering would darken the limb.
                            vec4 moonSample = texture(uMoonTexture, moonOffset * 0.45 + 0.5);
                            color += moonSample.rgb * moonSample.a * uMoonColor * 2.0;
                        }
                    }
                    else if (uMoonTextured == 0)
                    {
                        color += uMoonColor * pow(moonDot, 512.0) * 2.0;
                    }

                    color += uMoonColor * pow(moonDot, 24.0) * 0.08;
                    // The sky is authored display-referred in the LDR path; the HDR scene target
                    // needs linear values so the post tonemap can roll the sky off with the rest.
                    outputColor = vec4(uHdrScene != 0 ? srgbToLinear(color) : color, 1.0);
                }
                """;
            var compatibilityVertex = modernVertex
                .Replace("in vec2", "attribute vec2", StringComparison.Ordinal)
                .Replace("out vec2", "varying vec2", StringComparison.Ordinal);
            var compatibilityFragment = modernFragmentBody
                .Replace("in vec2", "varying vec2", StringComparison.Ordinal)
                .Replace("texture(", "texture2D(", StringComparison.Ordinal)
                .Replace("out vec4 outputColor;\n", string.Empty, StringComparison.Ordinal)
                .Replace("outputColor", "gl_FragColor", StringComparison.Ordinal);
            var shaderSources = new List<(string Name, string VertexShader, string FragmentShader)>();
            if (profileType == GlProfileType.OpenGLES)
            {
                shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + modernVertex, "#version 300 es\nprecision mediump float;\n" + modernFragmentBody));
                shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + compatibilityVertex, "#version 100\nprecision mediump float;\n" + compatibilityFragment));
                return shaderSources;
            }

            shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + modernVertex, "#version 300 es\nprecision mediump float;\n" + modernFragmentBody));
            shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + compatibilityVertex, "#version 100\nprecision mediump float;\n" + compatibilityFragment));
            shaderSources.Add(("GLSL 1.50", "#version 150\n" + modernVertex, "#version 150\n" + modernFragmentBody));
            shaderSources.Add(("GLSL 1.20", "#version 120\n" + compatibilityVertex, "#version 120\n" + compatibilityFragment));
            return shaderSources;
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetPostShaderSources(GlProfileType profileType)
        {
            var modernVertex = """
                in vec2 aPosition;
                out vec2 vUv;
                void main()
                {
                    vUv = aPosition * 0.5 + 0.5;
                    gl_Position = vec4(aPosition, 0.0, 1.0);
                }
                """;
            var modernFragmentBody = """
                uniform sampler2D uSceneTexture;
                uniform sampler2D uBloomTexture;
                uniform sampler2D uSsaoTexture;
                uniform vec2 uTexelSize;
                uniform int uFxaaEnabled;
                uniform float uBloomStrength;
                uniform float uSsaoStrength;
                uniform float uSsaoDebug;
                uniform float uExposure;
                uniform int uTonemapMode;
                uniform float uTonemapMix;
                uniform int uLinearInput;
                uniform int uLinearOutput;
                uniform sampler2D uExposureTexture;
                uniform int uAutoExposure;
                in vec2 vUv;
                out vec4 outputColor;
                float luma(vec3 color)
                {
                    return dot(color, vec3(0.299, 0.587, 0.114));
                }
                vec3 srgbEncode(vec3 color)
                {
                    // srgbF.glsl linear_to_srgb: exact sRGB transfer with the linear toe, not the
                    // pow(1/2.2) approximation. LDR keeps the legacy approximation in the world shader.
                    color = clamp(color, vec3(0.0), vec3(1.0));
                    vec3 highRange = 1.055 * pow(color, vec3(0.41666)) - 0.055;
                    return mix(color * 12.92, highRange, step(vec3(0.0031308), color));
                }
                // ACES filmic approximation (toneMapACES_Hill, tonemapUtilF.glsl).
                const mat3 acesInputMat = mat3(
                    0.59719, 0.07600, 0.02840,
                    0.35458, 0.90834, 0.13383,
                    0.04823, 0.01566, 0.83777);
                const mat3 acesOutputMat = mat3(
                    1.60475, -0.10208, -0.00327,
                    -0.53108, 1.10813, -0.07276,
                    -0.07367, -0.00605, 1.07602);
                vec3 rrtAndOdtFit(vec3 color)
                {
                    vec3 a = color * (color + 0.0245786) - 0.000090537;
                    vec3 b = color * (0.983729 * color + 0.4329510) + 0.238081;
                    return a / b;
                }
                vec3 toneMapAcesHill(vec3 color)
                {
                    color = acesInputMat * color;
                    color = rrtAndOdtFit(color);
                    color = acesOutputMat * color;
                    return clamp(color, 0.0, 1.0);
                }
                // Khronos PBR Neutral tonemapping (tonemapUtilF.glsl).
                vec3 toneMapNeutral(vec3 color)
                {
                    const float startCompression = 0.8 - 0.04;
                    const float desaturation = 0.15;
                    float x = min(color.r, min(color.g, color.b));
                    float offset = x < 0.08 ? x - 6.25 * x * x : 0.04;
                    color -= offset;
                    float peak = max(color.r, max(color.g, color.b));
                    if (peak < startCompression)
                    {
                        return color;
                    }

                    const float d = 1.0 - startCompression;
                    float newPeak = 1.0 - d * d / (peak + d - startCompression);
                    color *= newPeak / peak;
                    float g = 1.0 - 1.0 / (desaturation * (peak - newPeak) + 1.0);
                    return mix(color, newPeak * vec3(1.0), g);
                }
                void main()
                {
                    // The ambient-occlusion factor is low frequency, so it is applied after FXAA and
                    // only to the scene colour; bloom stays un-occluded as an additive light term.
                    float ao = mix(1.0, texture(uSsaoTexture, vUv).r, uSsaoStrength);
                    if (uSsaoDebug > 0.5)
                    {
                        // Diagnostics: the raw occlusion factor (white = unoccluded).
                        outputColor = vec4(vec3(texture(uSsaoTexture, vUv).r), 1.0);
                        return;
                    }
                    vec3 bloom = texture(uBloomTexture, vUv).rgb * uBloomStrength;
                    vec3 rgbM = texture(uSceneTexture, vUv).rgb;
                    vec3 rgbNW = texture(uSceneTexture, vUv + vec2(-1.0, -1.0) * uTexelSize).rgb;
                    vec3 rgbNE = texture(uSceneTexture, vUv + vec2(1.0, -1.0) * uTexelSize).rgb;
                    vec3 rgbSW = texture(uSceneTexture, vUv + vec2(-1.0, 1.0) * uTexelSize).rgb;
                    vec3 rgbSE = texture(uSceneTexture, vUv + vec2(1.0, 1.0) * uTexelSize).rgb;
                    float lumaM = luma(rgbM);
                    float lumaNW = luma(rgbNW);
                    float lumaNE = luma(rgbNE);
                    float lumaSW = luma(rgbSW);
                    float lumaSE = luma(rgbSE);
                    float lumaMin = min(lumaM, min(min(lumaNW, lumaNE), min(lumaSW, lumaSE)));
                    float lumaMax = max(lumaM, max(max(lumaNW, lumaNE), max(lumaSW, lumaSE)));
                    float lumaRange = lumaMax - lumaMin;
                    vec3 finalColor;
                    if (uFxaaEnabled == 0)
                    {
                        // SMAA runs as separate passes after this one (official RenderFSAAType 2);
                        // with AA off the scene is sampled verbatim.
                        finalColor = rgbM;
                    }
                    else if (lumaRange < max(0.0312, lumaMax * 0.125))
                    {
                        finalColor = rgbM * ao + bloom;
                    }
                    else
                    {
                        vec2 direction;
                        direction.x = -((lumaNW + lumaNE) - (lumaSW + lumaSE));
                        direction.y = (lumaNW + lumaSW) - (lumaNE + lumaSE);
                        float directionReduce = max((lumaNW + lumaNE + lumaSW + lumaSE) * 0.25 * 0.25, 0.0078125);
                        float inverseDirection = 1.0 / (min(abs(direction.x), abs(direction.y)) + directionReduce);
                        direction = min(vec2(8.0), max(vec2(-8.0), direction * inverseDirection)) * uTexelSize;
                        vec3 rgbA = 0.5 * (
                            texture(uSceneTexture, vUv + direction * (1.0 / 3.0 - 0.5)).rgb
                            + texture(uSceneTexture, vUv + direction * (2.0 / 3.0 - 0.5)).rgb);
                        vec3 rgbB = rgbA * 0.5 + 0.25 * (
                            texture(uSceneTexture, vUv - direction * 0.5).rgb
                            + texture(uSceneTexture, vUv + direction * 0.5).rgb);
                        float lumaB = luma(rgbB);
                        finalColor = ((lumaB < lumaMin || lumaB > lumaMax) ? rgbA : rgbB) * ao + bloom;
                    }
                    if (uLinearInput > 0)
                    {
                        // HDR scene target: exposure, optionally ACES Hill / Khronos Neutral mixed
                        // with the exposed linear input (tonemap_mix, default 0.7), then sRGB encode.
                        // The 1x1 eye-adaptation map scales RenderExposure (tonemapUtilF.glsl).
                        float autoExposure = uAutoExposure != 0
                            ? texture(uExposureTexture, vec2(0.5, 0.5)).r
                            : 1.0;
                        finalColor *= uExposure * autoExposure;
                        if (uTonemapMode > 0)
                        {
                            vec3 mapped = uTonemapMode == 1 ? toneMapAcesHill(finalColor) : toneMapNeutral(finalColor);
                            finalColor = mix(finalColor, mapped, uTonemapMix);
                        }

                        // With CAS enabled the official tonemap pass writes linear colour and the CAS
                        // pass applies linear_to_srgb itself (pipeline.cpp applyCAS/tonemap).
                        finalColor = uLinearOutput != 0
                            ? clamp(finalColor, 0.0, 1.0)
                            : srgbEncode(clamp(finalColor, 0.0, 1.0));
                    }

                    outputColor = vec4(finalColor, 1.0);
                }
                """;
            var compatibilityVertex = modernVertex
                .Replace("in vec2", "attribute vec2", StringComparison.Ordinal)
                .Replace("out vec2", "varying vec2", StringComparison.Ordinal);
            var compatibilityFragment = modernFragmentBody
                .Replace("in vec2", "varying vec2", StringComparison.Ordinal)
                .Replace("out vec4 outputColor;\n", string.Empty, StringComparison.Ordinal)
                .Replace("texture(", "texture2D(", StringComparison.Ordinal)
                .Replace("outputColor", "gl_FragColor", StringComparison.Ordinal);
            var shaderSources = new List<(string Name, string VertexShader, string FragmentShader)>();
            if (profileType == GlProfileType.OpenGLES)
            {
                shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + modernVertex, "#version 300 es\nprecision mediump float;\n" + modernFragmentBody));
                shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + compatibilityVertex, "#version 100\nprecision mediump float;\n" + compatibilityFragment));
                return shaderSources;
            }

            shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + modernVertex, "#version 300 es\nprecision mediump float;\n" + modernFragmentBody));
            shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + compatibilityVertex, "#version 100\nprecision mediump float;\n" + compatibilityFragment));
            shaderSources.Add(("GLSL 1.50", "#version 150\n" + modernVertex, "#version 150\n" + modernFragmentBody));
            shaderSources.Add(("GLSL 1.20", "#version 120\n" + compatibilityVertex, "#version 120\n" + compatibilityFragment));
            return shaderSources;
        }

        /// <summary>
        /// Screen-space ambient occlusion for the forward scene. Ports the official
        /// <c>aoUtil.glsl</c> <c>calcAmbientOcclusion</c> / <c>sunLightSSAOF.glsl</c> 8-sample kernel to our
        /// depth texture; view-space normals are reconstructed from the depth neighbours because the
        /// forward path has no normal buffer. The result is a scalar AO factor in R8.
        /// </summary>
        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetSsaoShaderSources(GlProfileType profileType)
        {
            var modernVertex = """
                in vec2 aPosition;
                out vec2 vUv;
                void main()
                {
                    vUv = aPosition * 0.5 + 0.5;
                    gl_Position = vec4(aPosition, 0.0, 1.0);
                }
                """;
            var modernFragmentBody = """
                uniform sampler2D uDepthTexture;
                uniform mat4 uInverseProjection;
                uniform vec2 uScreenSize;
                uniform float uSsaoRadius;
                uniform float uSsaoMaxRadius;
                uniform float uSsaoFactor;
                uniform float uSsaoFactorInv;
                in vec2 vUv;
                out vec4 outputColor;
                vec4 getPositionAo(vec2 uv)
                {
                    float depth = texture(uDepthTexture, uv).r;
                    vec4 ndc = vec4(uv * 2.0 - 1.0, depth * 2.0 - 1.0, 1.0);
                    vec4 pos = uInverseProjection * ndc;
                    pos /= pos.w;
                    pos.w = 1.0;
                    return pos;
                }
                vec2 getKern(int i)
                {
                    // aoUtil.glsl:60-74: exponentially distant occluder samples spread around the origin.
                    // Returned from an if-chain because GLSL ES 1.00 forbids dynamic local-array indexing.
                    if (i == 0) return vec2(-1.0, 0.0) * 0.125 * 0.125 / uScreenSize;
                    if (i == 1) return vec2(1.0, 0.0) * 0.250 * 0.250 / uScreenSize;
                    if (i == 2) return vec2(0.0, 1.0) * 0.375 * 0.375 / uScreenSize;
                    if (i == 3) return vec2(0.0, -1.0) * 0.500 * 0.500 / uScreenSize;
                    if (i == 4) return vec2(0.7071, 0.7071) * 0.625 * 0.625 / uScreenSize;
                    if (i == 5) return vec2(-0.7071, -0.7071) * 0.750 * 0.750 / uScreenSize;
                    if (i == 6) return vec2(-0.7071, 0.7071) * 0.875 * 0.875 / uScreenSize;
                    return vec2(0.7071, -0.7071) * 1.000 * 1.000 / uScreenSize;
                }
                float hash21(vec2 value)
                {
                    value = fract(value * vec2(123.34, 456.21));
                    value += dot(value, value + 45.32);
                    return fract(value.x * value.y);
                }
                void main()
                {
                    float depth = texture(uDepthTexture, vUv).r;
                    // The sky/far plane carries no occluding geometry.
                    if (depth >= 0.9999)
                    {
                        outputColor = vec4(1.0);
                        return;
                    }

                    vec4 position = getPositionAo(vUv);
                    // Reconstruct a view-space normal from the depth neighbours, choosing the closer
                    // sample on each axis so silhouette pixels fall back to a one-sided difference.
                    vec2 texel = 1.0 / uScreenSize;
                    vec4 left = getPositionAo(vUv - vec2(texel.x, 0.0));
                    vec4 right = getPositionAo(vUv + vec2(texel.x, 0.0));
                    vec4 down = getPositionAo(vUv - vec2(0.0, texel.y));
                    vec4 up = getPositionAo(vUv + vec2(0.0, texel.y));
                    vec3 dx = abs(left.z - position.z) < abs(right.z - position.z)
                        ? position.xyz - left.xyz
                        : right.xyz - position.xyz;
                    vec3 dy = abs(down.z - position.z) < abs(up.z - position.z)
                        ? position.xyz - down.xyz
                        : up.xyz - position.xyz;
                    vec3 norm = cross(dx, dy);
                    norm = dot(norm, norm) > 1e-10 ? normalize(norm) : vec3(0.0, 0.0, 1.0);

                    // aoUtil.glsl:81-116. The noise texture becomes a per-pixel hash rotation.
                    vec2 noise = normalize(vec2(hash21(vUv * 917.0), hash21(vUv * 533.0 + 17.0)) * 2.0 - 1.0 + vec2(0.001));
                    vec3 posWorld = position.xyz;
                    float angleHidden = 0.0;
                    float points = 0.0;
                    float scale = min(uSsaoRadius / max(-posWorld.z, 0.001), uSsaoMaxRadius);
                    for (int i = 0; i < 8; i++)
                    {
                        vec2 samppos = vUv + scale * reflect(getKern(i), noise);
                        vec3 sampposWorld = getPositionAo(samppos).xyz;
                        vec3 diff = posWorld - sampposWorld;
                        float dist2 = dot(diff, diff);
                        float funky = dot(sampposWorld - 0.05 * norm - posWorld, norm) > 0.0 ? 1.0 : 0.0;
                        angleHidden += funky * min(1.0 / max(dist2, 1e-6), uSsaoFactorInv);
                        // Samples significantly closer to the camera are "no data", not occlusion.
                        points += diff.z > -1.0 ? 1.0 : 0.0;
                    }

                    float ao = 1.0;
                    if (points > 0.0)
                    {
                        angleHidden = min(uSsaoFactor * angleHidden / points, 1.0);
                        ao = max(1.0 - angleHidden, 0.0);
                    }

                    outputColor = vec4(vec3(ao), 1.0);
                }
                """;
            var compatibilityVertex = modernVertex
                .Replace("in vec2", "attribute vec2", StringComparison.Ordinal)
                .Replace("out vec2", "varying vec2", StringComparison.Ordinal);
            var compatibilityFragment = modernFragmentBody
                .Replace("in vec2", "varying vec2", StringComparison.Ordinal)
                .Replace("out vec4 outputColor;\n", string.Empty, StringComparison.Ordinal)
                .Replace("texture(", "texture2D(", StringComparison.Ordinal)
                .Replace("outputColor", "gl_FragColor", StringComparison.Ordinal);
            return BuildPostShaderVariants(profileType, modernVertex, modernFragmentBody, compatibilityVertex, compatibilityFragment);
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetBloomShaderSources(GlProfileType profileType)
        {
            var modernVertex = """
                in vec2 aPosition;
                out vec2 vUv;
                void main()
                {
                    vUv = aPosition * 0.5 + 0.5;
                    gl_Position = vec4(aPosition, 0.0, 1.0);
                }
                """;
            var modernFragmentBody = """
                uniform sampler2D uSceneTexture;
                uniform float uThreshold;
                uniform float uKnee;
                in vec2 vUv;
                out vec4 outputColor;
                void main()
                {
                    vec3 color = texture(uSceneTexture, vUv).rgb;
                    float brightness = max(max(color.r, color.g), color.b);
                    float soft = clamp(brightness - uThreshold + uKnee, 0.0, 2.0 * uKnee);
                    soft = soft * soft / (4.0 * uKnee + 0.0001);
                    float contribution = max(soft, brightness - uThreshold) / max(brightness, 0.0001);
                    outputColor = vec4(color * contribution, 1.0);
                }
                """;
            var compatibilityVertex = modernVertex
                .Replace("in vec2", "attribute vec2", StringComparison.Ordinal)
                .Replace("out vec2", "varying vec2", StringComparison.Ordinal);
            var compatibilityFragment = modernFragmentBody
                .Replace("in vec2", "varying vec2", StringComparison.Ordinal)
                .Replace("out vec4 outputColor;\n", string.Empty, StringComparison.Ordinal)
                .Replace("texture(", "texture2D(", StringComparison.Ordinal)
                .Replace("outputColor", "gl_FragColor", StringComparison.Ordinal);
            return BuildPostShaderVariants(profileType, modernVertex, modernFragmentBody, compatibilityVertex, compatibilityFragment);
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetBlurShaderSources(GlProfileType profileType)
        {
            var modernVertex = """
                in vec2 aPosition;
                out vec2 vUv;
                void main()
                {
                    vUv = aPosition * 0.5 + 0.5;
                    gl_Position = vec4(aPosition, 0.0, 1.0);
                }
                """;
            var modernFragmentBody = """
                uniform sampler2D uSourceTexture;
                uniform vec2 uTexelSize;
                uniform vec2 uDirection;
                in vec2 vUv;
                out vec4 outputColor;
                void main()
                {
                    vec2 offset = uDirection * uTexelSize;
                    vec3 color = texture(uSourceTexture, vUv).rgb * 0.227027;
                    color += texture(uSourceTexture, vUv + offset * 1.384615).rgb * 0.316216;
                    color += texture(uSourceTexture, vUv - offset * 1.384615).rgb * 0.316216;
                    color += texture(uSourceTexture, vUv + offset * 3.230769).rgb * 0.070270;
                    color += texture(uSourceTexture, vUv - offset * 3.230769).rgb * 0.070270;
                    outputColor = vec4(color, 1.0);
                }
                """;
            var compatibilityVertex = modernVertex
                .Replace("in vec2", "attribute vec2", StringComparison.Ordinal)
                .Replace("out vec2", "varying vec2", StringComparison.Ordinal);
            var compatibilityFragment = modernFragmentBody
                .Replace("in vec2", "varying vec2", StringComparison.Ordinal)
                .Replace("out vec4 outputColor;\n", string.Empty, StringComparison.Ordinal)
                .Replace("texture(", "texture2D(", StringComparison.Ordinal)
                .Replace("outputColor", "gl_FragColor", StringComparison.Ordinal);
            return BuildPostShaderVariants(profileType, modernVertex, modernFragmentBody, compatibilityVertex, compatibilityFragment);
        }

        private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> BuildPostShaderVariants(
            GlProfileType profileType,
            string modernVertex,
            string modernFragmentBody,
            string compatibilityVertex,
            string compatibilityFragment)
        {
            var shaderSources = new List<(string Name, string VertexShader, string FragmentShader)>
            {
                ("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + modernVertex, "#version 300 es\nprecision mediump float;\n" + modernFragmentBody),
                ("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + compatibilityVertex, "#version 100\nprecision mediump float;\n" + compatibilityFragment),
            };
            if (profileType != GlProfileType.OpenGLES)
            {
                shaderSources.Add(("GLSL 1.50", "#version 150\n" + modernVertex, "#version 150\n" + modernFragmentBody));
                shaderSources.Add(("GLSL 1.20", "#version 120\n" + compatibilityVertex, "#version 120\n" + compatibilityFragment));
            }

            return shaderSources;
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetShadowShaderSources(GlProfileType profileType)
        {
            var modernVertex = """
                in vec3 aPosition;
                in vec2 aTextureCoordinate;
                in vec2 aTextureCoordinate1;
                in vec2 aTextureCoordinate2;
                in vec2 aTextureCoordinate3;
                in vec4 aColor;
                in vec4 aSkinWeight;
                uniform mat4 uViewProjection;
                uniform mat4 uModel;
                SKINNING
                uniform int uTextureCoordinateSet;
                out vec2 vUv;
                out float vAlpha;
                void main()
                {
                    gl_Position = uViewProjection * uModel * vec4(skinPosition(aPosition, vec3(0.0, 1.0, 0.0)), 1.0);
                    vUv = uTextureCoordinateSet == 1 ? aTextureCoordinate1
                        : uTextureCoordinateSet == 2 ? aTextureCoordinate2
                        : uTextureCoordinateSet == 3 ? aTextureCoordinate3 : aTextureCoordinate;
                    vAlpha = aColor.a;
                }
                """;
            var modernFragment = """
                uniform sampler2D uBaseTexture;
                uniform vec4 uTextureTransform;
                uniform float uTextureRotation;
                uniform vec4 uTextureFlags;
                uniform float uAlphaCutoff;
                uniform float uMaterialAlpha;
                in vec2 vUv;
                in float vAlpha;
                void main()
                {
                    if (uAlphaCutoff >= 0.0)
                    {
                        vec2 coordinates = uTextureFlags.w > 0.5 ? vec2(vUv.x, 1.0 - vUv.y) : vUv;
                        vec2 sourceUv = uTextureFlags.z > 0.5 ? coordinates : coordinates * uTextureTransform.xy;
                        float rotation = uTextureFlags.z > 0.5 ? uTextureRotation : -uTextureRotation;
                        float sine = sin(rotation);
                        float cosine = cos(rotation);
                        vec2 uv = vec2(sourceUv.x * cosine - sourceUv.y * sine, sourceUv.x * sine + sourceUv.y * cosine);
                        uv = (uTextureFlags.z > 0.5 ? uv * uTextureTransform.xy : uv) + uTextureTransform.zw;
                        if (uTextureFlags.y > 0.5)
                        {
                            uv.y = 1.0 - uv.y;
                        }
                        float alpha = uTextureFlags.x > 0.5 ? texture(uBaseTexture, uv).a : 1.0;
                        if (alpha * uMaterialAlpha * vAlpha < uAlphaCutoff)
                        {
                            discard;
                        }
                    }
                }
                """;
            modernVertex = modernVertex.Replace("SKINNING", SkinningShaderSource, StringComparison.Ordinal);
            var compatibilityVertex = modernVertex
                .Replace("in ", "attribute ", StringComparison.Ordinal)
                .Replace("out ", "varying ", StringComparison.Ordinal)
                .Replace("texture(", "texture2D(", StringComparison.Ordinal);
            var compatibilityFragment = modernFragment.Replace("in ", "varying ", StringComparison.Ordinal).Replace("texture(", "texture2D(", StringComparison.Ordinal);
            var shaderSources = new List<(string Name, string VertexShader, string FragmentShader)>();
            if (profileType == GlProfileType.OpenGLES)
            {
                shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + modernVertex, "#version 300 es\nprecision mediump float;\n" + modernFragment));
                shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + compatibilityVertex, "#version 100\nprecision mediump float;\n" + compatibilityFragment));
                return shaderSources;
            }

            shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + modernVertex, "#version 300 es\nprecision mediump float;\n" + modernFragment));
            shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + compatibilityVertex, "#version 100\nprecision mediump float;\n" + compatibilityFragment));
            shaderSources.Add(("GLSL 1.50", "#version 150\n" + modernVertex, "#version 150\n" + modernFragment));
            shaderSources.Add(("GLSL 1.20", "#version 120\n" + compatibilityVertex, "#version 120\n" + compatibilityFragment));
            return shaderSources;
        }

        /// <summary>
        /// Position-only program for the occlusion-query proxy boxes. Colour writes are disabled and the
        /// fragment output is a constant, so the query only measures depth-test coverage.
        /// </summary>
        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetOcclusionShaderSources(GlProfileType profileType)
        {
            const string ModernVertex = """
                in vec3 aPosition;
                uniform mat4 uViewProjection;
                uniform mat4 uModel;
                void main()
                {
                    gl_Position = uViewProjection * uModel * vec4(aPosition, 1.0);
                }
                """;
            const string ModernFragment = """
                out vec4 outputColor;
                void main()
                {
                    outputColor = vec4(0.0);
                }
                """;
            const string CompatibilityVertex = """
                attribute vec3 aPosition;
                uniform mat4 uViewProjection;
                uniform mat4 uModel;
                void main()
                {
                    gl_Position = uViewProjection * uModel * vec4(aPosition, 1.0);
                }
                """;
            const string CompatibilityFragment = """
                void main()
                {
                    gl_FragColor = vec4(0.0);
                }
                """;
            var shaderSources = new List<(string Name, string VertexShader, string FragmentShader)>();
            if (profileType == GlProfileType.OpenGLES)
            {
                shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision mediump float;\n" + ModernFragment));
                shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment));
                return shaderSources;
            }

            shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision mediump float;\n" + ModernFragment));
            shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment));
            shaderSources.Add(("GLSL 1.50", "#version 150\n" + ModernVertex, "#version 150\n" + ModernFragment));
            shaderSources.Add(("GLSL 1.20", "#version 120\n" + CompatibilityVertex, "#version 120\n" + CompatibilityFragment));
            return shaderSources;
        }

        private void CreateSkyResources(OpenGlApi api, GlProfileType profileType)
        {
            var shaderErrors = new List<string>();
            foreach (var shaderSources in GetSkyShaderSources(profileType))
            {
                try
                {
                    _skyProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_skyProgram == 0)
            {
                Trace.TraceWarning($"Sky shader unavailable; using a solid background. {string.Join(" | ", shaderErrors)}");
                return;
            }

            _skyHorizonColorLocation = api.GetUniformLocation(_skyProgram, "uHorizonColor");
            _skyHdrSceneLocation = api.GetUniformLocation(_skyProgram, "uHdrScene");
            _skySunHorizonColorLocation = api.GetUniformLocation(_skyProgram, "uSunHorizonColor");
            _skyZenithColorLocation = api.GetUniformLocation(_skyProgram, "uZenithColor");
            _skyAtmosphereHorizonColorLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereHorizonColor");
            _skyAtmosphereSunHorizonColorLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereSunHorizonColor");
            _skyAtmosphereZenithColorLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereZenithColor");
            _skyAtmosphereGradientLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereGradient");
            _skyAtmosphereBlueDensityLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereBlueDensity");
            _skyAtmosphereBlueHorizonLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereBlueHorizon");
            _skyAtmosphereHazeDensityLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereHazeDensity");
            _skyAtmosphereHazeHorizonLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereHazeHorizon");
            _skyAtmosphereDensityMultiplierLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereDensityMultiplier");
            _skyAtmosphereMaxYLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereMaxY");
            _skyAtmosphereGlowLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereGlow");
            _skyAtmosphereAmbientLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereAmbient");
            _skyAtmosphereSunlightLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereSunlight");
            _skyAtmosphereSunGlowFactorLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereSunGlowFactor");
            _skyAtmosphereCloudShadowLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereCloudShadow");
            _skyAtmosphereExposureLocation = api.GetUniformLocation(_skyProgram, "uAtmosphereExposure");
            _skySunDirectionLocation = api.GetUniformLocation(_skyProgram, "uSunDirection");
            _skySunDiscRadiusLocation = api.GetUniformLocation(_skyProgram, "uSunDiscRadius");
            _skyMoonDiscRadiusLocation = api.GetUniformLocation(_skyProgram, "uMoonDiscRadius");
            _skySunColorLocation = api.GetUniformLocation(_skyProgram, "uSunColor");
            _skyMoonDirectionLocation = api.GetUniformLocation(_skyProgram, "uMoonDirection");
            _skyMoonColorLocation = api.GetUniformLocation(_skyProgram, "uMoonColor");
            _skyBrightnessLocation = api.GetUniformLocation(_skyProgram, "uSkyBrightness");
            _skyStarBrightnessLocation = api.GetUniformLocation(_skyProgram, "uStarBrightness");
            _skyCloudTextureLocation = api.GetUniformLocation(_skyProgram, "uCloudTexture");
            _skyCloudTexturedLocation = api.GetUniformLocation(_skyProgram, "uCloudTextured");
            _skyCloudColorLocation = api.GetUniformLocation(_skyProgram, "uCloudColor");
            _skyCloudScaleLocation = api.GetUniformLocation(_skyProgram, "uCloudScale");
            _skyCloudPosDensity1Location = api.GetUniformLocation(_skyProgram, "uCloudPosDensity1");
            _skyCloudPosDensity2Location = api.GetUniformLocation(_skyProgram, "uCloudPosDensity2");
            _skyCloudScrollRateLocation = api.GetUniformLocation(_skyProgram, "uCloudScrollRate");
            _skyCloudVarianceLocation = api.GetUniformLocation(_skyProgram, "uCloudVariance");
            _skyCloudShadowLocation = api.GetUniformLocation(_skyProgram, "uCloudShadow");
            _skyCloudModelLocation = api.GetUniformLocation(_skyProgram, "uCloudModel");
            _skyMoonTextureLocation = api.GetUniformLocation(_skyProgram, "uMoonTexture");
            _skyMoonTexturedLocation = api.GetUniformLocation(_skyProgram, "uMoonTextured");
            _skySunTextureLocation = api.GetUniformLocation(_skyProgram, "uSunTexture");
            _skySunTexturedLocation = api.GetUniformLocation(_skyProgram, "uSunTextured");
            _skyRainbowTextureLocation = api.GetUniformLocation(_skyProgram, "uRainbowTexture");
            _skyRainbowTexturedLocation = api.GetUniformLocation(_skyProgram, "uRainbowTextured");
            _skyHaloTextureLocation = api.GetUniformLocation(_skyProgram, "uHaloTexture");
            _skyHaloTexturedLocation = api.GetUniformLocation(_skyProgram, "uHaloTextured");
            _skyMoistureLevelLocation = api.GetUniformLocation(_skyProgram, "uMoistureLevel");
            _skyIceLevelLocation = api.GetUniformLocation(_skyProgram, "uIceLevel");
            _skyDropletRadiusLocation = api.GetUniformLocation(_skyProgram, "uDropletRadius");
            _skyTimeLocation = api.GetUniformLocation(_skyProgram, "uTime");
            _skyRightLocation = api.GetUniformLocation(_skyProgram, "uSkyRight");
            _skyUpLocation = api.GetUniformLocation(_skyProgram, "uSkyUp");
            _skyForwardLocation = api.GetUniformLocation(_skyProgram, "uSkyForward");
            _skyTanHalfFovLocation = api.GetUniformLocation(_skyProgram, "uSkyTanHalfFov");
            _skyAspectLocation = api.GetUniformLocation(_skyProgram, "uSkyAspect");
            float[] vertices = [-1, -1, 3, -1, -1, 3];
            api.GenVertexArrays(1, out _skyVertexArray);
            api.BindVertexArray(_skyVertexArray);
            api.GenBuffers(1, out _skyVertexBuffer);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _skyVertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, vertices);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 2, OpenGlApi.Float, false, 2 * sizeof(float), IntPtr.Zero);
        }

        private void CreatePostResources(OpenGlApi api, GlProfileType profileType)
        {
            if (api.SupportsProbeCapture == false)
            {
                return;
            }

            var shaderErrors = new List<string>();
            foreach (var shaderSources in GetPostShaderSources(profileType))
            {
                try
                {
                    _postProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_postProgram == 0)
            {
                Trace.TraceWarning($"Post-process shader unavailable; rendering without anti-aliasing. {string.Join(" | ", shaderErrors)}");
                return;
            }

            _postSceneTextureLocation = api.GetUniformLocation(_postProgram, "uSceneTexture");
            _postTexelSizeLocation = api.GetUniformLocation(_postProgram, "uTexelSize");
            _postFxaaEnabledLocation = api.GetUniformLocation(_postProgram, "uFxaaEnabled");
            _postBloomTextureLocation = api.GetUniformLocation(_postProgram, "uBloomTexture");
            _postBloomStrengthLocation = api.GetUniformLocation(_postProgram, "uBloomStrength");
            _postSsaoTextureLocation = api.GetUniformLocation(_postProgram, "uSsaoTexture");
            _postSsaoStrengthLocation = api.GetUniformLocation(_postProgram, "uSsaoStrength");
            _postSsaoDebugLocation = api.GetUniformLocation(_postProgram, "uSsaoDebug");
            _postExposureLocation = api.GetUniformLocation(_postProgram, "uExposure");
            _postExposureTextureLocation = api.GetUniformLocation(_postProgram, "uExposureTexture");
            _postAutoExposureLocation = api.GetUniformLocation(_postProgram, "uAutoExposure");
            _postTonemapModeLocation = api.GetUniformLocation(_postProgram, "uTonemapMode");
            _postTonemapMixLocation = api.GetUniformLocation(_postProgram, "uTonemapMix");
            _postLinearInputLocation = api.GetUniformLocation(_postProgram, "uLinearInput");
            _postLinearOutputLocation = api.GetUniformLocation(_postProgram, "uLinearOutput");

            foreach (var shaderSources in GetSsaoShaderSources(profileType))
            {
                try
                {
                    _ssaoProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_ssaoProgram == 0)
            {
                Trace.TraceWarning($"Ambient-occlusion shader unavailable; rendering without SSAO. {string.Join(" | ", shaderErrors)}");
            }
            else
            {
                _ssaoDepthTextureLocation = api.GetUniformLocation(_ssaoProgram, "uDepthTexture");
                _ssaoInverseProjectionLocation = api.GetUniformLocation(_ssaoProgram, "uInverseProjection");
                _ssaoScreenSizeLocation = api.GetUniformLocation(_ssaoProgram, "uScreenSize");
                _ssaoRadiusLocation = api.GetUniformLocation(_ssaoProgram, "uSsaoRadius");
                _ssaoMaxRadiusLocation = api.GetUniformLocation(_ssaoProgram, "uSsaoMaxRadius");
                _ssaoFactorLocation = api.GetUniformLocation(_ssaoProgram, "uSsaoFactor");
                _ssaoFactorInvLocation = api.GetUniformLocation(_ssaoProgram, "uSsaoFactorInv");
            }

            foreach (var shaderSources in GetLuminanceShaderSources(profileType))
            {
                try
                {
                    _luminanceProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            foreach (var shaderSources in GetExposureShaderSources(profileType))
            {
                try
                {
                    _exposureProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_luminanceProgram == 0 || _exposureProgram == 0)
            {
                Trace.TraceWarning($"Auto-exposure shaders unavailable; HDR uses fixed exposure. {string.Join(" | ", shaderErrors)}");
                if (_luminanceProgram != 0)
                {
                    api.DeleteProgram(_luminanceProgram);
                    _luminanceProgram = 0;
                }
                if (_exposureProgram != 0)
                {
                    api.DeleteProgram(_exposureProgram);
                    _exposureProgram = 0;
                }
            }
            else
            {
                _luminanceSceneLocation = api.GetUniformLocation(_luminanceProgram, "uSceneTexture");
                _luminanceDepthLocation = api.GetUniformLocation(_luminanceProgram, "uDepthTexture");
                _luminanceScaleLocation = api.GetUniformLocation(_luminanceProgram, "uDiffuseLuminanceScale");
                _exposureLuminanceLocation = api.GetUniformLocation(_exposureProgram, "uLuminanceTexture");
                _exposureHistoryLocation = api.GetUniformLocation(_exposureProgram, "uPreviousExposure");
                _exposureParamsLocation = api.GetUniformLocation(_exposureProgram, "uExposureParams");
                _exposureParams2Location = api.GetUniformLocation(_exposureProgram, "uExposureParams2");
                _exposureDeltaSecondsLocation = api.GetUniformLocation(_exposureProgram, "uDeltaSeconds");
                _exposureUseHistoryLocation = api.GetUniformLocation(_exposureProgram, "uUseHistory");
            }

            foreach (var shaderSources in GetCasShaderSources(profileType))
            {
                try
                {
                    _casProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_casProgram == 0)
            {
                Trace.TraceWarning($"Contrast-adaptive sharpening shader unavailable. {string.Join(" | ", shaderErrors)}");
            }
            else
            {
                _casSceneLocation = api.GetUniformLocation(_casProgram, "uCasTexture");
                _casTexelSizeLocation = api.GetUniformLocation(_casProgram, "uCasTexelSize");
                _casSharpnessLocation = api.GetUniformLocation(_casProgram, "uCasSharpness");
            }

            foreach (var shaderSources in GetBloomShaderSources(profileType))
            {
                try
                {
                    _bloomProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }            foreach (var shaderSources in GetBlurShaderSources(profileType))
            {
                try
                {
                    _blurProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_bloomProgram == 0 || _blurProgram == 0)
            {
                Trace.TraceWarning($"Bloom pass unavailable; rendering without bloom. {string.Join(" | ", shaderErrors)}");
                if (_bloomProgram != 0)
                {
                    api.DeleteProgram(_bloomProgram);
                    _bloomProgram = 0;
                }
                if (_blurProgram != 0)
                {
                    api.DeleteProgram(_blurProgram);
                    _blurProgram = 0;
                }
                return;
            }

            _bloomSceneTextureLocation = api.GetUniformLocation(_bloomProgram, "uSceneTexture");
            _bloomThresholdLocation = api.GetUniformLocation(_bloomProgram, "uThreshold");
            _bloomKneeLocation = api.GetUniformLocation(_bloomProgram, "uKnee");
            _blurSourceTextureLocation = api.GetUniformLocation(_blurProgram, "uSourceTexture");
            _blurTexelSizeLocation = api.GetUniformLocation(_blurProgram, "uTexelSize");
            _blurDirectionLocation = api.GetUniformLocation(_blurProgram, "uDirection");
        }

        private bool EnsureSceneTarget(OpenGlApi api, int width, int height)
        {
            if (_postProgram == 0 || _skyVertexArray == 0 || api.SupportsProbeCapture == false
                || api.GenFramebuffers is null || api.FramebufferTexture2D is null || api.CheckFramebufferStatus is null)
            {
                return false;
            }
            if (_sceneFramebuffer != 0 && _sceneWidth == width && _sceneHeight == height
                && _sceneTargetFormatDirty == false)
            {
                return true;
            }

            DeleteSceneTarget(api);
            _hdrSceneActive = false;
            if (_hdrTonemapRequested == true)
            {
                if (CreateSceneTarget(api, width, height, OpenGlApi.Rgba16F) == true)
                {
                    _hdrSceneActive = true;
                }
                else
                {
                    Trace.TraceWarning("HDR scene target unavailable; falling back to RGBA8.");
                    if (CreateSceneTarget(api, width, height, OpenGlApi.Rgba) == false)
                    {
                        return false;
                    }
                }
            }
            else if (CreateSceneTarget(api, width, height, OpenGlApi.Rgba) == false)
            {
                return false;
            }

            _sceneTargetFormatDirty = false;
            return true;
        }

        private bool CreateSceneTarget(OpenGlApi api, int width, int height, int internalFormat)
        {
            if (api.GenFramebuffers is null || api.FramebufferTexture2D is null || api.CheckFramebufferStatus is null)
            {
                return false;
            }

            api.GenTextures(1, out _sceneColorTexture);
            api.BindTexture(OpenGlApi.Texture2D, _sceneColorTexture);
            // The data pointer is null, but some drivers validate the external format/type pair
            // against the sized internal format anyway; RGBA16F needs HALF_FLOAT, not UNSIGNED_BYTE.
            var colorType = internalFormat == OpenGlApi.Rgba16F ? OpenGlApi.HalfFloat : OpenGlApi.UnsignedByte;
            api.TexImage2D(OpenGlApi.Texture2D, 0, internalFormat, width, height, 0, OpenGlApi.Rgba, colorType, IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.GenTextures(1, out _sceneDepthTexture);
            api.BindTexture(OpenGlApi.Texture2D, _sceneDepthTexture);
            api.TexImage2D(
                OpenGlApi.Texture2D,
                0,
                (int)OpenGlApi.DepthComponent16,
                width,
                height,
                0,
                OpenGlApi.DepthComponent,
                OpenGlApi.UnsignedShort,
                IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);

            api.GenFramebuffers(1, out _sceneFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _sceneFramebuffer);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _sceneColorTexture, 0);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.DepthAttachment, OpenGlApi.Texture2D, _sceneDepthTexture, 0);
            var status = api.CheckFramebufferStatus(OpenGlApi.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            if (status != OpenGlApi.FramebufferComplete)
            {
                var extensions = api.GetExtensions();
                var floatSupport = extensions is null
                    ? "unknown"
                    : extensions.Contains("GL_EXT_color_buffer_half_float", StringComparison.OrdinalIgnoreCase)
                        || extensions.Contains("EXT_color_buffer_half_float", StringComparison.OrdinalIgnoreCase)
                        ? "half-float"
                        : extensions.Contains("GL_EXT_color_buffer_float", StringComparison.OrdinalIgnoreCase)
                            || extensions.Contains("EXT_color_buffer_float", StringComparison.OrdinalIgnoreCase)
                            ? "float"
                            : "none";
                DiagnosticsHub.Record("renderer", "Scene target format unsupported.", new
                {
                    format = $"0x{internalFormat:X}",
                    status = $"0x{status:X}",
                    floatSupport,
                });
                Trace.TraceWarning($"Scene target unavailable (format 0x{internalFormat:x}): framebuffer status 0x{status:x}.");
                DeleteSceneTarget(api);
                return false;
            }

            if (internalFormat == OpenGlApi.Rgba16F)
            {
                DiagnosticsHub.Record("renderer", "HDR scene target active.", new { format = "RGBA16F" });
            }

            _sceneWidth = width;
            _sceneHeight = height;
            return true;
        }

        private void DeleteSceneTarget(OpenGlApi api)
        {
            if (_sceneFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _sceneFramebuffer);
            }
            if (_sceneColorTexture != 0)
            {
                api.DeleteTextures(1, ref _sceneColorTexture);
            }
            if (_sceneDepthTexture != 0)
            {
                api.DeleteTextures(1, ref _sceneDepthTexture);
            }

            _sceneFramebuffer = 0;
            _sceneColorTexture = 0;
            _sceneDepthTexture = 0;
            _sceneWidth = 0;
            _sceneHeight = 0;
        }

        private bool EnsureSsaoTarget(OpenGlApi api, int width, int height)
        {
            if (_ssaoProgram == 0 || _skyVertexArray == 0
                || api.GenFramebuffers is null || api.FramebufferTexture2D is null || api.CheckFramebufferStatus is null)
            {
                return false;
            }
            if (_ssaoFramebuffer != 0 && _ssaoWidth == width && _ssaoHeight == height)
            {
                return true;
            }

            DeleteSsaoTarget(api);
            api.GenTextures(1, out _ssaoTexture);
            api.BindTexture(OpenGlApi.Texture2D, _ssaoTexture);
            api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, width, height, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.GenFramebuffers(1, out _ssaoFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _ssaoFramebuffer);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _ssaoTexture, 0);
            var status = api.CheckFramebufferStatus(OpenGlApi.Framebuffer);

            // A second target for the separable blur pass that smooths the noise-rotated kernel.
            api.GenTextures(1, out _ssaoBlurTexture);
            api.BindTexture(OpenGlApi.Texture2D, _ssaoBlurTexture);
            api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, width, height, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.GenFramebuffers(1, out _ssaoBlurFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _ssaoBlurFramebuffer);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _ssaoBlurTexture, 0);
            var blurStatus = api.CheckFramebufferStatus(OpenGlApi.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            if (status != OpenGlApi.FramebufferComplete || blurStatus != OpenGlApi.FramebufferComplete)
            {
                Trace.TraceWarning($"Ambient-occlusion target unavailable: framebuffer status 0x{status:x}/0x{blurStatus:x}.");
                DeleteSsaoTarget(api);
                return false;
            }

            _ssaoWidth = width;
            _ssaoHeight = height;
            return true;
        }

        private void DeleteSsaoTarget(OpenGlApi api)
        {
            if (_ssaoFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _ssaoFramebuffer);
            }
            if (_ssaoBlurFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _ssaoBlurFramebuffer);
            }
            if (_ssaoTexture != 0)
            {
                api.DeleteTextures(1, ref _ssaoTexture);
            }
            if (_ssaoBlurTexture != 0)
            {
                api.DeleteTextures(1, ref _ssaoBlurTexture);
            }

            _ssaoFramebuffer = 0;
            _ssaoBlurFramebuffer = 0;
            _ssaoTexture = 0;
            _ssaoBlurTexture = 0;
            _ssaoWidth = 0;
            _ssaoHeight = 0;
        }

        private bool EnsureBloomTarget(OpenGlApi api, int width, int height)
        {
            if (_bloomProgram == 0 || _blurProgram == 0 || _skyVertexArray == 0
                || api.GenFramebuffers is null || api.FramebufferTexture2D is null || api.CheckFramebufferStatus is null)
            {
                return false;
            }

            var bloomWidth = Math.Max(1, width / 2);
            var bloomHeight = Math.Max(1, height / 2);
            if (_bloomFramebufferA != 0 && _bloomFramebufferB != 0
                && _bloomWidth == bloomWidth && _bloomHeight == bloomHeight)
            {
                return true;
            }

            DeleteBloomTarget(api);
            api.GenTextures(1, out _bloomTextureA);
            api.BindTexture(OpenGlApi.Texture2D, _bloomTextureA);
            api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, bloomWidth, bloomHeight, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.GenFramebuffers(1, out _bloomFramebufferA);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _bloomFramebufferA);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _bloomTextureA, 0);
            var statusA = api.CheckFramebufferStatus(OpenGlApi.Framebuffer);

            api.GenTextures(1, out _bloomTextureB);
            api.BindTexture(OpenGlApi.Texture2D, _bloomTextureB);
            api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, bloomWidth, bloomHeight, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.GenFramebuffers(1, out _bloomFramebufferB);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _bloomFramebufferB);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _bloomTextureB, 0);
            var statusB = api.CheckFramebufferStatus(OpenGlApi.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            if (statusA != OpenGlApi.FramebufferComplete || statusB != OpenGlApi.FramebufferComplete)
            {
                Trace.TraceWarning($"Bloom target unavailable: framebuffer status 0x{statusA:x}/0x{statusB:x}.");
                DeleteBloomTarget(api);
                return false;
            }

            _bloomWidth = bloomWidth;
            _bloomHeight = bloomHeight;
            return true;
        }

        private void DeleteBloomTarget(OpenGlApi api)
        {
            if (_bloomFramebufferA != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _bloomFramebufferA);
            }
            if (_bloomFramebufferB != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _bloomFramebufferB);
            }
            if (_bloomTextureA != 0)
            {
                api.DeleteTextures(1, ref _bloomTextureA);
            }
            if (_bloomTextureB != 0)
            {
                api.DeleteTextures(1, ref _bloomTextureB);
            }

            _bloomFramebufferA = 0;
            _bloomFramebufferB = 0;
            _bloomTextureA = 0;
            _bloomTextureB = 0;
            _bloomWidth = 0;
            _bloomHeight = 0;
        }

        private void DeletePostResources(OpenGlApi api)
        {
            DeleteSceneTarget(api);
            DeleteBloomTarget(api);
            DeleteSsaoTarget(api);
            DeleteAutoExposureTargets(api);
            DeleteCasTarget(api);
            DeleteSmaaResources(api);
            DeleteDofResources(api);
            if (_casProgram != 0)
            {
                api.DeleteProgram(_casProgram);
                _casProgram = 0;
            }
            if (_postProgram != 0)
            {
                api.DeleteProgram(_postProgram);
                _postProgram = 0;
            }
            if (_ssaoProgram != 0)
            {
                api.DeleteProgram(_ssaoProgram);
                _ssaoProgram = 0;
            }
            if (_luminanceProgram != 0)
            {
                api.DeleteProgram(_luminanceProgram);
                _luminanceProgram = 0;
            }
            if (_exposureProgram != 0)
            {
                api.DeleteProgram(_exposureProgram);
                _exposureProgram = 0;
            }
            if (_bloomProgram != 0)
            {
                api.DeleteProgram(_bloomProgram);
                _bloomProgram = 0;
            }
            if (_blurProgram != 0)
            {
                api.DeleteProgram(_blurProgram);
                _blurProgram = 0;
            }
        }

        private void DrawPostProcess(
            OpenGlApi api,
            int framebuffer,
            int renderWidth,
            int renderHeight,
            int outputWidth,
            int outputHeight)
        {
            var ssao = DrawAmbientOcclusion(api, renderWidth, renderHeight);
            var bloom = QualityLevel > 0 && _bloomEnabled == true && EnsureBloomTarget(api, renderWidth, renderHeight);
            if (bloom == true)
            {
                DrawBloomPasses(api);
            }

            // Eye adaptation runs on the finished HDR scene before the tonemap consumes its 1x1 map.
            var autoExposure = DrawAutoExposure(api);

            // SMAA (official RenderFSAAType 2) is a multi-pass effect that consumes the tone-mapped
            // LDR image, so the post pass writes into an output-sized target. FXAA stays in the
            // single post shader for the default mode; a context that cannot build the SMAA
            // programs/targets keeps FXAA.
            var smaa = _antiAliasingMode == (int)WorldAntiAliasing.Smaa
                && EnsureSmaaResources(api, outputWidth, outputHeight);
            var fxaa = smaa == false && _antiAliasingMode != (int)WorldAntiAliasing.None;

            // Depth of field runs after the tone map/post pass but BEFORE anti-aliasing, matching the
            // official order (renderDoF -> FXAA/SMAA). When DoF is active the post pass writes the LDR
            // image into the DoF input, the combine writes either straight to the window (AA off) or
            // into the DoF result texture, and FXAA/SMAA consumes that result.
            var dof = _depthOfFieldEnabled
                && EnsureDofResources(api, outputWidth, outputHeight);
            var fxaaAfterDof = dof && smaa == false && fxaa && EnsureFxaaProgram(api);
            var aaAfterDof = dof && (smaa || fxaaAfterDof);
            var dofDestination = aaAfterDof ? checked((int)_dofResultFramebuffer) : framebuffer;
            var fxaaInPost = fxaa && dof == false;

            // CAS needs the tone-mapped result before the sRGB encode, so the post pass writes
            // linear colour into its own half-float target and a second pass sharpens and encodes.
            var cas = BeginCas(api, outputWidth, outputHeight);
            var postFramebuffer = dof
                ? (cas ? _casFramebuffer : _dofInputFramebuffer)
                : smaa
                    ? (cas ? _casFramebuffer : _smaaSourceFramebuffer)
                    : (cas ? _casFramebuffer : checked((uint)framebuffer));
            api.BindFramebuffer(OpenGlApi.Framebuffer, postFramebuffer);
            api.Viewport(0, 0, outputWidth, outputHeight);
            api.UseProgram(_postProgram);
            api.BindVertexArray(_skyVertexArray);
            api.Disable(OpenGlApi.DepthTest);
            SetCullFace(api, false);
            api.Disable(OpenGlApi.Blend);
            api.DepthMask(false);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _sceneColorTexture);
            api.Uniform1i(_postSceneTextureLocation, 0);
            api.ActiveTexture(OpenGlApi.Texture0 + 1);
            api.BindTexture(OpenGlApi.Texture2D, bloom == true ? _bloomTextureA : _sceneColorTexture);
            api.Uniform1i(_postBloomTextureLocation, 1);
            api.Uniform1f(_postBloomStrengthLocation, bloom == true ? 0.3f : 0f);
            // The occlusion factor is sampled for every post pixel; when the pass is off, a zero
            // strength makes the shader ignore it while a valid texture stays bound.
            api.ActiveTexture(OpenGlApi.Texture0 + 2);
            api.BindTexture(OpenGlApi.Texture2D, ssao == true ? _ssaoTexture : _sceneColorTexture);
            api.Uniform1i(_postSsaoTextureLocation, 2);
            api.Uniform1f(_postSsaoStrengthLocation, ssao == true ? 0.8f : 0f);
            api.Uniform1f(_postSsaoDebugLocation, _ssaoDebugEnabled == true && ssao == true ? 1f : 0f);
            // HDR tonemap: the scene target holds linear values; exposure and ACES Hill / Neutral
            // run here before the sRGB encode (postDeferredTonemap.glsl + tonemapUtilF.glsl).
            api.Uniform1i(_postLinearInputLocation, _hdrSceneActive == true ? 1 : 0);
            api.Uniform1f(_postExposureLocation, _tonemapExposure);
            // The adapted exposure map is sampled from unit 3; when the pass is off, a valid texture
            // stays bound and the uniform makes the shader ignore it.
            api.ActiveTexture(OpenGlApi.Texture0 + 3);
            api.BindTexture(OpenGlApi.Texture2D, autoExposure == true ? _autoExposureTexture : _sceneColorTexture);
            api.Uniform1i(_postExposureTextureLocation, 3);
            api.Uniform1i(_postAutoExposureLocation, autoExposure == true ? 1 : 0);
            api.Uniform1i(_postTonemapModeLocation, _hdrSceneActive == true ? _tonemapMode : 0);
            api.Uniform1f(_postTonemapMixLocation, _tonemapMix);
            api.Uniform1i(_postLinearOutputLocation, cas ? 1 : 0);
            api.Uniform1i(_postFxaaEnabledLocation, fxaaInPost ? 1 : 0);
            // FXAA samples the scene target, so its texel size follows the render resolution, not the output.
            api.Uniform2f(_postTexelSizeLocation, 1f / Math.Max(1, renderWidth), 1f / Math.Max(1, renderHeight));
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            if (cas)
            {
                // CAS sharpens and encodes sRGB; it writes the image the next stage consumes.
                var casDestination = dof
                    ? checked((int)_dofInputFramebuffer)
                    : smaa
                        ? checked((int)_smaaSourceFramebuffer)
                        : framebuffer;
                DrawCasPass(api, casDestination, outputWidth, outputHeight);
            }
            if (dof)
            {
                DrawDepthOfField(api, dofDestination, outputWidth, outputHeight, renderWidth, renderHeight);
                if (smaa)
                {
                    DrawSmaa(api, _dofResultTexture, framebuffer, outputWidth, outputHeight);
                }
                else if (fxaaAfterDof)
                {
                    DrawFxaa(api, _dofResultTexture, framebuffer, outputWidth, outputHeight);
                }
            }
            else if (smaa)
            {
                DrawSmaa(api, _smaaSourceTexture, framebuffer, outputWidth, outputHeight);
            }
            api.ActiveTexture(OpenGlApi.Texture0);
            api.DepthMask(true);
            api.Enable(OpenGlApi.DepthTest);
            SetCullFace(api, true);
        }

        /// <summary>
        /// Runs the SSAO kernel over the scene depth texture into a half-resolution target. Mirrors the
        /// official deferred pass's parameters (RenderSSAOScale 500, RenderSSAOMaxScale 200,
        /// RenderSSAOFactor 0.3) and is limited to the scene-target tiers (Balanced and above) so Low
        /// skips it.
        /// </summary>
        private bool DrawAmbientOcclusion(OpenGlApi api, int renderWidth, int renderHeight)
        {
            _ssaoActive = false;
            if (_ssaoEnabled == false || _ssaoProgram == 0 || QualityLevel < 1 || _sceneDepthTexture == 0)
            {
                return false;
            }

            var width = Math.Max(1, renderWidth / 2);
            var height = Math.Max(1, renderHeight / 2);
            if (EnsureSsaoTarget(api, width, height) == false)
            {
                return false;
            }

            var stageStart = Stopwatch.GetTimestamp();
            api.BindFramebuffer(OpenGlApi.Framebuffer, _ssaoFramebuffer);
            api.Viewport(0, 0, width, height);
            api.UseProgram(_ssaoProgram);
            api.BindVertexArray(_skyVertexArray);
            api.Disable(OpenGlApi.DepthTest);
            SetCullFace(api, false);
            api.Disable(OpenGlApi.Blend);
            api.DepthMask(false);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _sceneDepthTexture);
            api.Uniform1i(_ssaoDepthTextureLocation, 0);
            // Same projection the scene pass used (CreateViewProjection: the current FOV, near 0.1).
            var aspect = renderWidth / (float)Math.Max(1, renderHeight);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(
                _currentFieldOfView,
                aspect,
                0.1f,
                _lastDrawDistance + 64f);
            Matrix4x4.Invert(projection, out var inverseProjection);
            api.UniformMatrix4fv(_ssaoInverseProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(inverseProjection));
            api.Uniform2f(_ssaoScreenSizeLocation, renderWidth, renderHeight);
            api.Uniform1f(_ssaoRadiusLocation, 500f);
            api.Uniform1f(_ssaoMaxRadiusLocation, 200f);
            api.Uniform1f(_ssaoFactorLocation, 0.3f);
            api.Uniform1f(_ssaoFactorInvLocation, 1f / 0.3f);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            // The official deferred pipeline blurs the AO buffer before lighting. Reuse the bloom
            // blur program for a separable 5-tap pass so the 8-sample kernel's noise rotation does
            // not dither surfaces.
            if (_blurProgram != 0)
            {
                api.UseProgram(_blurProgram);
                api.BindFramebuffer(OpenGlApi.Framebuffer, _ssaoBlurFramebuffer);
                api.ActiveTexture(OpenGlApi.Texture0);
                api.BindTexture(OpenGlApi.Texture2D, _ssaoTexture);
                api.Uniform1i(_blurSourceTextureLocation, 0);
                api.Uniform2f(_blurTexelSizeLocation, 1f / width, 1f / height);
                api.Uniform2f(_blurDirectionLocation, 1f, 0f);
                api.DrawArrays(OpenGlApi.Triangles, 0, 3);

                api.BindFramebuffer(OpenGlApi.Framebuffer, _ssaoFramebuffer);
                api.BindTexture(OpenGlApi.Texture2D, _ssaoBlurTexture);
                api.Uniform2f(_blurDirectionLocation, 0f, 1f);
                api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            }

            _lastSsaoMilliseconds = (float)Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;
            _ssaoActive = true;
            return true;
        }

        /// <summary>
        /// Enables or disables screen-space ambient occlusion for A/B captures. The <c>ssao</c>
        /// diagnostics action sets it; it is enabled by default on the High/Ultra tiers.
        /// </summary>
        public void SetSsaoEnabled(bool enabled)
        {
            EnsureUiThread();
            _ssaoEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics: shows the raw occlusion factor (white = unoccluded) instead of the shaded
        /// scene, so the kernel's contact shading can be inspected directly.
        /// </summary>
        public void SetSsaoDebug(bool enabled)
        {
            EnsureUiThread();
            _ssaoDebugEnabled = enabled;
            RequestNextFrameRendering();
        }

        private void DrawBloomPasses(OpenGlApi api)
        {
            api.Disable(OpenGlApi.DepthTest);
            SetCullFace(api, false);
            api.Disable(OpenGlApi.Blend);
            api.DepthMask(false);
            api.BindVertexArray(_skyVertexArray);

            api.BindFramebuffer(OpenGlApi.Framebuffer, _bloomFramebufferA);
            api.Viewport(0, 0, _bloomWidth, _bloomHeight);
            api.UseProgram(_bloomProgram);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _sceneColorTexture);
            api.Uniform1i(_bloomSceneTextureLocation, 0);
            api.Uniform1f(_bloomThresholdLocation, _hdrSceneActive == true ? 1.0f : 0.9f);
            api.Uniform1f(_bloomKneeLocation, _hdrSceneActive == true ? 0.5f : 0.1f);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);

            api.BindFramebuffer(OpenGlApi.Framebuffer, _bloomFramebufferB);
            api.UseProgram(_blurProgram);
            api.BindTexture(OpenGlApi.Texture2D, _bloomTextureA);
            api.Uniform1i(_blurSourceTextureLocation, 0);
            api.Uniform2f(_blurTexelSizeLocation, 1f / Math.Max(1, _bloomWidth), 1f / Math.Max(1, _bloomHeight));
            api.Uniform2f(_blurDirectionLocation, 1f, 0f);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);

            api.BindFramebuffer(OpenGlApi.Framebuffer, _bloomFramebufferA);
            api.BindTexture(OpenGlApi.Texture2D, _bloomTextureB);
            api.Uniform2f(_blurDirectionLocation, 0f, 1f);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
        }

        public void SetBloomEnabled(bool enabled)
        {
            _bloomEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics material-channel isolation for A/B captures. Each flag disables one texture channel
        /// by binding the flat fallback and clearing the shader's material flag, which shows exactly what
        /// the channel contributes to the shaded result (normal perturbation, specular response,
        /// emissive addition or occlusion darkening). The <c>materialChannels</c> input action sets them.
        /// </summary>
        public void SetMaterialChannelDebug(bool normal, bool specular, bool emissive, bool occlusion)
        {
            _debugDisableNormalMaps = normal;
            _debugDisableSpecularMaps = specular;
            _debugDisableEmissiveMaps = emissive;
            _debugDisableOcclusionMaps = occlusion;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics A/B: forces the environment map count to zero so every env-mapped surface,
        /// including the water reflection when the planar map is off, samples the analytic sky gradient
        /// instead of the reflection-probe cubemaps. The <c>environmentMaps</c> input action sets it.
        /// </summary>
        public void SetEnvironmentMapsEnabled(bool enabled)
        {
            EnsureUiThread();
            _debugDisableEnvironmentMaps = enabled == false;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics A/B: toggles the camera-following default probe's use as the environment and
        /// ambient fallback (it only applies when no region probe cube is bound). The probe keeps
        /// capturing while disabled so re-enabling is immediate. The <c>defaultProbe</c> input action
        /// sets it; <c>frameLoop.defaultProbe</c> reports readiness.
        /// </summary>
        public void SetDefaultProbeEnabled(bool enabled)
        {
            EnsureUiThread();
            if (_defaultProbeEnabled == enabled)
            {
                return;
            }

            _defaultProbeEnabled = enabled;
            DiagnosticsHub.Record("renderer", "Default reflection probe toggled.", new { enabled });
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics: overrides the shadow PCF tap mode (0 = quality tier default, 1 = single tap,
        /// 2 = 5-tap cross, 3 = full 3x3). The world shader uses 9 taps on High/Ultra and 5 on
        /// Balanced/Low; an override enables an A/B of the GPU shadow-sampling cost. Session-only.
        /// </summary>
        public void SetShadowTapCountOverride(int tapCount)
        {
            EnsureUiThread();
            var next = Math.Clamp(tapCount, 0, 3);
            if (_shadowTapCountOverride == next)
            {
                return;
            }

            _shadowTapCountOverride = next;
            var effective = next > 0 ? next : QualityLevel >= 2 ? 3 : 2;
            DiagnosticsHub.Record("renderer", "Shadow tap count override changed.", new
            {
                mode = next,
                effectiveTaps = effective,
            });
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics: tint every PBR-material face magenta so an agent can find live PBR content in a
        /// capture without guessing from shading. The <c>materialDebug</c> input action sets it.
        /// </summary>
        public void SetDebugTintPbr(bool enabled)
        {
            _debugTintPbr = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Enables or disables the per-stage GPU timer queries at runtime. The diagnostics server exposes
        /// this as the <c>gpuTiming</c> input action. Timer result reads stall ANGLE, so pacing runs must
        /// leave this off; it re-enables the same opt-in path as <c>LIBFOPSLOP_GPU_TIMING=1</c>.
        /// </summary>
        public void SetGpuTiming(bool enabled)
        {
            _gpuTimingRequested = enabled;
            RequestNextFrameRendering();
        }

        public void SetWaterEnabled(bool enabled)
        {
            _waterEnabled = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Sets up the per-cell occlusion query proxy: a position-only program and a unit cube VBO. The
        /// query entry points are core GLES 3.0; hosts without them simply keep drawing every cell.
        /// </summary>
        private void CreateOcclusionResources(OpenGlApi api, GlProfileType profileType)
        {
            // Default off: the density-24 fixture measured the scene stage at ~13.5 ms with per-cell
            // queries versus ~0.8 ms without them on ANGLE, so this driver serializes occlusion queries
            // badly. The implementation stays as an opt-in experiment for hosts where queries are cheap.
            _occlusionCullingSupported = string.Equals(
                    Environment.GetEnvironmentVariable("LIBFOPSLOP_OCCLUSION"),
                    "1",
                    StringComparison.Ordinal) == true
                && api.QueryGen is not null
                && api.QueryDelete is not null
                && api.QueryBegin is not null
                && api.QueryEnd is not null
                && api.QueryResultRead is not null;
            if (_occlusionCullingSupported == false)
            {
                return;
            }

            var shaderErrors = new List<string>();
            foreach (var shaderSources in GetOcclusionShaderSources(profileType))
            {
                try
                {
                    _occlusionProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_occlusionProgram == 0)
            {
                Trace.TraceWarning($"Occlusion-query shader unavailable. {string.Join(" | ", shaderErrors)}");
                _occlusionCullingSupported = false;
                return;
            }

            _occlusionViewProjectionLocation = api.GetUniformLocation(_occlusionProgram, "uViewProjection");
            _occlusionModelLocation = api.GetUniformLocation(_occlusionProgram, "uModel");

            // Unit cube spanning -0.5..0.5; the draw scales it to the cell's bounding sphere. Winding does
            // not matter because face culling is disabled for the proxy.
            float[] vertices =
            [
                0.5f, -0.5f, -0.5f, 0.5f, 0.5f, -0.5f, 0.5f, 0.5f, 0.5f,
                0.5f, -0.5f, -0.5f, 0.5f, 0.5f, 0.5f, 0.5f, -0.5f, 0.5f,
                -0.5f, -0.5f, 0.5f, -0.5f, 0.5f, 0.5f, -0.5f, 0.5f, -0.5f,
                -0.5f, -0.5f, 0.5f, -0.5f, 0.5f, -0.5f, -0.5f, -0.5f, -0.5f,
                -0.5f, 0.5f, -0.5f, -0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f,
                -0.5f, 0.5f, -0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, -0.5f,
                -0.5f, -0.5f, 0.5f, -0.5f, -0.5f, -0.5f, 0.5f, -0.5f, -0.5f,
                -0.5f, -0.5f, 0.5f, 0.5f, -0.5f, -0.5f, 0.5f, -0.5f, 0.5f,
                -0.5f, -0.5f, 0.5f, 0.5f, -0.5f, 0.5f, 0.5f, 0.5f, 0.5f,
                -0.5f, -0.5f, 0.5f, 0.5f, 0.5f, 0.5f, -0.5f, 0.5f, 0.5f,
                0.5f, -0.5f, -0.5f, -0.5f, -0.5f, -0.5f, -0.5f, 0.5f, -0.5f,
                0.5f, -0.5f, -0.5f, -0.5f, 0.5f, -0.5f, 0.5f, 0.5f, -0.5f,
            ];
            api.GenVertexArrays(1, out _occlusionVertexArray);
            api.GenBuffers(1, out _occlusionVertexBuffer);
            api.BindVertexArray(_occlusionVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _occlusionVertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, vertices);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, 3 * sizeof(float), IntPtr.Zero);

            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private void CreateShadowResources(OpenGlApi api, GlProfileType profileType)
        {
            if (api.SupportsProbeCapture == false)
            {
                return;
            }

            var shaderErrors = new List<string>();
            foreach (var shaderSources in GetShadowShaderSources(profileType))
            {
                try
                {
                    _shadowProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_shadowProgram == 0)
            {
                Trace.TraceWarning($"Shadow shader unavailable. {string.Join(" | ", shaderErrors)}");
                return;
            }

            _shadowViewProjectionLocation = api.GetUniformLocation(_shadowProgram, "uViewProjection");
            _shadowModelLocation = api.GetUniformLocation(_shadowProgram, "uModel");
            // A fresh shadow program starts with zeroed uniforms; force the first upload.
            _shadowModelUniformDirty = true;
            api.UseProgram(_shadowProgram);
            _shadowSkinLocations.Load(api, _shadowProgram);
            _shadowBaseTextureLocation = api.GetUniformLocation(_shadowProgram, "uBaseTexture");
            _shadowTextureTransformLocation = api.GetUniformLocation(_shadowProgram, "uTextureTransform");
            _shadowTextureRotationLocation = api.GetUniformLocation(_shadowProgram, "uTextureRotation");
            _shadowTextureCoordinateSetLocation = api.GetUniformLocation(_shadowProgram, "uTextureCoordinateSet");
            _shadowTextureFlagsLocation = api.GetUniformLocation(_shadowProgram, "uTextureFlags");
            _shadowAlphaCutoffLocation = api.GetUniformLocation(_shadowProgram, "uAlphaCutoff");
            _shadowMaterialAlphaLocation = api.GetUniformLocation(_shadowProgram, "uMaterialAlpha");
            // The base sampler always reads unit 0; set it once per program instead of per caster.
            api.Uniform1i(_shadowBaseTextureLocation, 0);
            _shadowLastTextureTransform = null;
            _shadowLastTextureCoordinateSet = null;
            _shadowLastTextureFlags = null;
            _shadowLastAlphaCutoff = null;
            _shadowLastMaterialAlpha = null;
            _shadowSamplerLocation = api.GetUniformLocation(_program, "uShadowMapAtlas");
            for (var index = 0; index < _shadowMatrixLocations.Length; index++)
            {
                _shadowMatrixLocations[index] = api.GetUniformLocation(_program, $"uShadowMatrix{index}");
            }
            _shadowCascadeCountLocation = api.GetUniformLocation(_program, "uShadowCascadeCount");
            _shadowSplitLocation = api.GetUniformLocation(_program, "uShadowSplit");
            _shadowTexelSizeLocation = api.GetUniformLocation(_program, "uShadowTexelSize");
            _shadowTapCountLocation = api.GetUniformLocation(_program, "uShadowTapCount");
            api.GenTextures(1, out _shadowColorTexture);
            api.BindTexture(OpenGlApi.Texture2D, _shadowColorTexture);
            api.TexImage2D(
                OpenGlApi.Texture2D,
                0,
                OpenGlApi.Rgba,
                _shadowMapSize * 2,
                _shadowMapSize,
                0,
                OpenGlApi.Rgba,
                OpenGlApi.UnsignedByte,
                IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
            api.GenTextures(1, out _shadowDepthTexture);
            api.BindTexture(OpenGlApi.Texture2D, _shadowDepthTexture);
            api.TexImage2D(
                OpenGlApi.Texture2D,
                0,
                (int)OpenGlApi.DepthComponent16,
                _shadowMapSize * 2,
                _shadowMapSize,
                0,
                OpenGlApi.DepthComponent,
                OpenGlApi.UnsignedShort,
                IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);

            api.GenFramebuffers!(1, out _shadowFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _shadowFramebuffer);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _shadowColorTexture, 0);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.DepthAttachment, OpenGlApi.Texture2D, _shadowDepthTexture, 0);
            var status = api.CheckFramebufferStatus!(OpenGlApi.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            if (status != OpenGlApi.FramebufferComplete)
            {
                Trace.TraceWarning($"Shadow map unavailable: framebuffer status 0x{status:x}.");
                DeleteShadowResources(api);
                return;
            }

            _shadowReady = true;
        }

        private void DeleteShadowResources(OpenGlApi api)
        {
            if (_shadowFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _shadowFramebuffer);
            }
            if (_shadowColorTexture != 0)
            {
                api.DeleteTextures(1, ref _shadowColorTexture);
            }
            if (_shadowDepthTexture != 0)
            {
                api.DeleteTextures(1, ref _shadowDepthTexture);
            }
            Array.Clear(_shadowCascadeCaptured);
            _shadowNextCascade = 0;
            _shadowNeedsCapture = true;
            _shadowCapturedCenter = new Vector3(float.NaN);
            _shadowCapturedRevision = -1;
            _shadowCapturedLightDirection = new Vector3(float.NaN);
            if (_shadowProgram != 0)
            {
                api.DeleteProgram(_shadowProgram);
            }

            _shadowFramebuffer = 0;
            _shadowDepthTexture = 0;
            _shadowColorTexture = 0;
            _shadowProgram = 0;
            _shadowReady = false;
        }

        private void UpdateShadowMap(
            OpenGlApi api,
            int framebuffer,
            int pixelWidth,
            int pixelHeight,
            float drawDistance,
            Vector3 center)
        {
            if (_shadowReady == false || _shadowProgram == 0 || _activeMesh is null || _directionalShadowsEnabled == false)
            {
                return;
            }

            // The direct light is the sun while it is up, otherwise the moon (LLSettingsSky::getLightDirection),
            // and either can cast the directional shadow. Only skip when the active light is below the
            // horizon; render-space Y is the region's up axis.
            if (HasDirectionalShadowLight(_environmentLightDirection) == false)
            {
                return;
            }

            // Shadows only depend on static casters, the light direction and the shadow centre. While the
            // player stands still and the static mesh has not rebuilt, recapturing the cascades every few frames
            // is wasted GPU work; mark them dirty on movement, a scene rebuild or an environment-time change.
            var sceneRevision = _preparedRevision;
            var centerMoved = float.IsFinite(_shadowCapturedCenter.X) == false
                || Vector3.DistanceSquared(center, _shadowCapturedCenter) > 0.25f * 0.25f;
            var lightMoved = float.IsFinite(_shadowCapturedLightDirection.X) == false
                || Vector3.DistanceSquared(_environmentLightDirection, _shadowCapturedLightDirection) > 0.0004f;
            if (centerMoved == true || sceneRevision != _shadowCapturedRevision || lightMoved == true)
            {
                _shadowNeedsCapture = true;
            }
            if (_frameHasMovingObjects)
            {
                // Dynamic-prim motion does not advance the static revision, but its shadows must follow it.
                _shadowNeedsCapture = true;
            }
            if (_timeFrozen == true)
            {
                // Deterministic captures: the cascade cache would otherwise keep a map captured at an
                // arbitrary earlier camera/state for the whole capture, so an A/B or regression frame
                // depended on session history. Refresh the cascades continuously on the frozen clock
                // (one cascade per frame, so both are current within two frames).
                _shadowNeedsCapture = true;
            }

            if (_shadowNeedsCapture == false)
            {
                return;
            }

            var firstCapturePending = _shadowCascadeCaptured[0] == false || _shadowCascadeCaptured[1] == false;
            if (_timeFrozen == false && _shadowFrameCounter++ % 3 != 0 && firstCapturePending == false)
            {
                return;
            }

            var lightDirection = _environmentLightDirection;
            var up = MathF.Abs(Vector3.Dot(lightDirection, Vector3.UnitY)) > 0.95f ? Vector3.UnitZ : Vector3.UnitY;
            _shadowSplit = MathF.Min(drawDistance * 0.35f, 48f);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _shadowFramebuffer);
            api.UseProgram(_shadowProgram);
            api.BindVertexArray(_vertexArray);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthMask(true);
            SetCullFace(api, true);
            api.SetCullFace(OpenGlApi.Back);
            api.Disable(OpenGlApi.Blend);
            api.ClearColor(1, 1, 1, 1);
            // Refresh one cascade per capture. Drawing both cascades in the same
            // frame made every shadow update cost two full geometry passes; each
            // cascade now refreshes every six frames instead.
            var cascade = _shadowCascadeCaptured[0] == false
                ? 0
                : _shadowCascadeCaptured[1] == false
                    ? 1
                    : _shadowNextCascade;
            _shadowNextCascade = 1 - cascade;
            var extent = cascade == 0 ? _shadowSplit : drawDistance;
            var eye = center + lightDirection * extent * 2.5f;
            var view = Matrix4x4.CreateLookAt(eye, center, up);
            var projection = Matrix4x4.CreateOrthographic(extent * 2f, extent * 2f, 0.1f, extent * 4f);
            var bias = Matrix4x4.CreateScale(0.5f, 0.5f, 0.5f) * Matrix4x4.CreateTranslation(0.5f, 0.5f, 0.5f);
            _shadowMatrices[cascade] = view * projection * bias;
            api.Viewport(cascade * _shadowMapSize, 0, _shadowMapSize, _shadowMapSize);
            api.Enable(OpenGlApi.ScissorTest);
            api.Scissor(cascade * _shadowMapSize, 0, _shadowMapSize, _shadowMapSize);
            api.Clear(OpenGlApi.ColorBufferBit | OpenGlApi.DepthBufferBit);
            api.Disable(OpenGlApi.ScissorTest);
            api.UniformMatrix4fv(_shadowViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(view * projection));
            // Cull batches outside the cascade volume; the near cascade covers a
            // small radius and used to redraw the entire static scene.
            ResetShadowDrawStats("directional");
            DrawShadowBatches(api, center, extent * 1.5f);
            _shadowCascadeCaptured[cascade] = true;
            if (_shadowCascadeCaptured[0] == true && _shadowCascadeCaptured[1] == true)
            {
                // Both cascades now match this centre and static revision; skip further captures until
                // either changes.
                _shadowNeedsCapture = false;
                _shadowCapturedCenter = center;
                _shadowCapturedRevision = sceneRevision;
                _shadowCapturedLightDirection = _environmentLightDirection;
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, pixelWidth, pixelHeight);
        }

        private void SetShadowUniforms(OpenGlApi api)
        {
            api.ActiveTexture(OpenGlApi.Texture0 + 10);
            api.BindTexture(OpenGlApi.Texture2D, _shadowReady == true ? _shadowDepthTexture : 0);
            api.Uniform1i(_shadowSamplerLocation, 10);
            for (var cascade = 0; cascade < _shadowMatrixLocations.Length; cascade++)
            {
                api.UniformMatrix4fv(_shadowMatrixLocations[cascade], 1, false, MatrixToOpenGlColumnMajor(_shadowMatrices[cascade]));
            }

            var count = HasDirectionalShadowLight(_environmentLightDirection) && _directionalShadowsEnabled == true && QualityLevel > 0
                ? (_shadowCascadeCaptured[0] == true ? (_shadowCascadeCaptured[1] == true ? 2 : 1) : 0)
                : 0;
            api.Uniform1i(_shadowCascadeCountLocation, count);
            api.Uniform1f(_shadowSplitLocation, _shadowSplit);
            api.Uniform1f(_shadowTexelSizeLocation, 1f / _shadowMapSize);
            var shadowTapCount = _shadowTapCountOverride > 0 ? _shadowTapCountOverride : QualityLevel >= 2 ? 3 : 2;
            api.Uniform1i(_shadowTapCountLocation, shadowTapCount);
        }

        private void CreateSpotShadowResources(OpenGlApi api)
        {
            if (api.SupportsProbeCapture == false)
            {
                return;
            }

            _spotShadowTexelSizeLocation = api.GetUniformLocation(_program, "uSpotShadowTexelSize");
            for (var index = 0; index < _spotShadowMapLocations.Length; index++)
            {
                _spotShadowMapLocations[index] = api.GetUniformLocation(_program, $"uSpotShadowMap{index}");
                _spotShadowMatrixLocations[index] = api.GetUniformLocation(_program, $"uSpotShadowMatrix{index}");
                _spotShadowEnabledLocations[index] = api.GetUniformLocation(_program, $"uSpotShadowEnabled{index}");
            }
            _pointShadowEnabledLocation = api.GetUniformLocation(_program, "uPointShadowEnabled");
            _pointShadowLightPositionLocation = api.GetUniformLocation(_program, "uPointShadowLightPosition");
            _pointShadowTexelSizeLocation = api.GetUniformLocation(_program, "uPointShadowTexelSize");
            for (var index = 0; index < _pointShadowMatrixLocations.Length; index++)
            {
                _pointShadowMatrixLocations[index] = api.GetUniformLocation(_program, $"uPointShadowMatrix{index}");
            }
            api.GenTextures(1, out _spotShadowColorTexture);
            api.BindTexture(OpenGlApi.Texture2D, _spotShadowColorTexture);
            api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, _spotShadowMapSize * 2, _spotShadowMapSize * 2, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
            api.GenTextures(1, out _spotShadowDepthTexture);
            api.BindTexture(OpenGlApi.Texture2D, _spotShadowDepthTexture);
            api.TexImage2D(
                OpenGlApi.Texture2D,
                0,
                (int)OpenGlApi.DepthComponent16,
                _spotShadowMapSize * 2,
                _spotShadowMapSize * 2,
                0,
                OpenGlApi.DepthComponent,
                OpenGlApi.UnsignedShort,
                IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);

            api.GenFramebuffers!(1, out _spotShadowFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _spotShadowFramebuffer);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _spotShadowColorTexture, 0);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.DepthAttachment, OpenGlApi.Texture2D, _spotShadowDepthTexture, 0);
            var status = api.CheckFramebufferStatus!(OpenGlApi.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            if (status != OpenGlApi.FramebufferComplete)
            {
                Trace.TraceWarning($"Spot shadow map unavailable: framebuffer status 0x{status:x}.");
                DeleteSpotShadowResources(api);
            }
        }

        private void DeleteSpotShadowResources(OpenGlApi api)
        {
            if (_spotShadowFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _spotShadowFramebuffer);
            }
            if (_spotShadowColorTexture != 0)
            {
                api.DeleteTextures(1, ref _spotShadowColorTexture);
            }
            if (_spotShadowDepthTexture != 0)
            {
                api.DeleteTextures(1, ref _spotShadowDepthTexture);
            }

            _spotShadowFramebuffer = 0;
            _spotShadowColorTexture = 0;
            _spotShadowDepthTexture = 0;
            Array.Clear(_spotShadowCaptured);
            Array.Clear(_spotShadowCapturedMesh);
            Array.Clear(_spotShadowNeedsCapture);
            Array.Clear(_spotShadowCapturedLightCenter);
            Array.Clear(_spotShadowCapturedLightDirection);
            Array.Clear(_spotShadowCapturedLightRadius);
            Array.Clear(_spotShadowCapturedLightCosine);
            _pointShadowCaptured = false;
            _pointShadowCapturedMesh = null;
            Array.Clear(_pointShadowMatrices);
        }

        private void CreateMirrorResources(OpenGlApi api)
        {
            if (api.SupportsProbeCapture == false)
            {
                return;
            }

            api.GenTextures(1, out _mirrorColorTexture);
            api.BindTexture(OpenGlApi.Texture2D, _mirrorColorTexture);
            api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, MirrorMapSize, MirrorMapSize, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.GenTextures(1, out _mirrorDepthTexture);
            api.BindTexture(OpenGlApi.Texture2D, _mirrorDepthTexture);
            api.TexImage2D(
                OpenGlApi.Texture2D,
                0,
                (int)OpenGlApi.DepthComponent16,
                MirrorMapSize,
                MirrorMapSize,
                0,
                OpenGlApi.DepthComponent,
                OpenGlApi.UnsignedShort,
                IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);

            api.GenFramebuffers!(1, out _mirrorFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _mirrorFramebuffer);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _mirrorColorTexture, 0);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.DepthAttachment, OpenGlApi.Texture2D, _mirrorDepthTexture, 0);
            var status = api.CheckFramebufferStatus!(OpenGlApi.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            if (status != OpenGlApi.FramebufferComplete)
            {
                Trace.TraceWarning($"Mirror reflection map unavailable: framebuffer status 0x{status:x}.");
                DeleteMirrorResources(api);
                return;
            }

            _mirrorReady = true;
        }

        private void DeleteMirrorResources(OpenGlApi api)
        {
            if (_mirrorFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _mirrorFramebuffer);
            }
            if (_mirrorColorTexture != 0)
            {
                api.DeleteTextures(1, ref _mirrorColorTexture);
            }
            if (_mirrorDepthTexture != 0)
            {
                api.DeleteTextures(1, ref _mirrorDepthTexture);
            }

            _mirrorFramebuffer = 0;
            _mirrorColorTexture = 0;
            _mirrorDepthTexture = 0;
            _mirrorReady = false;
            _mirrorCaptured = false;
            _mirrorProbe = null;
            _mirrorViewProjection = Matrix4x4.Identity;
        }

        private void UpdateSpotShadowMaps(OpenGlApi api, int framebuffer, int pixelWidth, int pixelHeight)
        {
            if (api.SupportsProbeCapture == false || _spotShadowFramebuffer == 0 || _activeMesh is null)
            {
                Array.Clear(_spotShadowCaptured);
                _pointShadowCaptured = false;
                return;
            }

            var spotCount = Math.Min(_activeMesh.SpotLights.Count, _spotShadowCaptured.Length);
            WorldPointLight? pointLight = _pointShadowsEnabled == true
                && QualityLevel >= 2
                && _activeMesh.Lights.Count > 0
                && _activeMesh.Lights[0].Radius > 0.05f
                ? _activeMesh.Lights[0]
                : null;
            if (spotCount == 0 && pointLight is null)
            {
                Array.Clear(_spotShadowCaptured);
                _pointShadowCaptured = false;
                return;
            }

            var anySpotDirty = false;
            for (var slot = 0; slot < spotCount; slot++)
            {
                _spotShadowNeedsCapture[slot] = CanReuseSpotShadow(slot, _activeMesh.SpotLights[slot]) == false;
                anySpotDirty |= _spotShadowNeedsCapture[slot];
            }

            for (var slot = spotCount; slot < _spotShadowNeedsCapture.Length; slot++)
            {
                _spotShadowNeedsCapture[slot] = false;
                if (_spotShadowCaptured[slot] == true)
                {
                    _spotShadowCaptured[slot] = false;
                    _spotShadowCapturedMesh[slot] = null;
                }
            }

            var pointDirty = pointLight is { } pointCandidate && CanReusePointShadow(pointCandidate) == false;
            if (anySpotDirty == false && pointDirty == false)
            {
                // Every slot already matches its light and no animated caster is near it.
                return;
            }

            // Spot/point shadows are secondary lighting; updating them every other frame in a moving
            // scene halves their capture cost while keeping the lag under ~17 ms at 60 FPS. A static
            // scene already recaptures only every third frame. Clean slots are skipped below, so this
            // throttle applies only to slots that actually need a capture.
            var shadowInterval = _frameHasMovingObjects ? 2 : 3;
            if ((_shadowFrameCounter % shadowInterval) != 1
                && (_spotShadowCaptured[0] == true || _spotShadowCaptured[1] == true || _pointShadowCaptured == true))
            {
                return;
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, _spotShadowFramebuffer);
            api.DepthMask(true);
            api.ClearColor(1, 1, 1, 1);
            api.UseProgram(_shadowProgram);
            api.BindVertexArray(_vertexArray);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthMask(true);
            SetCullFace(api, true);
            api.SetCullFace(OpenGlApi.Back);
            api.Disable(OpenGlApi.Blend);
            for (var slot = 0; slot < spotCount; slot++)
            {
                if (_spotShadowNeedsCapture[slot] == false)
                {
                    continue;
                }

                var light = _activeMesh.SpotLights[slot];
                api.Viewport(slot * _spotShadowMapSize, 0, _spotShadowMapSize, _spotShadowMapSize);
                // Clear only this atlas slot; other slots may hold reused captures.
                api.Enable(OpenGlApi.ScissorTest);
                api.Scissor(slot * _spotShadowMapSize, 0, _spotShadowMapSize, _spotShadowMapSize);
                api.Clear(OpenGlApi.ColorBufferBit | OpenGlApi.DepthBufferBit);
                api.Disable(OpenGlApi.ScissorTest);
                api.UniformMatrix4fv(_shadowViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(light.ViewProjectionMatrix));
                var lightDirection = light.Direction.LengthSquared() > 0.0001f
                    ? Vector3.Normalize(light.Direction)
                    : Vector3.UnitZ;
                ResetShadowDrawStats("spot");
                DrawShadowBatches(api, light.Position, light.Radius, lightDirection, light.CosineOuter);
                _spotShadowCaptured[slot] = true;
                _spotShadowCapturedMesh[slot] = _activeMesh;
                _spotShadowCapturedLightCenter[slot] = light.Position;
                _spotShadowCapturedLightDirection[slot] = light.Direction;
                _spotShadowCapturedLightRadius[slot] = light.Radius;
                _spotShadowCapturedLightCosine[slot] = light.CosineOuter;
                _spotShadowCaptureCount++;
            }

            if (pointDirty == true && pointLight is { } shadowLight)
            {
                // Clear only the bottom half of the atlas where the cube faces live.
                api.Enable(OpenGlApi.ScissorTest);
                api.Scissor(0, _spotShadowMapSize, _spotShadowMapSize * 2, _spotShadowMapSize);
                api.Clear(OpenGlApi.ColorBufferBit | OpenGlApi.DepthBufferBit);
                api.Disable(OpenGlApi.ScissorTest);
                var far = MathF.Max(shadowLight.Radius, 0.5f);
                var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2f, 1, 0.05f, far);
                var bias = Matrix4x4.CreateScale(0.5f, 0.5f, 0.5f) * Matrix4x4.CreateTranslation(0.5f, 0.5f, 0.5f);
                var faces = new (Vector3 Direction, Vector3 Up)[]
                {
                    (Vector3.UnitX, Vector3.UnitY),
                    (-Vector3.UnitX, Vector3.UnitY),
                    (Vector3.UnitY, Vector3.UnitZ),
                    (-Vector3.UnitY, Vector3.UnitZ),
                    (Vector3.UnitZ, Vector3.UnitY),
                    (-Vector3.UnitZ, Vector3.UnitY),
                };
                for (var face = 0; face < faces.Length; face++)
                {
                    var (direction, up) = faces[face];
                    var view = Matrix4x4.CreateLookAt(shadowLight.Position, shadowLight.Position + direction, up);
                    _pointShadowMatrices[face] = view * projection * bias;
                    var column = face % 4;
                    var row = face / 4;
                    api.Viewport(
                        column * _pointShadowFaceSize,
                        _spotShadowMapSize + row * _pointShadowFaceSize,
                        _pointShadowFaceSize,
                        _pointShadowFaceSize);
                    api.UniformMatrix4fv(_shadowViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(view * projection));
                    ResetShadowDrawStats("point");
                    DrawShadowBatches(api, shadowLight.Position, far);
                }

                _pointShadowLightPosition = shadowLight.Position;
                _pointShadowCaptured = true;
                _pointShadowCapturedMesh = _activeMesh;
                _pointShadowCapturedLightCenter = shadowLight.Position;
                _pointShadowCapturedLightRadius = shadowLight.Radius;
                _pointShadowCaptureCount++;
            }
            else if (pointLight is null)
            {
                _pointShadowCaptured = false;
                _pointShadowCapturedMesh = null;
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, pixelWidth, pixelHeight);
        }

        /// <summary>
        /// True when a spot atlas slot can keep its previous capture: the static mesh and light
        /// transform are unchanged and no animated caster is inside the light's influence. Unlike
        /// <see cref="CanReusePointShadow"/>, this does not require the whole scene to be still;
        /// movers outside the light do not invalidate the capture.
        /// </summary>
        private bool CanReuseSpotShadow(int slot, WorldSpotLight light)
        {
            if (_spotShadowCaptured[slot] == false
                || ReferenceEquals(_spotShadowCapturedMesh[slot], _activeMesh) == false
                || SpotShadowCaptureMatches(
                    _spotShadowCapturedLightCenter[slot],
                    light.Position,
                    _spotShadowCapturedLightDirection[slot],
                    light.Direction,
                    _spotShadowCapturedLightRadius[slot],
                    light.Radius,
                    _spotShadowCapturedLightCosine[slot],
                    light.CosineOuter) == false)
            {
                return false;
            }

            return HasDynamicCasterWithin(light.Position, light.Radius) == false;
        }

        /// <summary>Epsilon comparison for the state that invalidates a spot-shadow capture.</summary>
        internal static bool SpotShadowCaptureMatches(
            Vector3 capturedCenter,
            Vector3 lightCenter,
            Vector3 capturedDirection,
            Vector3 lightDirection,
            float capturedRadius,
            float lightRadius,
            float capturedCosine,
            float lightCosine)
        {
            return Vector3.DistanceSquared(capturedCenter, lightCenter) <= 0.0004f
                && Vector3.DistanceSquared(capturedDirection, lightDirection) <= 0.0001f
                && MathF.Abs(capturedRadius - lightRadius) <= 0.05f
                && MathF.Abs(capturedCosine - lightCosine) <= 0.001f;
        }

        /// <summary>
        /// True when a moving/flexible prim, proxy avatar, or skinned avatar (with its attachments)
        /// could cast into the light's influence. The cone is treated conservatively as its bounding
        /// sphere so no partially visible caster is missed.
        /// </summary>
        private bool HasDynamicCasterWithin(Vector3 center, float radius)
        {
            if (_activeFlexibleMesh is { Batches.Count: > 0 } dynamicMesh)
            {
                foreach (var batch in dynamicMesh.Batches)
                {
                    if (IsShadowCasterVisible(
                        BatchDrawCenter(batch, null),
                        batch.BoundingRadius,
                        center,
                        radius,
                        coneDirection: null,
                        coneCosine: -2f) == true)
                    {
                        return true;
                    }
                }
            }
            else if (_frameHasMovingObjects == true)
            {
                // A mover exists but its geometry has not uploaded yet; do not reuse stale shadows.
                return true;
            }

            return AvatarRootsWithin(_selfSkin, center, radius)
                || AvatarRootsWithin(_remoteSkin, center, radius);
        }

        private static bool AvatarRootsWithin(SkinPaletteBinding skin, Vector3 center, float radius)
        {
            if (skin.Texture == 0 || skin.State.Layout is not { } layout)
            {
                return false;
            }

            // The root is the pelvis; a body plus worn attachments can extend a few metres around it.
            const float AvatarCasterRadius = 3f;
            for (var root = 0; root < layout.Roots.Count; root++)
            {
                if (layout.Roots[root] == Guid.Empty)
                {
                    continue;
                }

                if (IsShadowCasterVisible(
                    skin.State.GetRootRenderPosition(root),
                    AvatarCasterRadius,
                    center,
                    radius,
                    coneDirection: null,
                    coneCosine: -2f) == true)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// True when the last point-light cube can be reused: the light and static mesh are unchanged
        /// and no moving/flexible prim or animated avatar is inside the light's influence. Movers and
        /// avatars elsewhere in the region do not force a six-face recapture.
        /// </summary>
        private bool CanReusePointShadow(WorldPointLight light)
        {
            if (_pointShadowCaptured == false
                || _pointShadowCapturedMesh is null
                || ReferenceEquals(_pointShadowCapturedMesh, _activeMesh) == false
                || Vector3.DistanceSquared(light.Position, _pointShadowCapturedLightCenter) > 0.0004f
                || MathF.Abs(light.Radius - _pointShadowCapturedLightRadius) > 0.05f)
            {
                return false;
            }

            return HasDynamicCasterWithin(light.Position, light.Radius) == false;
        }

        /// <summary>
        /// Resets the shadow submission counters before a capture pass. Shadow maps are cached, so the
        /// counters describe the most recent capture rather than the most recent frame (an idle frame
        /// with no capture would otherwise always read zero).
        /// </summary>
        private void ResetShadowDrawStats(string pass)
        {
            _shadowStatsPass = pass;
            _shadowDrawBatches = 0;
            _shadowDrawTriangles = 0;
            _shadowSkippedBlend = 0;
            _shadowBlendCasterBatches = 0;
            _shadowMergedOpaqueRuns = 0;
            _shadowSkippedSmall = 0;
            _shadowSkippedCulled = 0;
            _shadowSkippedImpostor = 0;
            _shadowSkippedJelly = 0;
            _shadowSkippedInvisible = 0;
            _shadowModelUniformCalls = 0;
            _shadowModelUniformSkips = 0;
            _shadowUniformCalls = 0;
            _shadowUniformSkips = 0;
        }

        private void DrawShadowBatches(
            OpenGlApi api,
            Vector3? center = null,
            float radius = float.MaxValue,
            Vector3? coneDirection = null,
            float coneCosine = -2f)
        {
            InvalidateMaterialTextureBindings();
            // A caster smaller than roughly a shadow-map texel adds a sub-pixel smudge; skipping it saves a
            // draw call and state setup in every cascade and light-face pass. Use the configured map size:
            // the Ultra tier doubles it, and a hardcoded 1024 cull radius would drop casters that still
            // cover a texel there.
            var minimumCasterRadius = center is not null
                ? MathF.Max(0.02f, radius / _shadowMapSize)
                : 0.02f;
            if (_staticMeshUsesCells == true)
            {
                foreach (var cell in _gpuStaticCells)
                {
                    if (center is { } cellCenter
                        && Vector3.Distance(cell.Layout.Center, cellCenter) > radius + cell.Layout.BoundsRadius)
                    {
                        continue;
                    }

                    api.BindVertexArray(cell.VertexArray);
                    // Opaque static casters are state-identical in the depth-only program (identity
                    // model, uAlphaCutoff = -1 means no texture sample), so contiguous visible runs
                    // collapse into one submission instead of one draw per material batch. Blend and
                    // masked casters still need per-batch texture/cutoff state and stay individual.
                    WorldDrawBatch? runBatch = null;
                    var runStartIndex = 0;
                    var runIndexCount = 0;
                    var runDoubleSided = false;
                    void FlushOpaqueRun()
                    {
                        if (runBatch is null)
                        {
                            return;
                        }

                        SetShadowBatchState(api, runBatch);
                        DrawShadowElements(api, runIndexCount, runStartIndex);
                        _shadowMergedOpaqueRuns++;
                        runBatch = null;
                        runIndexCount = 0;
                    }

                    foreach (var batch in cell.Batches)
                    {
                        if (batch.Material.WaterExclusion || batch.Material.IsWater)
                        {
                            FlushOpaqueRun();
                            _shadowSkippedInvisible++;
                            continue;
                        }

                        if (batch.BoundingRadius < minimumCasterRadius)
                        {
                            FlushOpaqueRun();
                            _shadowSkippedSmall++;
                            continue;
                        }

                        if (IsShadowCasterVisible(batch, null, center, radius, coneDirection, coneCosine) == false)
                        {
                            FlushOpaqueRun();
                            _shadowSkippedCulled++;
                            continue;
                        }

                        if (batch.Material.AlphaMode == WorldAlphaMode.Opaque
                            && batch.ModelObjectId == Guid.Empty)
                        {
                            if (runBatch is not null
                                && (batch.Material.DoubleSided != runDoubleSided
                                    || batch.StartIndex != runStartIndex + runIndexCount))
                            {
                                FlushOpaqueRun();
                            }

                            if (runBatch is null)
                            {
                                runBatch = batch;
                                runStartIndex = batch.StartIndex;
                                runIndexCount = 0;
                                runDoubleSided = batch.Material.DoubleSided;
                            }

                            runIndexCount += batch.IndexCount;
                            continue;
                        }

                        FlushOpaqueRun();
                        DrawShadowBatch(api, batch, null);
                    }

                    FlushOpaqueRun();
                }
            }
            else if (_activeMesh is not null)
            {
                api.BindVertexArray(_vertexArray);
                foreach (var batch in _activeMesh.Batches)
                {
                    if (batch.Material.WaterExclusion || batch.Material.IsWater)
                    {
                        _shadowSkippedInvisible++;
                        continue;
                    }

                    if (batch.BoundingRadius < minimumCasterRadius)
                    {
                        _shadowSkippedSmall++;
                        continue;
                    }

                    if (IsShadowCasterVisible(batch, null, center, radius, coneDirection, coneCosine) == false)
                    {
                        _shadowSkippedCulled++;
                        continue;
                    }

                    DrawShadowBatch(api, batch, null);
                }
            }

            if (_activeFlexibleMesh is not null)
            {
                api.BindVertexArray(_flexibleVertexArray);
                foreach (var batch in _activeFlexibleMesh.Batches)
                {
                    if (batch.Material.WaterExclusion || batch.Material.IsWater)
                    {
                        _shadowSkippedInvisible++;
                        continue;
                    }

                    if (batch.BoundingRadius < minimumCasterRadius)
                    {
                        _shadowSkippedSmall++;
                        continue;
                    }

                    if (IsShadowCasterVisible(batch, null, center, radius, coneDirection, coneCosine) == false)
                    {
                        _shadowSkippedCulled++;
                        continue;
                    }

                    DrawShadowBatch(api, batch, null);
                }
            }

            if (_avatarIndexCount == 0
                || _activeAvatarMesh is null
                || _activeAvatarMesh.Generation != _preparedAvatarGeneration)
            {
                api.BindVertexArray(_vertexArray);
                return;
            }

            api.BindVertexArray(_avatarVertexArray);
            foreach (var batch in _activeAvatarMesh.Batches)
            {
                if (batch.Material.WaterExclusion || batch.Material.IsWater)
                {
                    _shadowSkippedInvisible++;
                    continue;
                }

                if (IsShadowCasterVisible(batch, _selfSkin, center, radius, coneDirection, coneCosine) == false)
                {
                    _shadowSkippedCulled++;
                    continue;
                }

                DrawShadowBatch(api, batch, _selfSkin);
            }

            if (_remoteAvatarIndexCount > 0 && _activeRemoteAvatarMesh is not null)
            {
                api.BindVertexArray(_remoteAvatarVertexArray);
                foreach (var batch in _activeRemoteAvatarMesh.Batches)
                {
                    if (batch.Material.WaterExclusion || batch.Material.IsWater)
                    {
                        _shadowSkippedInvisible++;
                        continue;
                    }

                    if (IsImpostorShadowBatch(batch, _remoteSkin))
                    {
                        _shadowSkippedImpostor++;
                        continue;
                    }

                    if (IsJellyShadowBatch(batch))
                    {
                        _shadowSkippedJelly++;
                        continue;
                    }

                    if (IsShadowCasterVisible(batch, _remoteSkin, center, radius, coneDirection, coneCosine) == false)
                    {
                        _shadowSkippedCulled++;
                        continue;
                    }

                    DrawShadowBatch(api, batch, _remoteSkin);
                }
            }

            api.BindVertexArray(_vertexArray);
        }

        /// <summary>
        /// True when the active direct light is above the horizon in render space and can cast the
        /// directional shadow. The light is the sun while it is up, otherwise the moon; at night this
        /// keeps moon shadows working (LLSettingsSky::getLightDirection).
        /// </summary>
        public static bool HasDirectionalShadowLight(Vector3 renderLightDirection)
        {
            return renderLightDirection.Y > 0.001f;
        }

        /// <summary>
        /// Conservative caster test for one shadow pass: distance against the light range, then an optional
        /// spot cone test widened by the batch's bounding radius so no partially visible caster is dropped.
        /// </summary>
        public static bool IsShadowCasterVisible(
            Vector3 drawCenter,
            float boundingRadius,
            Vector3? center,
            float radius,
            Vector3? coneDirection,
            float coneCosine)
        {
            if (center is not { } shadowCenter)
            {
                return true;
            }

            var offset = drawCenter - shadowCenter;
            var distance = offset.Length();
            if (distance > radius + boundingRadius)
            {
                return false;
            }

            if (coneDirection is { } direction && float.IsFinite(coneCosine) && coneCosine > -1f)
            {
                var bestProjection = Vector3.Dot(offset, direction) + boundingRadius;
                var nearestDistance = MathF.Max(0f, distance - boundingRadius);
                if (bestProjection < coneCosine * nearestDistance)
                {
                    return false;
                }
            }

            return true;
        }

        private bool IsShadowCasterVisible(
            WorldDrawBatch batch,
            SkinPaletteBinding? skin,
            Vector3? center,
            float radius,
            Vector3? coneDirection,
            float coneCosine)
        {
            return IsShadowCasterVisible(
                BatchDrawCenter(batch, skin),
                batch.BoundingRadius,
                center,
                radius,
                coneDirection,
                coneCosine);
        }

        private void DrawShadowBatch(OpenGlApi api, WorldDrawBatch batch, SkinPaletteBinding? skin)
        {
            SetShadowBatchState(api, batch, skin);
            DrawShadowElements(api, batch.IndexCount, batch.StartIndex);
        }

        private void DrawShadowElements(OpenGlApi api, int indexCount, int startIndex)
        {
            _shadowDrawBatches++;
            _shadowDrawTriangles += indexCount / 3;
            api.DrawElements(OpenGlApi.Triangles, indexCount, OpenGlApi.UnsignedInt, new IntPtr(startIndex * sizeof(uint)));
        }

        /// <summary>
        /// Uploads the depth-only shadow program's per-batch state. Opaque batches use
        /// uAlphaCutoff = -1, which the fragment shader treats as "no texture, no discard", so all
        /// opaque static casters are state-identical and can be submitted as merged index runs.
        /// </summary>
        private void SetShadowBatchState(OpenGlApi api, WorldDrawBatch batch, SkinPaletteBinding? skin = null)
        {
            SetSkinUniforms(api, _shadowSkinLocations, batch, skin);
            var shadowModel = GetModelTransform(batch);
            if (_shadowModelUniformDirty == true || shadowModel != _lastShadowModelUniform)
            {
                api.UniformMatrix4fv(_shadowModelLocation, 1, false, MatrixToOpenGlColumnMajor(shadowModel));
                _lastShadowModelUniform = shadowModel;
                _shadowModelUniformDirty = false;
                _shadowModelUniformCalls++;
            }
            else
            {
                _shadowModelUniformSkips++;
            }

            var material = batch.Material;
            var transform = material.GetShaderTextureTransform(_shaderTimeSeconds);
            // Masked faces use their authored cutoff; blend faces use the official shadow cutoff so
            // alpha foliage/curtains cast dappled shadows instead of being skipped.
            if (material.AlphaMode == WorldAlphaMode.Blend)
            {
                _shadowBlendCasterBatches++;
            }

            var texture = (material.AlphaMode is WorldAlphaMode.Mask or WorldAlphaMode.Blend)
                && BindTexture(api, 0, material.TextureId);
            if (_shadowLastTextureTransform != transform)
            {
                api.Uniform4f(_shadowTextureTransformLocation, transform.Scale.X, transform.Scale.Y, transform.Offset.X, transform.Offset.Y);
                api.Uniform1f(_shadowTextureRotationLocation, transform.Rotation);
                _shadowLastTextureTransform = transform;
                _shadowUniformCalls += 2;
            }
            else
            {
                _shadowUniformSkips += 2;
            }

            if (_shadowLastTextureCoordinateSet != material.TextureCoordinateSet)
            {
                api.Uniform1i(_shadowTextureCoordinateSetLocation, material.TextureCoordinateSet);
                _shadowLastTextureCoordinateSet = material.TextureCoordinateSet;
                _shadowUniformCalls++;
            }
            else
            {
                _shadowUniformSkips++;
            }

            var textureFlags = new Vector4(
                texture ? 1 : 0,
                material.FlipTextureV ? 1 : 0,
                material.UsesCenteredTextureTransform ? 1 : 0,
                material.FlipTextureInputV ? 1 : 0);
            if (_shadowLastTextureFlags != textureFlags)
            {
                api.Uniform4f(_shadowTextureFlagsLocation, textureFlags.X, textureFlags.Y, textureFlags.Z, textureFlags.W);
                _shadowLastTextureFlags = textureFlags;
                _shadowUniformCalls++;
            }
            else
            {
                _shadowUniformSkips++;
            }

            var alphaCutoff = material.AlphaMode switch
            {
                WorldAlphaMode.Mask => material.AlphaCutoff,
                WorldAlphaMode.Blend => ShadowBlendAlphaCutoff,
                _ => -1f,
            };
            if (_shadowLastAlphaCutoff != alphaCutoff)
            {
                api.Uniform1f(_shadowAlphaCutoffLocation, alphaCutoff);
                _shadowLastAlphaCutoff = alphaCutoff;
                _shadowUniformCalls++;
            }
            else
            {
                _shadowUniformSkips++;
            }

            var materialAlpha = material.Color.W;
            if (_shadowLastMaterialAlpha != materialAlpha)
            {
                api.Uniform1f(_shadowMaterialAlphaLocation, materialAlpha);
                _shadowLastMaterialAlpha = materialAlpha;
                _shadowUniformCalls++;
            }
            else
            {
                _shadowUniformSkips++;
            }
            if (material.DoubleSided)
            {
                SetCullFace(api, false);
            }
            else
            {
                SetCullFace(api, true);
            }
        }

        private void SetSpotShadowUniforms(OpenGlApi api)
        {
            var bias = Matrix4x4.CreateScale(0.5f, 0.5f, 0.5f) * Matrix4x4.CreateTranslation(0.5f, 0.5f, 0.5f);
            api.ActiveTexture(OpenGlApi.Texture0 + 11);
            api.BindTexture(OpenGlApi.Texture2D, _spotShadowDepthTexture);
            api.Uniform1i(_spotShadowMapLocations[0], 11);
            var effectsEnabled = QualityLevel > 0;
            for (var index = 0; index < _spotShadowMatrixLocations.Length; index++)
            {
                var hasLight = _activeMesh is not null && index < _activeMesh.SpotLights.Count;
                var enabled = effectsEnabled && _spotShadowsEnabled == true && hasLight && _spotShadowCaptured[index] == true && _spotShadowDepthTexture != 0;
                api.Uniform1f(_spotShadowEnabledLocations[index], enabled ? 1 : 0);
                var matrix = hasLight ? _activeMesh!.SpotLights[index].ViewProjectionMatrix * bias : Matrix4x4.Identity;
                api.UniformMatrix4fv(_spotShadowMatrixLocations[index], 1, false, MatrixToOpenGlColumnMajor(matrix));
            }
            api.Uniform1f(_spotShadowTexelSizeLocation, 1f / (_spotShadowMapSize * 2));
            api.Uniform1i(_pointShadowEnabledLocation, effectsEnabled && QualityLevel >= 2 && _pointShadowCaptured == true ? 1 : 0);
            api.Uniform3f(
                _pointShadowLightPositionLocation,
                _pointShadowLightPosition.X,
                _pointShadowLightPosition.Y,
                _pointShadowLightPosition.Z);
            api.Uniform1f(_pointShadowTexelSizeLocation, 1f / (_spotShadowMapSize * 2));
            for (var index = 0; index < _pointShadowMatrixLocations.Length; index++)
            {
                var matrix = _pointShadowCaptured == true ? _pointShadowMatrices[index] : Matrix4x4.Identity;
                api.UniformMatrix4fv(_pointShadowMatrixLocations[index], 1, false, MatrixToOpenGlColumnMajor(matrix));
            }
        }

        private void CreateProbeCaptureResources(OpenGlApi api)
        {
            if (api.SupportsProbeCapture == false)
            {
                return;
            }

            var size = _probeCaptureSize;
            for (var slot = 0; slot < _probeCubeTextures.Length; slot++)
            {
                api.GenTextures(1, out _probeCubeTextures[slot]);
                api.BindTexture(OpenGlApi.CubeMap, _probeCubeTextures[slot]);
                for (var face = 0; face < 6; face++)
                {
                    api.TexImage2D(OpenGlApi.CubeMapPositiveX + (uint)face, 0, OpenGlApi.Rgba, size, size, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
                }
                // A mip chain supplies roughness-filtered radiance; without GenerateMipmap the
                // texture must stay single-level or sampling would be incomplete.
                api.TexParameteri(
                    OpenGlApi.CubeMap,
                    OpenGlApi.TextureMinFilter,
                    api.GenerateMipmap is not null ? OpenGlApi.LinearMipmapLinear : OpenGlApi.Linear);
                api.TexParameteri(OpenGlApi.CubeMap, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
                api.TexParameteri(OpenGlApi.CubeMap, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
                api.TexParameteri(OpenGlApi.CubeMap, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
                _probeMipReady[slot] = false;
            }

            api.GenTextures(1, out _probeDepthTexture);
            api.BindTexture(OpenGlApi.Texture2D, _probeDepthTexture);
            api.TexImage2D(
                OpenGlApi.Texture2D,
                0,
                (int)OpenGlApi.DepthComponent16,
                size,
                size,
                0,
                OpenGlApi.DepthComponent,
                OpenGlApi.UnsignedShort,
                IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);

            api.GenFramebuffers!(1, out _probeFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _probeFramebuffer);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.CubeMapPositiveX, _probeCubeTextures[0], 0);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.DepthAttachment, OpenGlApi.Texture2D, _probeDepthTexture, 0);
            var status = api.CheckFramebufferStatus!(OpenGlApi.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            if (status != OpenGlApi.FramebufferComplete)
            {
                Trace.TraceWarning($"Reflection-probe cubemap unavailable: framebuffer status 0x{status:x}.");
                DeleteProbeCaptureResources(api);
                DeleteShadowResources(api);
                DeleteSpotShadowResources(api);
            }

            // Camera-following default probe at a fixed 64². It has its own depth attachment and
            // framebuffer because probeCaptureSize may be 128/256 and the attachments must match.
            api.GenTextures(1, out _defaultProbeTexture);
            api.BindTexture(OpenGlApi.CubeMap, _defaultProbeTexture);
            for (var face = 0; face < 6; face++)
            {
                api.TexImage2D(
                    OpenGlApi.CubeMapPositiveX + (uint)face,
                    0,
                    OpenGlApi.Rgba,
                    DefaultProbeSize,
                    DefaultProbeSize,
                    0,
                    OpenGlApi.Rgba,
                    OpenGlApi.UnsignedByte,
                    IntPtr.Zero);
            }

            api.TexParameteri(
                OpenGlApi.CubeMap,
                OpenGlApi.TextureMinFilter,
                api.GenerateMipmap is not null ? OpenGlApi.LinearMipmapLinear : OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.CubeMap, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.CubeMap, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.CubeMap, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);

            api.GenTextures(1, out _defaultProbeDepthTexture);
            api.BindTexture(OpenGlApi.Texture2D, _defaultProbeDepthTexture);
            api.TexImage2D(
                OpenGlApi.Texture2D,
                0,
                (int)OpenGlApi.DepthComponent16,
                DefaultProbeSize,
                DefaultProbeSize,
                0,
                OpenGlApi.DepthComponent,
                OpenGlApi.UnsignedShort,
                IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);

            api.GenFramebuffers!(1, out _defaultProbeFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _defaultProbeFramebuffer);
            api.FramebufferTexture2D!(
                OpenGlApi.Framebuffer,
                OpenGlApi.ColorAttachment0,
                OpenGlApi.CubeMapPositiveX,
                _defaultProbeTexture,
                0);
            api.FramebufferTexture2D!(
                OpenGlApi.Framebuffer,
                OpenGlApi.DepthAttachment,
                OpenGlApi.Texture2D,
                _defaultProbeDepthTexture,
                0);
            var defaultStatus = api.CheckFramebufferStatus!(OpenGlApi.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            if (defaultStatus != OpenGlApi.FramebufferComplete)
            {
                // The region probes keep working; only the default environment fallback is lost.
                Trace.TraceWarning($"Default reflection probe unavailable: framebuffer status 0x{defaultStatus:x}.");
                DeleteDefaultProbeResources(api);
            }
        }

        private void DeleteProbeCaptureResources(OpenGlApi api)
        {
            if (_probeFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _probeFramebuffer);
            }
            for (var slot = 0; slot < _probeCubeTextures.Length; slot++)
            {
                if (_probeCubeTextures[slot] != 0)
                {
                    api.DeleteTextures(1, ref _probeCubeTextures[slot]);
                }
                _capturedProbeKeys[slot] = default;
                _probeMipReady[slot] = false;
            }
            if (_probeDepthTexture != 0)
            {
                api.DeleteTextures(1, ref _probeDepthTexture);
            }

            _probeFramebuffer = 0;
            _probeDepthTexture = 0;
            _capturedProbeCount = 0;
            DeleteDefaultProbeResources(api);
            DeleteProbeIrradianceResources(api);
        }

        private void DeleteDefaultProbeResources(OpenGlApi api)
        {
            if (_defaultProbeFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _defaultProbeFramebuffer);
            }
            if (_defaultProbeTexture != 0)
            {
                api.DeleteTextures(1, ref _defaultProbeTexture);
            }
            if (_defaultProbeDepthTexture != 0)
            {
                api.DeleteTextures(1, ref _defaultProbeDepthTexture);
            }

            _defaultProbeFramebuffer = 0;
            _defaultProbeTexture = 0;
            _defaultProbeDepthTexture = 0;
            _defaultProbeFace = 0;
            _defaultProbeTargetKey = 0;
            _defaultProbeCapturedKey = 0;
            _defaultProbeCaptured = false;
            _defaultProbeReady = false;
            _defaultProbeMipReady = false;
            _defaultProbeCapturedTimestamp = 0;
        }

        private void TryCaptureProbes(
            OpenGlApi api,
            int framebuffer,
            int pixelWidth,
            int pixelHeight,
            float drawDistance,
            IReadOnlyList<WorldReflectionProbe> probes,
            int maximumProbes = int.MaxValue)
        {
            if (api.SupportsProbeCapture == false
                || _probeFramebuffer == 0
                || _probeCubeTextures[0] == 0
                || _probeCapableProgramMissing() == true
                || _activeMesh is null)
            {
                return;
            }

            // A frozen clock schedules one canonical flexible rebuild (SetTimeFrozen) so captures are
            // deterministic; wait for that build to settle before touching the cube. In a live region
            // the flexible simulator can rebuild continuously, and requiring a completely idle mesh
            // starved probe captures entirely (live Ahern captured zero probes); allow live captures
            // across builds, accepting the small chance that moving flexible geometry differs between
            // the six faces of one refresh.
            if (_flexibleRebuildAfterFreeze == true
                || (_timeFrozen == true
                    && (_flexibleMeshBuild is { IsCompleted: false }
                        || Volatile.Read(ref _pendingFlexibleMesh) is not null)))
            {
                return;
            }

            var probeLimit = Math.Min(Math.Min(probes.Count, _probeCubeTextures.Length), maximumProbes);
            if (probeLimit == 0)
            {
                Array.Clear(_capturedProbeKeys);
                Array.Clear(_probeCaptureTargetKeys);
                Array.Clear(_probeCaptureFace);
                Array.Clear(_probeCapturedOnce);
                _capturedProbeCount = 0;
                _probeCapturesPending = 0;
                return;
            }

            var keys = _probeKeysScratch;
            // A settled environment change recaptures the static probes, matching the viewer's
            // reflection-map reset on sky/water changes; the old cubemap stays bound until the six
            // faces complete.
            var environmentRevision = Scene?.GetProbeRevision() ?? 0;
            var anyPending = false;
            var pendingSlots = 0;
            for (var slot = 0; slot < probeLimit; slot++)
            {
                keys[slot] = ProbeCaptureKey.FromProbe(probes[slot], environmentRevision);
                if (keys[slot] != _capturedProbeKeys[slot])
                {
                    anyPending = true;
                    pendingSlots++;
                }
            }

            _probeCapturesPending = pendingSlots;

            for (var slot = probeLimit; slot < _probeCubeTextures.Length; slot++)
            {
                _capturedProbeKeys[slot] = default;
                _probeCaptureTargetKeys[slot] = default;
                _probeCaptureFace[slot] = 0;
                _probeCapturedOnce[slot] = false;
            }

            if (anyPending == false)
            {
                _capturedProbeCount = probeLimit;
                return;
            }

            var size = _probeCaptureSize;
            var faceDirections = s_probeFaceDirections;
            api.BindFramebuffer(OpenGlApi.Framebuffer, _probeFramebuffer);
            api.Viewport(0, 0, size, size);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
            SetAtmosphereUniforms(api, drawDistance);
            SetLightUniforms(api, _activeMesh.Lights);
            SetSpotLightUniforms(api, _activeMesh.SpotLights);
            SetProbeUniforms(api, _activeMesh.ReflectionProbes);
            api.Uniform1i(_environmentMapCountLocation, 0);
            // A probe capture must never sample the default environment cube (self-reference while
            // recapturing stale radiance).
            api.Uniform1i(_defaultEnvironmentEnabledLocation, 0);
            api.Uniform1i(_shadowCascadeCountLocation, 0);
            api.Uniform1i(_mirrorEnabledLocation, 0);
            api.Uniform1i(_pointShadowEnabledLocation, 0);
            api.ActiveTexture(OpenGlApi.Texture0 + 12);
            api.BindTexture(OpenGlApi.Texture2D, 0);
            for (var shadowIndex = 0; shadowIndex < _spotShadowEnabledLocations.Length; shadowIndex++)
            {
                api.Uniform1f(_spotShadowEnabledLocations[shadowIndex], 0);
            }

            for (var slot = 0; slot < probeLimit; slot++)
            {
                var key = keys[slot];
                if (_capturedProbeKeys[slot] == key)
                {
                    continue;
                }

                if (_probeCaptureTargetKeys[slot] != key)
                {
                    // New probe state: restart from face 0 and keep the previous cubemap bound until
                    // the sixth face completes, so the reflection is stale rather than missing. Its
                    // mip chain no longer matches the faces being replaced, so sample level 0 until
                    // the new chain is generated.
                    _probeCaptureTargetKeys[slot] = key;
                    _probeCaptureFace[slot] = 0;
                    _probeMipReady[slot] = false;
                }

                var face = _probeCaptureFace[slot];
                if (CaptureProbeFace(api, _probeCubeTextures[slot], probes[slot].Position, faceDirections[face], drawDistance, face) == false)
                {
                    _probeCaptureTargetKeys[slot] = default;
                    _probeCaptureFace[slot] = 0;
                    _probeCapturedOnce[slot] = false;
                    break;
                }

                face++;
                if (face >= faceDirections.Length)
                {
                    _capturedProbeKeys[slot] = key;
                    _probeCaptureTargetKeys[slot] = default;
                    _probeCaptureFace[slot] = 0;
                    _probeCapturedOnce[slot] = true;
                    if (api.GenerateMipmap is { } generateMipmap)
                    {
                        // Radiance mips for roughness sampling. The framebuffer still references the
                        // cubemap, so detach it (bind framebuffer 0) before generating, then restore
                        // the probe target for the next slot's face captures.
                        api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
                        api.BindTexture(OpenGlApi.CubeMap, _probeCubeTextures[slot]);
                        generateMipmap(OpenGlApi.CubeMap);
                        _probeMipReady[slot] = true;
                        // Replace the smallest mips with cosine-convolved irradiance (the world shader
                        // is at its sampler budget; ambient samples the chain's blurred end).
                        UpdateProbeIrradiance(api, _probeCubeTextures[slot], size);
                        api.BindFramebuffer(OpenGlApi.Framebuffer, _probeFramebuffer);
                    }
                }
                else
                {
                    _probeCaptureFace[slot] = face;
                }
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, pixelWidth, pixelHeight);
            var capturedSlots = 0;
            var stillPending = 0;
            for (var slot = 0; slot < probeLimit; slot++)
            {
                if (_probeCapturedOnce[slot] == true)
                {
                    capturedSlots++;
                }

                if (_capturedProbeKeys[slot] != keys[slot])
                {
                    stillPending++;
                }
            }

            _capturedProbeCount = capturedSlots;
            _probeCapturesPending = stillPending;
        }

        /// <summary>
        /// Captures one face per frame of the camera-following default reflection probe
        /// (<c>LLReflectionMapManager</c>'s <c>mDefaultProbe</c>), 64 m above the render camera at 64².
        /// The official refreshes it every ~2 s; this port recaptures when the camera crosses a 16 m
        /// origin cell or the environment changes, which keeps the added scene passes negligible. The
        /// cube is the environment/ambient fallback only while no region probe cube is bound, so it
        /// never competes with the region probes' environment maps.
        /// </summary>
        private void TryCaptureDefaultProbe(
            OpenGlApi api,
            int framebuffer,
            int pixelWidth,
            int pixelHeight,
            float drawDistance,
            Vector3 cameraPosition)
        {
            if (api.SupportsProbeCapture == false
                || _defaultProbeFramebuffer == 0
                || _defaultProbeTexture == 0
                || _probeCapableProgramMissing() == true
                || _activeMesh is null
                || QualityLevel < 1)
            {
                return;
            }

            // Same guard as the region probes: deterministic after a frozen-clock rebuild, but live
            // captures are allowed across the continuously rebuilding flexible mesh.
            if (_flexibleRebuildAfterFreeze == true
                || (_timeFrozen == true
                    && (_flexibleMeshBuild is { IsCompleted: false }
                        || Volatile.Read(ref _pendingFlexibleMesh) is not null)))
            {
                return;
            }

            var probePosition = cameraPosition + new Vector3(0f, DefaultProbeHeight, 0f);
            var environmentRevision = Scene?.GetProbeRevision() ?? 0;
            var bucketX = (int)MathF.Floor(probePosition.X / DefaultProbePositionBucketSize);
            var bucketY = (int)MathF.Floor(probePosition.Y / DefaultProbePositionBucketSize);
            var bucketZ = (int)MathF.Floor(probePosition.Z / DefaultProbePositionBucketSize);
            var key = HashCode.Combine(bucketX, bucketY, bucketZ, environmentRevision);
            if (_defaultProbeCaptured == true
                && _defaultProbeCapturedKey == key
                && _defaultProbeCapturedTimestamp != 0
                && Stopwatch.GetElapsedTime(_defaultProbeCapturedTimestamp).TotalSeconds < DefaultProbeRefreshSeconds)
            {
                return;
            }

            if (_defaultProbeTargetKey != key)
            {
                _defaultProbeTargetKey = key;
                _defaultProbeFace = 0;
                _defaultProbeMipReady = false;
            }

            var size = DefaultProbeSize;
            api.BindFramebuffer(OpenGlApi.Framebuffer, _defaultProbeFramebuffer);
            api.Viewport(0, 0, size, size);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
            SetAtmosphereUniforms(api, drawDistance);
            SetLightUniforms(api, _activeMesh.Lights);
            SetSpotLightUniforms(api, _activeMesh.SpotLights);
            SetProbeUniforms(api, _activeMesh.ReflectionProbes);
            api.Uniform1i(_environmentMapCountLocation, 0);
            // Never sample the default cube while a face of it is being rendered.
            api.Uniform1i(_defaultEnvironmentEnabledLocation, 0);
            api.Uniform1i(_shadowCascadeCountLocation, 0);
            api.Uniform1i(_mirrorEnabledLocation, 0);
            api.Uniform1i(_pointShadowEnabledLocation, 0);
            api.ActiveTexture(OpenGlApi.Texture0 + 12);
            api.BindTexture(OpenGlApi.Texture2D, 0);
            for (var shadowIndex = 0; shadowIndex < _spotShadowEnabledLocations.Length; shadowIndex++)
            {
                api.Uniform1f(_spotShadowEnabledLocations[shadowIndex], 0);
            }

            var face = _defaultProbeFace;
            if (CaptureProbeFace(api, _defaultProbeTexture, probePosition, s_probeFaceDirections[face], drawDistance, face) == false)
            {
                _defaultProbeTargetKey = 0;
                _defaultProbeFace = 0;
                _defaultProbeCaptured = false;
                _defaultProbeMipReady = false;
            }
            else
            {
                _defaultProbeCaptureCount++;
                face++;
                if (face >= s_probeFaceDirections.Length)
                {
                    _defaultProbeCapturedKey = key;
                    _defaultProbeCaptured = true;
                    _defaultProbeCapturedTimestamp = Stopwatch.GetTimestamp();
                    _defaultProbeFace = 0;
                    if (api.GenerateMipmap is { } generateMipmap)
                    {
                        // The framebuffer still references the cube; detach before generating, as the
                        // region probe capture does.
                        api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
                        api.BindTexture(OpenGlApi.CubeMap, _defaultProbeTexture);
                        generateMipmap(OpenGlApi.CubeMap);
                        _defaultProbeMipReady = true;
                        UpdateProbeIrradiance(api, _defaultProbeTexture, DefaultProbeSize);
                    }
                    else
                    {
                        _defaultProbeMipReady = false;
                    }

                    _defaultProbeReady = true;
                    DiagnosticsHub.Record("renderer", "Default reflection probe captured.", new
                    {
                        position = new[] { probePosition.X, probePosition.Y, probePosition.Z },
                        size = DefaultProbeSize,
                        captures = _defaultProbeCaptureCount,
                    });
                }
                else
                {
                    _defaultProbeFace = face;
                }
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, pixelWidth, pixelHeight);
        }

        private bool CaptureProbeFace(
            OpenGlApi api,
            uint cubeTexture,
            Vector3 probePosition,
            (Vector3 Direction, Vector3 Up) faceDirection,
            float drawDistance,
            int face)
        {
            api.FramebufferTexture2D!(
                OpenGlApi.Framebuffer,
                OpenGlApi.ColorAttachment0,
                OpenGlApi.CubeMapPositiveX + (uint)face,
                cubeTexture,
                0);
            if (api.CheckFramebufferStatus!(OpenGlApi.Framebuffer) != OpenGlApi.FramebufferComplete)
            {
                Trace.TraceWarning("Reflection-probe cubemap capture failed a framebuffer completeness check.");
                return false;
            }

            api.ClearColor(0.58f, 0.72f, 0.86f, 1);
            api.DepthMask(true);
            api.Clear(OpenGlApi.ColorBufferBit | OpenGlApi.DepthBufferBit);
            var (direction, up) = faceDirection;
            api.Uniform3f(_cameraPositionLocation, probePosition.X, probePosition.Y, probePosition.Z);
            var view = Matrix4x4.CreateLookAt(probePosition, probePosition + direction, up);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2f, 1, 0.1f, drawDistance + 64f);
            var probeViewProjection = view * projection;
            api.UniformMatrix4fv(_viewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(probeViewProjection));
            DrawSceneBatches(api, probePosition, direction, probeViewProjection);
            return true;
        }

        private void UpdateMirrorReflection(
            OpenGlApi api,
            int framebuffer,
            int pixelWidth,
            int pixelHeight,
            Vector3 eyePosition,
            Vector3 focusPosition,
            Vector3 cameraUp,
            float drawDistance,
            IReadOnlyList<WorldReflectionProbe> probes)
        {
            WorldReflectionProbe? selected = null;
            var nearest = float.MaxValue;
            foreach (var probe in probes)
            {
                if (probe.IsMirror == false)
                {
                    continue;
                }

                var distance = Vector3.DistanceSquared(probe.Position, eyePosition);
                if (distance < nearest)
                {
                    nearest = distance;
                    selected = probe;
                }
            }

            if (selected is not { } mirrorProbe || _mirrorReady == false || _activeMesh is null)
            {
                _mirrorCaptured = false;
                _mirrorProbe = null;
                return;
            }

            if ((_mirrorFrameCounter++ % 3) != 0 && _mirrorCaptured == true)
            {
                return;
            }

            var normal = mirrorProbe.AxisZ;
            if (normal.LengthSquared() < 0.000001f || float.IsFinite(normal.LengthSquared()) == false)
            {
                normal = Vector3.UnitY;
            }

            var reflectedEye = ReflectAcrossPlane(eyePosition, mirrorProbe.Position, normal);
            var reflectedFocus = ReflectAcrossPlane(focusPosition, mirrorProbe.Position, normal);
            if (Vector3.DistanceSquared(reflectedEye, reflectedFocus) < 0.000001f)
            {
                _mirrorCaptured = false;
                _mirrorProbe = null;
                return;
            }

            var viewDirection = Vector3.Normalize(reflectedFocus - reflectedEye);
            // Reflect the camera's up axis so a rolled camera produces a rolled reflection.
            if (cameraUp.LengthSquared() < 0.0001f)
            {
                cameraUp = Vector3.UnitY;
            }

            var up = cameraUp - 2f * Vector3.Dot(cameraUp, normal) * normal;
            if (up.LengthSquared() < 0.0001f || MathF.Abs(Vector3.Dot(Vector3.Normalize(up), viewDirection)) > 0.98f)
            {
                up = MathF.Abs(viewDirection.Y) > 0.9f ? Vector3.UnitZ : Vector3.UnitY;
            }

            var view = Matrix4x4.CreateLookAt(reflectedEye, reflectedFocus, Vector3.Normalize(up));
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(
                _currentFieldOfView,
                pixelWidth / (float)Math.Max(1, pixelHeight),
                0.1f,
                drawDistance + 64f);
            var viewProjection = view * projection;

            api.BindFramebuffer(OpenGlApi.Framebuffer, _mirrorFramebuffer);
            api.Viewport(0, 0, MirrorMapSize, MirrorMapSize);
            api.ClearColor(0.42f, 0.62f, 0.82f, 1f);
            api.DepthMask(true);
            api.Clear(OpenGlApi.ColorBufferBit | OpenGlApi.DepthBufferBit);
            DrawSky(
                api,
                reflectedEye,
                reflectedFocus,
                Vector3.Normalize(up),
                pixelWidth / (float)Math.Max(1, pixelHeight),
                _currentFieldOfView);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
            api.UniformMatrix4fv(_viewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.Uniform3f(_cameraPositionLocation, reflectedEye.X, reflectedEye.Y, reflectedEye.Z);
            SetAtmosphereUniforms(api, drawDistance);
            api.Uniform1i(_mirrorEnabledLocation, 0);
            api.ActiveTexture(OpenGlApi.Texture0 + 12);
            api.BindTexture(OpenGlApi.Texture2D, 0);
            SetLightUniforms(api, _activeMesh.Lights);
            SetSpotLightUniforms(api, _activeMesh.SpotLights);
            SetProbeUniforms(api, _activeMesh.ReflectionProbes);
            SetEnvironmentMaps(api);
            SetShadowUniforms(api);
            SetSpotShadowUniforms(api);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthMask(true);
            SetCullFace(api, false);
            api.Disable(OpenGlApi.Blend);
            var frustum = WorldFrustum.FromViewProjection(viewProjection);
            DrawSceneBatches(api, reflectedEye, viewDirection, viewProjection, frustum, mirrorProbe);

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, pixelWidth, pixelHeight);
            SetCullFace(api, true);
            api.SetCullFace(OpenGlApi.Back);
            api.Disable(OpenGlApi.Blend);
            api.DepthMask(true);
            _mirrorProbe = mirrorProbe;
            _mirrorViewProjection = viewProjection;
            _mirrorCaptured = true;
        }

        private static bool IsPowerOfTwo(int value)
        {
            return value > 0 && (value & (value - 1)) == 0;
        }

        private static Vector3 ReflectAcrossPlane(Vector3 point, Vector3 planePoint, Vector3 normal)
        {
            return point - 2f * Vector3.Dot(point - planePoint, normal) * normal;
        }

        private static bool IsInsideMirrorVolume(Vector3 position, WorldReflectionProbe probe)
        {
            var delta = position - probe.Position;
            var local = new Vector3(
                Vector3.Dot(delta, probe.AxisX),
                Vector3.Dot(delta, probe.AxisY),
                Vector3.Dot(delta, probe.AxisZ));
            if (probe.IsBox == true)
            {
                return MathF.Abs(local.X) <= probe.Extents.X * 1.05f
                    && MathF.Abs(local.Y) <= probe.Extents.Y * 1.05f
                    && MathF.Abs(local.Z) <= probe.Extents.Z * 1.05f;
            }

            var distance = probe.ClipDistance > 0 ? probe.ClipDistance : 32f;
            return local.LengthSquared() <= distance * distance;
        }

        private void SetMirrorUniforms(OpenGlApi api)
        {
            var enabled = QualityLevel >= 2 && _mirrorReady == true && _mirrorCaptured == true && _mirrorProbe is not null;
            api.ActiveTexture(OpenGlApi.Texture0 + 12);
            api.BindTexture(OpenGlApi.Texture2D, enabled ? _mirrorColorTexture : 0);
            api.Uniform1i(_mirrorTextureLocation, 12);
            api.Uniform1i(_mirrorEnabledLocation, enabled ? 1 : 0);
            if (enabled == false || _mirrorProbe is not { } mirrorProbe)
            {
                return;
            }

            api.UniformMatrix4fv(_mirrorViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(_mirrorViewProjection));
            api.Uniform3f(_mirrorPositionLocation, mirrorProbe.Position.X, mirrorProbe.Position.Y, mirrorProbe.Position.Z);
            api.Uniform3f(_mirrorAxisXLocation, mirrorProbe.AxisX.X, mirrorProbe.AxisX.Y, mirrorProbe.AxisX.Z);
            api.Uniform3f(_mirrorAxisYLocation, mirrorProbe.AxisY.X, mirrorProbe.AxisY.Y, mirrorProbe.AxisY.Z);
            api.Uniform3f(_mirrorAxisZLocation, mirrorProbe.AxisZ.X, mirrorProbe.AxisZ.Y, mirrorProbe.AxisZ.Z);
            api.Uniform4f(
                _mirrorBoxLocation,
                mirrorProbe.Extents.X + 0.05f,
                mirrorProbe.Extents.Y + 0.05f,
                MathF.Max(mirrorProbe.Extents.Z, 0.75f),
                mirrorProbe.IsBox ? 1 : 0);
            api.Uniform4f(_mirrorParamsLocation, 1, mirrorProbe.ClipDistance, 0, 0);
        }

        private bool _probeCapableProgramMissing()
        {
            return _environmentMapLocations[0] < 0 || _environmentMapLocations[1] < 0 || _environmentMapCountLocation < 0;
        }

        private void SetAtmosphereUniforms(OpenGlApi api, float drawDistance)
        {
            api.Uniform1f(_timeLocation, _shaderTimeSeconds);
            api.Uniform1f(_shadowDebugLocation, _debugShadowEnabled ? 1f : 0f);
            // Water fog applies whenever the region has a water plane, from either side. The world-space
            // plane (normal up, w = -height) is turned into the official camera-relative plane by the
            // shader; a waterless region uses a sentinel height below every fragment so nothing is
            // treated as submerged. The density follows LLSettingsWater::getModifiedWaterFogDensity.
            var waterHeight = WaterHeight ?? -1.0e9f;
            api.Uniform1f(_waterFogEnabledLocation, _waterFogEnabled ? 1 : 0);
            api.Uniform4f(_waterPlaneLocation, 0, 1, 0, -waterHeight);
            api.Uniform3f(_waterFogColorLocation, _environmentWaterFogColor.X, _environmentWaterFogColor.Y, _environmentWaterFogColor.Z);
            var waterFogDensity = WorldEnvironment.GetModifiedWaterFogDensity(
                _environmentWaterFogDensity,
                _environmentWaterFogMod,
                _underwater);
            api.Uniform1f(_waterFogDensityLocation, MathF.Max(0f, waterFogDensity));
            api.Uniform1f(_waterFogKSLocation, 1f / MathF.Max(_environmentLightDirection.Y, 0.3f));
            if (_underwater)
            {
                // The water track's fog color/density: visibility drops to a few metres and the view
                // takes the water tint, as LLVOSky/LLVOWater apply underwater fog. Submerged geometry
                // uses the official water fog above; this legacy branch covers above-water fragments
                // seen from under the surface.
                api.Uniform3f(_fogColorLocation, _environmentWaterColor.X, _environmentWaterColor.Y, _environmentWaterColor.Z);
                api.Uniform1f(_fogDensityLocation, Math.Clamp(0.02f * _environmentWaterFogDensity, 0.02f, 0.4f));
                api.Uniform1f(_atmosFogEnabledLocation, 0);
                return;
            }

            api.Uniform3f(_fogColorLocation, _environmentHorizonColor.X, _environmentHorizonColor.Y, _environmentHorizonColor.Z);
            api.Uniform1f(_fogDensityLocation, 1.6f / (drawDistance + 32f));
            var lighting = _environmentLighting;
            if (lighting is null || _atmosFogEnabled == false)
            {
                // No resolved sky (fixture, region transition) or the diagnostics A/B turned the
                // atmospheric model off: keep the legacy square-exponential fog.
                api.Uniform1f(_atmosFogEnabledLocation, 0);
                return;
            }

            // EEP atmospheric fog (atmosphericsFuncs.glsl calcAtmosphericVars). The raw legacy_haze
            // coefficients are uploaded; the fragment shader applies attenuation and the sun-ward
            // additive haze glow per pixel.
            api.Uniform1f(_atmosFogEnabledLocation, 1);
            api.Uniform3f(_atmosBlueDensityLocation, lighting.AtmosphereBlueDensity.X, lighting.AtmosphereBlueDensity.Y, lighting.AtmosphereBlueDensity.Z);
            api.Uniform3f(_atmosBlueHorizonLocation, lighting.AtmosphereBlueHorizon.X, lighting.AtmosphereBlueHorizon.Y, lighting.AtmosphereBlueHorizon.Z);
            api.Uniform1f(_atmosHazeDensityLocation, lighting.AtmosphereHazeDensity);
            api.Uniform1f(_atmosHazeHorizonLocation, lighting.AtmosphereHazeHorizon);
            api.Uniform1f(_atmosDensityMultiplierLocation, lighting.AtmosphereDensityMultiplier);
            api.Uniform1f(_atmosDistanceMultiplierLocation, lighting.AtmosphereDistanceMultiplier);
            api.Uniform1f(_atmosMaxYLocation, lighting.AtmosphereMaxY);
            api.Uniform3f(_atmosGlowLocation, lighting.AtmosphereGlow.X, lighting.AtmosphereGlow.Y, lighting.AtmosphereGlow.Z);
            api.Uniform3f(_atmosAmbientLocation, lighting.AtmosphereAmbient.X, lighting.AtmosphereAmbient.Y, lighting.AtmosphereAmbient.Z);
            api.Uniform3f(_atmosSunlightLocation, lighting.AtmosphereSunlight.X, lighting.AtmosphereSunlight.Y, lighting.AtmosphereSunlight.Z);
            api.Uniform1f(_atmosSunGlowFactorLocation, lighting.AtmosphereSunGlowFactor);
            api.Uniform1f(_atmosCloudShadowLocation, lighting.AtmosphereCloudShadow);
        }

        private void SetEnvironmentMaps(OpenGlApi api)
        {
            var environmentMapCount = _debugDisableEnvironmentMaps ? 0 : _capturedProbeCount;
            for (var slot = 0; slot < _environmentMapLocations.Length; slot++)
            {
                api.ActiveTexture(OpenGlApi.Texture0 + (uint)(8 + slot));
                api.BindTexture(OpenGlApi.CubeMap, slot < environmentMapCount ? _probeCubeTextures[slot] : 0);
                api.Uniform1i(_environmentMapLocations[slot], 8 + slot);
            }
            api.Uniform1i(_environmentMapCountLocation, environmentMapCount);
            var environmentMaxLod = 0f;
            if (environmentMapCount > 0)
            {
                var mipReady = api.GenerateMipmap is not null;
                for (var slot = 0; slot < environmentMapCount && mipReady; slot++)
                {
                    mipReady = _probeMipReady[slot];
                }

                if (mipReady)
                {
                    environmentMaxLod = MathF.Log2(_probeCaptureSize);
                }
            }

            api.Uniform1f(_environmentMaxLodLocation, environmentMaxLod);
            // Camera-following default probe: sampled only while no region probe cube is bound. It
            // reuses uEnvironmentMap0's texture unit (8), which the loop above left free because the
            // count is zero, so no extra sampler is added to the 16-sampler ES 3.0 budget. A stale
            // default cube stays bound while it recaptures; the enabled flag only turns on after the
            // first complete capture.
            var defaultEnvironment = environmentMapCount == 0
                && _defaultProbeEnabled
                && _debugDisableEnvironmentMaps == false
                && _defaultProbeReady == true
                && _defaultProbeTexture != 0;
            if (defaultEnvironment)
            {
                api.ActiveTexture(OpenGlApi.Texture0 + 8);
                api.BindTexture(OpenGlApi.CubeMap, _defaultProbeTexture);
            }

            api.Uniform1i(_defaultEnvironmentEnabledLocation, defaultEnvironment ? 1 : 0);
            api.Uniform1f(
                _defaultEnvironmentMaxLodLocation,
                defaultEnvironment && _defaultProbeMipReady ? MathF.Log2(DefaultProbeSize) : 0f);
            api.Uniform3f(_worldSunDirectionLocation, _environmentLightDirection.X, _environmentLightDirection.Y, _environmentLightDirection.Z);
            api.Uniform3f(_worldSunColorLocation, _environmentLightColor.X, _environmentLightColor.Y, _environmentLightColor.Z);
            api.Uniform3f(_worldSkyHorizonLocation, _environmentHorizonColor.X, _environmentHorizonColor.Y, _environmentHorizonColor.Z);
            api.Uniform3f(_worldSkyZenithLocation, _environmentZenithColor.X, _environmentZenithColor.Y, _environmentZenithColor.Z);
            api.Uniform1f(_ambientScaleLocation, _environmentAmbientScale);
            api.Uniform3f(_waterColorLocation, _environmentWaterColor.X, _environmentWaterColor.Y, _environmentWaterColor.Z);
            api.Uniform1f(_waterFresnelModelLocation, _waterFresnelOfficial ? 1f : 0f);
            api.Uniform1f(_waterFresnelScaleLocation, _environmentWaterFresnelScale);
            api.Uniform1f(_waterFresnelOffsetLocation, _environmentWaterFresnelOffset);
            var waterNormalResident = _environmentWaterNormalTextureId != Guid.Empty
                && _gpuTextures.ContainsKey(_environmentWaterNormalTextureId);
            api.Uniform1i(_waterNormalTexturedLocation, waterNormalResident ? 1 : 0);
            // lldrawpoolwater.cpp:283-290: scale_below while the camera is under the surface.
            api.Uniform1f(
                _waterRefractionScaleLocation,
                _underwater ? _environmentWaterRefractionScaleBelow : _environmentWaterRefractionScale);
        }

        private void DrawSky(OpenGlApi api, Vector3 eye, Vector3 target, Vector3 upAxis, float aspect, float verticalFov)
        {
            if (_skyProgram == 0)
            {
                return;
            }

            var forward = target - eye;
            if (forward.LengthSquared() < 0.000001f)
            {
                forward = Vector3.UnitX;
            }

            forward = Vector3.Normalize(forward);
            if (upAxis.LengthSquared() < 0.0001f)
            {
                upAxis = Vector3.UnitY;
            }

            // The camera up axis carries the roll, so a rolled view rolls the sky with it.
            var right = Vector3.Cross(forward, upAxis);
            if (right.LengthSquared() < 0.0001f)
            {
                right = Vector3.Cross(forward, Vector3.UnitZ);
            }

            right = Vector3.Normalize(right);
            var up = Vector3.Normalize(Vector3.Cross(right, forward));
            var tanHalfFov = MathF.Tan(verticalFov * 0.5f);
            api.UseProgram(_skyProgram);
            api.Uniform1i(_skyHdrSceneLocation, _hdrSceneActive ? 1 : 0);
            // Cloud layer: sample the region's authored cloud_id map when it has finished uploading;
            // until then (or below water) the fragment shader falls back to procedural noise.
            var cloudResident = false;
            var cloudHandle = 0u;
            if (!_underwater
                && _environmentCloudTextureId != Guid.Empty
                && _gpuTextures.TryGetValue(_environmentCloudTextureId, out var cloudTexture))
            {
                cloudResident = true;
                cloudHandle = cloudTexture.Handle;
            }

            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, cloudHandle);
            api.Uniform1i(_skyCloudTextureLocation, 0);
            api.Uniform1i(_skyCloudTexturedLocation, cloudResident ? 1 : 0);
            api.Uniform3f(_skyCloudColorLocation, _environmentCloudColor.X, _environmentCloudColor.Y, _environmentCloudColor.Z);
            // The shader treats a scale below 0.001 as "no cloud layer"; underwater suppresses it.
            api.Uniform1f(_skyCloudScaleLocation, _underwater ? 0f : _environmentCloudScale);
            api.Uniform4f(
                _skyCloudPosDensity1Location,
                _environmentCloudPosDensity1.X,
                _environmentCloudPosDensity1.Y,
                _environmentCloudPosDensity1.Z,
                _environmentCloudPosDensity1.W);
            api.Uniform4f(
                _skyCloudPosDensity2Location,
                _environmentCloudPosDensity2.X,
                _environmentCloudPosDensity2.Y,
                _environmentCloudPosDensity2.Z,
                _environmentCloudPosDensity2.W);
            api.Uniform2f(_skyCloudScrollRateLocation, _environmentCloudScrollRate.X, _environmentCloudScrollRate.Y);
            api.Uniform1f(_skyCloudVarianceLocation, _environmentCloudVariance);
            api.Uniform1f(_skyCloudShadowLocation, _environmentCloudShadow);
            api.Uniform1i(_skyCloudModelLocation, _cloudModelMode);
            var moonResident = false;
            var moonHandle = 0u;
            if (!_underwater
                && _environmentMoonTextureId != Guid.Empty
                && _gpuTextures.TryGetValue(_environmentMoonTextureId, out var moonTexture))
            {
                moonResident = true;
                moonHandle = moonTexture.Handle;
            }

            api.ActiveTexture(OpenGlApi.Texture0 + 1);
            api.BindTexture(OpenGlApi.Texture2D, moonHandle);
            api.Uniform1i(_skyMoonTextureLocation, 1);
            api.Uniform1i(_skyMoonTexturedLocation, moonResident ? 1 : 0);
            var sunTextureResident = false;
            var sunTextureHandle = 0u;
            if (!_underwater
                && _environmentSunTextureId != Guid.Empty
                && _gpuTextures.TryGetValue(_environmentSunTextureId, out var sunTexture))
            {
                sunTextureResident = true;
                sunTextureHandle = sunTexture.Handle;
            }

            api.ActiveTexture(OpenGlApi.Texture0 + 4);
            api.BindTexture(OpenGlApi.Texture2D, sunTextureHandle);
            api.Uniform1i(_skySunTextureLocation, 4);
            api.Uniform1i(_skySunTexturedLocation, sunTextureResident ? 1 : 0);
            var rainbowResident = false;
            var rainbowHandle = 0u;
            if (!_underwater
                && _environmentRainbowTextureId != Guid.Empty
                && _gpuTextures.TryGetValue(_environmentRainbowTextureId, out var rainbowTexture))
            {
                rainbowResident = true;
                rainbowHandle = rainbowTexture.Handle;
            }

            api.ActiveTexture(OpenGlApi.Texture0 + 2);
            api.BindTexture(OpenGlApi.Texture2D, rainbowHandle);
            api.Uniform1i(_skyRainbowTextureLocation, 2);
            api.Uniform1i(_skyRainbowTexturedLocation, rainbowResident ? 1 : 0);
            var haloResident = false;
            var haloHandle = 0u;
            if (!_underwater
                && _environmentHaloTextureId != Guid.Empty
                && _gpuTextures.TryGetValue(_environmentHaloTextureId, out var haloTexture))
            {
                haloResident = true;
                haloHandle = haloTexture.Handle;
            }

            api.ActiveTexture(OpenGlApi.Texture0 + 3);
            api.BindTexture(OpenGlApi.Texture2D, haloHandle);
            api.Uniform1i(_skyHaloTextureLocation, 3);
            api.Uniform1i(_skyHaloTexturedLocation, haloResident ? 1 : 0);
            api.Uniform1f(_skyMoistureLevelLocation, _underwater ? 0f : _environmentMoistureLevel);
            api.Uniform1f(_skyIceLevelLocation, _underwater ? 0f : _environmentIceLevel);
            api.Uniform1f(_skyDropletRadiusLocation, _environmentDropletRadius);
            // Raw legacy_haze coefficients for the per-fragment skyF.glsl atmosphere A/B. Without a
            // resolved environment the official default sky's values apply (llsettingssky.cpp:1226-1232:
            // blue_density/blue_horizon/haze/haze_horizon/density_multiplier/ambient, max_y 1605 and
            // glow (5, 0.001, -0.4799)); zeroing them turns the cloudsF density model black.
            var atmosphereLighting = _environmentLighting;
            var blueDensity = atmosphereLighting?.AtmosphereBlueDensity ?? new Vector3(0.2447f, 0.4487f, 0.7599f);
            var blueHorizon = atmosphereLighting?.AtmosphereBlueHorizon ?? new Vector3(0.4954f, 0.4954f, 0.6399f);
            var atmosphereGlow = atmosphereLighting?.AtmosphereGlow ?? new Vector3(5f, 0.001f, -0.4799f);
            var atmosphereAmbient = atmosphereLighting?.AtmosphereAmbient ?? new Vector3(0.25f);
            var atmosphereSunlight = atmosphereLighting?.AtmosphereSunlight ?? new Vector3(0.7342f, 0.7815f, 0.8999f);
            api.Uniform3f(_skyAtmosphereBlueDensityLocation, blueDensity.X, blueDensity.Y, blueDensity.Z);
            api.Uniform3f(_skyAtmosphereBlueHorizonLocation, blueHorizon.X, blueHorizon.Y, blueHorizon.Z);
            api.Uniform1f(_skyAtmosphereHazeDensityLocation, atmosphereLighting?.AtmosphereHazeDensity ?? 0.7f);
            api.Uniform1f(_skyAtmosphereHazeHorizonLocation, atmosphereLighting?.AtmosphereHazeHorizon ?? 0.19f);
            api.Uniform1f(_skyAtmosphereDensityMultiplierLocation, atmosphereLighting?.AtmosphereDensityMultiplier ?? 0.0001f);
            api.Uniform1f(_skyAtmosphereMaxYLocation, atmosphereLighting?.AtmosphereMaxY ?? 1605f);
            api.Uniform3f(_skyAtmosphereGlowLocation, atmosphereGlow.X, atmosphereGlow.Y, atmosphereGlow.Z);
            api.Uniform3f(_skyAtmosphereAmbientLocation, atmosphereAmbient.X, atmosphereAmbient.Y, atmosphereAmbient.Z);
            api.Uniform3f(_skyAtmosphereSunlightLocation, atmosphereSunlight.X, atmosphereSunlight.Y, atmosphereSunlight.Z);
            api.Uniform1f(_skyAtmosphereSunGlowFactorLocation, atmosphereLighting?.AtmosphereSunGlowFactor ?? 1f);
            api.Uniform1f(_skyAtmosphereCloudShadowLocation, atmosphereLighting?.AtmosphereCloudShadow ?? _environmentCloudShadow);
            api.Uniform1f(_skyAtmosphereExposureLocation, _atmosphereGradientExposure);
            api.ActiveTexture(OpenGlApi.Texture0);
            if (_underwater)
            {
                // Below the water plane: a flat water-tinted "sky" (the surface seen from below), no
                // sun/moon disc, stars or clouds.
                api.Uniform1f(_skyAtmosphereGradientLocation, 0f);
                api.Uniform3f(_skyHorizonColorLocation, _environmentWaterColor.X, _environmentWaterColor.Y, _environmentWaterColor.Z);
                api.Uniform3f(_skySunHorizonColorLocation, _environmentWaterColor.X, _environmentWaterColor.Y, _environmentWaterColor.Z);
                api.Uniform3f(_skyZenithColorLocation, _environmentWaterColor.X, _environmentWaterColor.Y, _environmentWaterColor.Z);
                api.Uniform3f(_skyAtmosphereHorizonColorLocation, _environmentWaterColor.X, _environmentWaterColor.Y, _environmentWaterColor.Z);
                api.Uniform3f(_skyAtmosphereSunHorizonColorLocation, _environmentWaterColor.X, _environmentWaterColor.Y, _environmentWaterColor.Z);
                api.Uniform3f(_skyAtmosphereZenithColorLocation, _environmentWaterColor.X, _environmentWaterColor.Y, _environmentWaterColor.Z);
                api.Uniform3f(_skySunColorLocation, 0f, 0f, 0f);
                api.Uniform3f(_skyMoonColorLocation, 0f, 0f, 0f);
                api.Uniform1f(_skyBrightnessLocation, 0f);
                api.Uniform1f(_skyStarBrightnessLocation, 0f);
            }
            else
            {
                api.Uniform1f(_skyAtmosphereGradientLocation, _atmosphereGradientEnabled ? 1f : 0f);
                api.Uniform3f(_skyHorizonColorLocation, _environmentHorizonColor.X, _environmentHorizonColor.Y, _environmentHorizonColor.Z);
                api.Uniform3f(_skySunHorizonColorLocation, _environmentSunHorizonColor.X, _environmentSunHorizonColor.Y, _environmentSunHorizonColor.Z);
                api.Uniform3f(_skyZenithColorLocation, _environmentZenithColor.X, _environmentZenithColor.Y, _environmentZenithColor.Z);
                api.Uniform3f(_skyAtmosphereHorizonColorLocation, _environmentAtmosphereHorizonColor.X, _environmentAtmosphereHorizonColor.Y, _environmentAtmosphereHorizonColor.Z);
                api.Uniform3f(_skyAtmosphereSunHorizonColorLocation, _environmentAtmosphereSunHorizonColor.X, _environmentAtmosphereSunHorizonColor.Y, _environmentAtmosphereSunHorizonColor.Z);
                api.Uniform3f(_skyAtmosphereZenithColorLocation, _environmentAtmosphereZenithColor.X, _environmentAtmosphereZenithColor.Y, _environmentAtmosphereZenithColor.Z);
                api.Uniform3f(_skySunColorLocation, _environmentSunDiscColor.X, _environmentSunDiscColor.Y, _environmentSunDiscColor.Z);
                api.Uniform3f(_skyMoonColorLocation, _environmentMoonDiscColor.X, _environmentMoonDiscColor.Y, _environmentMoonDiscColor.Z);
                api.Uniform1f(_skyBrightnessLocation, 0.22f + 0.78f * _environmentDaylight);
                api.Uniform1f(_skyStarBrightnessLocation, _environmentStarBrightness);
            }

            api.Uniform3f(_skySunDirectionLocation, _environmentSunDirection.X, _environmentSunDirection.Y, _environmentSunDirection.Z);
            api.Uniform3f(_skyMoonDirectionLocation, _environmentMoonDirection.X, _environmentMoonDirection.Y, _environmentMoonDirection.Z);
            // Heavenly-body disc angular radii: 0.1 * scale * diskRadius with diskRadius 0.5/0.45
            // (llvosky.cpp:72-73,1134-1135); sun_scale/moon_scale default to 1.
            api.Uniform1f(_skySunDiscRadiusLocation, 0.05f * MathF.Max(0f, _environmentLighting?.SunScale ?? 1f));
            api.Uniform1f(_skyMoonDiscRadiusLocation, 0.045f * MathF.Max(0f, _environmentLighting?.MoonScale ?? 1f));
            // The sky shares the frame's shader clock so freezeTime also stops cloud drift, star
            // twinkle and the procedural noise (otherwise a "frozen" capture still moves the sky).
            api.Uniform1f(_skyTimeLocation, _shaderTimeSeconds);
            api.Uniform3f(_skyRightLocation, right.X, right.Y, right.Z);
            api.Uniform3f(_skyUpLocation, up.X, up.Y, up.Z);
            api.Uniform3f(_skyForwardLocation, forward.X, forward.Y, forward.Z);
            api.Uniform1f(_skyTanHalfFovLocation, tanHalfFov);
            api.Uniform1f(_skyAspectLocation, aspect);
            api.BindVertexArray(_skyVertexArray);
            api.Disable(OpenGlApi.DepthTest);
            api.DepthMask(false);
            SetCullFace(api, false);
            api.Disable(OpenGlApi.Blend);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            api.DepthMask(true);
            api.Enable(OpenGlApi.DepthTest);
            SetCullFace(api, true);
        }

        private static uint CreateLinkedProgram(OpenGlApi api, string vertexSource, string fragmentSource)
        {
            var vertex = 0u;
            var fragment = 0u;
            var program = 0u;
            try
            {
                vertex = CompileShader(api, OpenGlApi.VertexShader, vertexSource);
                fragment = CompileShader(api, OpenGlApi.FragmentShader, fragmentSource);
                program = api.CreateProgram();
                api.AttachShader(program, vertex);
                api.AttachShader(program, fragment);
                api.BindAttribLocation(program, 0, "aPosition");
                api.BindAttribLocation(program, 1, "aNormal");
                api.BindAttribLocation(program, 2, "aTextureCoordinate");
                api.BindAttribLocation(program, 3, "aColor");
                api.BindAttribLocation(program, 4, "aTextureCoordinate1");
                api.BindAttribLocation(program, 5, "aTextureCoordinate2");
                api.BindAttribLocation(program, 6, "aTextureCoordinate3");
                api.BindAttribLocation(program, SkinWeightAttribute, "aSkinWeight");
                api.LinkProgram(program);
                api.GetProgramiv(program, OpenGlApi.LinkStatus, out var linked);
                if (linked == 0)
                {
                    var log = new System.Text.StringBuilder(2048);
                    api.GetProgramInfoLog(program, log.Capacity, out _, log);
                    throw new NotSupportedException($"OpenGL shader linking failed: {log}");
                }

                return program;
            }
            catch
            {
                if (program != 0)
                {
                    api.DeleteProgram(program);
                }

                throw;
            }
            finally
            {
                if (vertex != 0)
                {
                    api.DeleteShader(vertex);
                }
                if (fragment != 0)
                {
                    api.DeleteShader(fragment);
                }
            }
        }

        private static uint CompileShader(OpenGlApi api, uint kind, string source)
        {
            var shader = api.CreateShader(kind);
            api.ShaderSource(shader, 1, [source], [source.Length]);
            api.CompileShader(shader);
            api.GetShaderiv(shader, OpenGlApi.CompileStatus, out var compiled);
            if (compiled != 0)
            {
                return shader;
            }

            var log = new System.Text.StringBuilder(2048);
            api.GetShaderInfoLog(shader, log.Capacity, out _, log);
            api.DeleteShader(shader);
            throw new NotSupportedException($"OpenGL shader compilation failed: {log}");
        }

        private void CreateCheckerTexture(OpenGlApi api)
        {
            byte[] pixels =
            [
                232, 232, 232, 255,
                45, 50, 55, 255,
                45, 50, 55, 255,
                232, 232, 232, 255,
            ];
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                api.GenTextures(1, out _checkerTexture);
                api.BindTexture(OpenGlApi.Texture2D, _checkerTexture);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
                api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, 2, 2, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }
        }

        /// <summary>
        /// Debug UV checker: a 256 px, 16 px-cell checkerboard with a red band at U=0 and a green band at
        /// V=0 (SL bottom-left convention), nearest-filtered and repeating. Binding it as the base
        /// texture shows the post-transform texture coordinates on any surface.
        /// </summary>
        private uint EnsureUvDebugCheckerTexture(OpenGlApi api)
        {
            if (_uvDebugCheckerTexture != 0)
            {
                return _uvDebugCheckerTexture;
            }

            const int size = 256;
            const int cell = 16;
            var pixels = new byte[size * size * 4];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var light = (((x / cell) + (y / cell)) & 1) == 0;
                    var value = light ? (byte)225 : (byte)45;
                    var red = value;
                    var green = value;
                    var blue = value;
                    if (x < 4)
                    {
                        red = 255;
                        green = 0;
                        blue = 0;
                    }
                    else if (y >= size - 4)
                    {
                        red = 0;
                        green = 255;
                        blue = 0;
                    }

                    var offset = (y * size + x) * 4;
                    pixels[offset] = red;
                    pixels[offset + 1] = green;
                    pixels[offset + 2] = blue;
                    pixels[offset + 3] = 255;
                }
            }

            var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                api.GenTextures(1, out _uvDebugCheckerTexture);
                api.BindTexture(OpenGlApi.Texture2D, _uvDebugCheckerTexture);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.Repeat);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.Repeat);
                api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, size, size, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }

            return _uvDebugCheckerTexture;
        }

        // The compact GPU vertex layout lives in WorldVertexPacker; skinned meshes append four float
        // skin influences after its stride.
        private const int VertexStride = WorldVertexPacker.Stride;
        private const int SkinnedVertexStride = 60;
        private const int SkinWeightByteOffset = 44;

        private static PreparedMesh PrepareMesh(WorldMesh mesh)
        {
            var skins = mesh.Skinning is { } skinning && skinning.Length == mesh.Vertices.Length ? skinning : null;
            var stride = skins is null ? VertexStride : SkinnedVertexStride;
            var byteCount = checked(mesh.Vertices.Length * stride);
            var pooled = byteCount > 0 && byteCount <= MaximumPooledMeshBytes;
            // Every byte is written below; skip the zero-fill of a multi-megabyte buffer on each rebuild.
            var vertexData = pooled
                ? ArrayPool<byte>.Shared.Rent(byteCount)
                : GC.AllocateUninitializedArray<byte>(byteCount);
            var destination = vertexData.AsSpan();
            for (var index = 0; index < mesh.Vertices.Length; index++)
            {
                var vertex = mesh.Vertices[index];
                var offset = index * stride;
                WorldVertexPacker.Write(destination, offset, in vertex);
                if (skins is not null)
                {
                    var packedSkin = WorldSkinPalette.Pack(skins[index]);
                    BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(offset + SkinWeightByteOffset, sizeof(float)), packedSkin.X);
                    BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(offset + SkinWeightByteOffset + 4, sizeof(float)), packedSkin.Y);
                    BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(offset + SkinWeightByteOffset + 8, sizeof(float)), packedSkin.Z);
                    BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(offset + SkinWeightByteOffset + 12, sizeof(float)), packedSkin.W);
                }
            }

            return new PreparedMesh(mesh, vertexData, byteCount, pooled);
        }

        /// <summary>
        /// Packs only the cells a static build changed. Unchanged cells keep their GPU buffers, so a
        /// revision rebuild normally packs and uploads a single cell instead of the whole region mesh.
        /// Cells built by the static builder already retain their GPU-packed bytes, so they upload
        /// directly; legacy/hand-built layouts are packed here.
        /// </summary>
        private static PreparedStaticBuild PrepareStaticBuild(WorldMesh mesh)
        {
            if (mesh.StaticCells.Count == 0)
            {
                return new PreparedStaticBuild(mesh, [], PrepareMesh(mesh));
            }

            var cells = new List<PreparedStaticCell>(mesh.StaticCells.Count);
            foreach (var layout in mesh.StaticCells)
            {
                if (layout.Reused == true)
                {
                    continue;
                }

                var batches = layout.LocalBatches as WorldDrawBatch[] ?? layout.LocalBatches.ToArray();
                if (layout.PackedVertices is { Length: > 0 } packed)
                {
                    cells.Add(new PreparedStaticCell(layout, batches, packed, packed.Length, false, layout.LocalIndices));
                    continue;
                }

                var byteCount = checked(layout.Vertices.Length * VertexStride);
                var pooled = byteCount > 0 && byteCount <= MaximumPooledMeshBytes;
                var vertexData = pooled
                    ? ArrayPool<byte>.Shared.Rent(byteCount)
                    : GC.AllocateUninitializedArray<byte>(byteCount);
                var destination = vertexData.AsSpan();
                for (var index = 0; index < layout.Vertices.Length; index++)
                {
                    WorldVertexPacker.Write(destination, index * VertexStride, in layout.Vertices[index]);
                }

                cells.Add(new PreparedStaticCell(layout, batches, vertexData, byteCount, pooled, layout.LocalIndices));
            }

            return new PreparedStaticBuild(mesh, cells, null);
        }

        private static void WriteHalf(Span<byte> destination, int offset, float value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset, sizeof(ushort)), BitConverter.HalfToUInt16Bits((Half)value));
        }

        private static byte PackNormalComponent(float value)
        {
            var packed = Math.Clamp((int)MathF.Round(value * 127f), -127, 127);
            return unchecked((byte)(sbyte)packed);
        }

        private static byte PackColorComponent(float value)
        {
            return (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);
        }

        /// <summary>
        /// Starts an upload into the standby buffers. The upload is spread across frames by
        /// <see cref="ProcessUploadMesh"/>; the previously active mesh keeps rendering until the
        /// new one is complete. Uploading a large region mesh in one <c>glBufferData</c> call
        /// stalled the render thread for hundreds of milliseconds on every rebuild.
        /// </summary>
        private void BeginUploadMesh(OpenGlApi api, PreparedMesh prepared)
        {
            var mesh = prepared.Mesh;
            _staticUpload = prepared;
            _staticUploadVertexOffset = 0;
            _staticUploadIndexOffset = 0;
            api.BindVertexArray(_standbyVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _standbyVertexBuffer);
            api.BufferData(
                OpenGlApi.ArrayBuffer,
                new IntPtr(checked((long)prepared.VertexDataLength)),
                IntPtr.Zero,
                OpenGlApi.StaticDraw);
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _standbyIndexBuffer);
            api.BufferData(
                OpenGlApi.ElementArrayBuffer,
                new IntPtr(checked((long)mesh.Indices.Length * sizeof(uint))),
                IntPtr.Zero,
                OpenGlApi.StaticDraw);
            ConfigureStaticVertexAttributes(api);
        }

        private const long StaticUploadBytesPerFrame = 8L * 1024 * 1024;
        private const long MinimumStaticUploadBytesPerFrame = 2L * 1024 * 1024;
        private const long MaximumStaticUploadBytesPerFrame = 16L * 1024 * 1024;

        private void ProcessUploadMesh(OpenGlApi api)
        {
            if (_staticUpload is not { } prepared)
            {
                return;
            }

            var vertexBytes = (long)prepared.VertexDataLength;
            var indexBytes = (long)prepared.Mesh.Indices.Length * sizeof(uint);
            // Adapt the per-frame chunk to the previous frame's cost: a frame already over 25 ms gets a
            // smaller slice, while a fast (or settling) frame drains the pending upload faster.
            var budget = _lastFrameMilliseconds > 25f
                ? MinimumStaticUploadBytesPerFrame
                : _lastFrameMilliseconds < 12f
                    ? MaximumStaticUploadBytesPerFrame
                    : StaticUploadBytesPerFrame;
            while (budget > 0 && (_staticUploadVertexOffset < vertexBytes || _staticUploadIndexOffset < indexBytes))
            {
                if (_staticUploadVertexOffset < vertexBytes)
                {
                    var count = (int)Math.Min(budget, vertexBytes - _staticUploadVertexOffset);
                    count -= count % sizeof(float);
                    if (count <= 0)
                    {
                        break;
                    }

                    UploadBufferChunk(api, OpenGlApi.ArrayBuffer, _standbyVertexBuffer, prepared.VertexData, _staticUploadVertexOffset, count);
                    _staticUploadVertexOffset += count;
                    budget -= count;
                }
                else
                {
                    var count = (int)Math.Min(budget, indexBytes - _staticUploadIndexOffset);
                    count -= count % sizeof(uint);
                    if (count <= 0)
                    {
                        break;
                    }

                    UploadBufferChunk(api, OpenGlApi.ElementArrayBuffer, _standbyIndexBuffer, prepared.Mesh.Indices, _staticUploadIndexOffset, count);
                    _staticUploadIndexOffset += count;
                    budget -= count;
                }
            }

            if (_staticUploadVertexOffset >= vertexBytes && _staticUploadIndexOffset >= indexBytes)
            {
                CompleteUploadMesh(api);
            }
        }

        private static void UploadBufferChunk<T>(
            OpenGlApi api,
            uint target,
            uint buffer,
            T[] data,
            long byteOffset,
            int byteCount) where T : struct
        {
            api.BindBuffer(target, buffer);
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(data, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                var elementOffset = (int)(byteOffset / System.Runtime.InteropServices.Marshal.SizeOf<T>());
                var address = System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(data, elementOffset);
                api.BufferSubData(target, new IntPtr(byteOffset), new IntPtr(byteCount), address);
            }
            finally
            {
                handle.Free();
            }
        }

        private void CompleteUploadMesh(OpenGlApi api)
        {
            if (_staticUpload is not { } prepared)
            {
                return;
            }

            _staticUpload = null;
            prepared.ReleaseVertexData();
            (_vertexArray, _standbyVertexArray) = (_standbyVertexArray, _vertexArray);
            (_vertexBuffer, _standbyVertexBuffer) = (_standbyVertexBuffer, _vertexBuffer);
            (_indexBuffer, _standbyIndexBuffer) = (_standbyIndexBuffer, _indexBuffer);
            api.BindVertexArray(_vertexArray);
            DeleteAllGpuStaticCells(api);
            _staticMeshUsesCells = false;
            var mesh = prepared.Mesh;
            _activeStaticGeneration = mesh.Generation;
            _activeMesh = mesh;
            _lastFlexibleRebuildTimestamp = mesh.HasAnimatedObjects ? Stopwatch.GetTimestamp() : 0;
            SyncParticleEmitters(mesh.Generation);
            PruneMissingSelection("scene-missing");

            _activeStaticTextureIds = CollectTextureIds(mesh, _activeStaticTextureIds);
            _activeTextureIdCache = null;

            // Queue only textures the active meshes actually reference. The old loop enqueued the
            // entire scene dictionary on every static rebuild, pushing worn-clothing textures to
            // the back of a queue that could be flooded again before they uploaded.
            EnqueueMissingActiveTextures();

            _indexCount = mesh.EffectiveIndexCount;
            _triangleCount = mesh.EffectiveIndexCount / 3;
            Interlocked.Increment(ref _meshUploads);
        }

        private bool SceneContainsObject(Guid objectId)
        {
            return Scene is { } scene && scene.TryGetObject(objectId, out var worldObject) && worldObject is not null;
        }

        /// <summary>
        /// Drops selected roots that left the scene after a region rebuild. Merged duplicate prims and
        /// objects outside the rebuilt static mesh still exist in the scene, so their selection is kept
        /// and the highlight falls back to bounds; only roots genuinely gone from the scene are removed.
        /// </summary>
        private void PruneMissingSelection(string reason)
        {
            if (_selectedFaces.Count > 0
                && _selectedFaces.RemoveWhere(face => SceneContainsObject(face.ObjectId) == false) > 0)
            {
                InvalidateFaceHighlightGeometry();
            }

            RemoveSelectedRoots(reason, id => SceneContainsObject(id) == false);
        }

        private void RemoveSelectedRoots(string reason, Func<Guid, bool> shouldRemove)
        {
            if (_selectionRoots.Count == 0)
            {
                return;
            }

            var removed = false;
            foreach (var id in _selectionRoots.Keys.Where(shouldRemove).ToArray())
            {
                _selectionRoots.Remove(id);
                removed = true;
            }

            if (removed == false)
            {
                return;
            }

            if (_selectionRoots.Count == 0)
            {
                ClearSelection(reason);
                return;
            }

            if (_selectedObjectId != Guid.Empty && shouldRemove(_selectedObjectId))
            {
                var next = _selectionRoots.Values.OrderBy(candidate => candidate.Id).First();
                CommitSelection(next, contextSelection: false, pointAtOffset: null);
            }
            else
            {
                RefreshSelectionAfterSetChange();
            }
        }

        /// <summary>
        /// Applies a completed cell build: the merged CPU mesh becomes active immediately for picking and
        /// metadata, while changed cells queue for GPU upload and unchanged cells keep their existing VAOs.
        /// </summary>
        private void ApplyStaticBuild(OpenGlApi api, PreparedStaticBuild build)
        {
            var mesh = build.Mesh;
            if (_activeStaticGeneration != mesh.Generation)
            {
                DeleteAllGpuStaticCells(api);
                _activeStaticGeneration = mesh.Generation;
            }

            _activeMesh = mesh;
            _staticMeshUsesCells = true;
            _lastFlexibleRebuildTimestamp = mesh.HasAnimatedObjects ? Stopwatch.GetTimestamp() : 0;
            SyncParticleEmitters(mesh.Generation);
            PruneMissingSelection("scene-missing");

            _activeStaticTextureIds = CollectTextureIds(mesh, _activeStaticTextureIds);
            _activeTextureIdCache = null;
            EnqueueMissingActiveTextures();
            _indexCount = mesh.EffectiveIndexCount;
            _triangleCount = mesh.EffectiveIndexCount / 3;
            Interlocked.Increment(ref _meshUploads);

            var liveCells = new HashSet<int>(mesh.StaticCells.Select(layout => layout.CellIndex));
            ResetStaticCellOcclusion(api, liveCells);
            for (var index = _gpuStaticCells.Count - 1; index >= 0; index--)
            {
                var cell = _gpuStaticCells[index];
                if (liveCells.Contains(cell.Layout.CellIndex) == false)
                {
                    ReleaseGpuStaticCell(api, cell);
                    _gpuStaticCells.RemoveAt(index);
                    _gpuStaticCellsByIndex.Remove(cell.Layout.CellIndex);
                }
            }

            if (_pendingStaticCellParts.Count > 0)
            {
                foreach (var cellIndex in _pendingStaticCellParts.Keys.Where(key => liveCells.Contains(key) == false).ToArray())
                {
                    _pendingStaticCellParts.Remove(cellIndex);
                }
            }

            // Publish progressively, nearest first: terrain/water (cell -1) leads so the ground appears
            // immediately, then changed cells in camera-distance order.
            if (build.Cells.Count > 1)
            {
                var cameraRenderPosition = Camera is { } camera
                    ? SecondLifeCoordinates.ToRenderPosition(camera.CapturePose().Eye)
                    : Vector3.Zero;
                build.Cells.Sort((left, right) =>
                {
                    var leftBase = left.Layout.CellIndex < 0 ? 0 : 1;
                    var rightBase = right.Layout.CellIndex < 0 ? 0 : 1;
                    if (leftBase != rightBase)
                    {
                        return leftBase.CompareTo(rightBase);
                    }

                    return Vector3.DistanceSquared(left.Layout.Center, cameraRenderPosition)
                        .CompareTo(Vector3.DistanceSquared(right.Layout.Center, cameraRenderPosition));
                });
            }

            foreach (var part in build.Cells)
            {
                // A newer build supersedes a part that has not uploaded yet; the queue entry stays and
                // picks up the latest part when it is dequeued.
                if (_pendingStaticCellParts.ContainsKey(part.Layout.CellIndex) == false)
                {
                    _pendingStaticCellOrder.Enqueue(part.Layout.CellIndex);
                }

                _pendingStaticCellParts[part.Layout.CellIndex] = part;
            }

            // A warm CPU cell cache can outlive the GL context. If a reused cell has neither an active VAO
            // nor a pending upload, reset the cache and schedule one full build so it gets uploaded.
            var missingCell = false;
            foreach (var layout in mesh.StaticCells)
            {
                if (_gpuStaticCellsByIndex.ContainsKey(layout.CellIndex) == false
                    && _pendingStaticCellParts.ContainsKey(layout.CellIndex) == false)
                {
                    missingCell = true;
                    break;
                }
            }

            if (missingCell == true)
            {
                _staticCellCache.Reset();
                _preparedRevision = -1;
                _preparedStaticRevision = -1;
                _lastObservedRevision = -1;
                _lastRevisionAdvanceTimestamp = 0;
                RequestNextFrameRendering();
            }
        }

        private void ProcessStaticCellUploads(OpenGlApi api)
        {
            if (_pendingStaticCellOrder.Count == 0)
            {
                return;
            }

            var budget = _lastFrameMilliseconds > 25f
                ? MinimumStaticUploadBytesPerFrame
                : _lastFrameMilliseconds < 12f
                    ? MaximumStaticUploadBytesPerFrame
                    : StaticUploadBytesPerFrame;
            while (budget > 0 && _pendingStaticCellOrder.Count > 0)
            {
                var cellIndex = _pendingStaticCellOrder.Dequeue();
                if (_pendingStaticCellParts.Remove(cellIndex, out var part) == false)
                {
                    continue;
                }

                var bytes = (long)part.VertexDataLength + (long)part.Indices.Length * sizeof(uint);
                var cell = UploadStaticCell(api, part);
                ReplaceGpuStaticCell(api, cell);
                budget -= Math.Max(1, bytes);
            }
        }

        private static GpuStaticCell UploadStaticCell(OpenGlApi api, PreparedStaticCell part)
        {
            api.GenVertexArrays(1, out var vertexArray);
            api.BindVertexArray(vertexArray);
            api.GenBuffers(1, out var vertexBuffer);
            api.BindBuffer(OpenGlApi.ArrayBuffer, vertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, part.VertexData, part.VertexDataLength);
            ConfigureStaticVertexAttributes(api);
            api.GenBuffers(1, out var indexBuffer);
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, indexBuffer);
            UploadArray(api, OpenGlApi.ElementArrayBuffer, part.Indices);
            part.ReleaseVertexData();
            return new GpuStaticCell(part.Layout, part.Batches, vertexArray, vertexBuffer, indexBuffer, part.Indices.Length);
        }

        private void ReplaceGpuStaticCell(OpenGlApi api, GpuStaticCell cell)
        {
            if (_gpuStaticCellsByIndex.TryGetValue(cell.Layout.CellIndex, out var previous) == true)
            {
                ReleaseGpuStaticCell(api, previous);
                var index = _gpuStaticCells.IndexOf(previous);
                if (index >= 0)
                {
                    _gpuStaticCells[index] = cell;
                }
                else
                {
                    _gpuStaticCells.Add(cell);
                }
            }
            else
            {
                _gpuStaticCells.Add(cell);
            }

            _gpuStaticCellsByIndex[cell.Layout.CellIndex] = cell;
        }

        private void DeleteAllGpuStaticCells(OpenGlApi api)
        {
            foreach (var cell in _gpuStaticCells)
            {
                ReleaseGpuStaticCell(api, cell);
            }

            _gpuStaticCells.Clear();
            _gpuStaticCellsByIndex.Clear();
            _pendingStaticCellOrder.Clear();
            _pendingStaticCellParts.Clear();
            DeleteAllStaticCellOcclusion(api);
        }

        private void DeleteAllStaticCellOcclusion(OpenGlApi api)
        {
            if (api.QueryDelete is { } delete)
            {
                foreach (var state in _staticCellOcclusion.Values)
                {
                    if (state.Query != 0)
                    {
                        var query = state.Query;
                        delete(1, ref query);
                    }
                }
            }

            _staticCellOcclusion.Clear();
            _frameOccludedStaticCells = 0;
        }

        /// <summary>Invalidates previous cell visibility after a static rebuild; removed cells release their queries.</summary>
        private void ResetStaticCellOcclusion(OpenGlApi api, HashSet<int> liveCells)
        {
            if (_staticCellOcclusion.Count == 0)
            {
                return;
            }

            foreach (var cellIndex in _staticCellOcclusion.Keys.ToArray())
            {
                if (liveCells.Contains(cellIndex) == false)
                {
                    if (api.QueryDelete is { } delete)
                    {
                        var query = _staticCellOcclusion[cellIndex].Query;
                        delete(1, ref query);
                    }

                    _staticCellOcclusion.Remove(cellIndex);
                    continue;
                }

                var state = _staticCellOcclusion[cellIndex];
                // The cell's geometry and bounds changed; its old result no longer describes it. A query
                // still in flight is discarded by reissuing the object.
                state.Pending = false;
                state.HasResult = false;
                state.Visible = true;
            }
        }

        private StaticCellOcclusionState? GetStaticCellOcclusion(OpenGlApi api, int cellIndex)
        {
            if (_staticCellOcclusion.TryGetValue(cellIndex, out var state) == true)
            {
                return state;
            }

            if (api.QueryGen is not { } gen)
            {
                return null;
            }

            gen(1, out var query);
            state = new StaticCellOcclusionState { Query = query };
            _staticCellOcclusion[cellIndex] = state;
            return state;
        }

        /// <summary>Reads any finished occlusion queries. Unfinished queries stay pending and are not overwritten.</summary>
        private void PollStaticCellOcclusion(OpenGlApi api)
        {
            _frameOccludedStaticCells = 0;
            if (_occlusionCullingSupported == false || api.QueryResultRead is not { } read)
            {
                return;
            }

            foreach (var state in _staticCellOcclusion.Values)
            {
                if (state.Pending == false)
                {
                    continue;
                }

                read(state.Query, OpenGlApi.QueryResultAvailable, out var available);
                if (available == 0)
                {
                    continue;
                }

                read(state.Query, OpenGlApi.QueryResult, out var samples);
                state.Pending = false;
                state.HasResult = true;
                state.Visible = samples != 0;
            }
        }

        /// <summary>
        /// Issues one occlusion query per visible static cell against the frame's finished depth buffer.
        /// The results are consumed on the next frame, so culling never needs a synchronous query read.
        /// </summary>
        private void IssueStaticCellOcclusionQueries(OpenGlApi api)
        {
            if (_occlusionCullingSupported == false
                || QualityLevel <= 0
                || _occlusionProgram == 0
                || _staticMeshUsesCells == false
                || _gpuStaticCells.Count < 4
                || api.QueryBegin is not { } begin
                || api.QueryEnd is not { } end
                || _renderedViewProjection is not { } viewProjection)
            {
                return;
            }

            api.UseProgram(_occlusionProgram);
            api.BindVertexArray(_occlusionVertexArray);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthMask(false);
            api.ColorMask(false, false, false, false);
            SetCullFace(api, false);
            api.UniformMatrix4fv(
                _occlusionViewProjectionLocation,
                1,
                false,
                MatrixToOpenGlColumnMajor(viewProjection));
            foreach (var cell in _gpuStaticCells)
            {
                if (cell.Layout.CellIndex < 0 || cell.Layout.BoundsRadius <= 0)
                {
                    continue;
                }

                var state = GetStaticCellOcclusion(api, cell.Layout.CellIndex);
                if (state is null || state.Pending == true)
                {
                    // Never overwrite a query whose result has not been read; it is retried next frame.
                    continue;
                }

                var model = Matrix4x4.CreateScale(cell.Layout.BoundsRadius * 2f)
                    * Matrix4x4.CreateTranslation(cell.Layout.Center);
                api.UniformMatrix4fv(_occlusionModelLocation, 1, false, MatrixToOpenGlColumnMajor(model));
                begin(OpenGlApi.AnySamplesPassed, state.Query);
                api.DrawArrays(OpenGlApi.Triangles, 0, 36);
                end(OpenGlApi.AnySamplesPassed);
                state.Pending = true;
            }

            api.ColorMask(true, true, true, true);
            api.DepthMask(true);
            SetCullFace(api, true);
            api.BindVertexArray(_vertexArray);
            api.UseProgram(_program);
        }

        private bool ShouldSkipOccludedCell(GpuStaticCell cell)
        {
            return _occlusionCullingSupported
                && QualityLevel > 0
                && cell.Layout.CellIndex >= 0
                && cell.Layout.BoundsRadius > 0
                && _staticCellOcclusion.TryGetValue(cell.Layout.CellIndex, out var state) == true
                && state.HasResult == true
                && state.Visible == false;
        }

        private static void ReleaseGpuStaticCell(OpenGlApi api, GpuStaticCell cell)
        {
            var vertexArray = cell.VertexArray;
            var vertexBuffer = cell.VertexBuffer;
            var indexBuffer = cell.IndexBuffer;
            if (vertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref vertexArray);
            }
            if (vertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref vertexBuffer);
            }
            if (indexBuffer != 0)
            {
                api.DeleteBuffers(1, ref indexBuffer);
            }
        }

        private static void ConfigureStaticVertexAttributes(OpenGlApi api)
        {
            ConfigureVertexAttributes(api, VertexStride);
        }

        private static void ConfigureVertexAttributes(OpenGlApi api, int stride)
        {
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(1);
            api.VertexAttribPointer(1, 3, OpenGlApi.Byte, true, stride, new IntPtr(WorldVertexPacker.NormalByteOffset));
            api.EnableVertexAttribArray(2);
            api.VertexAttribPointer(2, 2, OpenGlApi.Float, false, stride, new IntPtr(WorldVertexPacker.TextureCoordinateByteOffset));
            api.EnableVertexAttribArray(3);
            api.VertexAttribPointer(3, 4, OpenGlApi.UnsignedByte, true, stride, new IntPtr(WorldVertexPacker.ColorByteOffset));
            api.EnableVertexAttribArray(4);
            api.VertexAttribPointer(4, 2, OpenGlApi.HalfFloat, false, stride, new IntPtr(WorldVertexPacker.TextureCoordinate1ByteOffset));
            api.EnableVertexAttribArray(5);
            api.VertexAttribPointer(5, 2, OpenGlApi.HalfFloat, false, stride, new IntPtr(WorldVertexPacker.TextureCoordinate2ByteOffset));
            api.EnableVertexAttribArray(6);
            api.VertexAttribPointer(6, 2, OpenGlApi.HalfFloat, false, stride, new IntPtr(WorldVertexPacker.TextureCoordinate3ByteOffset));
        }

        private static void ConfigureSkinnedVertexAttributes(OpenGlApi api, bool skinned)
        {
            ConfigureVertexAttributes(api, skinned == true ? SkinnedVertexStride : VertexStride);
            if (skinned == true)
            {
                api.EnableVertexAttribArray(SkinWeightAttribute);
                api.VertexAttribPointer(SkinWeightAttribute, 4, OpenGlApi.Float, false, SkinnedVertexStride, new IntPtr(SkinWeightByteOffset));
            }
            else
            {
                api.DisableVertexAttribArray(SkinWeightAttribute);
            }
        }

        private static HashSet<Guid> CollectTextureIds(WorldMesh mesh, HashSet<Guid>? reuse = null)
        {
            var textures = reuse ?? new HashSet<Guid>();
            textures.Clear();
            foreach (var batch in mesh.Batches)
            {
                foreach (var textureId in batch.TerrainTextureIds)
                {
                    textures.Add(textureId);
                }

                AddMaterialTextureIds(textures, batch.Material);
            }

            foreach (var emitter in mesh.ParticleEmitters)
            {
                textures.Add(emitter.System.TextureId);
            }

            foreach (var light in mesh.SpotLights)
            {
                textures.Add(light.TextureId);
            }

            textures.Remove(Guid.Empty);
            return textures;
        }

        /// <summary>
        /// Box-filters a texture so its longest side fits <paramref name="maximumDimension"/> for
        /// uploads under VRAM pressure. Mip levels no longer match the reduced size, so they are
        /// dropped and regenerated.
        /// </summary>
        private static WorldTextureAsset DownscaleTexture(WorldTextureAsset texture, int maximumDimension)
        {
            if (maximumDimension <= 0 || texture.Width <= 0 || texture.Height <= 0)
            {
                return texture;
            }

            var longestSide = Math.Max(texture.Width, texture.Height);
            if (longestSide <= maximumDimension)
            {
                return texture;
            }

            var divisor = GetTextureDownscaleDivisor(longestSide, maximumDimension);
            var mipOffset = BitOperations.Log2((uint)divisor);
            if (texture.MipLevels is { } mips && mips.Count >= mipOffset && IsPowerOfTwo(texture.Width) && IsPowerOfTwo(texture.Height))
            {
                return texture with
                {
                    Width = Math.Max(1, texture.Width / divisor),
                    Height = Math.Max(1, texture.Height / divisor),
                    Rgba = mips[mipOffset - 1],
                    MipLevels = mips.Skip(mipOffset).ToArray(),
                    Compressed = null,
                };
            }

            var width = Math.Max(1, texture.Width / divisor);
            var height = Math.Max(1, texture.Height / divisor);
            if (width == texture.Width && height == texture.Height)
            {
                return texture;
            }

            var source = texture.Rgba;
            if (source.Length < (long)texture.Width * texture.Height * 4)
            {
                return texture;
            }

            var target = new byte[width * height * 4];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var red = 0;
                    var green = 0;
                    var blue = 0;
                    var alpha = 0;
                    var samples = 0;
                    for (var dy = 0; dy < divisor; dy++)
                    {
                        var sourceY = Math.Min(texture.Height - 1, y * divisor + dy);
                        for (var dx = 0; dx < divisor; dx++)
                        {
                            var sourceX = Math.Min(texture.Width - 1, x * divisor + dx);
                            var offset = (sourceY * texture.Width + sourceX) * 4;
                            red += source[offset];
                            green += source[offset + 1];
                            blue += source[offset + 2];
                            alpha += source[offset + 3];
                            samples++;
                        }
                    }

                    var targetOffset = (y * width + x) * 4;
                    target[targetOffset] = (byte)(red / samples);
                    target[targetOffset + 1] = (byte)(green / samples);
                    target[targetOffset + 2] = (byte)(blue / samples);
                    target[targetOffset + 3] = (byte)(alpha / samples);
                }
            }

            return texture with
            {
                Width = width,
                Height = height,
                Rgba = target,
                MipLevels = null,
                Compressed = null,
            };
        }

        private static int GetTextureDownscaleDivisor(int longestSide, int maximumDimension)
        {
            var divisor = 1;
            while ((longestSide + divisor - 1) / divisor > maximumDimension)
            {
                divisor *= 2;
            }

            return divisor;
        }

        private static WorldAvatarOverlayBuffers? CaptureRetiredOverlayBuffers(WorldMesh? previous)
        {
            if (previous is null)
            {
                return null;
            }

            return new WorldAvatarOverlayBuffers
            {
                Vertices = previous.Vertices,
                Skinning = previous.Skinning,
                Indices = previous.Indices,
                Slots = previous.SkinLayout?.Slots as WorldSkinSlot[],
                Roots = previous.SkinLayout?.Roots as Guid[],
                RootFallbacks = previous.SkinLayout?.RootFallbacks as WorldAvatarRoot[],
            };
        }

        private void UploadAvatarMesh(OpenGlApi api, PreparedMesh prepared)
        {
            var mesh = prepared.Mesh;
            api.BindVertexArray(_avatarVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _avatarVertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, prepared.VertexData, prepared.VertexDataLength, OpenGlApi.DynamicDraw);
            prepared.ReleaseVertexData();
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _avatarIndexBuffer);
            UploadArray(api, OpenGlApi.ElementArrayBuffer, mesh.Indices, OpenGlApi.DynamicDraw);

            ConfigureSkinnedVertexAttributes(api, mesh.Skinning is not null);

            _selfSkin.State.Attach(mesh.SkinLayout);
            _retiredAvatarBuffers = CaptureRetiredOverlayBuffers(_activeAvatarMesh);
            _activeAvatarMesh = mesh;
            // The directional shadow cascades draw the dynamic meshes; a swapped overlay (frozen pose,
            // worn attachment motion) invalidates the captured maps even when the static revision and
            // light are unchanged.
            _shadowNeedsCapture = true;
            _activeAvatarTextureIds = CollectTextureIds(mesh, _activeAvatarTextureIds);
            _activeTextureIdCache = null;
            _avatarIndexCount = mesh.Indices.Length;
            _avatarTriangleCount = mesh.Indices.Length / 3;
            SyncParticleEmitters(mesh.Generation);
            EnqueueMissingActiveTextures();
        }

        private void UploadRemoteAvatarMesh(OpenGlApi api, PreparedMesh prepared)
        {
            var mesh = prepared.Mesh;
            api.BindVertexArray(_remoteAvatarVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _remoteAvatarVertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, prepared.VertexData, prepared.VertexDataLength, OpenGlApi.DynamicDraw);
            prepared.ReleaseVertexData();
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _remoteAvatarIndexBuffer);
            UploadArray(api, OpenGlApi.ElementArrayBuffer, mesh.Indices, OpenGlApi.DynamicDraw);

            ConfigureSkinnedVertexAttributes(api, mesh.Skinning is not null);

            _remoteSkin.State.Attach(mesh.SkinLayout);
            _retiredRemoteAvatarBuffers = CaptureRetiredOverlayBuffers(_activeRemoteAvatarMesh);
            _activeRemoteAvatarMesh = mesh;
            _shadowNeedsCapture = true;
            _activeRemoteAvatarTextureIds = CollectTextureIds(mesh, _activeRemoteAvatarTextureIds);
            _activeTextureIdCache = null;
            _remoteAvatarIndexCount = mesh.Indices.Length;
            _remoteAvatarTriangleCount = mesh.Indices.Length / 3;
            SyncParticleEmitters(mesh.Generation);
            EnqueueMissingActiveTextures();
        }

        /// <summary>Uploads the flexible-prim mesh rebuilt on the flexible simulation cadence.</summary>
        private void UploadFlexibleMesh(OpenGlApi api, FlexibleMeshBuildResult result)
        {
            var prepared = result.Prepared;
            var mesh = prepared.Mesh;
            api.BindVertexArray(_flexibleVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _flexibleVertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, prepared.VertexData, prepared.VertexDataLength, OpenGlApi.DynamicDraw);
            prepared.ReleaseVertexData();
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _flexibleIndexBuffer);
            UploadArray(api, OpenGlApi.ElementArrayBuffer, mesh.Indices, OpenGlApi.DynamicDraw);
            ConfigureStaticVertexAttributes(api);
            api.DisableVertexAttribArray(SkinWeightAttribute);

            _flexiblePrimaryVertices = result.PrimaryVertices;
            _flexiblePrimaryIndices = result.PrimaryIndices;
            _flexibleProxyVertices = result.ProxyVertices;
            _flexibleProxyIndices = result.ProxyIndices;
            _mergedFlexibleVertices = result.MergedVertices;
            _mergedFlexibleIndices = result.MergedIndices;

            _activeFlexibleMesh = mesh;
            _activeFlexibleTextureIds = CollectTextureIds(mesh, _activeFlexibleTextureIds);
            // A freeze rebuilds the flexible prims once at the frozen clock; without this the shadow map
            // could keep the pre-freeze flexible pose for the whole session (the two-state regression bug).
            _shadowNeedsCapture = true;
            _activeTextureIdCache = null;
            _flexibleIndexCount = mesh.Indices.Length;
            _flexibleTriangleCount = mesh.Indices.Length / 3;
            EnqueueMissingActiveTextures();
        }

        /// <summary>
        /// Merges particle sources from the static scene and the animated avatar overlay. Worn emitters
        /// exist in both meshes; the overlay copy wins because its transform follows the posed attachment.
        /// </summary>
        private void SyncParticleEmitters(long generation)
        {
            var staticEmitters = _activeMesh?.ParticleEmitters ?? Array.Empty<WorldParticleEmitter>();
            var avatarEmitters = _activeAvatarMesh?.ParticleEmitters ?? Array.Empty<WorldParticleEmitter>();
            var remoteEmitters = _activeRemoteAvatarMesh?.ParticleEmitters ?? Array.Empty<WorldParticleEmitter>();
            // Sources owned by a blocked resident stop emitting, like LLViewerPartSim's mute test.
            var mutedOwners = HiddenAvatars;
            if (avatarEmitters.Count == 0 && remoteEmitters.Count == 0)
            {
                _particles.SyncEmitters(staticEmitters, generation, mutedOwners);
                return;
            }

            var merged = _mergedParticleEmitters;
            merged.Clear();
            foreach (var emitter in staticEmitters)
            {
                merged[emitter.ObjectId] = emitter;
            }
            foreach (var emitter in avatarEmitters)
            {
                merged[emitter.ObjectId] = emitter;
            }
            foreach (var emitter in remoteEmitters)
            {
                merged[emitter.ObjectId] = emitter;
            }

            _mergedParticleEmitterList.Clear();
            _mergedParticleEmitterList.AddRange(merged.Values);
            _particles.SyncEmitters(_mergedParticleEmitterList, generation, mutedOwners);
        }

        /// <summary>
        /// Re-resolves auto-detected material alpha from newly arrived textures without rebuilding any mesh.
        /// Textures that turn out to carry alpha flip the batch to the blended pass in place.
        /// </summary>
        private void RefreshActiveBatchAlphaModes()
        {
            var scene = Scene;
            if (scene is null)
            {
                return;
            }

            var revision = scene.CaptureVersion().TextureRevision;
            if (revision == _alphaTextureRevision)
            {
                return;
            }

            _alphaTextureRevision = revision;
            Refresh(_activeMesh);
            Refresh(_activeAvatarMesh);
            Refresh(_activeRemoteAvatarMesh);
            Refresh(_activeFlexibleMesh);
            foreach (var cell in _gpuStaticCells)
            {
                RefreshBatches(cell.Batches);
            }

            void Refresh(WorldMesh? mesh)
            {
                if (mesh?.Batches is List<WorldDrawBatch> batches)
                {
                    RefreshBatches(batches);
                }
            }

            void RefreshBatches(IList<WorldDrawBatch> batches)
            {
                for (var index = 0; index < batches.Count; index++)
                {
                    var material = batches[index].Material;
                    if (material.AutoDetectAlpha == false || material.AlphaMode != WorldAlphaMode.Opaque)
                    {
                        continue;
                    }

                    if (scene.TryGetTexture(material.TextureId, out var texture) == true && texture is { HasAlpha: true })
                    {
                        batches[index] = batches[index] with { Material = material with { AlphaMode = WorldAlphaMode.Blend } };
                    }
                }
            }
        }

        /// <summary>
        /// Rebuilds the self avatar's HUD mesh when the scene, attachment poses or viewport aspect change. HUD
        /// geometry is small, so the build runs synchronously on the render thread.
        /// </summary>
        private void UpdateHudMesh(OpenGlApi api, int pixelWidth, int pixelHeight)
        {
            var scene = Scene;
            if (scene is null || pixelHeight <= 0)
            {
                return;
            }

            var aspect = pixelWidth / (float)pixelHeight;
            var version = scene.CaptureVersion();
            var selfId = scene.CaptureSelfAvatarPresentation().AvatarId;
            var aspectChanged = MathF.Abs(aspect - _hudAspect) >= 0.001f;
            var identityChanged = version.Generation != _hudGeneration || selfId != _hudSelfId || aspectChanged;
            var contentChanged = version.Revision != _hudRevision
                || version.AvatarGeometryVersion != _hudAvatarVersion
                || version.TextureRevision != _hudTextureRevision;
            if (identityChanged == false && contentChanged == false)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (identityChanged == false
                && _hudScanTimestamp != 0
                && Stopwatch.GetElapsedTime(_hudScanTimestamp, now).TotalSeconds < HudRebuildSeconds)
            {
                return;
            }

            _hudScanTimestamp = now;
            _hudRevision = version.Revision;
            _hudAvatarVersion = version.AvatarGeometryVersion;
            _hudTextureRevision = version.TextureRevision;
            _hudGeneration = version.Generation;
            _hudSelfId = selfId;
            _hudAspect = aspect;
            var hudSnapshot = scene.CaptureHud(selfId);
            if (hudSnapshot is not null)
            {
                // The global scene/avatar revisions advance for every resident and object, but the
                // HUD mesh only changes when the self avatar's HUD subtree (or a skinned HUD pose)
                // actually changes. Comparing the captured HUD signature avoids rebuilding and
                // re-uploading the same mesh every scan interval in a busy region.
                long signature;
                lock (scene.AvatarSkinFrameLock)
                {
                    signature = ComputeHudSignature(hudSnapshot, selfId);
                }
                if (identityChanged == false && _hudContentSignatureValid == true && signature == _hudContentSignature)
                {
                    return;
                }

                _hudContentSignature = signature;
                _hudContentSignatureValid = true;
            }
            else
            {
                _hudContentSignatureValid = false;
            }

            WorldMesh? mesh = null;
            if (hudSnapshot is not null)
            {
                // The HUD mesh may read published avatar poses for skinned HUD parts; synchronize
                // with the animation tick's reusable pose buffers.
                lock (scene.AvatarSkinFrameLock)
                {
                    mesh = WorldHudOverlayBuilder.Build(hudSnapshot, selfId, aspect);
                }
            }
            if (mesh is null)
            {
                _activeHudMesh = null;
                _activeHudTextureIds.Clear();
                _activeTextureIdCache = null;
                return;
            }

            var prepared = PrepareMesh(mesh);
            if (_hudVertexArray == 0)
            {
                api.GenVertexArrays(1, out _hudVertexArray);
                api.GenBuffers(1, out _hudVertexBuffer);
                api.GenBuffers(1, out _hudIndexBuffer);
            }

            api.BindVertexArray(_hudVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _hudVertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, prepared.VertexData, prepared.VertexDataLength, OpenGlApi.DynamicDraw);
            prepared.ReleaseVertexData();
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _hudIndexBuffer);
            UploadArray(api, OpenGlApi.ElementArrayBuffer, mesh.Indices, OpenGlApi.DynamicDraw);
            ConfigureStaticVertexAttributes(api);
            _activeHudMesh = mesh;
            // HUD-only textures are not referenced by any other active mesh; tracking them keeps the
            // upload queue, the missing-texture refill and the VRAM trim from treating them as unused
            // and leaving every HUD face on the white fallback texture.
            _activeHudTextureIds = CollectTextureIds(mesh, _activeHudTextureIds);
            _activeTextureIdCache = null;
            EnqueueMissingActiveTextures();
        }

        private static long ComputeHudSignature(WorldSceneSnapshot snapshot, Guid selfId)
        {
            var hash = new HashCode();
            hash.Add(selfId);
            var hasSkinned = false;
            foreach (var worldObject in snapshot.Objects)
            {
                hash.Add(RuntimeHelpers.GetHashCode(worldObject));
                hash.Add(worldObject.Id);
                hash.Add(worldObject.Shape);
                hash.Add(worldObject.AttachmentPoint);
                hash.Add(worldObject.ParentLocalId);
                hash.Add(worldObject.Position);
                hash.Add(worldObject.Rotation);
                hash.Add(worldObject.Scale);
                hash.Add(worldObject.Color);
                hash.Add(worldObject.FaceMaterials.Count);
                if (worldObject.FaceMaterials.Count > 0)
                {
                    hash.Add(RuntimeHelpers.GetHashCode(worldObject.FaceMaterials));
                }
                if (worldObject.Geometry is { } geometry)
                {
                    hash.Add(RuntimeHelpers.GetHashCode(geometry));
                    if (geometry.Skin is not null)
                    {
                        hasSkinned = true;
                    }
                }
            }

            if (hasSkinned == true
                && snapshot.AvatarPoses.TryGetValue(selfId, out var pose) == true)
            {
                hash.Add(pose.WorldMatrices.Length);
                foreach (var matrix in pose.WorldMatrices)
                {
                    hash.Add(matrix);
                }
            }

            if (snapshot.AvatarAttachmentSkins.Count > 0)
            {
                foreach (var pair in snapshot.AvatarAttachmentSkins)
                {
                    hash.Add(pair.Key);
                    hash.Add(pair.Value.Length);
                    foreach (var matrix in pair.Value)
                    {
                        hash.Add(matrix);
                    }
                }
            }

            return hash.ToHashCode();
        }

        /// <summary>
        /// Debug: draw the worn HUD overlay. The diagnostics <c>hud</c> action turns it off so an agent
        /// can capture the world without HUD panels covering the view (the fixture's checker HUD sits
        /// across the screen centre).
        /// </summary>
        public bool HudVisible
        {
            get => _hudVisible;
            set
            {
                if (_hudVisible == value)
                {
                    return;
                }

                _hudVisible = value;
                RequestNextFrameRendering();
            }
        }

        private bool _hudVisible = true;

        /// <summary>
        /// Draws the HUD mesh with the official orthographic HUD camera after world post-processing. HUDs ignore the
        /// world camera, lighting, fog and shadows and always draw over the scene.
        /// </summary>
        private void DrawHud(OpenGlApi api, int framebuffer, int pixelWidth, int pixelHeight)
        {
            if (HudVisible == false
                || _activeHudMesh is null
                || _hudVertexArray == 0
                || _activeHudMesh.Batches.Count == 0)
            {
                return;
            }

            InvalidateMaterialTextureBindings();
            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, pixelWidth, pixelHeight);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(true);
            SetCullFace(api, true);
            api.SetCullFace(OpenGlApi.Back);
            api.Disable(OpenGlApi.Blend);
            InvalidateBlendStateCache();
            api.Clear(OpenGlApi.DepthBufferBit);
            api.UseProgram(_program);
            var aspect = pixelWidth / (float)pixelHeight;
            var projection = Matrix4x4.CreateOrthographic(aspect, 1f, 0.01f, 100f);
            api.UniformMatrix4fv(_viewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(projection));
            api.Uniform3f(_cameraPositionLocation, 0, 0, 0);
            api.Uniform1i(_lightCountLocation, 0);
            api.Uniform1i(_spotCountLocation, 0);
            for (var index = 0; index < _spotShadowEnabledLocations.Length; index++)
            {
                api.Uniform1f(_spotShadowEnabledLocations[index], 0);
            }

            api.Uniform1i(_pointShadowEnabledLocation, 0);
            api.Uniform1i(_mirrorEnabledLocation, 0);
            api.Uniform1i(_shadowCascadeCountLocation, 0);
            api.Uniform1i(_probeCountLocation, 0);
            api.Uniform1f(_fogDensityLocation, 0);
            api.Uniform1f(_atmosFogEnabledLocation, 0);
            api.Uniform1f(_waterFogEnabledLocation, 0);
            api.Uniform1f(_skinLocations.Enabled, 0);
            _skinLocations.EnabledValue = 0f;
            api.BindVertexArray(_hudVertexArray);
            foreach (var batch in _activeHudMesh.Batches)
            {
                // HUD batches are already in uniform HUD units (the projection maps
                // x to +-aspect/2 and y to +-0.5). Large worn HUD linksets contain many prims that
                // sit completely outside that range; skipping them avoids a draw call each without
                // affecting anything on screen.
                if (WorldHudLayout.IsBatchVisible(batch.SortCenter, batch.BoundingRadius, aspect) == false)
                {
                    continue;
                }

                DrawBatch(api, batch);
            }

            api.BindVertexArray(_vertexArray);
        }

        private void UploadPendingTextures(OpenGlApi api)
        {
            TrimInactiveGpuTextures(api, requiredBytes: 0);
            // Drain bursts quickly while an area streams in; steady-state scenes still upload a
            // couple per frame. The old fixed limit of two per frame made a 500-texture backlog
            // take minutes at loading frame rates.
            if (_textureUploads.Count == 0)
            {
                if (_gpuTextureBytes > _gpuTextureByteLimit && TryReduceGpuTextureResolution())
                {
                    return;
                }

                EnqueueMissingActiveTextures();
            }
            var maximumUploads = _textureUploads.Count >= 128 ? 16 : _textureUploads.Count >= 24 ? 8 : 2;

            var uploadStarted = Stopwatch.GetTimestamp();
            long uploadedBytes = 0;
            for (var upload = 0; upload < maximumUploads && _textureUploads.Count > 0; upload++)
            {
                var texture = _textureUploads.Dequeue();
                _queuedTextureUploads.Remove(texture.Id);
                if (!ActiveTextureIds().Contains(texture.Id))
                {
                    continue;
                }

                // A demand upgrade or CPU pixel release may have replaced the queued copy.
                texture = ResolveActiveTexture(texture.Id) ?? texture;
                _gpuTextures.TryGetValue(texture.Id, out var resident);
                if (!NeedsTextureUpload(texture, resident))
                {
                    continue;
                }

                var compressed = WorldTextureCompressionSupport.BcAvailable ? texture.Compressed : null;
                var firstCompressedLevel = compressed?.SelectFirstLevel(_gpuTextureDimensionLimit) ?? 0;
                var uploadTexture = compressed is not null
                    ? texture
                    : DownscaleTexture(texture, _gpuTextureDimensionLimit);
                var powerOfTwo = IsPowerOfTwo(uploadTexture.Width) && IsPowerOfTwo(uploadTexture.Height);
                var explicitMips = compressed is null && powerOfTwo && uploadTexture.MipLevels is { Count: > 0 };
                var generatedMips = compressed is null && powerOfTwo && !explicitMips && api.GenerateMipmap is not null;
                var gpuBytes = compressed?.GetByteCount(firstCompressedLevel)
                    ?? (explicitMips ? uploadTexture.ByteCount : RgbaGpuByteCount(uploadTexture.Width, uploadTexture.Height, generatedMips));
                if (uploadedBytes > 0
                    && (uploadedBytes + gpuBytes > MaximumTextureUploadBytesPerFrame
                        || Stopwatch.GetElapsedTime(uploadStarted).TotalMilliseconds >= MaximumTextureUploadMillisecondsPerFrame))
                {
                    // Keep the rest of the backlog for later frames; one huge upload must not starve the frame.
                    EnqueueTextureUpload(texture);
                    break;
                }

                var requiredBytes = gpuBytes - (resident?.ByteCount ?? 0);
                if (requiredBytes > 0 && !TrimInactiveGpuTextures(api, requiredBytes))
                {
                    // An optional upgrade must not force every other texture down a mip level.
                    if (resident is null && TryReduceGpuTextureResolution())
                    {
                        return;
                    }

                    DeferTextureUpload(texture.Id);
                    continue;
                }

                // Read the GL error state before uploading so an unrelated pass cannot reject this swap.
                var getError = api.GetError;
                if (getError is not null)
                {
                    for (var i = 0; i < 16 && getError() != 0; i++) { }
                }

                uint handle;
                var uploadedDimension = Math.Max(uploadTexture.Width, uploadTexture.Height);
                if (compressed is not null)
                {
                    handle = UploadCompressedTexture(api, compressed, firstCompressedLevel);
                    uploadedDimension = Math.Max(1, Math.Max(compressed.Width, compressed.Height) >> firstCompressedLevel);
                }
                else
                {
                    var pixels = System.Runtime.InteropServices.GCHandle.Alloc(uploadTexture.Rgba, System.Runtime.InteropServices.GCHandleType.Pinned);
                    try
                    {
                        api.GenTextures(1, out handle);
                        api.BindTexture(OpenGlApi.Texture2D, handle);
                        api.TexParameteri(
                            OpenGlApi.Texture2D,
                            OpenGlApi.TextureMinFilter,
                            explicitMips || generatedMips ? OpenGlApi.LinearMipmapLinear : OpenGlApi.Linear);
                        api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
                        api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, uploadTexture.Width, uploadTexture.Height, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, pixels.AddrOfPinnedObject());
                        if (explicitMips == true)
                        {
                            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMaxLevel, uploadTexture.MipLevels!.Count);
                            UploadMipLevels(api, uploadTexture);
                        }
                        else if (generatedMips == true)
                        {
                            api.GenerateMipmap!(OpenGlApi.Texture2D);
                        }
                    }
                    finally
                    {
                        pixels.Free();
                    }
                }

                var mipmapped = compressed is not null
                    ? compressed.LevelCount - firstCompressedLevel > 1
                    : explicitMips || generatedMips;
                if (mipmapped)
                {
                    ApplyAnisotropicFiltering(api);
                }

                var error = getError?.Invoke() ?? 0;
                if (handle == 0 || error != 0)
                {
                    _gpuTextureUploadFailures++;
                    _lastGpuTextureUploadError = error;
                    if (handle != 0)
                    {
                        api.DeleteTextures(1, ref handle);
                    }

                    if (error == OpenGlApi.OutOfMemory && resident is null && TryReduceGpuTextureResolution())
                    {
                        return;
                    }

                    DeferTextureUpload(texture.Id);
                    continue;
                }

                _gpuTextures[texture.Id] = new WorldGpuTexture(
                    handle, gpuBytes, ++_textureAccessSequence, compressed is not null,
                    texture.Width, texture.Height, uploadedDimension);
                if (resident is not null)
                {
                    var oldHandle = resident.Handle;
                    api.DeleteTextures(1, ref oldHandle);
                }

                if (compressed is not null)
                {
                    Scene?.ReleaseTexturePixels(texture.Id);
                }

                _gpuTextureBytes += requiredBytes;
                uploadedBytes += gpuBytes;
                Scene?.NoteTextureUpload();
            }
        }

        private void DeferTextureUpload(Guid id)
        {
            _textureUploadRetryAfter[id] = Stopwatch.GetTimestamp() + 2 * Stopwatch.Frequency;
        }

        private bool NeedsTextureUpload(WorldTextureAsset texture, WorldGpuTexture? resident)
        {
            var compressed = WorldTextureCompressionSupport.BcAvailable ? texture.Compressed : null;
            if (compressed is null && texture.Rgba.LongLength < (long)texture.Width * texture.Height * 4)
            {
                return false;
            }

            if (resident is null)
            {
                return true;
            }

            var longestSide = Math.Max(texture.Width, texture.Height);
            var targetDimension = compressed is not null
                ? Math.Max(1, longestSide >> compressed.SelectFirstLevel(_gpuTextureDimensionLimit))
                : Math.Max(1, longestSide / GetTextureDownscaleDivisor(longestSide, _gpuTextureDimensionLimit));
            return targetDimension != resident.UploadedDimension
                || (longestSide <= _gpuTextureDimensionLimit
                    && (resident.AssetWidth != texture.Width || resident.AssetHeight != texture.Height));
        }

        private void EnqueueTextureUpload(WorldTextureAsset texture)
        {
            if (texture.Id == Guid.Empty
                || _queuedTextureUploads.Add(texture.Id) == false)
            {
                return;
            }

            _textureUploads.Enqueue(texture);
        }

        private void EnqueueMissingActiveTextures()
        {
            const int MaximumRefill = 32;
            var added = 0;
            var now = Stopwatch.GetTimestamp();
            foreach (var textureId in ActiveTextureIds())
            {
                if (_textureUploadRetryAfter.TryGetValue(textureId, out var retryAfter))
                {
                    if (now < retryAfter)
                    {
                        continue;
                    }

                    _textureUploadRetryAfter.Remove(textureId);
                }

                var texture = ResolveActiveTexture(textureId);
                if (texture is null)
                {
                    continue;
                }

                _gpuTextures.TryGetValue(textureId, out var resident);
                if (!NeedsTextureUpload(texture, resident))
                {
                    continue;
                }

                var before = _textureUploads.Count;
                EnqueueTextureUpload(texture);
                if (_textureUploads.Count > before && ++added >= MaximumRefill)
                {
                    break;
                }
            }
        }

        /// <summary>Resolves the scene asset currently referenced by one active mesh.</summary>
        private WorldTextureAsset? ResolveActiveTexture(Guid textureId)
        {
            if (Scene?.TryGetTexture(textureId, out var current) == true)
            {
                return current;
            }

            if (_activeMesh?.Textures.TryGetValue(textureId, out var sceneTexture) == true)
            {
                return sceneTexture;
            }

            if (_activeAvatarMesh?.Textures.TryGetValue(textureId, out var avatarTexture) == true)
            {
                return avatarTexture;
            }

            if (_activeRemoteAvatarMesh?.Textures.TryGetValue(textureId, out var remoteTexture) == true)
            {
                return remoteTexture;
            }

            if (_activeFlexibleMesh?.Textures.TryGetValue(textureId, out var flexibleTexture) == true)
            {
                return flexibleTexture;
            }

            return _activeHudMesh?.Textures.TryGetValue(textureId, out var hudTexture) == true ? hudTexture : null;
        }

        private void SetTerrainPbrUniforms(OpenGlApi api, WorldTerrainPbrLayers? terrain)
        {
            api.Uniform1i(_terrainPbrLocation, terrain is null ? 0 : 1);
            if (terrain is null)
            {
                return;
            }

            var metallic = Vector4.Zero;
            var roughness = Vector4.Zero;
            var minimumAlpha = Vector4.Zero;
            var rotation = Vector4.Zero;
            for (var index = 0; index < 4; index++)
            {
                var layer = terrain.Layers[index];
                api.Uniform4f(_terrainBaseColorLocations[index], layer.BaseColor.X, layer.BaseColor.Y, layer.BaseColor.Z, layer.BaseColor.W);
                api.Uniform3f(_terrainEmissiveLocations[index], layer.Emissive.X, layer.Emissive.Y, layer.Emissive.Z);
                api.Uniform4f(_terrainTransformLocations[index], layer.Transform.Scale.X, layer.Transform.Scale.Y, layer.Transform.Offset.X, layer.Transform.Offset.Y);
                metallic[index] = layer.Metallic;
                roughness[index] = layer.Roughness;
                minimumAlpha[index] = layer.MinimumAlpha;
                rotation[index] = layer.Transform.Rotation;
            }

            api.Uniform4f(_terrainMetallicLocation, metallic.X, metallic.Y, metallic.Z, metallic.W);
            api.Uniform4f(_terrainRoughnessLocation, roughness.X, roughness.Y, roughness.Z, roughness.W);
            api.Uniform4f(_terrainMinimumAlphaLocation, minimumAlpha.X, minimumAlpha.Y, minimumAlpha.Z, minimumAlpha.W);
            api.Uniform4f(_terrainRotationLocation, rotation.X, rotation.Y, rotation.Z, rotation.W);
            api.Uniform1f(_terrainCellSizeLocation, terrain.CellSize);
        }

        /// <summary>
        /// Applies the official viewer's anisotropic filtering to a mipmapped world texture. The official
        /// quality tiers set RenderAnisotropicLevel to 0/2/4/8 (app_settings/featuretable.txt; the highest
        /// GPU profile can request 16); enabling it matters most on the steeply slanted surfaces where
        /// trilinear mip sampling alone smears a face atlas into visible blocks. The driver clamps the
        /// request to GL_MAX_TEXTURE_MAX_ANISOTROPY_EXT.
        /// </summary>
        private void ApplyAnisotropicFiltering(OpenGlApi api)
        {
            if (_anisotropicFilteringSupported == false)
            {
                return;
            }

            api.TexParameterf(OpenGlApi.Texture2D, OpenGlApi.TextureMaxAnisotropy, AnisotropyLevel);
        }

        private int AnisotropyLevel => QualityLevel switch
        {
            // Matches the official featuretable tiers: Low disables anisotropy, Balanced 2x, High 4x,
            // Ultra 8x (the highest GPU profile can request 16x).
            0 => 1,
            1 => 2,
            2 => 4,
            _ => 8,
        };

        private static void UploadMipLevels(OpenGlApi api, WorldTextureAsset texture)
        {
            var width = texture.Width;
            var height = texture.Height;
            for (var level = 0; level < texture.MipLevels!.Count; level++)
            {
                width = Math.Max(1, width / 2);
                height = Math.Max(1, height / 2);
                var levelPixels = System.Runtime.InteropServices.GCHandle.Alloc(texture.MipLevels[level], System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    api.TexImage2D(OpenGlApi.Texture2D, level + 1, OpenGlApi.Rgba, width, height, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, levelPixels.AddrOfPinnedObject());
                }
                finally
                {
                    levelPixels.Free();
                }
            }
        }

        /// <summary>
        /// Uploads a BC1/BC3 chain. Every level, including the base, arrives pre-compressed from the decode
        /// worker, so the render thread only issues the texture calls.
        /// </summary>
        private static uint UploadCompressedTexture(OpenGlApi api, WorldCompressedTexture compressed, int firstLevel)
        {
            var compressedUpload = api.CompressedTexImage2D
                ?? throw new NotSupportedException("The OpenGL context does not provide glCompressedTexImage2D.");
            var internalFormat = compressed.Format == WorldTextureCompression.Bc3
                ? OpenGlApi.Dxt5Rgba
                : OpenGlApi.Dxt1Rgb;
            api.GenTextures(1, out var handle);
            api.BindTexture(OpenGlApi.Texture2D, handle);
            api.TexParameteri(
                OpenGlApi.Texture2D,
                OpenGlApi.TextureMinFilter,
                compressed.LevelCount - firstLevel > 1 ? OpenGlApi.LinearMipmapLinear : OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMaxLevel, compressed.LevelCount - firstLevel - 1);
            for (var level = firstLevel; level < compressed.Levels.Count; level++)
            {
                var width = Math.Max(1, compressed.Width >> level);
                var height = Math.Max(1, compressed.Height >> level);
                var data = compressed.Levels[level];
                var levelPixels = System.Runtime.InteropServices.GCHandle.Alloc(data, System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    compressedUpload(
                        OpenGlApi.Texture2D,
                        level - firstLevel,
                        internalFormat,
                        width,
                        height,
                        0,
                        data.Length,
                        levelPixels.AddrOfPinnedObject());
                }
                finally
                {
                    levelPixels.Free();
                }
            }

            return handle;
        }

        private int DrawSceneBatches(
            OpenGlApi api,
            Vector3 eye,
            Vector3 forward,
            Matrix4x4 viewProjection,
            WorldFrustum? frustum = null,
            WorldReflectionProbe? excludedMirror = null,
            bool mainView = false,
            int mainFramebuffer = 0,
            int mainWidth = 0,
            int mainHeight = 0)
        {
            InvalidateBlendStateCache();
            var scenePassStart = mainView == true ? Stopwatch.GetTimestamp() : 0L;
            if (mainView == true)
            {
                _sceneDrawTicks = 0;
                _sceneScanTicks = 0;
                _sceneSubmitTicks = 0;
                _sceneTransparentSortTicks = 0;
                PublishDrawnTextureProjectedRadii();
                PollStaticCellOcclusion(api);
                Array.Clear(_drawKindBatches);
                Array.Clear(_drawKindTriangles);
                Array.Clear(_drawKindTransparentBatches);
                Array.Clear(_drawKindTransparentTriangles);
                _drawTransparentBatches = 0;
                _drawTransparentPreWaterBatches = 0;
                _drawTransparentPostWaterBatches = 0;
                _drawTransparentTriangles = 0;
                _drawOpaqueBatches = 0;
                _drawOpaqueTriangles = 0;
                _drawBatchesNormalMapped = 0;
                _drawBatchesPbr = 0;
                _drawBatchesEmissive = 0;
                _drawBatchesGlow = 0;
                _drawBatchesBump = 0;
                _drawBatchesFullbright = 0;
                _drawBatchesTerrain = 0;
                _drawMaterialUniformCalls = 0;
                _drawMaterialUniformSkips = 0;
                _drawTextureBindCalls = 0;
                _drawTextureBindSkips = 0;
                _drawModelUniformCalls = 0;
                _drawModelUniformSkips = 0;
                _drawExclusionMaskUniformCalls = 0;
                _drawExclusionMaskUniformSkips = 0;
                _drawCullFaceCalls = 0;
                _drawCullFaceSkips = 0;
                _impostorBatchesSkipped = 0;
                _waterExclusionBatchesSeen = 0;
                _waterExclusionBatchesVisible = 0;
                _avatarTransparentThreePassBatches = 0;
                _avatarTransparentTwoPassBatches = 0;
            }

            InvalidateMaterialTextureBindings();
            api.Uniform1i(_textureLocation, 0);
            // HDR scene target: the world, sky, captured probes and water copies are all linear;
            // decodeSceneColor() in the shader skips its sRGB decode and the final output is linear.
            api.Uniform1i(_hdrSceneLocation, _hdrSceneActive ? 1 : 0);
            api.Uniform1i(_normalTextureLocation, 1);
            api.Uniform1i(_specularTextureLocation, 2);
            api.Uniform1i(_emissiveTextureLocation, 3);
            api.Uniform1i(_occlusionTextureLocation, 4);
            // Culling works in render pixels: use the main pass's actual target height and vertical
            // FOV. The old fixed 60 deg/Bounds.Height pair ignored zoom and render scaling, submitting
            // sub-pixel batches when zoomed out and culling visibly large geometry when zoomed in.
            // Probe/mirror passes use a 90 deg projection unless the caller supplies the main size.
            var focalHeight = mainView == true && mainHeight > 0
                ? (float)mainHeight
                : MathF.Max(1f, (float)Bounds.Height);
            var focalFieldOfView = mainView == true ? _currentFieldOfView : MathF.PI / 2f;
            var focalPixels = MathF.Max(1f, focalHeight) / (2f * MathF.Tan(focalFieldOfView * 0.5f));
            // The static mesh is built with a margin beyond the draw distance so camera movement does not
            // trigger rebuilds; the extra ring is culled here, per batch, at draw time.
            var drawDistance = GetDrawDistance();
            // The weak-GPU tier culls more aggressively; the high tiers let small details through.
            var minimumPixelRadius = SelectQualityMinimumPixelRadius(QualityLevel);
            if (_capturingWaterReflection == true)
            {
                // Reflected content is wave-distorted and low-contrast; cull small and distant
                // geometry harder than the direct view so the mirror pass submits less.
                drawDistance = MathF.Min(drawDistance, 96f);
                minimumPixelRadius *= 2f;
            }
            var transparent = _transparentBatches;
            transparent.Clear();
            var transparentHasWater = false;
            // Set when a visible invisiprim/water-exclusion face was culled from the colour pass;
            // the face is then drawn into the water-exclusion alpha mask before the refraction copy.
            var exclusionSeen = false;
            var count = 0;
            if (_staticMeshUsesCells == true)
            {
                foreach (var cell in _gpuStaticCells)
                {
                    if (frustum is not null && frustum.IntersectsSphere(cell.Layout.Center, cell.Layout.BoundsRadius) == false)
                    {
                        continue;
                    }

                    if (ShouldSkipOccludedCell(cell) == true)
                    {
                        _frameOccludedStaticCells++;
                        Interlocked.Increment(ref _occludedStaticCells);
                        continue;
                    }

                    DrawOpaquePass(cell.Batches, cell.VertexArray, null, 0);
                }
            }
            else
            {
                DrawOpaquePass(_activeMesh?.Batches, _vertexArray, null, 0);
            }
            if (_activeMesh is null || _activeAvatarMesh?.Generation == _activeMesh.Generation)
            {
                DrawOpaquePass(_activeAvatarMesh?.Batches, _avatarVertexArray, _selfSkin, 1);
            }
            if (_activeMesh is null || _activeRemoteAvatarMesh?.Generation == _activeMesh.Generation)
            {
                DrawOpaquePass(_activeRemoteAvatarMesh?.Batches, _remoteAvatarVertexArray, _remoteSkin, 2);
            }
            DrawOpaquePass(_activeFlexibleMesh?.Batches, _flexibleVertexArray, null, 3);

            if (mainView == true)
            {
                // Land Owners belongs immediately after the opaque terrain/objects and before the
                // transparent pass, like LLDrawPoolTerrain::renderDeferred: water and glass must
                // blend over the ownership tint, not be covered by it.
                DrawParcelOwners(api, viewProjection, eye, eye + forward);
                InvalidateMaterialTextureBindings();
            }

            // Split alpha submissions the way LLDrawPoolAlpha does: content on the far side of the
            // water plane renders before the water pass so the refraction copy contains it, and the
            // near side renders after (lldrawpoolalpha.cpp:592-596; pipeline.cpp:4165-4176). Under
            // water the roles flip because the surface is viewed from below. Mirror and probe
            // captures have no refraction copy, so they keep the single depth-sorted list.
            var transparentPre = _transparentPreWaterBatches;
            var transparentPost = _transparentPostWaterBatches;
            transparentPre.Clear();
            transparentPost.Clear();
            var waterPlane = WaterHeight;
            if (mainView == false || waterPlane is not { } plane)
            {
                transparentPost.AddRange(transparent);
            }
            else
            {
                var underwaterEye = eye.Y < plane;
                foreach (var entry in transparent)
                {
                    var centerY = BatchDrawCenter(entry.Batch, entry.Skin).Y;
                    var drawPre = entry.Batch.Material.IsWater == false
                        && (underwaterEye ? centerY > plane : centerY < plane);
                    if (drawPre)
                    {
                        transparentPre.Add(entry);
                    }
                    else
                    {
                        transparentPost.Add(entry);
                    }
                }
            }

            transparent.Clear();
            if (mainView == true)
            {
                _drawTransparentPreWaterBatches = transparentPre.Count;
                _drawTransparentPostWaterBatches = transparentPost.Count;
                _sceneTimingActive = true;
            }

            var sortStart = mainView == true ? Stopwatch.GetTimestamp() : 0L;
            transparentPre.Sort((left, right) => right.Depth.CompareTo(left.Depth));
            if (mainView == true)
            {
                _sceneTransparentSortTicks += Stopwatch.GetTimestamp() - sortStart;
            }

            // Pre-water transparency is part of the opaque scene colour sampled by refraction.
            DrawTransparentList(transparentPre);

            // The transparent pass may include the water plane, which samples the opaque scene colour.
            // Copy the opaque result before any transparency draws into the source target.
            var waterCopy = mainView == true && transparentHasWater == true && mainWidth > 0 && mainHeight > 0;
            if (mainView == true)
            {
                // The reflection capture runs before the next frame's scene pass; remember whether
                // water was actually on screen so a camera facing away does not re-render it.
                _waterVisibleLastFrame = transparentHasWater;
            }
            var waterMaskPass = waterCopy == true
                && exclusionSeen == true
                && _waterExclusionEnabled == true
                && _waterRefractionEnabled == true
                && _waterRefractionSupported == true;
            if (waterMaskPass == true)
            {
                // Invisiprim/water-exclusion faces write alpha 0 into the scene target just before the
                // copy, so the copy's alpha channel doubles as the water mask (1 elsewhere).
                DrawWaterExclusionMask(api, frustum, eye, drawDistance, focalPixels, minimumPixelRadius);
            }

            if (waterCopy == true)
            {
                CopySceneForWaterRefraction(api, mainFramebuffer, mainWidth, mainHeight);                if (waterMaskPass == true)
                {
                    // The mask lives only in the copy; restore the scene alpha so later passes and
                    // the window composite never see the masked-out pixels.
                    _waterExclusionMaskValid = _waterRefractionActive;
                    RestoreSceneAlpha(api);
                }
            }

            sortStart = mainView == true ? Stopwatch.GetTimestamp() : 0L;
            transparentPost.Sort((left, right) => right.Depth.CompareTo(left.Depth));
            if (mainView == true)
            {
                _sceneTransparentSortTicks += Stopwatch.GetTimestamp() - sortStart;
            }

            InvalidateBlendStateCache();
            DrawTransparentList(transparentPost);

            if (mainView == true)
            {
                _sceneTimingActive = false;
                DrawTransparentHighlight(api, viewProjection, frustum, eye, drawDistance, focalPixels, minimumPixelRadius);
            }

            if (mainView == true)
            {
                // Test the cell proxies against the finished depth buffer; the next frame's cell loop
                // consumes the results without a synchronous query read.
                IssueStaticCellOcclusionQueries(api);
            }

            api.Uniform1f(_skinLocations.Enabled, 0);
            _skinLocations.EnabledValue = 0f;
            if (mainView == true)
            {
                _sceneDrawMilliseconds = _sceneDrawTicks * 1000.0 / Stopwatch.Frequency;
                _sceneSubmitMilliseconds = _sceneSubmitTicks * 1000.0 / Stopwatch.Frequency;
                // DrawBatch's own time that is not the glDrawElements call: material uniforms,
                // texture binds, model/skin setup and blend/cull state.
                _sceneSetupMilliseconds = Math.Max(0, _sceneDrawTicks - _sceneSubmitTicks) * 1000.0 / Stopwatch.Frequency;
                _sceneTransparentSortMilliseconds = _sceneTransparentSortTicks * 1000.0 / Stopwatch.Frequency;
                _sceneCullMilliseconds = _sceneScanTicks * 1000.0 / Stopwatch.Frequency;
                // Everything in the pass that is neither a DrawBatch, the alpha sort nor the batch
                // scan: pass setup, land-owners and water-copy passes, occlusion query issue, etc.
                var remainingTicks = Stopwatch.GetTimestamp()
                    - scenePassStart
                    - _sceneDrawTicks
                    - _sceneScanTicks
                    - _sceneTransparentSortTicks;
                _sceneOtherMilliseconds = Math.Max(0, remainingTicks) * 1000.0 / Stopwatch.Frequency;
            }

            return count;

            void DrawTransparentList(
                IReadOnlyList<(WorldDrawBatch Batch, uint VertexArray, SkinPaletteBinding? Skin, float Depth, int Kind)> entries)
            {
                foreach (var entry in entries)
                {
                    var drawStart = mainView == true ? Stopwatch.GetTimestamp() : 0L;
                    api.BindVertexArray(entry.VertexArray);
                    if (mainView == true)
                    {
                        RecordDrawStat(entry.Kind, entry.Batch, transparent: true);
                    }

                    if (mainView == true && entry.Batch.Material.AvatarTransparent == true)
                    {
                        // Hair and skirt use the viewer's transparent joint sequence: above 64x64 px
                        // (MIN_PIXEL_AREA_3PASS_HAIR) draw the colour, depth-only and colour passes;
                        // below it, draw inside (front-culled) then outside (back-culled, depth writes).
                        var sortCenter = BatchDrawCenter(entry.Batch, entry.Skin);
                        var batchDistance = MathF.Max(Vector3.Distance(sortCenter, eye), 0.001f);
                        var pixelRadius = entry.Batch.BoundingRadius * focalPixels / batchDistance;
                        var pixelArea = MathF.PI * pixelRadius * pixelRadius;
                        if (pixelArea > 64f * 64f)
                        {
                            _avatarTransparentThreePassBatches++;
                            DrawBatch(api, entry.Batch, entry.Skin, avatarTransparentPass: 1);
                            DrawBatch(api, entry.Batch, entry.Skin, avatarTransparentPass: 2);
                            DrawBatch(api, entry.Batch, entry.Skin, avatarTransparentPass: 3);
                        }
                        else
                        {
                            _avatarTransparentTwoPassBatches++;
                            DrawBatch(api, entry.Batch, entry.Skin, avatarTransparentPass: 4);
                            DrawBatch(api, entry.Batch, entry.Skin, avatarTransparentPass: 5);
                        }

                        api.ColorMask(true, true, true, true);
                        api.SetCullFace(OpenGlApi.Back);
                        if (mainView == true)
                        {
                            _sceneDrawTicks += Stopwatch.GetTimestamp() - drawStart;
                        }

                        continue;
                    }

                    DrawBatch(api, entry.Batch, entry.Skin);
                    if (mainView == true)
                    {
                        _sceneDrawTicks += Stopwatch.GetTimestamp() - drawStart;
                    }
                }
            }

            void DrawOpaquePass(IReadOnlyList<WorldDrawBatch>? batches, uint vertexArray, SkinPaletteBinding? skin, int kind)
            {
                if (mainView == false)
                {
                    DrawOpaque(batches, vertexArray, skin, kind);
                    return;
                }

                // Attribute the batch-scan time without timing every individual check: the pass wall
                // time minus the DrawBatch calls accumulated inside DrawOpaque is the culling and
                // transparent-list collection cost.
                var wallStart = Stopwatch.GetTimestamp();
                var drawBefore = _sceneDrawTicks;
                _sceneTimingActive = true;
                DrawOpaque(batches, vertexArray, skin, kind);
                _sceneTimingActive = false;
                var wallTicks = Stopwatch.GetTimestamp() - wallStart;
                var drawTicks = _sceneDrawTicks - drawBefore;
                _sceneScanTicks += Math.Max(0, wallTicks - drawTicks);
            }

            void DrawOpaque(IReadOnlyList<WorldDrawBatch>? batches, uint vertexArray, SkinPaletteBinding? skin, int kind)
            {
                if (batches is null)
                {
                    return;
                }

                api.BindVertexArray(vertexArray);
                foreach (var batch in batches)
                {
                    if (mainView == true && batch.Material.WaterExclusion)
                    {
                        _waterExclusionBatchesSeen++;
                    }

                    var sortCenter = BatchDrawCenter(batch, skin);
                    if ((frustum is not null && frustum.IntersectsSphere(sortCenter, batch.BoundingRadius) == false)
                        || (batch.Material.IsWater && (_waterEnabled == false || _capturingWaterReflection == true))
                        || (excludedMirror is { } mirror && IsInsideMirrorVolume(sortCenter, mirror)))
                    {
                        continue;
                    }

                    // Batches below a pixel of projected radius cost a full draw call and state
                    // setup while contributing almost nothing; dense regions otherwise submit
                    // thousands of them every frame.
                    var distance = Vector3.Distance(sortCenter, eye);
                    if (distance - batch.BoundingRadius > drawDistance)
                    {
                        continue;
                    }

                    if (batch.BoundingRadius * focalPixels / MathF.Max(distance, 0.001f) < minimumPixelRadius)
                    {
                        continue;
                    }

                    if (batch.Material.WaterExclusion)
                    {
                        // Invisiprim faces never contribute colour; the main view records them for
                        // the alpha mask pass, mirror and probe passes drop them silently.
                        exclusionSeen = mainView == true;
                        if (mainView == true)
                        {
                            _waterExclusionBatchesVisible++;
                        }

                        continue;
                    }

                    // A baked impostor's own batches are represented by its billboard card, which is
                    // drawn after the scene pass; only avatars that already have a bake are hidden.
                    // Mirrors and probe captures still draw the full avatar: cards are not rendered
                    // into those targets, so hiding the batches there would make the avatar vanish.
                    if (mainView == true && skin is not null && IsImpostorBatch(batch, skin, eye))
                    {
                        continue;
                    }

                    if (mainView == true)
                    {
                        // Feed the texture-demand scan with the projected size of geometry that was
                        // actually submitted, not the object's bounding radius.
                        RecordDrawnTextureProjectedRadius(
                            batch.Material,
                            batch.BoundingRadius / MathF.Max(distance, 0.001f));
                    }

                    count++;
                    if (batch.Material.AlphaMode == WorldAlphaMode.Blend)
                    {
                        transparent.Add((batch, vertexArray, skin, Vector3.Dot(sortCenter - eye, forward), kind));
                        transparentHasWater |= batch.Material.IsWater;
                    }
                    else
                    {
                        if (mainView == true)
                        {
                            RecordDrawStat(kind, batch, transparent: false);
                            var drawStart = Stopwatch.GetTimestamp();
                            DrawBatch(api, batch, skin);
                            _sceneDrawTicks += Stopwatch.GetTimestamp() - drawStart;
                        }
                        else
                        {
                            DrawBatch(api, batch, skin);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Records one drawn main-view batch into the draw-call breakdown. Counters reset at the start of
        /// each main-view pass, so /status.meshBuilds.drawStats describes exactly the frame's submissions;
        /// material-feature counts count draw calls, not prims, which is the unit instancing/permutations
        /// can remove.
        /// </summary>
        /// <summary>
        /// Publishes the largest projected radius (bounding radius / distance) each texture reached
        /// on batches actually submitted during the last second. The texture-demand scan uses this
        /// instead of the object-level radius estimate, matching the viewer's last-frame face-area
        /// accounting: culled batches and screen-space-tiny faces no longer keep a texture hot.
        /// The snapshot is rebuilt once per second and is immutable once published.
        /// </summary>
        private void PublishDrawnTextureProjectedRadii()
        {
            var now = Stopwatch.GetTimestamp();
            if (_lastDrawnTexturePublishTimestamp != 0
                && now - _lastDrawnTexturePublishTimestamp < Stopwatch.Frequency)
            {
                return;
            }

            _lastDrawnTexturePublishTimestamp = now;
            var snapshot = new Dictionary<Guid, float>(_drawnTextureProjectedRadii);
            lock (_drawnTextureProjectedRadiiGate)
            {
                _publishedDrawnTextureProjectedRadii = snapshot;
            }

            _drawnTextureProjectedRadii.Clear();
        }

        /// <summary>
        /// Diagnostics: the last published per-texture drawn projected radius map (radius / distance),
        /// or null before the first main pass. Consumers only read it; it is replaced, never mutated.
        /// </summary>
        public IReadOnlyDictionary<Guid, float>? CaptureDrawnTextureProjectedRadii()
        {
            lock (_drawnTextureProjectedRadiiGate)
            {
                return _publishedDrawnTextureProjectedRadii;
            }
        }

        private void RecordDrawnTextureProjectedRadius(WorldSurfaceMaterial material, float projectedRadius)
        {
            RecordTexture(material.TextureId);
            RecordTexture(material.NormalTextureId);
            RecordTexture(material.SpecularTextureId);
            RecordTexture(material.PbrMetallicRoughnessTextureId);
            RecordTexture(material.PbrEmissiveTextureId);
            RecordTexture(material.OcclusionTextureId);

            void RecordTexture(Guid textureId)
            {
                if (textureId == Guid.Empty)
                {
                    return;
                }

                if (_drawnTextureProjectedRadii.TryGetValue(textureId, out var current) == false
                    || projectedRadius > current)
                {
                    _drawnTextureProjectedRadii[textureId] = projectedRadius;
                }
            }
        }

        private void RecordDrawStat(int kind, WorldDrawBatch batch, bool transparent)
        {
            if ((uint)kind >= (uint)_drawKindBatches.Length)
            {
                kind = 0;
            }

            var triangles = Math.Max(0, batch.IndexCount) / 3;
            _drawKindBatches[kind]++;
            _drawKindTriangles[kind] += triangles;
            if (transparent)
            {
                _drawTransparentBatches++;
                _drawTransparentTriangles += triangles;
                _drawKindTransparentBatches[kind]++;
                _drawKindTransparentTriangles[kind] += triangles;
            }
            else
            {
                _drawOpaqueBatches++;
                _drawOpaqueTriangles += triangles;
            }

            var material = batch.Material;
            if (material.NormalTextureId != Guid.Empty)
            {
                _drawBatchesNormalMapped++;
            }
            if (material.PbrMaterialId != Guid.Empty || material.PbrMetallicRoughnessTextureId != Guid.Empty)
            {
                _drawBatchesPbr++;
            }
            if (material.PbrEmissiveTextureId != Guid.Empty || material.EmissiveColor != Vector3.Zero)
            {
                _drawBatchesEmissive++;
            }
            if (material.Glow > 0)
            {
                _drawBatchesGlow++;
            }
            if (material.Bump != 0)
            {
                _drawBatchesBump++;
            }
            if (material.Fullbright == true)
            {
                _drawBatchesFullbright++;
            }
            if (batch.IsTerrain == true)
            {
                _drawBatchesTerrain++;
            }
        }

        /// <summary>
        /// Enables or disables face culling only when the tracked state differs. All viewport cull
        /// toggles go through this method, so the tracked value stays authoritative; a new GL context
        /// clears it and forces the first upload.
        /// </summary>
        private void SetCullFace(OpenGlApi api, bool enabled)
        {
            if (_cullFaceEnabled == enabled)
            {
                _drawCullFaceSkips++;
                return;
            }

            if (enabled)
            {
                api.Enable(OpenGlApi.CullFaceCapability);
            }
            else
            {
                api.Disable(OpenGlApi.CullFaceCapability);
            }

            _cullFaceEnabled = enabled;
            _drawCullFaceCalls++;
        }

        private void InvalidateBlendStateCache()
        {
            _blendEnabledState = null;
            _depthMaskState = null;
            _hasCachedBlendFunc = false;
        }

        private void SetBlendEnabled(OpenGlApi api, bool enabled)
        {
            if (_blendEnabledState == enabled)
            {
                return;
            }

            if (enabled)
            {
                api.Enable(OpenGlApi.Blend);
            }
            else
            {
                api.Disable(OpenGlApi.Blend);
            }

            _blendEnabledState = enabled;
        }

        private void SetDepthMask(OpenGlApi api, bool enabled)
        {
            if (_depthMaskState == enabled)
            {
                return;
            }

            api.DepthMask(enabled);
            _depthMaskState = enabled;
        }

        private void SetSceneBlendFunc(OpenGlApi api, uint source, uint destination)
        {
            if (_hasCachedBlendFunc == true
                && _cachedBlendSource == source
                && _cachedBlendDestination == destination)
            {
                return;
            }

            api.BlendFunc(source, destination);
            _cachedBlendSource = source;
            _cachedBlendDestination = destination;
            _hasCachedBlendFunc = true;
        }

        /// <summary>
        /// Diagnostics override for the legacy emboss bump: 0 uses each material's own bump value,
        /// 1/2/3 force brightness/darkness/both on every classic material for an A/B capture.
        /// </summary>
        public void SetLegacyBumpOverride(int mode)
        {
            EnsureUiThread();
            _debugForceLegacyBump = mode is >= 1 and <= 3 ? (byte)mode : (byte)0;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Diagnostics/live A/B for HDR rendering: when enabled the main scene target becomes
        /// RGBA16F, the world and sky write linear colour, and the post pass applies exposure plus
        /// ACES Hill (mode 1) or Khronos Neutral (mode 2) before sRGB encoding. Requires quality
        /// above Low (the scene target path). Falls back to the LDR target when the GPU cannot
        /// render to RGBA16F.
        /// </summary>
        public void SetTonemap(bool enabled, int mode, float exposure, float mix)
        {
            EnsureUiThread();
            var nextMode = mode is 1 or 2 ? mode : 1;
            var nextExposure = Math.Clamp(exposure, 0.05f, 8f);
            var nextMix = Math.Clamp(mix, 0f, 1f);
            if (_hdrTonemapRequested == enabled
                && _tonemapMode == nextMode
                && _tonemapExposure == nextExposure
                && _tonemapMix == nextMix)
            {
                return;
            }

            _hdrTonemapRequested = enabled;
            _tonemapMode = nextMode;
            _tonemapExposure = nextExposure;
            _tonemapMix = nextMix;
            if (_sceneFramebuffer != 0)
            {
                _sceneTargetFormatDirty = true;
            }

            DiagnosticsHub.Record("renderer", "Tonemap settings changed.", new
            {
                enabled,
                mode = nextMode,
                exposure = nextExposure,
                mix = nextMix,
                sceneTargetDirty = _sceneTargetFormatDirty,
            });

            // Captured reflections and probes carry the previous colour space; re-capture them.
            Array.Clear(_capturedProbeKeys);
            _mirrorCaptured = false;
            RequestNextFrameRendering();
        }

        private void DrawBatch(
            OpenGlApi api,
            WorldDrawBatch batch,
            SkinPaletteBinding? skin = null,
            bool waterExclusionMask = false,
            int avatarTransparentPass = 0)
        {
            SetSkinUniforms(api, _skinLocations, batch, skin);
            var modelTransform = GetModelTransform(batch);
            if (_modelUniformDirty == true || modelTransform != _lastModelUniform)
            {
                api.UniformMatrix4fv(_modelLocation, 1, false, MatrixToOpenGlColumnMajor(modelTransform));
                _lastModelUniform = modelTransform;
                _modelUniformDirty = false;
                _drawModelUniformCalls++;
            }
            else
            {
                _drawModelUniformSkips++;
            }

            var exclusionMaskValue = waterExclusionMask ? 1f : 0f;
            if (_lastWaterExclusionMaskUniform != exclusionMaskValue)
            {
                api.Uniform1f(_waterExclusionMaskPassLocation, exclusionMaskValue);
                _lastWaterExclusionMaskUniform = exclusionMaskValue;
                _drawExclusionMaskUniformCalls++;
            }
            else
            {
                _drawExclusionMaskUniformSkips++;
            }
            var material = batch.Material;
            var baseTexture = BindTexture(api, 0, material.TextureId);
            // Diagnostics channel isolation: binding an empty id selects the flat fallback and clears the
            // corresponding material flag, so an A/B capture shows exactly what the map contributes.
            var normalTexture = BindTexture(api, 1, _debugDisableNormalMaps == true ? Guid.Empty : material.NormalTextureId);
            var specularTextureId = material.SpecularTextureId != Guid.Empty
                ? material.SpecularTextureId
                : material.PbrMetallicRoughnessTextureId;
            var specularTexture = BindTexture(api, 2, _debugDisableSpecularMaps == true ? Guid.Empty : specularTextureId);
            var emissiveTexture = BindTexture(api, 3, _debugDisableEmissiveMaps == true ? Guid.Empty : material.PbrEmissiveTextureId);
            var occlusionTexture = BindTexture(api, 4, _debugDisableOcclusionMaps == true ? Guid.Empty : material.OcclusionTextureId);
            if (material.IsWater
                && _environmentWaterNormalTextureId != Guid.Empty
                && _gpuTextures.TryGetValue(_environmentWaterNormalTextureId, out var waterNormalTexture))
            {
                // Water faces have no emissive map, so the emissive sampler (unit 3) is reused for
                // the region water normal_map without exceeding the 16-sampler shader budget. The
                // bind cache is invalidated so the next batch rebinds its own emissive texture.
                if (_activeMaterialTextureUnit != 3)
                {
                    api.ActiveTexture(OpenGlApi.Texture0 + 3);
                    _activeMaterialTextureUnit = 3;
                }

                api.BindTexture(OpenGlApi.Texture2D, waterNormalTexture.Handle);
                waterNormalTexture.LastAccess = ++_textureAccessSequence;
                _boundMaterialTextureHandles[3] = 0;
            }
            if (material.IsWater)
            {
                // Water has no specular map, so the specular sampler (unit 2) carries the whole-scene
                // planar reflection rendered from a camera mirrored across the water plane. The
                // shader only samples it in the water branch, and the specular-map path is skipped
                // for water faces.
                var waterReflection = _waterReflectionEnabled
                    && _waterReflectionCaptured
                    && _waterReflectionReady
                    && QualityLevel >= 2
                    && _capturingWaterReflection == false
                    && _waterReflectionColorTexture != 0;
                if (waterReflection)
                {
                    if (_activeMaterialTextureUnit != 2)
                    {
                        api.ActiveTexture(OpenGlApi.Texture0 + 2);
                        _activeMaterialTextureUnit = 2;
                    }

                    api.BindTexture(OpenGlApi.Texture2D, _waterReflectionColorTexture);
                    _boundMaterialTextureHandles[2] = 0;
                    api.UniformMatrix4fv(
                        _waterReflectionViewProjectionLocation,
                        1,
                        false,
                        MatrixToOpenGlColumnMajor(_waterReflectionViewProjection));
                }

                api.Uniform1i(
                    _waterReflectionEnabledLocation,
                    waterReflection == false ? 0 : _waterReflectionDebugEnabled == true ? 2 : 1);

                // Water has no occlusion map, so the occlusion sampler (unit 4) carries the opaque
                // scene copy for screen-space refraction. The shader only reads it in the water
                // branch and the occlusion path is skipped for water faces.
                var waterRefraction = _waterRefractionEnabled && _waterRefractionActive && _waterRefractionTexture != 0;
                if (waterRefraction)
                {
                    if (_activeMaterialTextureUnit != 4)
                    {
                        api.ActiveTexture(OpenGlApi.Texture0 + 4);
                        _activeMaterialTextureUnit = 4;
                    }

                    api.BindTexture(OpenGlApi.Texture2D, _waterRefractionTexture);
                    _boundMaterialTextureHandles[4] = 0;
                }

                var waterDepth = waterRefraction
                    && _waterShorelineEnabled
                    && _waterDepthSupported
                    && _waterDepthActive
                    && _waterRefractionDepthTexture != 0
                    && material.NormalTextureId == Guid.Empty;
                if (waterDepth)
                {
                    // The normal sampler (unit 1) is unused by water faces (their normal map is the
                    // EEP water track asset on the emissive unit), so the full-resolution scene-depth
                    // copy rides there for the shoreline fade.
                    if (_activeMaterialTextureUnit != 1)
                    {
                        api.ActiveTexture(OpenGlApi.Texture0 + 1);
                        _activeMaterialTextureUnit = 1;
                    }

                    api.BindTexture(OpenGlApi.Texture2D, _waterRefractionDepthTexture);
                    _boundMaterialTextureHandles[1] = 0;
                }

                api.Uniform1f(_waterRefractionEnabledLocation, waterRefraction ? 1f : 0f);
                api.Uniform1f(_waterDepthEnabledLocation, waterDepth ? 1f : 0f);
                api.Uniform1f(_waterDepthDebugLocation, _waterDepthDebugEnabled ? 1f : 0f);
                api.Uniform1f(_waterExclusionEnabledLocation, _waterExclusionEnabled && _waterExclusionMaskValid ? 1f : 0f);
                api.Uniform1f(_waterExclusionDebugLocation, _waterExclusionDebugEnabled ? 1f : 0f);
                api.Uniform1f(_waterRefractionBlurLocation, _waterRefractionBlurEnabled ? 1f : 0f);
            }
            if (batch.IsTerrain == true)
            {
                for (var index = 0; index < _terrainTextureLocations.Length; index++)
                {
                    var textureId = index < batch.TerrainTextureIds.Count ? batch.TerrainTextureIds[index] : Guid.Empty;
                    BindTexture(api, index, textureId);
                    api.Uniform1i(_terrainTextureLocations[index], index);
                }
            }

            var baseTransform = material.GetShaderTextureTransform(_shaderTimeSeconds);
            SetMaterialUniform2f(api, MaterialUniformSlot.TextureScale, _textureScaleLocation, baseTransform.Scale.X, baseTransform.Scale.Y);
            SetMaterialUniform2f(api, MaterialUniformSlot.TextureOffset, _textureOffsetLocation, baseTransform.Offset.X, baseTransform.Offset.Y);
            SetMaterialUniform1f(api, MaterialUniformSlot.TextureRotation, _textureRotationLocation, baseTransform.Rotation);
            SetMaterialUniform1i(api, MaterialUniformSlot.LegacyTextureTransforms, _legacyTextureTransformsLocation, material.UsesCenteredTextureTransform ? 1 : 0);
            SetMaterialUniform1i(api, MaterialUniformSlot.LinearColorFactors, _linearColorFactorsLocation, material.ColorFactorsAreLinear ? 1 : 0);
            SetMaterialUniform1i(api, MaterialUniformSlot.AlphaMode, _alphaModeLocation, (int)material.AlphaMode);
            SetMaterialUniform1f(api, MaterialUniformSlot.FlipTextureV, _flipTextureVLocation, material.FlipTextureV ? 1 : 0);
            SetMaterialUniform1i(api, MaterialUniformSlot.FlipTextureInputV, _flipTextureInputVLocation, material.FlipTextureInputV ? 1 : 0);
            SetMaterialUniform1i(api, MaterialUniformSlot.TextureCoordinateSet, _textureCoordinateSetLocation, material.TextureCoordinateSet);
            SetMaterialUniform1i(api, MaterialUniformSlot.NormalTextureCoordinateSet, _normalTextureCoordinateSetLocation, material.NormalTextureCoordinateSet);
            SetMaterialUniform1i(api, MaterialUniformSlot.PbrTextureCoordinateSet, _pbrTextureCoordinateSetLocation, material.PbrMetallicRoughnessTextureCoordinateSet);
            SetMaterialUniform1i(api, MaterialUniformSlot.EmissiveTextureCoordinateSet, _emissiveTextureCoordinateSetLocation, material.PbrEmissiveTextureCoordinateSet);
            SetMaterialUniform1i(api, MaterialUniformSlot.OcclusionTextureCoordinateSet, _occlusionTextureCoordinateSetLocation, material.OcclusionTextureCoordinateSet);
            var normalTransform = material.NormalTextureTransform ?? baseTransform;
            var pbrTransform = material.PbrMetallicRoughnessTextureTransform ?? baseTransform;
            var emissiveTransform = material.PbrEmissiveTextureTransform ?? baseTransform;
            var occlusionTransform = material.OcclusionTextureTransform ?? baseTransform;
            SetMaterialUniform4f(api, MaterialUniformSlot.NormalTextureTransform, _normalTextureTransformLocation, normalTransform.Scale.X, normalTransform.Scale.Y, normalTransform.Offset.X, normalTransform.Offset.Y);
            SetMaterialUniform1f(api, MaterialUniformSlot.NormalTextureRotation, _normalTextureRotationLocation, normalTransform.Rotation);
            SetMaterialUniform1f(api, MaterialUniformSlot.NormalScale, _normalScaleLocation, material.NormalScale);
            // Legacy emboss bump: only for classic materials without a normal map or PBR data.
            // Values 1-3 select brightness/darkness/both; the shader derives the normals from the
            // base texture's luminance gradient, using the uploaded texture's texel size.
            var legacyBump = _debugForceLegacyBump != 0
                ? _debugForceLegacyBump
                : material.Bump is > 0 and < 4
                    && material.NormalTextureId == Guid.Empty
                    && material.PbrMaterialId == Guid.Empty
                    && material.PbrMetallicRoughnessTextureId == Guid.Empty
                        ? material.Bump
                        : 0;
            SetMaterialUniform1f(api, MaterialUniformSlot.LegacyBump, _legacyBumpLocation, legacyBump);
            var baseTexel = 1f / 64f;
            if (material.TextureId != Guid.Empty
                && _gpuTextures.TryGetValue(material.TextureId, out var baseTextureRecord) == true
                && baseTextureRecord.UploadedDimension > 0)
            {
                baseTexel = 1f / baseTextureRecord.UploadedDimension;
            }

            SetMaterialUniform2f(api, MaterialUniformSlot.BaseTexel, _baseTexelLocation, baseTexel, baseTexel);
            SetMaterialUniform4f(api, MaterialUniformSlot.PbrTextureTransform, _pbrTextureTransformLocation, pbrTransform.Scale.X, pbrTransform.Scale.Y, pbrTransform.Offset.X, pbrTransform.Offset.Y);
            SetMaterialUniform1f(api, MaterialUniformSlot.PbrTextureRotation, _pbrTextureRotationLocation, pbrTransform.Rotation);
            SetMaterialUniform4f(api, MaterialUniformSlot.EmissiveTextureTransform, _emissiveTextureTransformLocation, emissiveTransform.Scale.X, emissiveTransform.Scale.Y, emissiveTransform.Offset.X, emissiveTransform.Offset.Y);
            SetMaterialUniform1f(api, MaterialUniformSlot.EmissiveTextureRotation, _emissiveTextureRotationLocation, emissiveTransform.Rotation);
            SetMaterialUniform4f(api, MaterialUniformSlot.OcclusionTextureTransform, _occlusionTextureTransformLocation, occlusionTransform.Scale.X, occlusionTransform.Scale.Y, occlusionTransform.Offset.X, occlusionTransform.Offset.Y);
            SetMaterialUniform1f(api, MaterialUniformSlot.OcclusionTextureRotation, _occlusionTextureRotationLocation, occlusionTransform.Rotation);
            SetMaterialUniform1f(api, MaterialUniformSlot.OcclusionTextureEnabled, _occlusionTextureEnabledLocation, occlusionTexture ? 1 : 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.OcclusionStrength, _occlusionStrengthLocation, material.OcclusionStrength);
            SetMaterialUniform3f(
                api,
                MaterialUniformSlot.PbrFactors,
                _pbrFactorsLocation,
                material.Metallic,
                material.Roughness,
                // A PBR material may carry only factors (no metallic-roughness texture), so the flag
                // must come from the material identity, not from the texture binding. The shader still
                // requires a bound texture (uMaterialFlags.z) before sampling the MR channels.
                material.PbrMaterialId != Guid.Empty || material.PbrMetallicRoughnessTextureId != Guid.Empty ? 1 : 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.EmissiveTextureEnabled, _emissiveTextureEnabledLocation, emissiveTexture ? 1 : 0);
            SetMaterialUniform4f(api, MaterialUniformSlot.MaterialColor, _materialColorLocation, material.Color.X, material.Color.Y, material.Color.Z, material.Color.W);
            SetMaterialUniform4f(api, MaterialUniformSlot.MaterialFlags, _materialFlagsLocation, baseTexture ? 1 : 0, normalTexture ? 1 : 0, specularTexture ? 1 : 0, material.Fullbright ? 1 : 0);
            SetMaterialUniform1i(api, MaterialUniformSlot.Unlit, _unlitLocation, material.IsUnlit ? 1 : 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.DebugTintPbr, _debugTintPbrLocation, _debugTintPbr ? 1 : 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.Glow, _glowLocation, material.Glow);
            var pbrSpecular = material.Metallic * (1 - material.Roughness * 0.75f);
            var placeholderSpecular = Math.Max(Math.Max(material.SpecularStrength, pbrSpecular), material.Shiny / 3f * 0.35f);
            var legacyMaterial = material.LegacyMaterialId != Guid.Empty;
            // Legacy materials carry glossiness in the specular exponent (materialF.glsl:204,307);
            // the shader uses uLegacySpecular.z to replace the GGX highlight with the LUT term.
            var specularAlpha = legacyMaterial ? material.SpecularGlossiness : placeholderSpecular;
            SetMaterialUniform4f(api, MaterialUniformSlot.Specular, _specularLocation, material.SpecularColor.X, material.SpecularColor.Y, material.SpecularColor.Z, specularAlpha);
            SetMaterialUniform3f(
                api,
                MaterialUniformSlot.LegacySpecular,
                _legacySpecularLocation,
                material.SpecularGlossiness,
                material.EnvironmentIntensity,
                legacyMaterial ? 1 : 0);
            SetMaterialUniform3f(api, MaterialUniformSlot.Emissive, _emissiveLocation, material.EmissiveColor.X, material.EmissiveColor.Y, material.EmissiveColor.Z);
            SetMaterialUniform1f(api, MaterialUniformSlot.AlphaCutoff, _alphaCutoffLocation, material.AlphaMode == WorldAlphaMode.Mask ? material.AlphaCutoff : 0);
            SetMaterialUniform1i(
                api,
                MaterialUniformSlot.RenderMode,
                _renderModeLocation,
                material.IsWater == true ? 2 : batch.IsTerrain == true ? 1 : 0);
            SetMaterialUniform1i(api, MaterialUniformSlot.TerrainDebug, _terrainDebugLocation, batch.IsTerrain == true && _terrainDebugEnabled == true ? 1 : 0);
            var starts = TerrainValues(batch.TerrainHeightStarts, 0);
            var ranges = TerrainValues(batch.TerrainHeightRanges, 1);
            SetMaterialUniform4f(api, MaterialUniformSlot.TerrainHeightStarts, _terrainHeightStartsLocation, starts.X, starts.Y, starts.Z, starts.W);
            SetMaterialUniform4f(api, MaterialUniformSlot.TerrainHeightRanges, _terrainHeightRangesLocation, ranges.X, ranges.Y, ranges.Z, ranges.W);
            SetTerrainPbrUniforms(api, batch.IsTerrain == true ? batch.TerrainPbr : null);

            if (material.DoubleSided == true)
            {
                SetCullFace(api, false);
            }
            else
            {
                SetCullFace(api, true);
            }

            if (waterExclusionMask)
            {
                // The exclusion mask pass writes only the alpha channel (the caller masks colour)
                // and must replace alpha rather than blend it, so blending stays disabled.
                SetBlendEnabled(api, false);
                SetDepthMask(api, false);
            }
            else if (avatarTransparentPass != 0)
            {
                // LLViewerJoint's transparent joint sequence for classic hair and skirt
                // (llviewerjoint.cpp:95-130):
                //   1/3 = colour passes with depth writes off, culling off;
                //   2   = depth-only pass (colour mask off, depth writes on);
                //   4/5 = below 64x64 px: inside faces (front-cull) then outside faces (back-cull).
                SetBlendEnabled(api, true);
                SetSceneBlendFunc(api, OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
                switch (avatarTransparentPass)
                {
                    case 2:
                        SetBlendEnabled(api, false);
                        SetDepthMask(api, true);
                        api.ColorMask(false, false, false, false);
                        SetCullFace(api, false);
                        break;
                    case 4:
                        SetDepthMask(api, false);
                        api.ColorMask(true, true, true, true);
                        SetCullFace(api, true);
                        api.SetCullFace(OpenGlApi.Front);
                        break;
                    case 5:
                        SetDepthMask(api, true);
                        api.ColorMask(true, true, true, true);
                        SetCullFace(api, true);
                        api.SetCullFace(OpenGlApi.Back);
                        break;
                    default:
                        SetDepthMask(api, false);
                        api.ColorMask(true, true, true, true);
                        SetCullFace(api, false);
                        break;
                }
            }
            else if (material.AlphaMode == WorldAlphaMode.Blend)
            {
                SetBlendEnabled(api, true);
                SetSceneBlendFunc(api, OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
                SetDepthMask(api, false);
            }
            else
            {
                SetBlendEnabled(api, false);
                SetDepthMask(api, true);
            }

            if (_sceneTimingActive == true)
            {
                var submitStart = Stopwatch.GetTimestamp();
                api.DrawElements(
                    OpenGlApi.Triangles,
                    batch.IndexCount,
                    OpenGlApi.UnsignedInt,
                    new IntPtr(batch.StartIndex * sizeof(uint)));
                _sceneSubmitTicks += Stopwatch.GetTimestamp() - submitStart;
            }
            else
            {
                api.DrawElements(
                    OpenGlApi.Triangles,
                    batch.IndexCount,
                    OpenGlApi.UnsignedInt,
                    new IntPtr(batch.StartIndex * sizeof(uint)));
            }
        }

        private static Vector4 TerrainValues(IReadOnlyList<float> values, float fallback)
        {
            return new Vector4(
                values.Count > 0 ? values[0] : fallback,
                values.Count > 1 ? values[1] : fallback,
                values.Count > 2 ? values[2] : fallback,
                values.Count > 3 ? values[3] : fallback);
        }

        private void SetLightUniforms(OpenGlApi api, IReadOnlyList<WorldPointLight> lights)
        {
            var count = Math.Min(lights.Count, _lightPositionLocations.Length);
            api.Uniform1i(_lightCountLocation, count);
            for (var index = 0; index < _lightPositionLocations.Length; index++)
            {
                if (index < count)
                {
                    var light = lights[index];
                    api.Uniform3f(_lightPositionLocations[index], light.Position.X, light.Position.Y, light.Position.Z);
                    api.Uniform3f(_lightColorLocations[index], light.Color.X, light.Color.Y, light.Color.Z);
                    api.Uniform4f(_lightParamsLocations[index], light.Radius, light.Cutoff, light.Falloff, 0);
                }
                else
                {
                    api.Uniform3f(_lightPositionLocations[index], 0, 0, 0);
                    api.Uniform3f(_lightColorLocations[index], 0, 0, 0);
                    api.Uniform4f(_lightParamsLocations[index], 0, 0, 0, 0);
                }
            }
        }

        private void SetSpotLightUniforms(OpenGlApi api, IReadOnlyList<WorldSpotLight> spotLights)
        {
            var count = Math.Min(spotLights.Count, _spotPositionLocations.Length);
            api.Uniform1i(_spotCountLocation, count);
            for (var index = 0; index < _spotPositionLocations.Length; index++)
            {
                if (index < count)
                {
                    var light = spotLights[index];
                    api.Uniform3f(_spotPositionLocations[index], light.Position.X, light.Position.Y, light.Position.Z);
                    api.Uniform3f(_spotColorLocations[index], light.Color.X, light.Color.Y, light.Color.Z);
                    api.Uniform3f(_spotDirectionLocations[index], light.Direction.X, light.Direction.Y, light.Direction.Z);
                    api.Uniform4f(_spotParamsLocations[index], light.Radius, light.Cutoff, light.Falloff, light.CosineOuter);
                    var hasTexture = light.TextureId != Guid.Empty && _gpuTextures.ContainsKey(light.TextureId);
                    api.Uniform3f(_spotExtraLocations[index], light.Focus, light.Ambiance, hasTexture ? 1 : 0);
                    api.UniformMatrix4fv(_spotMatrixLocations[index], 1, false, MatrixToOpenGlColumnMajor(light.ProjectorMatrix));
                    BindTexture(api, 6 + index, light.TextureId);
                    api.Uniform1i(_spotTextureLocations[index], 6 + index);
                }
                else
                {
                    api.Uniform3f(_spotPositionLocations[index], 0, 0, 0);
                    api.Uniform3f(_spotColorLocations[index], 0, 0, 0);
                    api.Uniform3f(_spotDirectionLocations[index], 0, 0, -1);
                    api.Uniform4f(_spotParamsLocations[index], 0, 0, 0, 1);
                    api.Uniform3f(_spotExtraLocations[index], 0, 0, 0);
                    api.UniformMatrix4fv(_spotMatrixLocations[index], 1, false, MatrixToOpenGlColumnMajor(Matrix4x4.Identity));
                }
            }
        }

        private void SetProbeUniforms(OpenGlApi api, IReadOnlyList<WorldReflectionProbe> probes, int maximumProbes = int.MaxValue)
        {
            var count = Math.Min(Math.Min(probes.Count, maximumProbes), _probePositionLocations.Length);
            api.Uniform1i(_probeCountLocation, count);
            for (var index = 0; index < _probePositionLocations.Length; index++)
            {
                if (index < count)
                {
                    var probe = probes[index];
                    api.Uniform3f(_probePositionLocations[index], probe.Position.X, probe.Position.Y, probe.Position.Z);
                    api.Uniform4f(_probeParamsLocations[index], probe.Ambiance, probe.ClipDistance, probe.Flags, 0);
                    if (index < _probeBoxLocations.Length)
                    {
                        api.Uniform3f(_probeAxisXLocations[index], probe.AxisX.X, probe.AxisX.Y, probe.AxisX.Z);
                        api.Uniform3f(_probeAxisYLocations[index], probe.AxisY.X, probe.AxisY.Y, probe.AxisY.Z);
                        api.Uniform3f(_probeAxisZLocations[index], probe.AxisZ.X, probe.AxisZ.Y, probe.AxisZ.Z);
                        api.Uniform4f(_probeBoxLocations[index], probe.Extents.X, probe.Extents.Y, probe.Extents.Z, probe.IsBox ? 1 : 0);
                    }
                }
                else
                {
                    api.Uniform3f(_probePositionLocations[index], 0, 0, 0);
                    api.Uniform4f(_probeParamsLocations[index], 0, 0, 0, 0);
                    if (index < _probeBoxLocations.Length)
                    {
                        api.Uniform3f(_probeAxisXLocations[index], 0, 0, 0);
                        api.Uniform3f(_probeAxisYLocations[index], 0, 0, 0);
                        api.Uniform3f(_probeAxisZLocations[index], 0, 0, 0);
                        api.Uniform4f(_probeBoxLocations[index], 0, 0, 0, 0);
                    }
                }
            }
        }

        private void DrawParticles(OpenGlApi api, Vector3 cameraPositionRender, Vector3 cameraFocusRender, float maximumDistance)
        {
            var cameraDirection = cameraPositionRender - cameraFocusRender;
            var particleNormal = cameraDirection.LengthSquared() > 0.000001f ? Vector3.Normalize(cameraDirection) : Vector3.UnitY;
            var captureStart = Stopwatch.GetTimestamp();
            var batches = _particles.CaptureBatches(cameraPositionRender, maximumDistance, particleNormal);
            _particleCaptureMilliseconds = Stopwatch.GetElapsedTime(captureStart).TotalMilliseconds;
            var captureTimings = _particles.CaptureTimings;
            _particleCollectMilliseconds = captureTimings.CollectMilliseconds;
            _particleSortMilliseconds = captureTimings.SortMilliseconds;
            _particleVertexMilliseconds = captureTimings.VertexMilliseconds;
            _particleStagingMilliseconds = 0;
            _particleSubmitMilliseconds = 0;
            if (batches.Count == 0)
            {
                return;
            }

            // The simulator writes the final interleaved layout directly (position, normal, UV,
            // colour), so the per-batch pools upload as-is: no per-frame staging copy or second
            // float buffer to grow.
            const int floatsPerVertex = 12;
            var totalBytes = 0;
            foreach (var batch in batches)
            {
                totalBytes += batch.VertexCount * floatsPerVertex * sizeof(float);
            }

            api.BindVertexArray(_particleVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _particleVertexBuffer);
            var submitStart = Stopwatch.GetTimestamp();
            if (_particleVertexBufferCapacityBytes < totalBytes)
            {
                var capacity = Math.Max(totalBytes, _particleVertexBufferCapacityBytes * 2);
                api.BufferData(
                    OpenGlApi.ArrayBuffer,
                    new IntPtr(capacity),
                    IntPtr.Zero,
                    OpenGlApi.DynamicDraw);
                _particleVertexBufferCapacityBytes = capacity;
            }

            var byteOffset = 0;
            foreach (var batch in batches)
            {
                var byteCount = batch.VertexCount * floatsPerVertex * sizeof(float);
                var vertexHandle = System.Runtime.InteropServices.GCHandle.Alloc(
                    batch.Vertices,
                    System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    api.BufferSubData(
                        OpenGlApi.ArrayBuffer,
                        new IntPtr(byteOffset),
                        new IntPtr(byteCount),
                        vertexHandle.AddrOfPinnedObject());
                }
                finally
                {
                    vertexHandle.Free();
                }

                byteOffset += byteCount;
            }

            var stride = floatsPerVertex * sizeof(float);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(1);
            api.VertexAttribPointer(1, 3, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
            api.EnableVertexAttribArray(2);
            api.VertexAttribPointer(2, 2, OpenGlApi.Float, false, stride, new IntPtr(6 * sizeof(float)));
            api.EnableVertexAttribArray(3);
            api.VertexAttribPointer(3, 4, OpenGlApi.Float, false, stride, new IntPtr(8 * sizeof(float)));
            SetParticleMaterialUniforms(api);
            SetCullFace(api, false);
            api.Enable(OpenGlApi.Blend);
            api.DepthMask(false);
            var firstVertex = 0;
            InvalidateMaterialTextureBindings();
            foreach (var batch in batches)
            {
                BindTexture(api, 0, batch.TextureId);
                api.Uniform1i(_textureLocation, 0);
                api.Uniform4f(_materialFlagsLocation, 1, 0, 0, batch.Fullbright ? 1 : 0);
                api.BlendFunc(ToOpenGlBlend(batch.BlendSource, destination: false), ToOpenGlBlend(batch.BlendDest, destination: true));
                api.DrawArrays(OpenGlApi.Triangles, firstVertex, batch.VertexCount);
                firstVertex += batch.VertexCount;
            }

            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            SetCullFace(api, true);
            _particleSubmitMilliseconds = Stopwatch.GetElapsedTime(submitStart).TotalMilliseconds;
        }

        private void SetParticleMaterialUniforms(OpenGlApi api)
        {
            api.Uniform1i(_textureLocation, 0);
            api.Uniform1i(_normalTextureLocation, 1);
            api.Uniform1i(_specularTextureLocation, 2);
            api.Uniform1i(_emissiveTextureLocation, 3);
            api.Uniform1i(_occlusionTextureLocation, 4);
            api.Uniform2f(_textureScaleLocation, 1, 1);
            api.Uniform2f(_textureOffsetLocation, 0, 0);
            api.Uniform1f(_textureRotationLocation, 0);
            api.Uniform1i(_legacyTextureTransformsLocation, 1);
            api.Uniform1i(_linearColorFactorsLocation, 0);
            api.Uniform1i(_alphaModeLocation, (int)WorldAlphaMode.Blend);
            api.Uniform1f(_flipTextureVLocation, 1);
            api.Uniform1i(_flipTextureInputVLocation, 0);
            api.Uniform1i(_textureCoordinateSetLocation, 0);
            api.Uniform1i(_normalTextureCoordinateSetLocation, 0);
            api.Uniform1i(_pbrTextureCoordinateSetLocation, 0);
            api.Uniform1i(_emissiveTextureCoordinateSetLocation, 0);
            api.Uniform1i(_occlusionTextureCoordinateSetLocation, 0);
            api.Uniform4f(_normalTextureTransformLocation, 1, 1, 0, 0);
            api.Uniform1f(_normalTextureRotationLocation, 0);
            api.Uniform1f(_normalScaleLocation, 1);
            api.Uniform4f(_pbrTextureTransformLocation, 1, 1, 0, 0);
            api.Uniform1f(_pbrTextureRotationLocation, 0);
            api.Uniform4f(_emissiveTextureTransformLocation, 1, 1, 0, 0);
            api.Uniform1f(_emissiveTextureRotationLocation, 0);
            api.Uniform4f(_occlusionTextureTransformLocation, 1, 1, 0, 0);
            api.Uniform1f(_occlusionTextureRotationLocation, 0);
            api.Uniform1f(_occlusionTextureEnabledLocation, 0);
            api.Uniform1f(_occlusionStrengthLocation, 1);
            api.Uniform3f(_pbrFactorsLocation, 0, 1, 0);
            api.Uniform1f(_emissiveTextureEnabledLocation, 0);
            api.Uniform4f(_materialColorLocation, 1, 1, 1, 1);
            api.Uniform1i(_unlitLocation, 0);
            api.Uniform1i(_mirrorEnabledLocation, 0);
            api.Uniform1f(_glowLocation, 0);
            api.Uniform4f(_specularLocation, 0, 0, 0, 0);
            api.Uniform3f(_emissiveLocation, 0, 0, 0);
            api.Uniform1f(_alphaCutoffLocation, 0);
            api.Uniform1i(_renderModeLocation, 0);
            api.Uniform1i(_terrainDebugLocation, 0);
            api.Uniform1i(_terrainPbrLocation, 0);
        }

        /// <summary>Maps LLPartData blend functions to OpenGL; unsupported destination-alpha modes use source alpha.</summary>
        private static uint ToOpenGlBlend(byte blend, bool destination)
        {
            return blend switch
            {
                0 => OpenGlApi.One,
                1 => OpenGlApi.Zero,
                2 => OpenGlApi.DestinationColor,
                3 => OpenGlApi.SourceColor,
                4 => OpenGlApi.OneMinusDestinationColor,
                5 => OpenGlApi.OneMinusSourceColor,
                7 => OpenGlApi.SourceAlpha,
                9 => OpenGlApi.OneMinusSourceAlpha,
                _ => destination == true ? OpenGlApi.OneMinusSourceAlpha : OpenGlApi.SourceAlpha,
            };
        }

        private void InvalidateMaterialTextureBindings()
        {
            Array.Clear(_boundMaterialTextureHandles);
            _activeMaterialTextureUnit = -1;
            InvalidateMaterialUniformCache();
        }

        private bool BindTexture(OpenGlApi api, int unit, Guid textureId)
        {
            uint handle;
            var found = false;            if (DebugUvChecker == true && unit == 0)
            {
                // Replace the base texture with the UV checkerboard; the material's transform and
                // sampling flags stay in place so the image shows the actual sampled texture space.
                handle = EnsureUvDebugCheckerTexture(api);
                found = true;
            }
            else if (textureId != Guid.Empty && _gpuTextures.TryGetValue(textureId, out var texture) == true)
            {
                texture.LastAccess = ++_textureAccessSequence;
                handle = texture.Handle;
                found = true;
            }
            else
            {
                handle = _checkerTexture;
            }

            // Most materials only have a base texture; rebinding the same checker texture to the
            // normal/specular/emissive/occlusion units for every one of the ~1,600 visible batches
            // dominated the draw thread. Track per-unit bindings within a batch pass instead.
            if (unit >= 0 && unit < _boundMaterialTextureHandles.Length)
            {
                if (_boundMaterialTextureHandles[unit] == handle)
                {
                    _drawTextureBindSkips++;
                    return found;
                }

                _boundMaterialTextureHandles[unit] = handle;
            }

            if (_activeMaterialTextureUnit != unit)
            {
                api.ActiveTexture(OpenGlApi.Texture0 + checked((uint)unit));
                _activeMaterialTextureUnit = unit;
            }
            _drawTextureBindCalls++;
            api.BindTexture(OpenGlApi.Texture2D, handle);
            return found;
        }

        private enum MaterialUniformSlot
        {
            TextureScale = 0,
            TextureOffset,
            TextureRotation,
            LegacyTextureTransforms,
            LinearColorFactors,
            AlphaMode,
            FlipTextureV,
            FlipTextureInputV,
            TextureCoordinateSet,
            NormalTextureCoordinateSet,
            PbrTextureCoordinateSet,
            EmissiveTextureCoordinateSet,
            OcclusionTextureCoordinateSet,
            NormalTextureTransform,
            NormalTextureRotation,
            NormalScale,
            PbrTextureTransform,
            PbrTextureRotation,
            EmissiveTextureTransform,
            EmissiveTextureRotation,
            OcclusionTextureTransform,
            OcclusionTextureRotation,
            OcclusionTextureEnabled,
            OcclusionStrength,
            PbrFactors,
            EmissiveTextureEnabled,
            MaterialColor,
            MaterialFlags,
            Unlit,
            DebugTintPbr,
            Glow,
            Specular,
            LegacySpecular,
            Emissive,
            AlphaCutoff,
            RenderMode,
            TerrainDebug,
            TerrainHeightStarts,
            TerrainHeightRanges,
            LegacyBump,
            BaseTexel,
            ModelMatrix,
            Count,
        }

        private const int MaterialUniformSlotCount = (int)MaterialUniformSlot.Count;
        private readonly int[] _uniformCacheLocations = new int[MaterialUniformSlotCount];
        private readonly int[] _uniformCacheCounts = new int[MaterialUniformSlotCount];
        private readonly float[] _uniformCacheValues = new float[MaterialUniformSlotCount * 16];

        /// <summary>
        /// Reduces the draw thread's uniform submission. Most material uniforms (coordinate sets,
        /// flags, default transforms, terrain values) are identical from batch to batch; the old
        /// path issued about 45 glUniform calls for every one of the 1,500-2,000 visible batches.
        /// </summary>
        private void SetMaterialUniform1i(OpenGlApi api, MaterialUniformSlot slot, int location, int value)
        {
            var index = (int)slot;
            var offset = index * 16;
            if (_uniformCacheLocations[index] == location
                && _uniformCacheCounts[index] == 1
                && _uniformCacheValues[offset] == value)
            {
                _drawMaterialUniformSkips++;
                return;
            }

            _drawMaterialUniformCalls++;
            api.Uniform1i(location, value);
            _uniformCacheLocations[index] = location;
            _uniformCacheCounts[index] = 1;
            _uniformCacheValues[offset] = value;
        }

        private void SetMaterialUniform1f(OpenGlApi api, MaterialUniformSlot slot, int location, float value)
        {
            var index = (int)slot;
            var offset = index * 16;
            if (_uniformCacheLocations[index] == location
                && _uniformCacheCounts[index] == 1
                && _uniformCacheValues[offset] == value)
            {
                _drawMaterialUniformSkips++;
                return;
            }

            _drawMaterialUniformCalls++;
            api.Uniform1f(location, value);
            _uniformCacheLocations[index] = location;
            _uniformCacheCounts[index] = 1;
            _uniformCacheValues[offset] = value;
        }

        private void SetMaterialUniform2f(OpenGlApi api, MaterialUniformSlot slot, int location, float x, float y)
        {
            var index = (int)slot;
            var offset = index * 16;
            if (_uniformCacheLocations[index] == location
                && _uniformCacheCounts[index] == 2
                && _uniformCacheValues[offset] == x
                && _uniformCacheValues[offset + 1] == y)
            {
                _drawMaterialUniformSkips++;
                return;
            }

            _drawMaterialUniformCalls++;
            api.Uniform2f(location, x, y);
            _uniformCacheLocations[index] = location;
            _uniformCacheCounts[index] = 2;
            _uniformCacheValues[offset] = x;
            _uniformCacheValues[offset + 1] = y;
        }

        private void SetMaterialUniform3f(OpenGlApi api, MaterialUniformSlot slot, int location, float x, float y, float z)
        {
            var index = (int)slot;
            var offset = index * 16;
            if (_uniformCacheLocations[index] == location
                && _uniformCacheCounts[index] == 3
                && _uniformCacheValues[offset] == x
                && _uniformCacheValues[offset + 1] == y
                && _uniformCacheValues[offset + 2] == z)
            {
                _drawMaterialUniformSkips++;
                return;
            }

            _drawMaterialUniformCalls++;
            api.Uniform3f(location, x, y, z);
            _uniformCacheLocations[index] = location;
            _uniformCacheCounts[index] = 3;
            _uniformCacheValues[offset] = x;
            _uniformCacheValues[offset + 1] = y;
            _uniformCacheValues[offset + 2] = z;
        }

        private void SetMaterialUniform4f(OpenGlApi api, MaterialUniformSlot slot, int location, float x, float y, float z, float w)
        {
            var index = (int)slot;
            var offset = index * 16;
            if (_uniformCacheLocations[index] == location
                && _uniformCacheCounts[index] == 4
                && _uniformCacheValues[offset] == x
                && _uniformCacheValues[offset + 1] == y
                && _uniformCacheValues[offset + 2] == z
                && _uniformCacheValues[offset + 3] == w)
            {
                _drawMaterialUniformSkips++;
                return;
            }

            _drawMaterialUniformCalls++;
            api.Uniform4f(location, x, y, z, w);
            _uniformCacheLocations[index] = location;
            _uniformCacheCounts[index] = 4;
            _uniformCacheValues[offset] = x;
            _uniformCacheValues[offset + 1] = y;
            _uniformCacheValues[offset + 2] = z;
            _uniformCacheValues[offset + 3] = w;
        }

        private void SetMaterialUniformMatrix(OpenGlApi api, MaterialUniformSlot slot, int location, float[] values)
        {
            var index = (int)slot;
            var offset = index * 16;
            if (_uniformCacheLocations[index] == location && _uniformCacheCounts[index] == 16)
            {
                var matches = true;
                for (var component = 0; component < 16; component++)
                {
                    if (_uniformCacheValues[offset + component] != values[component])
                    {
                        matches = false;
                        break;
                    }
                }

                if (matches == true)
                {
                    _drawMaterialUniformSkips++;
                    return;
                }
            }

            _drawMaterialUniformCalls++;
            api.UniformMatrix4fv(location, 1, false, values);
            _uniformCacheLocations[index] = location;
            _uniformCacheCounts[index] = 16;
            Array.Copy(values, 0, _uniformCacheValues, offset, 16);
        }

        private void InvalidateMaterialUniformCache()
        {
            Array.Clear(_uniformCacheCounts);
        }

        private void ResetGpuTextureBudget()
        {
            _textureUploadRetryAfter.Clear();
            _maximumGpuTextureDimension = QualityLevel >= 3 ? UltraGpuTextureDimension : MaximumGpuTextureDimension;
            _gpuTextureDimensionLimit = _maximumGpuTextureDimension;
            _gpuTextureByteLimit = QualityLevel switch
            {
                <= 0 => LowQualityGpuTextureBytes,
                1 => MaximumGpuTextureBytes,
                _ => HighQualityGpuTextureBytes,
            };
        }

        private bool TrimInactiveGpuTextures(OpenGlApi api, long requiredBytes)
        {
            while (_gpuTextureBytes + requiredBytes > _gpuTextureByteLimit)
            {
                if (!EvictOldestInactiveTexture(api, ActiveTextureIds()))
                {
                    return false;
                }
            }

            return true;
        }

        private bool TryReduceGpuTextureResolution()
        {
            if (_gpuTextureDimensionLimit <= MinimumGpuTextureDimension)
            {
                return false;
            }

            _gpuTextureDimensionLimit /= 2;
            _gpuTextureResolutionReductions++;
            _textureUploadRetryAfter.Clear();

            // Reclaim space before trying new uploads at this dimension. The refill picks up
            // discarded queue entries once these replacements have been processed.
            _textureUploads.Clear();
            _queuedTextureUploads.Clear();
            foreach (var id in ActiveTextureIds())
            {
                if (_gpuTextures.TryGetValue(id, out var resident)
                    && resident.UploadedDimension > _gpuTextureDimensionLimit
                    && ResolveActiveTexture(id) is { } texture)
                {
                    EnqueueTextureUpload(texture);
                }
            }

            return true;
        }

        private static long RgbaGpuByteCount(int width, int height, bool mipmapped)
        {
            var bytes = (long)width * height * 4;
            while (mipmapped && (width > 1 || height > 1))
            {
                width = Math.Max(1, width / 2);
                height = Math.Max(1, height / 2);
                bytes += (long)width * height * 4;
            }

            return bytes;
        }

        private HashSet<Guid> ActiveTextureIds()
        {
            if (_activeTextureIdCache is { } cached)
            {
                return cached;
            }

            var nextIndex = 1 - _activeTextureIdPublishedIndex;
            var textures = _activeTextureIdBuffers[nextIndex];
            textures.Clear();
            textures.UnionWith(_activeHudTextureIds);
            textures.UnionWith(_activeAvatarTextureIds);
            textures.UnionWith(_activeStaticTextureIds);
            textures.UnionWith(_activeRemoteAvatarTextureIds);
            textures.UnionWith(_activeFlexibleTextureIds);
            textures.UnionWith(_activeEnvironmentTextureIds);
            textures.Remove(Guid.Empty);
            _activeTextureIdCache = textures;
            _activeTextureIdPublishedIndex = nextIndex;
            Scene?.SetActiveTextureIds(textures);
            return textures;
        }

        private static void AddMaterialTextureIds(HashSet<Guid> textures, WorldSurfaceMaterial material)
        {
            textures.Add(material.TextureId);
            textures.Add(material.NormalTextureId);
            textures.Add(material.SpecularTextureId);
            textures.Add(material.PbrMetallicRoughnessTextureId);
            textures.Add(material.PbrEmissiveTextureId);
            textures.Add(material.OcclusionTextureId);
        }

        private bool EvictOldestInactiveTexture(OpenGlApi api, IReadOnlySet<Guid> activeTextures)
        {
            var oldest = default(KeyValuePair<Guid, WorldGpuTexture>);
            var found = false;
            foreach (var pair in _gpuTextures)
            {
                if (activeTextures.Contains(pair.Key))
                {
                    continue;
                }

                if (found == false || pair.Value.LastAccess < oldest.Value.LastAccess)
                {
                    oldest = pair;
                    found = true;
                }
            }

            if (found == false)
            {
                return false;
            }

            var handle = oldest.Value.Handle;
            api.DeleteTextures(1, ref handle);
            _gpuTextures.Remove(oldest.Key);
            _gpuTextureBytes -= oldest.Value.ByteCount;
            _gpuTextureEvictions++;
            return true;
        }

        private void PostRendererReady(string backendName)
        {
            Dispatcher.UIThread.Post(() =>
            {
                _backendName = backendName;
                InitializationError = null;
                FailureDetail = null;
                _lastStatusUpdate = DateTimeOffset.UtcNow;
                StatusText = $"{_backendName} · waiting for scene";
                DiagnosticsHub.Record("renderer", "OpenGL renderer ready.", new
                {
                    backend = backendName,
                    size = new[] { Bounds.Width, Bounds.Height },
                });
            });
        }

        private void PostRendererFailure(string summary, string detail)
        {
            Dispatcher.UIThread.Post(() =>
            {
                InitializationError = summary;
                FailureDetail = detail;
                StatusText = detail;
                DiagnosticsHub.Record("renderer", summary, new { detail });
            });
        }

        private void RecordMeshBuildFailure(long revision, Exception exception)
        {
            Volatile.Write(ref _meshPreparationError, exception.Message);
            Interlocked.Exchange(ref _meshFailureRevision, revision);
            DiagnosticsHub.Record("renderer", "Mesh preparation failed.", new
            {
                revision,
                type = exception.GetType().Name,
                message = exception.Message,
            });
            Trace.TraceError($"3D mesh preparation failed: {exception}");
        }

        private void UpdateStatusText()
        {
            var now = DateTimeOffset.UtcNow;
            var elapsed = now - _lastStatusUpdate;
            if (elapsed < TimeSpan.FromSeconds(1))
            {
                return;
            }

            var frames = Interlocked.Read(ref _renderedFrames);
            var uploads = Interlocked.Read(ref _meshUploads);
            // Prefer the frame timer's 600-frame mean. A one-second rendered-frame delta swings with a
            // single hitch (and with the status update's own cost), so it can report the 40s while the
            // measured frame interval is a steady 16.7 ms; the mean tracks what the renderer sustains.
            var meanIntervalMilliseconds = _frameTimer.MeanIntervalMilliseconds;
            var framesPerSecond = meanIntervalMilliseconds > 0
                ? 1000.0 / meanIntervalMilliseconds
                : (frames - _lastReportedFrames) / elapsed.TotalSeconds;
            var uploadDelta = uploads - _lastReportedUploads;
            var scene = Scene;
            var camera = Camera;
            var meshStatus = $"{_triangleCount + _avatarTriangleCount:N0} triangles";
            if (_activeMesh is not null && Volatile.Read(ref _meshPreparationError) is { } staleMeshError)
            {
                meshStatus += $" · new mesh failed: {staleMeshError}";
            }
            if (_activeMesh is null)
            {
                var meshError = Volatile.Read(ref _meshPreparationError);
                if (meshError is not null)
                {
                    meshStatus = $"mesh preparation failed: {meshError}";
                }
                else if (scene is null)
                {
                    meshStatus = "waiting for scene";
                }
                else if (camera is null)
                {
                    meshStatus = "waiting for camera";
                }
                else if (Interlocked.CompareExchange(ref _pendingMesh, null, null) is not null)
                {
                    meshStatus = "mesh queued";
                }
                else if (_meshBuild is { IsCompleted: false })
                {
                    meshStatus = "preparing mesh";
                }
                else
                {
                    meshStatus = "waiting for world geometry";
                }
            }

            var totalBatchCount = (_activeMesh?.Batches.Count ?? 0)
                + (_activeAvatarMesh?.Batches.Count ?? 0)
                + (_activeRemoteAvatarMesh?.Batches.Count ?? 0);
            var batchStatus = _activeMesh is null
                ? string.Empty
                : $" · {_visibleBatchCount}/{totalBatchCount} batches visible";
            if (_particles.EmitterCount > 0)
            {
                batchStatus += $" · {_particles.EmitterCount} particle sources · {_particles.ParticleCount} particles";
            }
            if (_capturedProbeCount > 0)
            {
                batchStatus += $" · probe cubemaps x{_capturedProbeCount}";
            }
            var shadowCascadeCount = _shadowCascadeCaptured.Count(captured => captured == true);
            if (shadowCascadeCount > 0)
            {
                batchStatus += $" · shadow cascades x{shadowCascadeCount}";
            }
            var spotShadowCount = _spotShadowCaptured.Count(captured => captured == true);
            if (spotShadowCount > 0)
            {
                batchStatus += $" · spot shadows x{spotShadowCount}";
            }
            if (_pointShadowCaptured == true)
            {
                batchStatus += " · point shadow";
            }
            if (_mirrorCaptured == true)
            {
                batchStatus += " · mirror map";
            }
            if (_sceneFramebuffer != 0 && _postProgram != 0)
            {
                var antiAliasing = (WorldAntiAliasing)_antiAliasingMode;
                if (antiAliasing == WorldAntiAliasing.Smaa && _smaaUnavailable == false)
                {
                    batchStatus += " · SMAA";
                }
                else if (antiAliasing != WorldAntiAliasing.None)
                {
                    batchStatus += " · FXAA";
                }

                if (_bloomEnabled == true && _bloomProgram != 0 && _blurProgram != 0)
                {
                    batchStatus += " · bloom";
                }
            }

            _lastReportedFrames = frames;
            _lastReportedUploads = uploads;
            _lastStatusUpdate = now;
            StatusText = $"{_backendName} · {framesPerSecond:0} FPS · {meshStatus}{batchStatus} · {uploadDelta:N0} uploads/s";
            if (ShowPerformanceDetails == true)
            {
                var timing = FrameTiming;
                var cpu = _stageTimings;
                var gpu = GpuStageTimings;
                var cpuShadows = cpu.ShadowMilliseconds + cpu.SpotShadowMilliseconds;
                var gpuShadows = SumGpu(gpu.ShadowMilliseconds, gpu.SpotShadowMilliseconds);
                var textureMegabytes = _gpuTextureBytes / (1024.0 * 1024.0);
                PerformanceText =
                    $"{framesPerSecond:0} FPS · p50 {timing.P50IntervalMs:0.00} ms · p95 {timing.P95IntervalMs:0.00} ms · render {timing.AverageRenderMs:0.00} ms\n"
                    + $"CPU scene {cpu.SceneMilliseconds:0.00} · shadows {cpuShadows:0.00} · particles {cpu.ParticleMilliseconds:0.00} · upload {cpu.MeshUploadMilliseconds + cpu.TextureUploadMilliseconds:0.00} · post {cpu.PostMilliseconds:0.00}\n"
                    + (gpu.Supported == true
                        ? $"GPU scene {FormatGpu(gpu.SceneMilliseconds)} · shadows {FormatGpu(gpuShadows)} · particles {FormatGpu(gpu.ParticleMilliseconds)} · post {FormatGpu(gpu.PostMilliseconds)}\n"
                        : string.Empty)
                    + $"draw {_visibleBatchCount}/{totalBatchCount} · tris {_triangleCount + _avatarTriangleCount:N0} · textures {_gpuTextures.Count} ({textureMegabytes:0.0} MB)\n"
                    + $"GC {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}";
            }
        }

        private static string FormatGpu(double? milliseconds)
        {
            return milliseconds is { } value ? value.ToString("0.00") : "-";
        }

        private static double? SumGpu(double? first, double? second)
        {
            return first is null && second is null ? null : (first ?? 0) + (second ?? 0);
        }

        private static void UploadArray<T>(OpenGlApi api, uint target, T[] data, uint usage = OpenGlApi.StaticDraw) where T : struct
        {
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(data, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                var byteCount = checked(data.Length * System.Runtime.InteropServices.Marshal.SizeOf<T>());
                api.BufferData(target, new IntPtr(byteCount), handle.AddrOfPinnedObject(), usage);
            }
            finally
            {
                handle.Free();
            }
        }

        /// <summary>Uploads the used prefix of a pooled buffer whose rented length may exceed the packed size.</summary>
        private static void UploadArray(OpenGlApi api, uint target, byte[] data, int byteCount, uint usage = OpenGlApi.StaticDraw)
        {
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(data, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                api.BufferData(target, new IntPtr(byteCount), handle.AddrOfPinnedObject(), usage);
            }
            finally
            {
                handle.Free();
            }
        }

        /// <summary>What an unmodified left press does with the object under the pointer.</summary>
        public enum WorldLeftPressAction
        {
            /// <summary>Select only; empty space, terrain and ordinary world objects.</summary>
            Select,

            /// <summary>Select the HUD prim and send it a touch; HUD prims are screen-space and never drag the camera.</summary>
            SelectAndTouch,

            /// <summary>Select and begin mouse steering, the official camera tool's gesture on the agent avatar.</summary>
            OrbitAvatar,
        }

        /// <summary>
        /// Decides the unmodified left press gesture. A HUD pick wins over the avatar/attachment test: a HUD is
        /// technically worn by the agent, but it is a screen-space button that must be touched instead of starting a
        /// camera drag. Avatar and body-attachment picks orbit the camera; everything else is a plain selection.
        /// </summary>
        public static WorldLeftPressAction ResolveLeftPressAction(bool picked, bool isHudPick, bool isSelfAvatarOrAttachment)
        {
            if (picked == false)
            {
                return WorldLeftPressAction.Select;
            }

            if (isHudPick)
            {
                return WorldLeftPressAction.SelectAndTouch;
            }

            return isSelfAvatarOrAttachment
                ? WorldLeftPressAction.OrbitAvatar
                : WorldLeftPressAction.Select;
        }

        private void BeginPointerInteraction(Point position, string button, KeyModifiers modifiers)
        {
            // Flycam has no orbit/dolly drags; modified presses are ignored while flying.
            if (_flycamMode && (modifiers & (KeyModifiers.Alt | KeyModifiers.Control)) != 0)
            {
                return;
            }

            if (_mouselookMode && (modifiers & KeyModifiers.Control) != 0)
            {
                return;
            }

            if (_mouselookMode
                && (modifiers & KeyModifiers.Alt) != 0
                && string.Equals(button, "left", StringComparison.OrdinalIgnoreCase))
            {
                // LLToolCompGun::handleHover switches the gun to the grab tool while Alt is held:
                // the view stops turning and a left press runs the grab/touch path at the free
                // pointer. Script-grabbed buttons still become the script click.
                _mouselookAltGrabHeld = true;
                if (ScriptLeftButtonGrabbed?.Invoke(_mouselookMode) == true)
                {
                    _scriptMouseButtonDown = true;
                    ScriptMouseButtonRequested?.Invoke(this, new WorldScriptMouseButtonRequest(true));
                    DiagnosticsHub.Record("pointer", "Script-grabbed Alt click in mouselook.", new { });
                    return;
                }

                if (TryBeginObjectGrab(position, modifiers, overrideGrab: false) == true)
                {
                    // The Alt-started grab stays on the grab tool until the button comes up, even if
                    // Alt is released first (LLToolCompGun only switches back while the button is up).
                    _mouselookAltGrabSession = true;
                    if (MouselookPointer.IsSupported
                        && MouselookPointer.TryGetCursorPosition(out var grabCursor))
                    {
                        // Seed the raw-delta baseline at the click point; the first move then drags.
                        _mouselookCursorOrigin = grabCursor;
                        _mouselookLastPoint = null;
                    }
                }

                return;
            }

            _cameraDragAccumulatedX = 0;
            _cameraDragAccumulatedY = 0;
            _cameraDragExceededSlop = false;
            _cameraDragSteering = false;
            _cameraSteeringBegun = false;
            _pointerDownPosition = position;
            var modified = (modifiers & (KeyModifiers.Alt | KeyModifiers.Control)) != 0;
            if (string.Equals(button, "left", StringComparison.OrdinalIgnoreCase))
            {
                if (ManipulatorEnabled
                    && _mouselookMode == false
                    && _flycamMode == false
                    && (modifiers & KeyModifiers.Alt) == 0)
                {
                    // The build floater's inspect tool owns the left button: unmodified presses try a
                    // manipulator drag, every other press starts rectangle tracking, and selection is
                    // committed on release (LLToolCompInspect::handleMouseDown -> pickAsync ->
                    // LLToolSelectRect::handlePick; LLToolSelect::handleMouseUp). Click actions and the
                    // grab tool belong to the pie/mouselook toolsets, not the edit tools.
                    if ((modifiers & KeyModifiers.Control) == 0
                        && TryBeginManipulatorDrag(position, modifiers))
                    {
                        // Shift on a handle starts the translate copy drag; Shift elsewhere still
                        // falls through to additive rectangle selection.
                        return;
                    }

                    BeginRectangleSelection(position, modifiers);
                    return;
                }

                if (modified == false)
                {
                    if (ScriptLeftButtonGrabbed?.Invoke(_mouselookMode) == true)
                    {
                        // A script took the left button for this camera mode: the click becomes the
                        // script control and never reaches picking/selection, exactly as
                        // script_trigger_lbutton / LLToolCompGun's grabbed branch swallows it
                        // (llviewerinput.cpp:931-967, lltoolcomp.cpp:748-756).
                        _scriptMouseButtonDown = true;
                        ScriptMouseButtonRequested?.Invoke(this, new WorldScriptMouseButtonRequest(true));
                        DiagnosticsHub.Record("pointer", "Script-grabbed left press routed to the control flag.", new
                        {
                            mouselook = _mouselookMode,
                        });
                        return;
                    }

                    // A press on a build move axis starts a translate drag before the click action,
                    // grab tool and selection (LLToolCompTranslate::handleMouseDownOnPart).
                    if (TryBeginManipulatorDrag(position, modifiers))
                    {
                        return;
                    }

                    // A plain click on a physical or touch-handling object grabs it, as the viewer's grab
                    // tool does; the release is also the touch the object's scripts receive. An object
                    // click action (Sit/Pay/Zoom/Disabled) runs first and consumes the click when it
                    // applies (LLToolPie::handleLeftClickPick).
                    if (TryPerformClickAction(position))
                    {
                        return;
                    }

                    if (TryBeginObjectGrab(position, modifiers, overrideGrab: false))
                    {
                        return;
                    }

                    _focusObjectId = Guid.Empty;
                    // A plain left press selects. HUD prims are screen-space buttons: a click on one also sends the
                    // picked child prim a touch instead of starting a camera drag. The official camera tool treats
                    // a plain left drag that starts on the agent avatar (or its body attachments) as mouse
                    // steering: the view orbits the avatar.
                    var picked = TryPickAt(position, includeTerrain: false, out var pickedId, out _, out var isHudPick);
                    var pickedAvatarOrAttachment = picked
                        && isHudPick == false
                        && IsAvatarOrAttachment(pickedId);
                    var action = ResolveLeftPressAction(
                        picked,
                        isHudPick,
                        picked && isHudPick == false && IsSelfAvatarOrAttachment(pickedId));
                    if (action == WorldLeftPressAction.OrbitAvatar)
                    {
                        // Mouse steering: the official camera tool focuses and follows the avatar before
                        // orbiting it (lltoolfocus.cpp pickCallback mMouseSteering).
                        Camera?.FollowAvatar();
                        _cameraDragMode = CameraDragMode.Orbit;
                        _cameraDragUsesModifiers = false;
                        _lastPointerPosition = position;
                    }

                    // The camera tool handles avatars and worn attachments; they are not selected
                    // (LLToolPie::handleLeftClickPick switches to the transient camera tool and
                    // selects nothing). HUD prims are handled as screen-space buttons and still
                    // select for touch.
                    if (pickedAvatarOrAttachment == false)
                    {
                        SelectObjectAt(position, modifiers);
                    }

                    if (action == WorldLeftPressAction.SelectAndTouch)
                    {
                        // Re-pick for the face and texture coordinate the touch carries; SelectObjectAt has
                        // already selected the same child prim.
                        var hudViewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
                        if (hudViewportSize.X > 0
                            && hudViewportSize.Y > 0
                            && TryPickHud(position, hudViewportSize, out var hudPick) == true
                            && hudPick.ObjectId == pickedId)
                        {
                            DiagnosticsHub.Record("hud-touch", "HUD click touch requested.", new
                            {
                                objectId = hudPick.ObjectId,
                                face = hudPick.FaceIndex,
                                stU = hudPick.StCoordinate.X,
                                stV = hudPick.StCoordinate.Y,
                                uvU = hudPick.UvCoordinate.X,
                                uvV = hudPick.UvCoordinate.Y,
                            });
                            ObjectTouchRequested?.Invoke(this, new WorldObjectTouchRequest(
                                hudPick.ObjectId,
                                hudPick.FaceIndex,
                                hudPick.StCoordinate,
                                hudPick.UvCoordinate));
                        }
                    }

                    if (isHudPick == false
                        && _mouselookMode == false
                        && _flycamMode == false
                        && Camera is { IsFollowingAvatar: true })
                    {
                        // A plain left drag that did not grab or run a click action steers the body around
                        // the avatar's vertical axis once it passes the 3 px drag threshold
                        // (LLToolPie::handleHover -> startCameraSteering, lltoolpie.cpp:752-770,2058-2104).
                        // The steering pick is captured now, from the press, like mPick in handleMouseDown;
                        // a click on our own avatar steers from 3 m along the camera's at-axis and an
                        // invalid pick falls back to a point 100 m along the mouse ray.
                        _cameraDragMode = CameraDragMode.Orbit;
                        _cameraDragUsesModifiers = false;
                        _cameraDragSteering = true;
                        _cameraSteerTargetSl = ResolveCameraSteerTarget(position);
                        _lastPointerPosition = position;
                    }

                    return;
                }

                // Ctrl is the viewer's grab override (DEFAULT_GRAB_MASK = MASK_CONTROL,
                // lltoolpie.cpp:1428-1438): Ctrl+Shift spins, Ctrl alone drags vertically, and any object
                // can be grabbed. Alt combinations keep the camera focus/orbit drags below.
                if ((modifiers & KeyModifiers.Control) != 0
                    && (modifiers & KeyModifiers.Alt) == 0)
                {
                    if (TryBeginObjectGrab(position, modifiers, overrideGrab: true))
                    {
                        return;
                    }

                    // The grab tool was still selected even when the pick was empty, non-physical
                    // or lacked move rights; it must never fall through to camera focus
                    // (LLToolPie's grab mask). Build mode falls through so Ctrl can extend the
                    // selection like Shift (LLToolSelect's extend mask).
                    if (ManipulatorEnabled == false)
                    {
                        if (LastGrabRejection == "no-pick"
                            && _mouselookMode == false
                            && _flycamMode == false)
                        {
                            // The grab tool stays selected over empty ground and shows the NO cursor
                            // until the button comes up (LLToolGrabBase::handleHoverFailed).
                            _grabFailureCursorShown = true;
                            Cursor = new Cursor(StandardCursorType.No);
                            DiagnosticsHub.Record("pointer", "Grab cursor: no object.", new
                            {
                                rejection = LastGrabRejection,
                            });
                        }

                        return;
                    }
                }

                if (TryPickAt(position, includeTerrain: true, out var focusObjectId, out var hit, out _) == false)
                {
                    return;
                }

                Camera?.FocusAt(SecondLifeCoordinates.ToSecondLifePosition(hit));
                _cameraDragMode = GetCameraDragMode(modifiers);
                _cameraDragUsesModifiers = true;
                // Alt/Ctrl-focus tracks a picked object while it moves (the official mTrackFocusObject).
                _focusObjectId = focusObjectId;
                if (focusObjectId != Guid.Empty
                    && Scene is { } focusScene
                    && focusScene.TryGetObject(focusObjectId, out var focusedObject)
                    && focusedObject is not null)
                {
                    _focusObjectLastPosition = focusedObject.Position;
                }
                else
                {
                    _focusObjectId = Guid.Empty;
                }
            }
            else if (string.Equals(button, "right", StringComparison.OrdinalIgnoreCase))
            {
                // LLToolPie only opens the context pie when the camera is not in mouselook; in first
                // person the right button does nothing (it is not a camera drag either).
                if (_mouselookMode == true)
                {
                    return;
                }

                // LLToolFocus: holding the right button during a camera drag pushes the avatar
                // forward and suppresses the pie menu.
                if (_cameraDragMode != CameraDragMode.None)
                {
                    if (_cameraDragForwardHeld == false)
                    {
                        _cameraDragForwardHeld = true;
                        CameraDragForwardRequested?.Invoke(this, new WorldCameraDragForwardRequest(true));
                        DiagnosticsHub.Record("pointer", "Camera drag forward held.", new { active = true });
                    }

                    return;
                }

                // The official viewer spawns the context menu on right mouse down and selects the clicked
                // object and its family first (LLToolPie::handleRightMouseDown and
                // LLToolSelect::handleObjectSelection in indra/newview/lltoolpie.cpp/lltoolselect.cpp).
                // The right button is never used for a camera drag.
                var contextSelfId = Scene?.CaptureSelfAvatarPresentation().AvatarId ?? Guid.Empty;
                // HUDs are drawn by the screen-space pass and are not in the world pick mesh. The
                // official pick includes them, and right-clicking one opens the attachment-self menu
                // (LLToolPie::handleRightClickPick: object->isAttachment() after the other-avatar
                // branches). Pick the HUD first so a HUD over the world wins, as it does on screen.
                var contextViewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
                if (HudVisible
                    && contextViewportSize.X > 0
                    && contextViewportSize.Y > 0
                    && TryPickHud(position, contextViewportSize, out var hudPick))
                {
                    WorldSceneObject? hudWorldObject = null;
                    if (Scene is { } hudScene)
                    {
                        hudScene.TryGetObject(hudPick.ObjectId, out hudWorldObject);
                    }

                    var hudOwner = ResolveAvatarOwner(hudWorldObject)?.Id ?? contextSelfId;
                    var hudAttachmentRoot = ResolveAttachmentRoot(hudWorldObject);
                    var hudOwnerId = hudOwner != Guid.Empty ? hudOwner : contextSelfId;
                    // HUD space has no meaningful world focus or selection silhouette.
                    SetSelectedObject(null, clearReason: "context-hud");
                    ObjectContextRequested?.Invoke(this, new WorldObjectContextRequest(
                        hudOwnerId,
                        null,
                        IsAvatar: true,
                        IsAttachment: true,
                        AttachmentPoint: hudWorldObject?.AttachmentPoint ?? 0,
                        Surface: new WorldObjectContextSurface(
                            hudPick.FaceIndex,
                            hudPick.StCoordinate,
                            hudPick.UvCoordinate),
                        IsTransientSelection: true,
                        SelectedRootIds: SelectedRootIds,
                        AttachmentObjectId: hudAttachmentRoot?.Id ?? hudPick.ObjectId,
                        IsSelfAttachment: true));
                    return;
                }

                var particleOwnerId = TryPickParticleOwner(position, out var pickedParticleOwner) == true
                    && (contextSelfId == Guid.Empty || pickedParticleOwner != contextSelfId)
                        ? pickedParticleOwner
                        : Guid.Empty;
                WorldObjectContextRequest request;
                if (TryPickAt(position, includeTerrain: true, out var pickedId, out var hit, out _, out var surface))
                {
                    WorldSceneObject? worldObject = null;
                    if (pickedId != Guid.Empty)
                    {
                        Scene?.TryGetObject(pickedId, out worldObject);
                    }

                    Vector3? pointAtOffset = worldObject is null ? null : PointAtLocalOffset(worldObject, hit);
                    var clickedRoot = ResolveSelectionRoot(worldObject);
                    if (clickedRoot is not null && _selectionRoots.ContainsKey(clickedRoot.Id))
                    {
                        // Right-clicking an object that is already part of a multi-selection keeps the
                        // whole selection (LLToolSelect::handleObjectSelection's already_selected path);
                        // the take combined/separate variants then act on every selected root.
                        FocusSelectedObject(worldObject!, pointAtOffset);
                    }
                    else
                    {
                        SetSelectedObject(worldObject, contextSelection: true, pointAtOffset: pointAtOffset);
                    }

                    // LLToolPie::handleRightClickPick opens the avatar pie for any object worn by an
                    // avatar (find_avatar_from_object); target the owner, not the attachment prim.
                    var requestAvatar = ResolveAvatarOwner(worldObject);
                    var attachmentRoot = ResolveAttachmentRoot(worldObject);
                    var isSelfAttachment = attachmentRoot is not null
                        && requestAvatar?.Id == contextSelfId
                        && contextSelfId != Guid.Empty;
                    request = new WorldObjectContextRequest(
                        requestAvatar?.Id ?? pickedId,
                        SecondLifeCoordinates.ToSecondLifePosition(hit),
                        requestAvatar is not null,
                        IsAttachmentObject(worldObject),
                        worldObject?.AttachmentPoint ?? 0,
                        surface,
                        IsTransientSelection: true,
                        ParticleOwnerId: particleOwnerId,
                        SelectedRootIds: SelectedRootIds,
                        AttachmentObjectId: attachmentRoot?.Id ?? Guid.Empty,
                        IsSelfAttachment: isSelfAttachment);
                }
                else
                {
                    // An empty sky pick shows no pie at all (LLToolPie::handleRightMouseDown's
                    // no-object/no-particle path); only a picked particle source still offers
                    // "Block Particle Owner".
                    if (particleOwnerId == Guid.Empty)
                    {
                        return;
                    }

                    SetSelectedObject(null, clearReason: "context-sky");
                    request = new WorldObjectContextRequest(
                        Guid.Empty,
                        null,
                        ParticleOwnerId: particleOwnerId,
                        SelectedRootIds: SelectedRootIds);
                }

                ObjectContextRequested?.Invoke(this, request);
                return;
            }
            else if (string.Equals(button, "middle", StringComparison.OrdinalIgnoreCase))
            {
                // Middle-drag pan is a non-official convenience; it does not overlap any official gesture.
                _cameraDragMode = CameraDragMode.Pan;
                _cameraDragUsesModifiers = false;
            }
            else
            {
                throw new ArgumentOutOfRangeException(nameof(button), "Use 'left', 'right', or 'middle'.");
            }

            _lastPointerPosition = position;
            if (_cameraDragUsesModifiers && _cameraDragMode != CameraDragMode.None)
            {
                // LLToolCamera::handleMouseDown hides the cursor and recenters it after the pick; the
                // drag then consumes raw deltas on top of the virtual pointer position. Injected moves
                // bypass the raw path, so the virtual pointer stays anchored at the press point.
                TryLockDragCursor();
            }
        }

        private static CameraDragMode GetCameraDragMode(KeyModifiers modifiers)
        {
            if ((modifiers & KeyModifiers.Control) != 0)
            {
                return (modifiers & KeyModifiers.Shift) != 0 ? CameraDragMode.Pan : CameraDragMode.Orbit;
            }

            return CameraDragMode.Zoom;
        }

        private void DragCameraTo(Point position, KeyModifiers modifiers)
        {
            var camera = Camera;
            if (_cameraDragMode == CameraDragMode.None || camera is null)
            {
                return;
            }

            if (_dragCursorLocked && TryReadLockedDragDelta(out var lockedDeltaX, out var lockedDeltaY))
            {
                // Raw cursor motion from the hidden centre; move the virtual pointer by the same
                // amount so the slop/accumulation logic below stays unchanged.
                position = new Point(
                    _lastPointerPosition.X + lockedDeltaX,
                    _lastPointerPosition.Y + lockedDeltaY);
            }

            var deltaX = (float)(position.X - _lastPointerPosition.X);
            var deltaY = (float)(position.Y - _lastPointerPosition.Y);
            _lastPointerPosition = position;
            if ((_cameraDragUsesModifiers || _cameraDragSteering) && _cameraDragExceededSlop == false)
            {
                _cameraDragAccumulatedX += deltaX;
                _cameraDragAccumulatedY += deltaY;
                if (_cameraDragUsesModifiers)
                {
                    // LLToolCamera's SLOP_RANGE: a modified click focuses without nudging the view until
                    // one axis has travelled 4 pixels, then the accumulated motion is applied at once.
                    if (MathF.Abs(_cameraDragAccumulatedX) < 4f && MathF.Abs(_cameraDragAccumulatedY) < 4f)
                    {
                        return;
                    }
                }
                else if (_cameraDragAccumulatedX * _cameraDragAccumulatedX + _cameraDragAccumulatedY * _cameraDragAccumulatedY
                    <= DragNDropDistanceThreshold * DragNDropDistanceThreshold)
                {
                    // handleHover starts camera steering after the drag-and-drop threshold, so a click
                    // that selects an object never nudges the view (lltoolpie.cpp:752-766).
                    return;
                }

                _cameraDragExceededSlop = true;
                if (_cameraDragSteering)
                {
                    // startCameraSteering marks the steering pick with the same blob in 2 s mode and
                    // anchors the first steering sample at the mouse-down point (lltoolpie.cpp:2088-2102).
                    StartCameraSteering();
                }

                deltaX = _cameraDragAccumulatedX;
                deltaY = _cameraDragAccumulatedY;
                _cameraDragAccumulatedX = 0;
                _cameraDragAccumulatedY = 0;
            }

            if (_cameraDragSteering)
            {
                // Steering turns the agent body through the arcball math; it is not an orbit drag and has
                // no pitch component (LLToolPie::steerCameraWithMouse, lltoolpie.cpp:2106-2185).
                SteerCameraTo(position);
                RequestNextFrameRendering();
                return;
            }

            var mode = _cameraDragUsesModifiers && (modifiers & (KeyModifiers.Alt | KeyModifiers.Control)) != 0
                ? GetCameraDragMode(modifiers)
                : _cameraDragMode;
            var width = MathF.Max(1, (float)Bounds.Width);
            var radiansPerPixel = MathF.Tau / width;
            if (mode == CameraDragMode.Pan)
            {
                var pose = camera.CapturePose();
                var metersPerPixel = 3 * Vector3.Distance(pose.Eye, pose.Focus) / width;
                // cameraPanLeft(dx*mpp) / cameraPanUp(-dy*mpp), lltoolfocus.cpp:409-424.
                camera.Pan(-deltaX * metersPerPixel, -deltaY * metersPerPixel);
            }
            else
            {
                // cameraOrbitAround(-dx*rpp) / cameraOrbitOver(-dy*rpp), lltoolfocus.cpp:386-396, with
                // the user-requested inverted pitch (pointer-down orbits up instead of down).
                camera.Orbit(-deltaX * radiansPerPixel, mode == CameraDragMode.Orbit ? deltaY * radiansPerPixel : 0);
                if (mode == CameraDragMode.Zoom)
                {
                    // Alt-drag dolly: 0.99^dy, so dragging down zooms in (lltoolfocus.cpp:436-455).
                    camera.Dolly(deltaY);
                }
            }
            RequestNextFrameRendering();
        }

        private void EndCameraDrag()
        {
            UnlockDragCursor();
            if (_cameraDragForwardHeld)
            {
                _cameraDragForwardHeld = false;
                CameraDragForwardRequested?.Invoke(this, new WorldCameraDragForwardRequest(false));
            }

            _cameraDragMode = CameraDragMode.None;
            _cameraDragAccumulatedX = 0;
            _cameraDragAccumulatedY = 0;
            _cameraDragExceededSlop = false;
            _cameraDragSteering = false;
            if (_cameraSteeringBegun)
            {
                _cameraSteeringBegun = false;
                DiagnosticsHub.Record("pointer", "Camera steering ended.", new
                {
                    target = new[] { _cameraSteerTargetSl.X, _cameraSteerTargetSl.Y, _cameraSteerTargetSl.Z },
                    clockwise = _cameraSteerClockwise,
                });
                CameraSteerEnded?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// LLToolPie::startCameraSteering's steering pick (lltoolpie.cpp:2058-2095): the press pick point,
        /// projected 3 m in front of the avatar when the press was on our own avatar or an attachment, or a
        /// point 100 m along the mouse ray when the pick is invalid (sky).
        /// </summary>
        private Vector3 ResolveCameraSteerTarget(Point position)
        {
            var camera = Camera;
            if (camera is null)
            {
                return Vector3.Zero;
            }

            var frame = camera.Capture();
            if (TryPickAt(position, includeTerrain: true, out var pickedId, out var hit, out _))
            {
                if (pickedId != Guid.Empty && IsSelfAvatarOrAttachment(pickedId))
                {
                    var pose = camera.CapturePose();
                    var at = pose.Focus - pose.Eye;
                    return at.LengthSquared() > 0.000001f
                        ? frame.Position + Vector3.Normalize(at) * 3f
                        : frame.Position;
                }

                return SecondLifeCoordinates.ToSecondLifePosition(hit);
            }

            var viewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            if (viewportSize.X > 0
                && viewportSize.Y > 0
                && _renderedViewProjection is { } viewProjection
                && WorldMeshPicker.TryCreateRay(new Vector2((float)position.X, (float)position.Y), viewportSize, viewProjection, out var ray))
            {
                return camera.CapturePose().Eye + SecondLifeCoordinates.ToSecondLifeDirection(ray.Direction) * 100f;
            }

            return frame.Position;
        }

        /// <summary>Captures mClockwise and anchors the first steering sample at the mouse-down point.</summary>
        private void StartCameraSteering()
        {
            var camera = Camera;
            if (camera is null)
            {
                return;
            }

            var pose = camera.CapturePose();
            var frame = camera.Capture();
            _cameraSteerClockwise = WorldCameraSteering.IsClockwise(pose.Eye, frame.Position, _cameraSteerTargetSl);
            _cameraSteerLastPosition = _pointerDownPosition;
            _cameraSteeringBegun = true;
            DiagnosticsHub.Record("pointer", "Camera steering started.", new
            {
                target = new[] { _cameraSteerTargetSl.X, _cameraSteerTargetSl.Y, _cameraSteerTargetSl.Z },
                clockwise = _cameraSteerClockwise,
            });
            ShowNavigateMarker(_cameraSteerTargetSl, WorldNavigateMarker.SteeringDurationSeconds);
        }

        /// <summary>
        /// One steerCameraWithMouse sample: converts the previous and current pointer positions to world
        /// mouse rays and raises the signed body-yaw delta. The agent frame's current heading supplies the
        /// at/left axes; the heading lags the applied deltas by at most one world tick, which cancels out of
        /// the difference of two angles measured against the same frame.
        /// </summary>
        private void SteerCameraTo(Point position)
        {
            var camera = Camera;
            if (camera is null)
            {
                return;
            }

            var viewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            if (viewportSize.X <= 0
                || viewportSize.Y <= 0
                || _renderedViewProjection is not { } viewProjection
                || WorldMeshPicker.TryCreateRay(new Vector2((float)position.X, (float)position.Y), viewportSize, viewProjection, out var currentRay) == false
                || WorldMeshPicker.TryCreateRay(new Vector2((float)_cameraSteerLastPosition.X, (float)_cameraSteerLastPosition.Y), viewportSize, viewProjection, out var previousRay) == false)
            {
                return;
            }

            var pose = camera.CapturePose();
            var frame = camera.Capture();
            if (WorldCameraSteering.TryComputeYawDelta(
                    pose.Eye,
                    frame.Position,
                    frame.Heading,
                    _cameraSteerTargetSl,
                    SecondLifeCoordinates.ToSecondLifeDirection(currentRay.Direction),
                    SecondLifeCoordinates.ToSecondLifeDirection(previousRay.Direction),
                    _cameraSteerClockwise,
                    out var deltaYaw) == false)
            {
                return;
            }

            _cameraSteerLastPosition = position;
            if (deltaYaw != 0f)
            {
                CameraSteerRequested?.Invoke(this, new WorldCameraSteerRequest(deltaYaw));
            }
        }

        /// <summary>
        /// Keeps an Alt/Ctrl-focused object centred while it moves, the official LLAgentCamera
        /// mTrackFocusObject behavior: translate the focus by the object's frame delta so the picked
        /// surface point stays fixed on the object. A dead object returns the camera to the avatar.
        /// </summary>
        private void TrackFocusedObject()
        {
            if (_focusObjectId == Guid.Empty)
            {
                return;
            }

            if (Scene is { } scene
                && scene.TryGetObject(_focusObjectId, out var trackedObject)
                && trackedObject is not null)
            {
                var delta = trackedObject.Position - _focusObjectLastPosition;
                if (delta.LengthSquared() > 0.0000001f)
                {
                    Camera?.TranslateFocus(delta);
                    _focusObjectLastPosition = trackedObject.Position;
                }

                return;
            }

            _focusObjectId = Guid.Empty;
            Camera?.FollowAvatar();
        }

        private static void EnsureUiThread()
        {
            if (Dispatcher.UIThread.CheckAccess() == false)
            {
                throw new InvalidOperationException("World viewport interactions must run on the Avalonia UI thread.");
            }
        }

        private void CompletePendingCapture(OpenGlApi api, int framebuffer, int pixelWidth, int pixelHeight)
        {
            var request = Interlocked.Exchange(ref _pendingCapture, null);
            if (request is null)
            {
                return;
            }

            if (api.ReadPixels is null)
            {
                request.Completion.TrySetException(new NotSupportedException("The OpenGL context does not provide glReadPixels."));
                return;
            }

            try
            {
                api.PixelStorei?.Invoke(OpenGlApi.PackAlignment, 1);
                api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
                api.Viewport(0, 0, pixelWidth, pixelHeight);
                var pixels = new byte[checked(pixelWidth * pixelHeight * 4)];
                var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try
                {
                    api.ReadPixels(0, 0, pixelWidth, pixelHeight, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, handle.AddrOfPinnedObject());
                }
                finally
                {
                    handle.Free();
                }

                request.Completion.TrySetResult(new WorldViewportCapture(pixelWidth, pixelHeight, pixels));
            }
            catch (Exception exception)
            {
                request.Completion.TrySetException(exception);
            }
        }

        /// <summary>
        /// Renders the pending avatar bake after the main scene's uniforms are bound and before the scene
        /// geometry draws. The FBO is cleared to transparent, the selected overlay's VAO and palette are drawn
        /// with the world program exactly as the main pass would (only the selected avatar's batches for the
        /// remote overlay), the RGBA target is read back and encoded as PNG, and the scene framebuffer/viewport
        /// are restored so the presented frame continues unchanged.
        /// </summary>
        private void CompletePendingImpostorBake(
            OpenGlApi api,
            Vector3 cameraPosition,
            Vector3 cameraFocus,
            int restoreFramebuffer,
            int restoreWidth,
            int restoreHeight)
        {
            if (Volatile.Read(ref _pendingImpostorBake) is null)
            {
                return;
            }

            var request = Interlocked.Exchange(ref _pendingImpostorBake, null);
            if (request is null)
            {
                return;
            }

            if (api.ReadPixels is null)
            {
                request.Completion.TrySetException(new NotSupportedException("The OpenGL context does not provide glReadPixels."));
                return;
            }

            WorldMesh? avatarMesh;
            uint vertexArray;
            SkinPaletteBinding skin;
            Guid? onlyAvatar = null;
            Vector3 bakeTarget;
            if (request.AvatarId == Guid.Empty)
            {
                avatarMesh = _activeAvatarMesh;
                vertexArray = _avatarVertexArray;
                skin = _selfSkin;
                bakeTarget = cameraFocus;
            }
            else
            {
                avatarMesh = _activeRemoteAvatarMesh;
                vertexArray = _remoteAvatarVertexArray;
                skin = _remoteSkin;
                onlyAvatar = request.AvatarId;
                var layout = skin.State.Layout;
                if (layout is null || layout.Roots.Contains(request.AvatarId) == false)
                {
                    request.Completion.TrySetException(new InvalidOperationException("The avatar is not in the rendered overlay."));
                    return;
                }

                // Frame the presented avatar root, not the camera focus, so a remote bake is centered on it.
                // The exact vertical centre and height follow the overlay's bind-pose bounds below.
                bakeTarget = skin.State.TryGetRootMatrix(request.AvatarId, out var rootMatrix)
                    ? SecondLifeCoordinates.ToRenderPosition(new Vector3(rootMatrix.M41, rootMatrix.M42, rootMatrix.M43))
                        + new Vector3(0f, ImpostorCenterHeight, 0f)
                    : cameraFocus;
            }

            if (avatarMesh is null || avatarMesh.Batches.Count == 0 || vertexArray == 0)
            {
                request.Completion.TrySetException(new InvalidOperationException("The avatar overlay is not ready."));
                return;
            }

            // Remote bakes use the same bounds-framed card window as the billboard pool; the self bake
            // keeps the fixed diagnostic frame around the camera focus.
            var bakeHalfHeight = ImpostorHalfHeight;
            if (onlyAvatar is { } bakeAvatarId && skin.State.Layout is { } boundsLayout)
            {
                var rootIndex = -1;
                for (var index = 0; index < boundsLayout.Roots.Count; index++)
                {
                    if (boundsLayout.Roots[index] == bakeAvatarId)
                    {
                        rootIndex = index;
                        break;
                    }
                }

                if (rootIndex >= 0)
                {
                    var (centerOffset, halfExtent) = ResolveImpostorBounds(avatarMesh, skin, rootIndex);
                    bakeHalfHeight = halfExtent;
                    bakeTarget = skin.State.GetRootRenderPosition(rootIndex) + new Vector3(0f, centerOffset, 0f);
                }
            }

            try
            {
                EnsureImpostorBakeResources(api);
                AttachImpostorColorTexture(api, _impostorColorTexture);
                if (Vector3.DistanceSquared(cameraPosition, bakeTarget) < 1e-6f)
                {
                    bakeTarget = cameraFocus;
                }

                RenderAvatarBake(api, avatarMesh, vertexArray, skin, onlyAvatar, cameraPosition, bakeTarget, bakeHalfHeight);

                // Read back the colour attachment rather than the default framebuffer; the target is still bound.
                api.PixelStorei?.Invoke(OpenGlApi.PackAlignment, 1);
                var pixels = new byte[ImpostorBakeSize * ImpostorBakeSize * 4];
                var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try
                {
                    api.ReadPixels(0, 0, ImpostorBakeSize, ImpostorBakeSize, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, handle.AddrOfPinnedObject());
                }
                finally
                {
                    handle.Free();
                }

                request.Completion.TrySetResult(PngEncoder.EncodeRgbaBottomUp(ImpostorBakeSize, ImpostorBakeSize, pixels));
            }
            catch (Exception exception)
            {
                request.Completion.TrySetException(exception);
            }
            finally
            {
                api.DepthMask(true);
                api.Disable(OpenGlApi.Blend);
                api.Enable(OpenGlApi.DepthTest);
                api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)restoreFramebuffer));
                api.Viewport(0, 0, restoreWidth, restoreHeight);
            }
        }

        /// <summary>
        /// Draws one avatar overlay into the currently bound impostor framebuffer: clears it, sets a
        /// view-projection framed on <paramref name="bakeTarget"/> (a vertical span of
        /// 2 * <paramref name="halfHeight"/> metres), draws the selected opaque batches and then
        /// alpha-blended batches back to front. Shared by the diagnostic PNG bake and the per-avatar
        /// billboard bake pool; FBO binding, readback and state restoration stay with the caller.
        /// </summary>
        private void RenderAvatarBake(
            OpenGlApi api,
            WorldMesh avatarMesh,
            uint vertexArray,
            SkinPaletteBinding skin,
            Guid? onlyAvatar,
            Vector3 eye,
            Vector3 bakeTarget,
            float halfHeight)
        {
            api.Viewport(0, 0, ImpostorBakeSize, ImpostorBakeSize);
            api.ClearColor(0, 0, 0, 0);
            api.DepthMask(true);
            api.Enable(OpenGlApi.DepthTest);
            SetCullFace(api, true);
            api.Disable(OpenGlApi.Blend);
            api.Clear(OpenGlApi.ColorBufferBit | OpenGlApi.DepthBufferBit);
            api.UseProgram(_program);
            // The eye must never coincide with the target; CreateLookAt would normalize a zero direction.
            if (Vector3.DistanceSquared(eye, bakeTarget) < 1e-6f)
            {
                bakeTarget += new Vector3(0f, 0f, -1f);
            }

            halfHeight = Math.Clamp(halfHeight, 0.25f, 4f);
            var bakeDistance = Vector3.Distance(eye, bakeTarget);
            var bakeView = Matrix4x4.CreateLookAt(eye, bakeTarget, Vector3.UnitY);
            // The lower bound admits distant avatars (a 3 m span at 100 m is ~1.7 degrees); without it
            // a far bake shrinks to a few pixels. The upper bound stops near avatars from using a
            // fisheye projection.
            var bakeFieldOfView = Math.Clamp(
                2f * MathF.Atan(halfHeight / MathF.Max(bakeDistance, 0.5f)),
                0.01f,
                MathF.PI / 3f);
            var bakeViewProjection = bakeView * Matrix4x4.CreatePerspectiveFieldOfView(
                bakeFieldOfView,
                1f,
                0.05f,
                MathF.Max(64f, bakeDistance + 8f));
            api.UniformMatrix4fv(_viewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(bakeViewProjection));
            api.BindVertexArray(vertexArray);
            var layout = skin.State.Layout;
            var blended = _impostorBakeBlends;
            blended.Clear();
            foreach (var batch in avatarMesh.Batches)
            {
                if (onlyAvatar is { } avatarId
                    && (layout is null
                        || batch.SkinRoot < 0
                        || batch.SkinRoot >= layout.Roots.Count
                        || layout.Roots[batch.SkinRoot] != avatarId))
                {
                    continue;
                }

                if (batch.Material.AlphaMode == WorldAlphaMode.Blend)
                {
                    blended.Add(batch);
                }
                else
                {
                    DrawBatch(api, batch, skin);
                }
            }

            if (blended.Count > 0)
            {
                blended.Sort((left, right) =>
                    Vector3.DistanceSquared(right.SortCenter, eye)
                        .CompareTo(Vector3.DistanceSquared(left.SortCenter, eye)));
                api.Enable(OpenGlApi.Blend);
                api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
                api.DepthMask(false);
                foreach (var batch in blended)
                {
                    DrawBatch(api, batch, skin);
                }

                blended.Clear();
            }
        }

        /// <summary>Points the shared impostor framebuffer's colour attachment at one bake texture.</summary>
        private void AttachImpostorColorTexture(OpenGlApi api, uint texture)
        {
            api.BindFramebuffer(OpenGlApi.Framebuffer, _impostorFramebuffer);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, texture, 0);
        }

        /// <summary>Allocates a 256x256 RGBA render target texture with the bake's filtering and wrap modes.</summary>
        private static uint CreateImpostorColorTexture(OpenGlApi api)
        {
            api.GenTextures(1, out var texture);
            api.BindTexture(OpenGlApi.Texture2D, texture);
            api.TexImage2D(
                OpenGlApi.Texture2D,
                0,
                OpenGlApi.Rgba,
                ImpostorBakeSize,
                ImpostorBakeSize,
                0,
                OpenGlApi.Rgba,
                OpenGlApi.UnsignedByte,
                IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            return texture;
        }

        private void EnsureImpostorBakeResources(OpenGlApi api)
        {
            if (_impostorFramebuffer != 0)
            {
                return;
            }

            _impostorColorTexture = CreateImpostorColorTexture(api);

            api.GenTextures(1, out _impostorDepthTexture);
            api.BindTexture(OpenGlApi.Texture2D, _impostorDepthTexture);
            api.TexImage2D(
                OpenGlApi.Texture2D,
                0,
                (int)OpenGlApi.DepthComponent16,
                ImpostorBakeSize,
                ImpostorBakeSize,
                0,
                OpenGlApi.DepthComponent,
                OpenGlApi.UnsignedShort,
                IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);

            api.GenFramebuffers!(1, out _impostorFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _impostorFramebuffer);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _impostorColorTexture, 0);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.DepthAttachment, OpenGlApi.Texture2D, _impostorDepthTexture, 0);
            var status = api.CheckFramebufferStatus!(OpenGlApi.Framebuffer);
            if (status != OpenGlApi.FramebufferComplete)
            {
                DeleteImpostorBakeResources(api);
                throw new InvalidOperationException($"The impostor bake framebuffer is incomplete (0x{status:x}).");
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
        }

        private void DeleteImpostorBakeResources(OpenGlApi api)
        {
            if (_impostorFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _impostorFramebuffer);
            }

            _impostorFramebuffer = 0;
            if (_impostorColorTexture != 0)
            {
                api.DeleteTextures(1, ref _impostorColorTexture);
            }

            _impostorColorTexture = 0;
            if (_impostorDepthTexture != 0)
            {
                api.DeleteTextures(1, ref _impostorDepthTexture);
            }

            _impostorDepthTexture = 0;
        }

        private void SelectObjectAt(Point pointerPosition, KeyModifiers modifiers)
        {
            // Shift and Ctrl both extend the selection; the official tool's extend_select mask is
            // MASK_SHIFT|MASK_CONTROL (LLToolSelect::handleObjectSelection). Ctrl is usually claimed
            // by the grab override before this path, but when it is not, it extends like Shift.
            var extend = (modifiers & (KeyModifiers.Shift | KeyModifiers.Control)) != 0;
            if (TryPickAt(pointerPosition, includeTerrain: false, out var objectId, out var hit, out _, out var surface) == false)
            {
                if (extend == false)
                {
                    SetSelectedObject(null, clearReason: "left-click-miss");
                }

                return;
            }

            WorldSceneObject? worldObject = null;
            Scene?.TryGetObject(objectId, out worldObject);
            if (worldObject is null)
            {
                if (extend == false)
                {
                    SetSelectedObject(null, clearReason: "left-click-miss");
                }

                return;
            }

            if (FaceSelectionEnabled && TrySelectFaceAt(worldObject, surface, extend))
            {
                return;
            }

            var pointAtOffset = PointAtLocalOffset(worldObject, hit);
            if (extend)
            {
                ToggleSelectedObject(worldObject, pointAtOffset);
                return;
            }

            var root = ResolveSelectionTarget(worldObject);
            if (root is not null && _selectionRoots.ContainsKey(root.Id))
            {
                FocusSelectedObject(worldObject, pointAtOffset);
                return;
            }

            SetSelectedObject(worldObject, pointAtOffset: pointAtOffset);
        }

        /// <summary>
        /// Diagnostics: selects a world object by id without a pointer pick, optionally adding it to the
        /// current selection (the same path as Shift+click). Returns false when the object is not in the
        /// scene. Agents use this to build a multi-object selection and exercise the take variants.
        /// </summary>
        public bool SelectObject(Guid objectId, bool extend = false)
        {
            EnsureUiThread();
            if (objectId == Guid.Empty || Scene is not { } scene || scene.TryGetObject(objectId, out var worldObject) == false || worldObject is null)
            {
                return false;
            }

            if (extend)
            {
                ToggleSelectedObject(worldObject, pointAtOffset: null);
            }
            else
            {
                SetSelectedObject(worldObject);
            }

            return true;
        }

        /// <summary>Diagnostics: clears the world selection.</summary>
        public void ClearSelection()
        {
            EnsureUiThread();
            if (HasSelectedObject)
            {
                ClearSelection("diagnostics-clear");
            }
        }

        /// <summary>
        /// Diagnostics: the nearest world/HUD hit under a viewport point, using the same pick a real
        /// click performs but without changing selection or opening the context menu. Agents use this
        /// to identify what is on screen (object id, local id through /object, hit point and surface).
        /// </summary>
        internal WorldPickResult DescribePickAt(double x, double y)
        {
            EnsureUiThread();
            var available = _renderedViewProjection is not null && Bounds.Width > 0 && Bounds.Height > 0;
            if (available == false)
            {
                return new WorldPickResult(false, false, Guid.Empty, false, default, 0, 0, default, default, null, null, null, null, null);
            }

            var viewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            WorldPickMeshHit? staticMesh = null;
            WorldPickMeshHit? avatarSurface = null;
            WorldPickMeshHit? avatarHull = null;
            WorldPickMeshHit? remoteAvatar = null;
            WorldPickMeshHit? flexibleMesh = null;
            WorldSurfacePick? staticPickSurface = null;
            WorldSurfacePick? avatarPickSurface = null;
            WorldSurfacePick? remotePickSurface = null;
            WorldSurfacePick? flexiblePickSurface = null;
            WorldRay ray = default;
            var rayAvailable = false;
            if (_renderedViewProjection is { } viewProjection
                && WorldMeshPicker.TryCreateRay(new Vector2((float)x, (float)y), viewportSize, viewProjection, out ray))
            {
                rayAvailable = true;
                // Per-mesh diagnostics: the scene merge only keeps the nearest hit, so expose each
                // mesh's own pick. The avatar hull pick (TryPick) is what pickAvatar reports, while
                // the scene uses the surface pick; a disagreement between them explains click misses.
                if (_activeMesh is not null
                    && WorldMeshPicker.TryPickSurface(_activeMesh, ray, out var staticPick, true, GetModelTransform))
                {
                    staticPickSurface = staticPick;
                    staticMesh = new WorldPickMeshHit(staticPick.ObjectId, staticPick.Distance);
                }

                if (_activeAvatarMesh is not null)
                {
                    var skinned = ResolveSkinned(_activeAvatarMesh, _selfSkin);
                    if (WorldMeshPicker.TryPickSurface(skinned, ray, out var surfacePick))
                    {
                        avatarPickSurface = surfacePick;
                        avatarSurface = new WorldPickMeshHit(surfacePick.ObjectId, surfacePick.Distance);
                    }

                    if (WorldMeshPicker.TryPick(skinned, ray, out var hullId, out var hullDistance))
                    {
                        avatarHull = new WorldPickMeshHit(hullId, hullDistance);
                    }
                }

                if (_activeRemoteAvatarMesh is not null
                    && WorldMeshPicker.TryPickSurface(ResolveSkinned(_activeRemoteAvatarMesh, _remoteSkin), ray, out var remotePick))
                {
                    remotePickSurface = remotePick;
                    remoteAvatar = new WorldPickMeshHit(remotePick.ObjectId, remotePick.Distance);
                }

                if (_activeFlexibleMesh is not null
                    && WorldMeshPicker.TryPickSurface(_activeFlexibleMesh, ray, out var flexiblePick, false, GetModelTransform))
                {
                    flexiblePickSurface = flexiblePick;
                    flexibleMesh = new WorldPickMeshHit(flexiblePick.ObjectId, flexiblePick.Distance);
                }
            }

            // Merge the per-mesh picks directly instead of calling TryPickAt, which repeated the
            // static and every other pick. The merge order and strict nearer-wins rule match
            // TryPickAt(includeTerrain: true), which never checks the HUD pass.
            WorldSurfacePick? merged = null;
            Consider(staticPickSurface);
            Consider(avatarPickSurface);
            Consider(remotePickSurface);
            Consider(flexiblePickSurface);
            if (rayAvailable == false || merged is not { } winner)
            {
                return new WorldPickResult(true, false, Guid.Empty, false, default, 0, 0, default, default, staticMesh, avatarSurface, avatarHull, remoteAvatar, flexibleMesh);
            }

            // Picking runs in render space (x, up, -north); report the hit in region coordinates like
            // the rest of the diagnostics.
            var position = ray.Origin + ray.Direction * winner.Distance;
            return new WorldPickResult(
                true,
                true,
                winner.ObjectId,
                false,
                SecondLifeCoordinates.ToSecondLifePosition(position),
                winner.Distance,
                winner.FaceIndex,
                winner.StCoordinate,
                winner.UvCoordinate,
                staticMesh,
                avatarSurface,
                avatarHull,
                remoteAvatar,
                flexibleMesh);

            void Consider(WorldSurfacePick? pick)
            {
                if (pick is { } candidate && (merged is null || candidate.Distance < merged.Value.Distance))
                {
                    merged = candidate;
                }
            }
        }

        /// <summary>
        /// Diagnostics: the scripted point/spot lights and reflection probes the renderer submitted for
        /// this scene, with region-space positions, camera distances and the spot/point shadow capture
        /// state. Use it to explain lighting and shadow-pass costs without inferring them from /world.
        /// </summary>
        internal object DescribeLights()
        {
            EnsureUiThread();
            var mesh = _activeMesh;
            var eye = Camera?.CapturePose().Eye ?? Vector3.Zero;
            // Light and probe positions are render-space; the displayed position is converted to region
            // space, so the diagnostics distance must use that converted point (mixing the render-space
            // probe with the region-space eye reported bogus ~185 m distances).
            var pointLights = (mesh?.Lights ?? Array.Empty<WorldPointLight>())
                .Select(light =>
                {
                    var regionPosition = SecondLifeCoordinates.ToSecondLifePosition(light.Position);
                    var position = new[] { regionPosition.X, regionPosition.Y, regionPosition.Z };
                    return new
                    {
                        position,
                        color = new[] { light.Color.X, light.Color.Y, light.Color.Z },
                        light.Radius,
                        light.Cutoff,
                        light.Falloff,
                        distance = Vector3.Distance(eye, regionPosition),
                    };
                })
                .ToArray();
            var spotLights = (mesh?.SpotLights ?? Array.Empty<WorldSpotLight>())
                .Select(light =>
                {
                    var regionPosition = SecondLifeCoordinates.ToSecondLifePosition(light.Position);
                    var position = new[] { regionPosition.X, regionPosition.Y, regionPosition.Z };
                    return new
                    {
                        position,
                        direction = RegionCoordinates(light.Direction),
                        color = new[] { light.Color.X, light.Color.Y, light.Color.Z },
                        light.Radius,
                        light.Cutoff,
                        light.Falloff,
                        light.CosineOuter,
                        light.Focus,
                        light.Ambiance,
                        textureId = light.TextureId == Guid.Empty ? null : light.TextureId.ToString("D"),
                        distance = Vector3.Distance(eye, regionPosition),
                    };
                })
                .ToArray();
            var probes = (mesh?.ReflectionProbes ?? Array.Empty<WorldReflectionProbe>())
                .Select(probe =>
                {
                    var regionPosition = SecondLifeCoordinates.ToSecondLifePosition(probe.Position);
                    var position = new[] { regionPosition.X, regionPosition.Y, regionPosition.Z };
                    return new
                    {
                        position,
                        probe.Ambiance,
                        probe.ClipDistance,
                        flags = probe.Flags,
                        isBox = probe.IsBox,
                        isMirror = probe.IsMirror,
                        extents = new[] { probe.Extents.X, probe.Extents.Y, probe.Extents.Z },
                        distance = Vector3.Distance(eye, regionPosition),
                    };
                })
                .ToArray();
            return new
            {
                available = mesh is not null,
                cameraEye = RegionCoordinates(eye),
                pointLights,
                spotLights,
                probes,
                spotShadowCaptured = _spotShadowCaptured.ToArray(),
                spotShadowCache = new
                {
                    captures = _spotShadowCaptureCount,
                    slots = Enumerable.Range(0, _spotShadowCaptured.Length).Select(slot => new
                    {
                        captured = _spotShadowCaptured[slot],
                        hasLight = mesh is not null && slot < mesh.SpotLights.Count,
                        meshSame = _spotShadowCapturedMesh[slot] is not null
                            && ReferenceEquals(_spotShadowCapturedMesh[slot], _activeMesh),
                        reusable = mesh is not null
                            && slot < mesh.SpotLights.Count
                            && CanReuseSpotShadow(slot, mesh.SpotLights[slot]),
                    }).ToArray(),
                },
                pointShadowCaptured = _pointShadowCaptured,
                pointShadowCache = PointShadowCacheState(),
            };
        }

        /// <summary>Diagnostics: which guard holds or blocks the stationary point-light shadow cache.</summary>
        private object PointShadowCacheState()
        {
            WorldPointLight? firstPoint = _activeMesh is { Lights.Count: > 0 } mesh ? mesh.Lights[0] : null;
            return new
            {
                captured = _pointShadowCaptured,
                captures = _pointShadowCaptureCount,
                meshSame = _pointShadowCapturedMesh is not null && ReferenceEquals(_pointShadowCapturedMesh, _activeMesh),
                lightSame = firstPoint is { } light
                    && _pointShadowCapturedMesh is not null
                    && Vector3.DistanceSquared(light.Position, _pointShadowCapturedLightCenter) <= 0.0004f
                    && MathF.Abs(light.Radius - _pointShadowCapturedLightRadius) <= 0.05f,
                moving = Scene?.HasMovingObjects,
                flexibleBatches = _activeFlexibleMesh?.Batches.Count ?? 0,
                avatarCount = Scene?.AvatarCount,
                avatarDistance = firstPoint is { } candidate && Camera is { } camera
                    ? Vector3.Distance(camera.Capture().Position, candidate.Position)
                    : (float?)null,
                reusable = firstPoint is { } reusableLight && CanReusePointShadow(reusableLight),
            };
        }

        private static float[] RegionCoordinates(Vector3 value)
        {
            var region = SecondLifeCoordinates.ToSecondLifePosition(value);
            return new[] { region.X, region.Y, region.Z };
        }

        /// <summary>
        /// CLICK_ACTION_IGNORE objects are transparent to interaction picks, like the official
        /// lineSegmentIntersect rejection while the build tools are closed
        /// (llvovolume.cpp:4758-4761). Diagnostics picks deliberately bypass this so an agent can
        /// see what is under the cursor and why a click did nothing.
        /// </summary>
        private bool IsPickingIgnored(Guid objectId)
        {
            // CLICK_ACTION_IGNORE is only transparent while the build tools are closed; the official
            // lineSegmentIntersect lets ignored objects through when edit/build mode is active
            // (llvovolume.cpp:4758-4761). The manipulator toggle tracks the build toolbar state here.
            return ManipulatorEnabled == false
                && Scene is { } scene
                && scene.TryGetObject(objectId, out var worldObject)
                && worldObject is not null
                && worldObject.ClickAction == ObjectClickAction.Ignore;
        }

        private bool TryPickAt(Point pointerPosition, bool includeTerrain, out Guid objectId, out Vector3 hit, out bool isHud)
        {
            return TryPickAt(pointerPosition, includeTerrain, out objectId, out hit, out isHud, out _);
        }

        private bool TryPickAt(
            Point pointerPosition,
            bool includeTerrain,
            out Guid objectId,
            out Vector3 hit,
            out bool isHud,
            out WorldObjectContextSurface? surface,
            bool pickTransparent = false)
        {
            objectId = Guid.Empty;
            hit = default;
            isHud = false;
            surface = null;
            var viewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            // HUDs sit on top of the world; a click on one selects the HUD object instead of whatever is behind it.
            if (includeTerrain == false
                && viewportSize.X > 0
                && viewportSize.Y > 0
                && TryPickHud(pointerPosition, viewportSize, out var hudPick) == true)
            {
                isHud = true;
                objectId = hudPick.ObjectId;
                hit = Vector3.Zero;
                surface = new WorldObjectContextSurface(hudPick.FaceIndex, hudPick.StCoordinate, hudPick.UvCoordinate);
                return true;
            }

            if (_renderedViewProjection is not { } viewProjection || viewportSize.X <= 0 || viewportSize.Y <= 0)
            {
                return false;
            }

            var pointer = new Vector2((float)pointerPosition.X, (float)pointerPosition.Y);
            if (WorldMeshPicker.TryCreateRay(pointer, viewportSize, viewProjection, out var ray) == false)
            {
                return false;
            }

            var nearestDistance = float.PositiveInfinity;
            var picked = false;
            if (_activeMesh is not null
                && WorldMeshPicker.TryPickSurface(_activeMesh, ray, out var staticPick, includeTerrain, GetModelTransform, IsPickingIgnored, pickTransparent) == true
                && staticPick.Distance < nearestDistance)
            {
                nearestDistance = staticPick.Distance;
                objectId = staticPick.ObjectId;
                surface = new WorldObjectContextSurface(staticPick.FaceIndex, staticPick.StCoordinate, staticPick.UvCoordinate);
                picked = true;
            }

            if (_activeAvatarMesh is not null
                && WorldMeshPicker.TryPickSurface(ResolveSkinned(_activeAvatarMesh, _selfSkin), ray, out var avatarPick, ignoreObject: IsPickingIgnored, pickTransparent: pickTransparent) == true
                && avatarPick.Distance < nearestDistance)
            {
                nearestDistance = avatarPick.Distance;
                objectId = avatarPick.ObjectId;
                surface = new WorldObjectContextSurface(avatarPick.FaceIndex, avatarPick.StCoordinate, avatarPick.UvCoordinate);
                picked = true;
            }

            if (_activeRemoteAvatarMesh is not null
                && WorldMeshPicker.TryPickSurface(ResolveSkinned(_activeRemoteAvatarMesh, _remoteSkin), ray, out var remotePick, ignoreObject: IsPickingIgnored, pickTransparent: pickTransparent) == true
                && remotePick.Distance < nearestDistance)
            {
                nearestDistance = remotePick.Distance;
                objectId = remotePick.ObjectId;
                surface = new WorldObjectContextSurface(remotePick.FaceIndex, remotePick.StCoordinate, remotePick.UvCoordinate);
                picked = true;
            }

            if (_activeFlexibleMesh is not null
                && WorldMeshPicker.TryPickSurface(_activeFlexibleMesh, ray, out var flexiblePick, includeTerrain, GetModelTransform, IsPickingIgnored, pickTransparent) == true
                && flexiblePick.Distance < nearestDistance)
            {
                nearestDistance = flexiblePick.Distance;
                objectId = flexiblePick.ObjectId;
                surface = new WorldObjectContextSurface(flexiblePick.FaceIndex, flexiblePick.StCoordinate, flexiblePick.UvCoordinate);
                picked = true;
            }

            if (picked)
            {
                hit = ray.Origin + ray.Direction * nearestDistance;
            }
            return picked;
        }

        /// <summary>
        /// The left mouse down pick: both a transparent and a visible surface pick merged with
        /// LLToolPie's priority list (lltoolpie.cpp:118-169). Right clicks, hover and selection use
        /// the visible pick only, so transparent surfaces can neither be paid nor right-clicked.
        /// </summary>
        private bool TryPickForLeftClick(
            Point pointerPosition,
            out Guid objectId,
            out Vector3 hit,
            out bool isHud,
            out WorldObjectContextSurface? surface)
        {
            var hasTransparent = TryPickAt(
                pointerPosition,
                includeTerrain: false,
                out var transparentId,
                out var transparentHit,
                out var transparentHud,
                out var transparentSurface,
                pickTransparent: true);
            var hasVisible = TryPickAt(
                pointerPosition,
                includeTerrain: false,
                out var visibleId,
                out var visibleHit,
                out var visibleHud,
                out var visibleSurface);

            if (hasTransparent == false && hasVisible == false)
            {
                objectId = Guid.Empty;
                hit = default;
                isHud = false;
                surface = null;
                return false;
            }

            var chooseTransparent = hasVisible == false
                || (hasTransparent == true && transparentId == visibleId)
                || (hasTransparent == true
                    && WorldPickPriority.ChooseTransparentPick(
                        IsPickedAttachment(transparentId),
                        IsPickedActionable(transparentId),
                        IsPickedAttachment(visibleId),
                        IsPickedActionable(visibleId)));
            if (chooseTransparent == true && hasTransparent == true)
            {
                objectId = transparentId;
                hit = transparentHit;
                isHud = transparentHud;
                surface = transparentSurface;
                return true;
            }

            objectId = visibleId;
            hit = visibleHit;
            isHud = visibleHud;
            surface = visibleSurface;
            return hasVisible;
        }

        /// <summary>
        /// The right-click particle pick: the nearest live particle under the pointer and its source
        /// owner, mirroring LLViewerWindow's mParticleOwnerID fill (llviewerwindow.cpp:6575-6585).
        /// Feeds the Block Particle Owner context-menu entry.
        /// </summary>
        private bool TryPickParticleOwner(Point pointerPosition, out Guid ownerId)
        {
            ownerId = Guid.Empty;
            var viewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            if (_renderedViewProjection is not { } viewProjection
                || viewportSize.X <= 0
                || viewportSize.Y <= 0
                || WorldMeshPicker.TryCreateRay(
                    new Vector2((float)pointerPosition.X, (float)pointerPosition.Y),
                    viewportSize,
                    viewProjection,
                    out var renderRay) == false)
            {
                return false;
            }

            // Particles live in region Z-up coordinates; convert the unprojected render ray back.
            var origin = SecondLifeCoordinates.ToSecondLifePosition(renderRay.Origin);
            var target = SecondLifeCoordinates.ToSecondLifePosition(renderRay.Origin + renderRay.Direction);
            return _particles.TryPickParticleOwner(new WorldRay(origin, target - origin), out ownerId);
        }

        /// <summary>True when the object is a worn attachment or part of one (LLViewerObject::isAttachment).</summary>
        private bool IsPickedAttachment(Guid objectId)
        {
            if (Scene is not { } scene
                || scene.TryGetObject(objectId, out var worldObject) == false
                || worldObject is null)
            {
                return false;
            }

            var current = worldObject;
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.AttachmentPoint != 0)
                {
                    return true;
                }

                if (current.ParentLocalId == 0
                    || scene.TryGetObjectByLocalId(current.ParentLocalId, out var parent) == false
                    || parent is null)
                {
                    return false;
                }

                current = parent;
            }

            return false;
        }

        /// <summary>
        /// LLToolPie's actionable test: the resolved click action is not Disabled/Ignore, and the
        /// object or its root handles touch or carries a typed action (lltoolpie.cpp:147-159).
        /// Avatars always count, since their pick opens the avatar pie.
        /// </summary>
        private bool IsPickedActionable(Guid objectId)
        {
            if (Scene is not { } scene
                || scene.TryGetObject(objectId, out var picked) == false
                || picked is null)
            {
                return false;
            }

            if (picked.Shape == WorldPrimitiveShape.Avatar)
            {
                return true;
            }

            var root = picked;
            while (root.ParentLocalId != 0
                && scene.TryGetObjectByLocalId(root.ParentLocalId, out var parent)
                && parent is not null)
            {
                root = parent;
            }

            var action = ResolveClickAction(
                picked.ClickAction,
                root.Id == picked.Id ? ObjectClickAction.Touch : root.ClickAction);
            if (action is ObjectClickAction.Disabled or ObjectClickAction.Ignore)
            {
                return false;
            }

            if (((picked.Flags | root.Flags) & ObjectFlags.HandlesTouch) != 0)
            {
                return true;
            }

            return action is ObjectClickAction.Sit or ObjectClickAction.Pay or ObjectClickAction.Buy
                or ObjectClickAction.Open or ObjectClickAction.Play or ObjectClickAction.OpenMedia
                or ObjectClickAction.Zoom;
        }

        /// <summary>Picks the HUD mesh with the same orthographic projection used by the HUD pass.</summary>
        private bool TryPickHud(Point pointerPosition, Vector2 viewportSize, out WorldHudPick pick)
        {
            pick = default;
            if (_activeHudMesh is null || _hudVertexArray == 0 || _activeHudMesh.Indices.Length == 0)
            {
                return false;
            }

            var aspect = viewportSize.X / viewportSize.Y;
            var projection = Matrix4x4.CreateOrthographic(aspect, 1f, 0.01f, 100f);
            var pointer = new Vector2((float)pointerPosition.X, (float)pointerPosition.Y);
            return WorldMeshPicker.TryCreateRay(pointer, viewportSize, projection, out var ray) == true
                && WorldMeshPicker.TryPickHud(_activeHudMesh, ray, out pick, cullBackFaces: true) == true;
        }

        /// <summary>Diagnostics: the built HUD mesh grouped by object and material slot, in HUD render space.</summary>
        internal object DescribeHudMesh()
        {
            if (_activeHudMesh is null || _activeHudMesh.Indices.Length < 3)
            {
                return new { available = false, groups = Array.Empty<object>(), batches = Array.Empty<object>() };
            }

            var mesh = _activeHudMesh;
            var groups = new Dictionary<(Guid ObjectId, int Slot), (int Triangles, Vector3 Min, Vector3 Max, double Area)>();
            for (var index = 0; index + 2 < mesh.Indices.Length; index += 3)
            {
                var firstIndex = mesh.Indices[index];
                var secondIndex = mesh.Indices[index + 1];
                var thirdIndex = mesh.Indices[index + 2];
                if (firstIndex >= mesh.Vertices.Length
                    || secondIndex >= mesh.Vertices.Length
                    || thirdIndex >= mesh.Vertices.Length)
                {
                    continue;
                }

                var first = mesh.Vertices[firstIndex];
                var second = mesh.Vertices[secondIndex];
                var third = mesh.Vertices[thirdIndex];
                var key = (first.ObjectId, first.MaterialSlot);
                groups.TryGetValue(key, out var group);
                group.Triangles++;
                group.Min = group.Triangles == 1 ? Vector3.Min(first.Position, Vector3.Min(second.Position, third.Position)) : Vector3.Min(group.Min, Vector3.Min(first.Position, Vector3.Min(second.Position, third.Position)));
                group.Max = group.Triangles == 1 ? Vector3.Max(first.Position, Vector3.Max(second.Position, third.Position)) : Vector3.Max(group.Max, Vector3.Max(first.Position, Vector3.Max(second.Position, third.Position)));
                group.Area += Vector3.Cross(second.Position - first.Position, third.Position - first.Position).Length() * 0.5;
                groups[key] = group;
            }

            return new
            {
                available = true,
                groups = groups
                    .OrderBy(pair => pair.Key.ObjectId)
                    .ThenBy(pair => pair.Key.Slot)
                    .Select(pair => new
                    {
                        objectId = pair.Key.ObjectId,
                        slot = pair.Key.Slot,
                        triangles = pair.Value.Triangles,
                        area = pair.Value.Area,
                        min = new[] { pair.Value.Min.X, pair.Value.Min.Y, pair.Value.Min.Z },
                        max = new[] { pair.Value.Max.X, pair.Value.Max.Y, pair.Value.Max.Z },
                    })
                    .ToArray(),
                batches = mesh.Batches.Select(batch => new
                {
                    batch.StartIndex,
                    batch.IndexCount,
                    textureId = batch.Material.TextureId,
                    alpha = batch.Material.AlphaMode.ToString(),
                    doubleSided = batch.Material.DoubleSided,
                }).ToArray(),
            };
        }

        /// <summary>
        /// Diagnostics: the built draw batches (static cells, self/remote avatar overlays and the
        /// flexible mesh) with material identity, sizes and bounds. Use it to explain batch counts,
        /// find tiny batches worth merging, and see which materials span the most draw calls.
        /// </summary>
        internal object DescribeDrawBatches(int limit, string? sort, string? kind = null)
        {
            var rows = new List<(string Kind, int Cell, WorldDrawBatch Batch)>();
            if (_staticMeshUsesCells == true)
            {
                foreach (var cell in _gpuStaticCells)
                {
                    foreach (var batch in cell.Batches)
                    {
                        rows.Add(("static", cell.Layout.CellIndex, batch));
                    }
                }
            }
            else if (_activeMesh is not null)
            {
                foreach (var batch in _activeMesh.Batches)
                {
                    rows.Add(("static", -1, batch));
                }
            }

            if (_activeAvatarMesh is not null)
            {
                foreach (var batch in _activeAvatarMesh.Batches)
                {
                    rows.Add(("self", -1, batch));
                }
            }

            if (_activeRemoteAvatarMesh is not null)
            {
                foreach (var batch in _activeRemoteAvatarMesh.Batches)
                {
                    rows.Add(("remote", -1, batch));
                }
            }

            if (_activeFlexibleMesh is not null)
            {
                foreach (var batch in _activeFlexibleMesh.Batches)
                {
                    rows.Add(("flexible", -1, batch));
                }
            }

            if (string.IsNullOrWhiteSpace(kind) == false)
            {
                // Agent diagnostics: narrow the totals and rows to one mesh (static/self/remote/flexible)
                // so a tiny-batch or shared-material question can be answered per pass.
                rows = rows
                    .Where(row => string.Equals(row.Kind, kind, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            var materialGroups = new Dictionary<WorldSurfaceMaterial, int>();
            var kindBatches = new Dictionary<string, int>();
            var kindTriangles = new Dictionary<string, long>();
            long triangles = 0;
            var tiny = 0;
            var withoutObject = 0;
            foreach (var row in rows)
            {
                var batchTriangles = Math.Max(0, row.Batch.IndexCount) / 3;
                triangles += batchTriangles;
                kindBatches[row.Kind] = kindBatches.TryGetValue(row.Kind, out var kindCount) ? kindCount + 1 : 1;
                kindTriangles[row.Kind] = kindTriangles.TryGetValue(row.Kind, out var kindTotal) ? kindTotal + batchTriangles : batchTriangles;
                materialGroups[row.Batch.Material] = materialGroups.TryGetValue(row.Batch.Material, out var materialCount) ? materialCount + 1 : 1;
                if (batchTriangles <= 8)
                {
                    tiny++;
                }

                if (row.Batch.ModelObjectId == Guid.Empty)
                {
                    withoutObject++;
                }
            }

            var ordered = string.Equals(sort, "index", StringComparison.OrdinalIgnoreCase) == true
                ? rows.OrderBy(row => row.Cell).ThenBy(row => row.Batch.StartIndex)
                : string.Equals(sort, "smallest", StringComparison.OrdinalIgnoreCase) == true
                    ? rows.OrderBy(row => row.Batch.IndexCount)
                    : rows.OrderByDescending(row => row.Batch.IndexCount);
            var sharedByKind = new Dictionary<string, int>();
            var tinyByKind = new Dictionary<string, int>();
            foreach (var row in rows)
            {
                if (materialGroups[row.Batch.Material] > 1)
                {
                    sharedByKind[row.Kind] = sharedByKind.TryGetValue(row.Kind, out var sharedKind) ? sharedKind + 1 : 1;
                }

                if (Math.Max(0, row.Batch.IndexCount) / 3 <= 8)
                {
                    tinyByKind[row.Kind] = tinyByKind.TryGetValue(row.Kind, out var tinyKind) ? tinyKind + 1 : 1;
                }
            }

            return new
            {
                available = rows.Count > 0,
                batchCount = rows.Count,
                triangleCount = triangles,
                materials = materialGroups.Count,
                sharedMaterials = materialGroups.Count(pair => pair.Value > 1),
                sharedMaterialBatches = materialGroups.Where(pair => pair.Value > 1).Sum(pair => pair.Value),
                tinyBatches = tiny,
                batchesWithoutObject = withoutObject,
                byKind = kindBatches
                    .Select(pair => new
                    {
                        kind = pair.Key,
                        batches = pair.Value,
                        triangles = kindTriangles[pair.Key],
                        sharedMaterialBatches = sharedByKind.TryGetValue(pair.Key, out var sharedKindCount) ? sharedKindCount : 0,
                        tinyBatches = tinyByKind.TryGetValue(pair.Key, out var tinyKindCount) ? tinyKindCount : 0,
                    })
                    .ToArray(),
                batches = ordered.Take(limit).Select(row => new
                {
                    kind = row.Kind,
                    cell = row.Cell,
                    startIndex = row.Batch.StartIndex,
                    indexCount = row.Batch.IndexCount,
                    triangles = Math.Max(0, row.Batch.IndexCount) / 3,
                    // A malformed face/transform can carry NaN or infinite bounds and material
                    // values; System.Text.Json refuses to serialize those (the whole /batches
                    // response failed for live flexible batches). Emit zeroes so the endpoint stays
                    // usable and flag the row instead.
                    nonFinite = HasNonFiniteBatchValues(row.Batch),
                    center = new[]
                    {
                        FiniteOrZero(row.Batch.SortCenter.X),
                        FiniteOrZero(row.Batch.SortCenter.Y),
                        FiniteOrZero(row.Batch.SortCenter.Z),
                    },
                    radius = FiniteOrZero(row.Batch.BoundingRadius),
                    modelObjectId = row.Batch.ModelObjectId,
                    terrain = row.Batch.IsTerrain,
                    water = row.Batch.Material.IsWater,
                    exclusion = row.Batch.Material.WaterExclusion,
                    textureId = row.Batch.Material.TextureId,
                    normalTextureId = row.Batch.Material.NormalTextureId,
                    specularTextureId = row.Batch.Material.SpecularTextureId,
                    color = new[]
                    {
                        FiniteOrZero(row.Batch.Material.Color.X),
                        FiniteOrZero(row.Batch.Material.Color.Y),
                        FiniteOrZero(row.Batch.Material.Color.Z),
                        FiniteOrZero(row.Batch.Material.Color.W),
                    },
                    textureScale = new[]
                    {
                        FiniteOrZero(row.Batch.Material.TextureScale.X),
                        FiniteOrZero(row.Batch.Material.TextureScale.Y),
                    },
                    textureOffset = new[]
                    {
                        FiniteOrZero(row.Batch.Material.TextureOffset.X),
                        FiniteOrZero(row.Batch.Material.TextureOffset.Y),
                    },
                    textureRotation = FiniteOrZero(row.Batch.Material.TextureRotation),
                    textureCoordinateSet = row.Batch.Material.TextureCoordinateSet,
                    planarMapping = row.Batch.Material.PlanarMapping,
                    // The build baked this face's base transform into UV0 (UV1 keeps the surface
                    // coordinate), so faces differing only by scale/offset share a batch.
                    textureTransformBaked = row.Batch.Material.TextureTransformBaked,
                    legacyMaterialId = row.Batch.Material.LegacyMaterialId,
                    pbrMaterialId = row.Batch.Material.PbrMaterialId,
                    normalScale = FiniteOrZero(row.Batch.Material.NormalScale),
                    glow = FiniteOrZero(row.Batch.Material.Glow),
                    shiny = FiniteOrZero(row.Batch.Material.Shiny),
                    bump = row.Batch.Material.Bump,
                    animateTexture = row.Batch.Material.TextureAnimation is not null,
                    autoDetectAlpha = row.Batch.Material.AutoDetectAlpha,
                    centeredTransform = row.Batch.Material.UsesCenteredTextureTransform,
                    flipV = row.Batch.Material.FlipTextureV,
                    alpha = row.Batch.Material.AlphaMode.ToString(),
                    doubleSided = row.Batch.Material.DoubleSided,
                    fullbright = row.Batch.Material.Fullbright,
                }).ToArray(),
            };
        }

        private static float FiniteOrZero(float value)
        {
            return float.IsFinite(value) ? value : 0f;
        }

        /// <summary>
        /// True when a built batch carries a NaN/infinite bound or material value. The JSON
        /// diagnostics sanitize those values and set <c>nonFinite</c> so an agent can still fetch
        /// /batches and find the malformed geometry instead of losing the whole response.
        /// </summary>
        private static bool HasNonFiniteBatchValues(WorldDrawBatch batch)
        {
            var material = batch.Material;
            return !float.IsFinite(batch.SortCenter.X)
                || !float.IsFinite(batch.SortCenter.Y)
                || !float.IsFinite(batch.SortCenter.Z)
                || !float.IsFinite(batch.BoundingRadius)
                || !float.IsFinite(material.TextureScale.X)
                || !float.IsFinite(material.TextureScale.Y)
                || !float.IsFinite(material.TextureOffset.X)
                || !float.IsFinite(material.TextureOffset.Y)
                || !float.IsFinite(material.TextureRotation)
                || !float.IsFinite(material.NormalScale)
                || !float.IsFinite(material.Glow)
                || !float.IsFinite(material.Shiny)
                || !float.IsFinite(material.Color.X)
                || !float.IsFinite(material.Color.Y)
                || !float.IsFinite(material.Color.Z)
                || !float.IsFinite(material.Color.W);
        }

        /// <summary>Diagnostics: every HUD triangle hit under a viewport point, nearest first.</summary>
        internal object DescribeHudPick(double x, double y)
        {
            if (_activeHudMesh is null || _hudVertexArray == 0 || _activeHudMesh.Indices.Length == 0)
            {
                return new { available = false, hits = Array.Empty<object>() };
            }

            var viewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            if (viewportSize.X <= 0 || viewportSize.Y <= 0)
            {
                return new { available = false, hits = Array.Empty<object>() };
            }

            var aspect = viewportSize.X / viewportSize.Y;
            var projection = Matrix4x4.CreateOrthographic(aspect, 1f, 0.01f, 100f);
            if (WorldMeshPicker.TryCreateRay(
                    new Vector2((float)x, (float)y),
                    viewportSize,
                    projection,
                    out var ray) == false)
            {
                return new { available = true, hits = Array.Empty<object>() };
            }

            var hits = WorldMeshPicker.DescribeHudHits(_activeHudMesh, ray)
                .Take(24)
                .Select(hit => new
                {
                    objectId = hit.ObjectId,
                    distance = hit.Distance,
                    face = hit.FaceIndex,
                    stU = hit.StCoordinate.X,
                    stV = hit.StCoordinate.Y,
                    uvU = hit.UvCoordinate.X,
                    uvV = hit.UvCoordinate.Y,
                    alpha = hit.AlphaMode.ToString(),
                    area = hit.Area,
                    frontFacing = hit.FrontFacing,
                })
                .ToArray();
            return new
            {
                available = true,
                viewportWidth = viewportSize.X,
                viewportHeight = viewportSize.Y,
                hits,
            };
        }

        /// <summary>
        /// Diagnostics: the HUD surface a click at a viewport point would send with the surface convention the
        /// real click path uses. <paramref name="faceIndex"/> restricts the pick to one face so the touch
        /// convention can be exercised without moving the pointer.
        /// </summary>
        internal WorldHudPick? PickHudForDiagnostics(double x, double y, int? faceIndex, bool cullBackFaces = true)
        {
            if (_activeHudMesh is null || _hudVertexArray == 0 || _activeHudMesh.Indices.Length == 0)
            {
                return null;
            }

            var viewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            if (viewportSize.X <= 0 || viewportSize.Y <= 0)
            {
                return null;
            }

            var aspect = viewportSize.X / viewportSize.Y;
            var projection = Matrix4x4.CreateOrthographic(aspect, 1f, 0.01f, 100f);
            if (WorldMeshPicker.TryCreateRay(
                    new Vector2((float)x, (float)y),
                    viewportSize,
                    projection,
                    out var ray) == false)
            {
                return null;
            }

            return WorldMeshPicker.TryPickHud(
                    _activeHudMesh,
                    ray,
                    out var pick,
                    faceIndex: faceIndex,
                    cullBackFaces: cullBackFaces)
                ? pick
                : null;
        }

        /// <summary>True for any avatar or worn attachment; the camera tool picks these without selecting them.</summary>
        private bool IsAvatarOrAttachment(Guid objectId)
        {
            if (Scene is not { } scene
                || objectId == Guid.Empty
                || scene.TryGetObject(objectId, out var worldObject) == false
                || worldObject is null)
            {
                return false;
            }

            return worldObject.Shape == WorldPrimitiveShape.Avatar || IsAttachmentObject(worldObject);
        }

        /// <summary>True for the local avatar or any object worn by it, which the official camera tool uses for mouse steering.</summary>
        private bool IsSelfAvatarOrAttachment(Guid objectId)
        {
            var scene = Scene;
            if (scene is null)
            {
                return false;
            }

            var selfId = scene.CaptureSelfAvatarPresentation().AvatarId;
            if (selfId == Guid.Empty || objectId == Guid.Empty)
            {
                return false;
            }

            if (objectId == selfId)
            {
                return true;
            }

            if (scene.TryGetObject(objectId, out var current) == false || current is null)
            {
                return false;
            }

            for (var depth = 0; depth < 64; depth++)
            {
                if (current.ParentLocalId == 0
                    || scene.TryGetObjectByLocalId(current.ParentLocalId, out var parent) == false
                    || parent is null)
                {
                    return false;
                }

                if (parent.Id == selfId)
                {
                    return true;
                }

                current = parent;
            }

            return false;
        }

        private void SetSelectedObject(
            WorldSceneObject? worldObject,
            bool contextSelection = false,
            Vector3? pointAtOffset = null,
            string? clearReason = null)
        {
            CancelManipulatorDrag("selection");
            ClearSelectedFaces();
            if (worldObject is null)
            {
                ClearSelection(clearReason);
                return;
            }

            var root = ResolveSelectionTarget(worldObject);
            _selectionRoots.Clear();
            _selectionRoots[root.Id] = root;
            CommitSelection(worldObject, contextSelection, pointAtOffset);
        }

        /// <summary>
        /// The object a click stores in the selection: the picked child prim while EditLinkedParts is
        /// on, otherwise its linkset root (LLToolSelect::handleObjectSelection's ignore_group).
        /// </summary>
        private WorldSceneObject ResolveSelectionTarget(WorldSceneObject worldObject)
        {
            return EditLinkedParts ? worldObject : ResolveSelectionRoot(worldObject) ?? worldObject;
        }

        /// <summary>
        /// Shift-click adds or removes one linkset family, matching LLToolSelect::handleObjectSelection's
        /// extend_select path (indra/newview/lltoolselect.cpp:95,130-153).
        /// </summary>
        private void ToggleSelectedObject(WorldSceneObject worldObject, Vector3? pointAtOffset)
        {
            CancelManipulatorDrag("selection");
            ClearSelectedFaces();
            var root = ResolveSelectionTarget(worldObject);
            if (_selectionRoots.Remove(root.Id) == true)
            {
                if (_selectionRoots.Count == 0)
                {
                    ClearSelection("left-click-deselect");
                    return;
                }

                // If the removed family owned the focus, move focus to a remaining selected root.
                var focusRoot = _selectedObject is { } focus ? ResolveSelectionTarget(focus) : null;
                if (focusRoot is null
                    || focusRoot.Id == root.Id
                    || _selectionRoots.ContainsKey(focusRoot.Id) == false)
                {
                    var next = _selectionRoots.Values.OrderBy(candidate => candidate.Id).First();
                    CommitSelection(next, contextSelection: false, pointAtOffset: null);
                    return;
                }

                RefreshSelectionAfterSetChange();
                return;
            }

            _selectionRoots[root.Id] = root;
            CommitSelection(worldObject, contextSelection: false, pointAtOffset);
        }

        /// <summary>
        /// A plain click on an object that is already part of the selection keeps the rest of the
        /// selection and only moves the focus, mirroring the official already_selected path that skips
        /// deselectAll before selecting the clicked family (lltoolselect.cpp:164-177).
        /// </summary>
        private void FocusSelectedObject(WorldSceneObject worldObject, Vector3? pointAtOffset)
        {
            ClearSelectedFaces();
            if (_selectionRoots.Count == 0)
            {
                SetSelectedObject(worldObject, pointAtOffset: pointAtOffset);
                return;
            }

            CommitSelection(worldObject, contextSelection: false, pointAtOffset);
        }

        private void CommitSelection(WorldSceneObject focus, bool contextSelection, Vector3? pointAtOffset)
        {
            var previousHasSelection = HasSelectedObject;
            _selectedObjectId = focus.Id;
            _selectedObject = focus;
            _selectionIsContext = contextSelection;
            RebuildSelectionFamily();
            InvalidateSelectionGeometry();
            UpdateSelectedObjectText();
            RaisePropertyChanged(HasSelectedObjectProperty, previousHasSelection, HasSelectedObject);
            // LLSelectMgr::updatePointAt broadcasts the selection hint whenever the target changes; avatars
            // and attachments are refused by LLAgentCamera::setPointAt, which PublishPointAt mirrors.
            PublishPointAt(focus, pointAtOffset);
            // The selection also drives the look-at target (LLAgentCamera::setLookAt LOOKAT_TARGET_SELECT),
            // where avatars are valid; this event is independent of the point-at refusal rules.
            LookAtChanged?.Invoke(this, new WorldLookAtRequest(focus.Id, pointAtOffset ?? Vector3.Zero));
            RequestNextFrameRendering();
        }

        private void RefreshSelectionAfterSetChange()
        {
            RebuildSelectionFamily();
            InvalidateSelectionGeometry();
            UpdateSelectedObjectText();
            RequestNextFrameRendering();
        }

        private void ClearSelection(string? clearReason)
        {
            CancelManipulatorDrag(clearReason ?? "selection-cleared");
            ClearSelectedFaces();
            var previousHasSelection = HasSelectedObject;
            _lastSelectionClearReason = clearReason ?? "unspecified";
            _selectionIsContext = false;
            _selectedObjectId = Guid.Empty;
            _selectedObject = null;
            _selectionRoots.Clear();
            _selectionFamily = [];
            _selectionFamilySet = [];
            _selectionFamilyHash = 0;
            InvalidateSelectionGeometry();
            SelectedObjectText = string.Empty;
            RaisePropertyChanged(HasSelectedObjectProperty, previousHasSelection, false);
            PublishPointAt(null);
            LookAtChanged?.Invoke(this, new WorldLookAtRequest(Guid.Empty, Vector3.Zero));
            RequestNextFrameRendering();
        }

        private void UpdateSelectedObjectText()
        {
            if (_selectedObject is null || _selectionRoots.Count == 0)
            {
                SelectedObjectText = string.Empty;
                return;
            }

            SelectedObjectText = _selectionRoots.Count == 1
                ? $"Selected {_selectedObject.Shape} (local ID {_selectedObject.LocalId})"
                : $"Selected {_selectionRoots.Count} objects ({_selectedObject.Shape} local ID {_selectedObject.LocalId})";
        }

        /// <summary>True when the object is worn by an avatar, directly or through a linkset ancestor.</summary>
        private bool IsAttachmentObject(WorldSceneObject? worldObject)
        {
            if (worldObject is null || worldObject.Shape == WorldPrimitiveShape.Avatar)
            {
                return false;
            }

            if (worldObject.AttachmentPoint != 0)
            {
                return true;
            }

            // The parent chain needs a scene; a scene-less viewport still recognises the attachment point.
            if (Scene is not { } scene)
            {
                return false;
            }

            var current = worldObject;
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.ParentLocalId == 0
                    || scene.TryGetObjectByLocalId(current.ParentLocalId, out var parent) == false
                    || parent is null)
                {
                    return false;
                }

                if (parent.Shape == WorldPrimitiveShape.Avatar)
                {
                    return true;
                }

                current = parent;
            }

            return false;
        }

        /// <summary>
        /// The avatar that wears <paramref name="worldObject"/>, or the object itself when it is an
        /// avatar. The official right-click resolves worn attachments to their owner through
        /// find_avatar_from_object, so the avatar pie targets the resident rather than the prim.
        /// </summary>
        private WorldSceneObject? ResolveAvatarOwner(WorldSceneObject? worldObject)
        {
            if (worldObject is null || Scene is not { } scene)
            {
                return worldObject?.Shape == WorldPrimitiveShape.Avatar ? worldObject : null;
            }

            if (worldObject.Shape == WorldPrimitiveShape.Avatar)
            {
                return worldObject;
            }

            var current = worldObject;
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.ParentLocalId == 0
                    || scene.TryGetObjectByLocalId(current.ParentLocalId, out var parent) == false
                    || parent is null)
                {
                    return null;
                }

                if (parent.Shape == WorldPrimitiveShape.Avatar)
                {
                    return parent;
                }

                current = parent;
            }

            return null;
        }

        /// <summary>
        /// The attachment linkset root for a picked part (its parent is an avatar), or null for a
        /// world object. Detach and the attachment-self menu act on this root, not a child prim.
        /// </summary>
        private WorldSceneObject? ResolveAttachmentRoot(WorldSceneObject? worldObject)
        {
            if (worldObject is null || worldObject.Shape == WorldPrimitiveShape.Avatar)
            {
                return null;
            }

            if (Scene is not { } scene)
            {
                return worldObject.AttachmentPoint != 0 ? worldObject : null;
            }

            if (worldObject.AttachmentPoint != 0
                && (worldObject.ParentLocalId == 0
                    || scene.TryGetObjectByLocalId(worldObject.ParentLocalId, out var immediateParent) == false
                    || immediateParent?.Shape == WorldPrimitiveShape.Avatar))
            {
                return worldObject;
            }

            var current = worldObject;
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.ParentLocalId == 0
                    || scene.TryGetObjectByLocalId(current.ParentLocalId, out var parent) == false
                    || parent is null)
                {
                    return null;
                }

                if (parent.Shape == WorldPrimitiveShape.Avatar)
                {
                    return current;
                }

                current = parent;
            }

            return null;
        }

        internal static Matrix4x4 CreateViewProjection(
            WorldCameraPose cameraPose,
            float aspectRatio,
            float farPlane,
            float fieldOfViewRadians = WorldCamera.DefaultFieldOfView)
        {
            var eye = SecondLifeCoordinates.ToRenderPosition(cameraPose.Eye);
            var target = SecondLifeCoordinates.ToRenderPosition(cameraPose.Focus);
            // The pose's Second Life-space up carries the camera roll; convert it with the same rotation.
            var up = SecondLifeCoordinates.ToRenderPosition(cameraPose.Up);
            if (up.LengthSquared() < 0.0001f)
            {
                up = Vector3.UnitY;
            }

            var view = Matrix4x4.CreateLookAt(eye, target, Vector3.Normalize(up));
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(
                WorldCamera.ClampFieldOfView(fieldOfViewRadians),
                aspectRatio,
                0.1f,
                farPlane);
            return view * projection;
        }

        /// <summary>Skins an overlay on the CPU with the palette currently on screen, for picking.</summary>
        private static WorldMesh ResolveSkinned(WorldMesh mesh, SkinPaletteBinding skin)
        {
            return mesh.Skinning is not null && ReferenceEquals(skin.State.Layout, mesh.SkinLayout)
                ? WorldSkinPalette.Resolve(mesh, skin.State.Data)
                : mesh;
        }

        /// <summary>Uniform locations of the shared skinning block in one shader program.</summary>
        private sealed class SkinLocations
        {
            public int Palette { get; private set; } = -1;

            public int PaletteSize { get; private set; } = -1;

            public int Enabled { get; private set; } = -1;

            public int Base { get; private set; } = -1;

            public int Root { get; private set; } = -1;

            /// <summary>
            /// Last value submitted for <see cref="Enabled"/>. Skinning is off for every static and
            /// flexible batch, so a run of unskinned draws skips the per-batch uniform; Load resets it
            /// after binding the program so a stale value can never suppress the initial 0.
            /// </summary>
            public float EnabledValue { get; set; } = float.NaN;

            public float PaletteSizeRows { get; set; } = float.NaN;

            public float BaseValue { get; set; } = float.NaN;

            public float RootValue { get; set; } = float.NaN;

            public void Load(OpenGlApi api, uint program)
            {
                Palette = api.GetUniformLocation(program, "uSkinPalette");
                PaletteSize = api.GetUniformLocation(program, "uSkinPaletteSize");
                Enabled = api.GetUniformLocation(program, "uSkinEnabled");
                Base = api.GetUniformLocation(program, "uSkinBase");
                Root = api.GetUniformLocation(program, "uSkinRoot");
                api.Uniform1i(Palette, SkinPaletteTextureUnit);
                api.Uniform1f(Enabled, 0);
                EnabledValue = 0f;
                PaletteSizeRows = float.NaN;
                BaseValue = float.NaN;
                RootValue = float.NaN;
            }
        }

        /// <summary>One avatar overlay's palette texture and the CPU state that feeds it.</summary>
        private sealed class SkinPaletteBinding
        {
            public WorldSkinPaletteState State { get; } = new();

            public uint Texture { get; set; }

            public int Rows { get; set; }

            public void Reset()
            {
                Texture = 0;
                Rows = 0;
                State.Attach(null);
            }
        }

        private float[] MatrixToOpenGlColumnMajor(Matrix4x4 rowVectorMatrix)
        {
            FillMatrixToOpenGlColumnMajor(rowVectorMatrix, _matrixScratch);
            return _matrixScratch;
        }

        /// <summary>
        /// Writes the upload order for a row-vector System.Numerics matrix. Uploads are immediate, so one scratch
        /// buffer per viewport replaces a fresh 64-byte array on every uniform call (shadow cascades, spot/point
        /// cubes, probes, mirror and HUD all use this path).
        /// </summary>
        private static void FillMatrixToOpenGlColumnMajor(Matrix4x4 rowVectorMatrix, float[] destination)
        {
            destination[0] = rowVectorMatrix.M11;
            destination[1] = rowVectorMatrix.M12;
            destination[2] = rowVectorMatrix.M13;
            destination[3] = rowVectorMatrix.M14;
            destination[4] = rowVectorMatrix.M21;
            destination[5] = rowVectorMatrix.M22;
            destination[6] = rowVectorMatrix.M23;
            destination[7] = rowVectorMatrix.M24;
            destination[8] = rowVectorMatrix.M31;
            destination[9] = rowVectorMatrix.M32;
            destination[10] = rowVectorMatrix.M33;
            destination[11] = rowVectorMatrix.M34;
            destination[12] = rowVectorMatrix.M41;
            destination[13] = rowVectorMatrix.M42;
            destination[14] = rowVectorMatrix.M43;
            destination[15] = rowVectorMatrix.M44;
        }
    }
}
