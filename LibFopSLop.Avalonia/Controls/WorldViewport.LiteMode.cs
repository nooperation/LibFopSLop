using System.Diagnostics;
using System.Globalization;
using Avalonia;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Lite mode: a rendering mode for low-end computers and small screens that deliberately leaves official-viewer
    /// behaviour behind. It keeps the same scene (the same avatars, objects, land and sky) and spends as little as
    /// possible drawing it. Every piece is listed in docs/viewer.md ("Lite mode").
    /// </summary>
    public sealed partial class WorldViewport
    {
        /// <summary>Default clustering cell for avatar geometry, in rendered pixels at the avatar's distance.</summary>
        public const float DefaultLiteAvatarPixels = 1.5f;

        /// <summary>Default triangle budget per frame for full-detail remote avatars in lite mode.</summary>
        public const int DefaultLiteAvatarTriangles = 200_000;

        /// <summary>Default draw-call budget per frame for full-detail remote avatars in lite mode.</summary>
        public const int DefaultLiteAvatarDraws = 160;

        /// <summary>A card must fit the remaining budget with this factor to spare before it returns to full detail.</summary>
        private const float LiteBudgetReturnSlack = 1.25f;
        private const float DefaultLitePixelCull = 3f;
        private const double DefaultLiteCadenceScale = 2.5;

        private const float UltraLiteAvatarPixels = 2.5f;
        private const int UltraLiteAvatarTriangles = 60_000;
        private const int UltraLiteAvatarDraws = 60;
        private const float UltraLitePixelCull = 4f;

        private bool _liteMode;
        private bool _ultraLite;
        private bool _liteDepthCards = true;
        private float _litePixelCull;
        private bool _liteCardPoseThrottle = true;
        private double _liteCadenceScale = DefaultLiteCadenceScale;
        private float _liteAvatarPixels;
        private float _liteAvatarAngle;
        private int _liteAvatarTriangleBudget;
        private int _liteAvatarDrawBudget;
        private int _liteFullLimit = int.MaxValue;
        private WorldMesh? _liteRootCostMesh;
        private int[] _liteRootTriangles = [];
        private int[] _liteRootBatches = [];
        private readonly Dictionary<Guid, int> _liteRootIndex = [];
        private readonly HashSet<Guid> _liteFullAvatars = [];
        private uint _liteCardProgram;
        private bool _liteCardProgramFailed;
        private int _liteCardViewProjectionLocation = -1;
        private int _liteCardTextureLocation = -1;
        private int _liteCardDepthLocation = -1;
        private int _liteCardEyeLocation = -1;
        private int _liteCardForwardLocation = -1;
        private int _liteCardRangeLocation = -1;

        /// <summary>
        /// Master switch (bound to the persisted lite-mode setting). Turning it on applies the default lite settings
        /// (<see cref="LiteAvatarPixels"/>, the avatar budgets, <see cref="LitePixelCull"/>); the individual
        /// properties can then be changed for A/B checks.
        /// </summary>
        public static readonly StyledProperty<bool> LiteModeProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(LiteMode));

        public bool LiteMode
        {
            get => _liteMode;
            set => SetValue(LiteModeProperty, value);
        }

        /// <summary>On top of <see cref="LiteMode"/>, and only with it: the world layer and smaller avatar budgets.</summary>
        public static readonly StyledProperty<bool> UltraLiteProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(UltraLite));

        public bool UltraLite
        {
            get => _ultraLite;
            set => SetValue(UltraLiteProperty, value);
        }

        /// <summary>
        /// The most particles in ultra-lite. The official viewer draws none with its lowest setting and 2048 with the next
        /// (featuretable.txt). Large clouds are thinned for it and small effects stay whole.
        /// </summary>
        internal int UltraLiteParticleLimit { get; set; } = 1024;

        /// <summary>
        /// Lite mode's ring of static geometry built beyond the draw distance (not official behaviour). The usual
        /// 48 m ring makes the built area three times the drawn one at lite's 64 m draw distance (112 m against
        /// 64 m radius), and every built face loads its textures: in London City 7,356 of 16,022 static batches sat
        /// in cells entirely beyond the draw distance. LIBFOPSLOP_LITE_BUILD_MARGIN overrides it (metres) for A/B runs.
        /// </summary>
        internal const float DefaultLiteStaticBuildMargin = 16f;

        private static readonly float s_liteStaticBuildMargin =
            float.TryParse(
                Environment.GetEnvironmentVariable("LIBFOPSLOP_LITE_BUILD_MARGIN"),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var liteBuildMargin) && liteBuildMargin >= 4f && liteBuildMargin <= 256f
                ? liteBuildMargin
                : DefaultLiteStaticBuildMargin;

        /// <summary>How far beyond the draw distance the static build reaches.</summary>
        private float StaticBuildMargin => SelectStaticBuildMargin(_liteMode, s_liteStaticBuildMargin);

        internal static float SelectStaticBuildMargin(bool liteMode, float liteMargin)
        {
            return liteMode ? liteMargin : StaticRebuildMargin;
        }

        /// <summary>
        /// Camera travel that re-centres the static build. The full margin outside lite mode; three quarters of it
        /// in lite mode, where the ring is narrow and the build is slow enough on a weak machine that the camera
        /// would otherwise reach unbuilt ground before the rebuild lands.
        /// </summary>
        internal static float SelectStaticRebuildTravel(bool liteMode, float margin)
        {
            return liteMode ? margin * 0.75f : margin;
        }

        private void ApplyLiteMode(bool value)
        {
            if (_liteMode == value)
            {
                return;
            }

            _liteMode = value;
            _textureArrays.PageByteLimit = value
                ? WorldTextureArrayAllocator.LitePageBytes
                : WorldTextureArrayAllocator.MaximumPageBytes;
            // The build ring changes with the mode: re-centre the static build. The dynamic mesh changes its proxy
            // dolls, and the remote avatar build its range.
            _preparedCameraPosition = new System.Numerics.Vector3(float.NaN);
            _flexibleRebuildRequested = true;
            _preparedRemoteAvatarGeometryVersion = -1;
            ApplyLiteBudgets();
            _liteLeafThinning = LiteLeafThinningAutomatic;
            _liteLeafGovernor.Reset();
            _liteLeafEveryTree = false;
            PublishLiteLeafThinning();
            PublishLiteFlatFaces();
            PublishSurfaceMapUse();
            if (value == false)
            {
                WorldAvatarOverlayBuilder.ClearSimplifyCache();
                PublishLiteCardAvatars();
            }

            DiagnosticsHub.Record("renderer", "Lite mode changed.", new { liteMode = value });
            RequestNextFrameRendering();
        }

        private void ApplyLiteBudgets()
        {
            LiteAvatarPixels = _liteMode == false ? 0f : _ultraLite ? UltraLiteAvatarPixels : DefaultLiteAvatarPixels;
            _liteAvatarTriangleBudget = _liteMode == false ? 0 : _ultraLite ? UltraLiteAvatarTriangles : DefaultLiteAvatarTriangles;
            _liteAvatarDrawBudget = _liteMode == false ? 0 : _ultraLite ? UltraLiteAvatarDraws : DefaultLiteAvatarDraws;
            _litePixelCull = _liteMode == false ? 0f : _ultraLite ? UltraLitePixelCull : DefaultLitePixelCull;
        }

        private void ApplyUltraLite(bool value)
        {
            if (_ultraLite == value)
            {
                return;
            }

            _ultraLite = value;
            ApplyLiteBudgets();
            SkylineDistance = value ? s_skylineDistance : 0f;
            CutsOutAlpha = value && s_cutsOutAlpha;
            ResetWorldLayer();
            DiagnosticsHub.Record("renderer", "Ultra-lite changed.", new { ultraLite = value });
            RequestNextFrameRendering();
        }

        private static readonly bool s_cutsOutAlpha = Environment.GetEnvironmentVariable("LIBFOPSLOP_ALPHA_CUTOUT") != "0";

        /// <summary><see cref="WorldAlphaCutout"/>; a change builds the static cells again.</summary>
        public bool CutsOutAlpha
        {
            get => WorldAlphaCutout.IsEnabled;
            set
            {
                if (WorldAlphaCutout.IsEnabled == value)
                {
                    return;
                }

                WorldAlphaCutout.IsEnabled = value;
                Scene?.NoteAlphaRuleChanged();
                ResetWorldLayer();
                RequestNextFrameRendering();
            }
        }

        // A graphics chip that needed three steps down of the detail level goes without the skyline, until all is well again.
        // A city that comes and goes would be worse than what it costs.
        private const float SkylineLowestDetail = 0.7f;
        private const float SkylineReturnsAtDetail = 0.95f;
        private bool _isSkylineShown = true;

        internal static bool SelectSkylineShown(bool isShown, float detail) =>
            detail >= (isShown ? SkylineLowestDetail : SkylineReturnsAtDetail);

        private static readonly float s_skylineDistance =
            float.TryParse(Environment.GetEnvironmentVariable("LIBFOPSLOP_SKYLINE"), CultureInfo.InvariantCulture, out var skyline) && skyline >= 0f
                ? skyline
                : WorldSkyline.DefaultDistance;

        /// <summary><see cref="WorldSkyline.Distance"/>; a change builds the static cells again.</summary>
        public float SkylineDistance
        {
            get => WorldSkyline.Distance;
            set
            {
                if (WorldSkyline.Distance == value)
                {
                    return;
                }

                WorldSkyline.Distance = value;
                _preparedCameraPosition = new System.Numerics.Vector3(float.NaN);
                _lastMeshBuildCompletedTimestamp = 0;
                ResetWorldLayer();
                RequestNextFrameRendering();
            }
        }

        /// <summary><see cref="LiteLeafThinning"/> value that leaves the decision to <see cref="LiteLeafThinningGovernor"/>.</summary>
        public const int LiteLeafThinningAutomatic = -2;

        /// <summary>Detail level below which automatic leaf thinning includes sparse trees.</summary>
        internal const float LiteLeafEveryTreeBelowDetail = 0.7f;

        /// <summary>Detail level at which sparse trees get all their leaves back.</summary>
        internal const float LiteLeafEveryTreeAboveDetail = 0.875f;

        private readonly LiteLeafThinningGovernor _liteLeafGovernor = new();
        private bool _liteLeafEveryTree;
        private int _liteLeafThinning = LiteLeafThinningAutomatic;

        /// <summary>
        /// Lite leaf thinning (<see cref="WorldFoliageMeshBuilder.LiteLeafThinning"/>). The default,
        /// <see cref="LiteLeafThinningAutomatic"/>, keeps every leaf until the GPU has been short for a few seconds
        /// and then thins dense trees by their size on screen (<see cref="LiteLeafThinningGovernor"/>), sparse ones
        /// as well once the detail level is below <see cref="LiteLeafEveryTreeBelowDetail"/>. Pinned values:
        /// -1 never thins, 0 always thins dense trees by size, 8 every tree by size, 1-3 pin a level for every
        /// tree, and <see cref="WorldFoliageMeshBuilder.NoLeaves"/> draws bare trees to bound what leaves cost. Only applies
        /// in lite mode. A change re-tessellates the static trees.
        /// </summary>
        public int LiteLeafThinning
        {
            get => _liteLeafThinning;
            set
            {
                _liteLeafThinning = value;
                PublishLiteLeafThinning();
            }
        }

        private void PublishLiteLeafThinning()
        {
            // Automatic: dense trees first; sparse ones (potted plants, saplings) only once the detail level is down too.
            var thinning = _liteMode == false ? -1
                : _liteLeafThinning != LiteLeafThinningAutomatic ? _liteLeafThinning
                : _liteLeafGovernor.Thinned == false ? -1
                : _liteLeafEveryTree ? WorldFoliageMeshBuilder.ThinEveryTreeBySize : 0;
            if (WorldFoliageMeshBuilder.LiteLeafThinning != thinning)
            {
                WorldFoliageMeshBuilder.LiteLeafThinning = thinning;
                Scene?.InvalidateAllStaticCells();
                DiagnosticsHub.Record("renderer", "Lite leaf thinning changed.", new
                {
                    thinning,
                    setting = _liteLeafThinning,
                    automatic = _liteLeafThinning == LiteLeafThinningAutomatic,
                });
                RequestNextFrameRendering();
            }
        }

        private int _liteFlatFaces = Environment.GetEnvironmentVariable("LIBFOPSLOP_LITE_FLAT_FACES") == "1" ? 1 : 0;

        /// <summary>
        /// Experiment, off by default: flat prim faces without the official profile split
        /// (<see cref="WorldVolumeMeshBuilder.LiteFlatFaces"/>). 0 off, 1 in lite mode, 2 in every mode. A change
        /// rebuilds the static cells. <c>LIBFOPSLOP_LITE_FLAT_FACES=1</c> starts with 1. It is off because it
        /// changes which of two coplanar prims wins the depth test (see the property it sets).
        /// </summary>
        public int LiteFlatFaces
        {
            get => _liteFlatFaces;
            set
            {
                _liteFlatFaces = Math.Clamp(value, 0, 2);
                PublishLiteFlatFaces();
            }
        }

        /// <summary>Longest prim side lite flat faces apply to (<see cref="WorldVolumeMeshBuilder.LiteFlatFaceMaximumSize"/>).</summary>
        public float LiteFlatFaceMaximumSize
        {
            get => WorldVolumeMeshBuilder.LiteFlatFaceMaximumSize;
            set
            {
                var size = Math.Clamp(value, 0f, 256f);
                if (WorldVolumeMeshBuilder.LiteFlatFaceMaximumSize != size)
                {
                    WorldVolumeMeshBuilder.LiteFlatFaceMaximumSize = size;
                    Scene?.InvalidateAllStaticCells();
                    RequestNextFrameRendering();
                }
            }
        }

        private void PublishLiteFlatFaces()
        {
            var flat = _liteFlatFaces == 2 || (_liteFlatFaces == 1 && _liteMode);
            if (WorldVolumeMeshBuilder.LiteFlatFaces != flat)
            {
                WorldVolumeMeshBuilder.LiteFlatFaces = flat;
                Scene?.InvalidateAllStaticCells();
                DiagnosticsHub.Record("renderer", "Lite flat faces changed.", new { flat, setting = _liteFlatFaces });
                RequestNextFrameRendering();
            }
        }

        private int _gpuStressRepeat = 1;

        /// <summary>
        /// Weak-GPU simulation for measurements (<c>gpuStress</c> diagnostics action): the sky and the main scene
        /// pass are drawn this many times a frame (1 = normal), the depth buffer cleared between repeats. At
        /// 60 FPS with head-room the laptop GPU clocks down and stage times say nothing; repeated until the frame
        /// is past one refresh, the frame rate itself measures what a change to the scene pass costs or saves.
        /// Blended surfaces composite once per repeat, so the picture is wrong while it is above 1.
        /// </summary>
        public int GpuStressRepeat
        {
            get => _gpuStressRepeat;
            set => _gpuStressRepeat = Math.Clamp(value, 1, 16);
        }

        /// <summary>
        /// Lite mode stretches the background rebuild cadences by this factor (1 = the usual ones): the animated
        /// self and remote avatar overlays, the remote overlay's minimum rebuild interval and the flexible mesh.
        /// Flexible prims and animated attachments move in coarser steps; less worker time, uploads and garbage.
        /// </summary>
        public double LiteCadenceScale
        {
            get => _liteCadenceScale;
            set => _liteCadenceScale = double.IsFinite(value) ? Math.Clamp(value, 1.0, 8.0) : DefaultLiteCadenceScale;
        }

        internal double LiteCadence => _liteMode ? _liteCadenceScale : 1.0;

        /// <summary>
        /// Shortest time between two builds of the dynamic mesh (flexible prims, moving prims, proxy avatars).
        /// Any scene change asks for a rebuild, and a busy region changes all the time, so this floor is the
        /// cadence there: three build times, at least 0.1 s. A stretched cadence (lite mode) scales it and raises
        /// the floor to 0.2 s times the scale: in London City on two processors the build ran 4-5 times a second
        /// at 42-47 ms each, a fifth of a processor, to move far avatars' stand-ins.
        /// </summary>
        internal static double SelectDynamicRebuildFloor(double buildSeconds, double cadence)
        {
            var scale = double.IsFinite(cadence) ? Math.Max(1.0, cadence) : 1.0;
            var floor = scale > 1.0 ? 0.2 * scale : 0.1;
            return Math.Clamp(buildSeconds * 3.0 * scale, floor, 2.0 * scale);
        }

        /// <summary>
        /// True when a static change belongs to a stream of changes rather than standing alone: it was first seen
        /// before the usual wait after the previous build had passed. A change after a quiet spell (a door opened
        /// in a still room) is not churn and builds at once in every mode; only churn waits the stretched cadence.
        /// </summary>
        private readonly HashSet<Guid> _liteWornDynamicScratch = [];
        private IReadOnlySet<Guid>? _liteWornDynamicAvatars;
        private long _liteWornDynamicRevision;
        private long _preparedFlexibleWornDynamicRevision;

        /// <summary>
        /// Lite mode: the avatars whose worn flexible, script-animated and glTF-animated attachments the dynamic
        /// mesh builds: the agent's own and those of the built overlay that are not cards. A card is a picture
        /// baked from the overlay alone and a proxy is a doll, so neither shows that geometry, yet in a crowd it
        /// was most of the dynamic vertex buffer, re-sent whole whenever a flexible prim swayed. Outside lite mode the
        /// avatars whose worn things are loaded (<see cref="WorldScene.DressedAvatars"/>), or null for everyone. The set is replaced, and its revision advanced, only when its members change.
        /// </summary>
        private IReadOnlySet<Guid>? LiteWornDynamicAvatars(Guid selfAvatarId)
        {
            if (_liteMode == false)
            {
                var dressed = Scene?.DressedAvatars;
                if (ReferenceEquals(_liteWornDynamicAvatars, dressed) == false)
                {
                    _liteWornDynamicAvatars = dressed;
                    _liteWornDynamicRevision++;
                }

                return dressed;
            }

            var drawn = _liteWornDynamicScratch;
            drawn.Clear();
            SelectWornDynamicAvatars(selfAvatarId, _remoteSkin.State.Layout?.Roots, _impostorActive, drawn);
            if (_liteWornDynamicAvatars is { } current && current.SetEquals(drawn))
            {
                return current;
            }

            _liteWornDynamicAvatars = new HashSet<Guid>(drawn);
            _liteWornDynamicRevision++;
            return _liteWornDynamicAvatars;
        }

        internal static void SelectWornDynamicAvatars(
            Guid selfAvatarId,
            IReadOnlyList<Guid>? builtAvatars,
            IReadOnlySet<Guid> cardAvatars,
            HashSet<Guid> destination)
        {
            if (selfAvatarId != Guid.Empty)
            {
                destination.Add(selfAvatarId);
            }

            if (builtAvatars is null)
            {
                return;
            }

            for (var index = 0; index < builtAvatars.Count; index++)
            {
                if (cardAvatars.Contains(builtAvatars[index]) == false)
                {
                    destination.Add(builtAvatars[index]);
                }
            }
        }

        /// <summary>
        /// Lite mode uploads a texture at 256 px unless its demand bucket is one of the two nearest
        /// (<see cref="SelectLiteUploadCap"/>). <c>LIBFOPSLOP_LITE_DEMAND_UPLOADS=0</c> or <c>liteMode
        /// demandUploads=false</c> turns it off.
        /// </summary>
        public bool LiteDemandUploads { get; set; } =
            Environment.GetEnvironmentVariable("LIBFOPSLOP_LITE_DEMAND_UPLOADS") != "0";

        private long _liteDemandUploadsReduced;
        private long _liteDemandUploadsRaised;

        /// <summary>
        /// Lite mode: a world texture is uploaded when a drawn batch uses it, not when its mesh is built. The build
        /// ring holds everything within 80 m of the camera, most of it behind the camera, outside the frustum or
        /// under the small-object cull, and every upload is several driver calls of which any one can block the
        /// frame for tens of milliseconds on a weak machine (measured: single calls of 50-170 ms while the camera
        /// moves into ground that is not loaded). Textures of static and dynamic world geometry that no batch
        /// submitted in the last one to two seconds uses are held back; they are promoted as soon as a drawn
        /// batch asks for them, and otherwise trickle in one per frame while frames are on time. Avatar, HUD,
        /// environment and data textures load as in every mode. <c>LIBFOPSLOP_LITE_VISIBLE_UPLOADS=0</c> or the
        /// <c>liteMode visibleUploads=false</c> action turns it off.
        /// </summary>
        public bool LiteVisibleUploads { get; set; } =
            Environment.GetEnvironmentVariable("LIBFOPSLOP_LITE_VISIBLE_UPLOADS") != "0";

        /// <summary>Held and main-queue entries examined per frame at most.</summary>
        private const int MaximumHeldUploadScan = 256;

        /// <summary>A frame interval up to this counts as on time for the trickle of held uploads.</summary>
        internal const float LiteHeldUploadFrameMilliseconds = 20f;

        /// <summary>A frame whose own work took at most this has room whatever its interval was.</summary>
        internal const double LiteHeldUploadRenderMilliseconds = 12.0;

        /// <summary>
        /// Whether the last frame left room for optional upload work (the held trickle, layer seasoning): it
        /// arrived on time, or its own work was short. The interval alone is not enough: it includes the wait
        /// of a frame cap or a slow display, so at a 30 frames a second cap it never read as on time and both
        /// features were off for good.
        /// </summary>
        internal static bool HasRoomForOptionalUploads(float frameIntervalMilliseconds, double renderMilliseconds)
        {
            return frameIntervalMilliseconds <= LiteHeldUploadFrameMilliseconds
                || (renderMilliseconds > 0 && renderMilliseconds <= LiteHeldUploadRenderMilliseconds);
        }

        /// <summary>
        /// How long a held texture keeps its decoded pixels. On a machine that is rarely on time the trickle hardly runs,
        /// and a city's held textures were 180 MB. When memory is short the pixels go after this, as they do after an
        /// upload, and come back from the disk cache when a batch draws with the texture; its faces are plain for up to a
        /// second then, so with memory to spare they stay.
        /// </summary>
        internal static double HeldPayloadSeconds(MemoryPressure pressure) => pressure switch
        {
            MemoryPressure.Critical => 10.0,
            MemoryPressure.Elevated => 30.0,
            _ => double.PositiveInfinity,
        };

        private readonly Queue<(WorldTextureAsset Texture, long Since)> _textureUploadsHeld = new();
        private readonly Queue<WorldTextureAsset> _textureUploadsPromoted = new();
        private long _liteUploadsHeld;
        private long _liteUploadsPromoted;
        private long _liteUploadsTrickled;
        private long _liteUploadsParked;

        /// <summary>
        /// Whether a held texture may upload now: a batch drew with it, or nothing else is waiting and the frame
        /// has room (<paramref name="idleAndOnTime"/>).
        /// </summary>
        internal static bool IsHeldUploadDue(bool drawnLately, bool idleAndOnTime) => drawnLately || idleAndOnTime;

        /// <summary>True for a texture only world geometry uses that no batch drawn lately asked for.</summary>
        private bool IsUnseenWorldTexture(Guid textureId)
        {
            var published = _publishedDrawnTextureProjectedRadii;
            if (published is null
                || published.ContainsKey(textureId) == true
                || _drawnTextureProjectedRadii.ContainsKey(textureId) == true)
            {
                return false;
            }

            return IsWorldOnlyTexture(textureId);
        }

        /// <summary>True for a texture that only static or dynamic world geometry uses: no data, HUD, avatar or environment use.</summary>
        private bool IsWorldOnlyTexture(Guid textureId)
        {
            // Terrain detail, particle and light projector textures (and PBR emissive maps) are plain 2D
            // textures that no drawn batch reports, so holding them for "drawn lately" would hold them for good.
            return _dataTextureIds.Contains(textureId) == false
                && _plainTextureIds.Contains(textureId) == false
                && _activeHudTextureIds.Contains(textureId) == false
                && _activeAvatarTextureIds.Contains(textureId) == false
                && _activeRemoteAvatarTextureIds.Contains(textureId) == false
                && _activeEnvironmentTextureIds.Contains(textureId) == false;
        }

        /// <summary>
        /// Before a frame's uploads: moves held textures that a batch has drawn with since (or, when nothing else
        /// waits and the last frame was on time, the oldest one) to the front of this frame's uploads. Returns
        /// whether new entries are to be held. Outside lite mode everything held goes back to the queue.
        /// </summary>
        private bool PrepareHeldTextureUploads()
        {
            var hold = _liteMode == true && LiteVisibleUploads == true;
            if (hold == false)
            {
                while (_textureUploadsHeld.Count > 0)
                {
                    _textureUploads.Enqueue(_textureUploadsHeld.Dequeue().Texture);
                }

                return false;
            }

            var active = ActiveTextureIds();
            var now = Stopwatch.GetTimestamp();
            var scan = Math.Min(_textureUploadsHeld.Count, MaximumHeldUploadScan);
            var payloadSeconds = scan > 0 ? HeldPayloadSeconds(MemoryBudget.Shared.Level) : 0;
            for (var index = 0; index < scan; index++)
            {
                var (texture, since) = _textureUploadsHeld.Dequeue();
                if (active.Contains(texture.Id) == false)
                {
                    // Its mesh left the build ring while it waited.
                    _queuedTextureUploads.Remove(texture.Id);
                }
                else if (IsHeldUploadDue(IsUnseenWorldTexture(texture.Id) == false, idleAndOnTime: false) == true)
                {
                    _textureUploadsPromoted.Enqueue(texture);
                    _liteUploadsPromoted++;
                }
                else
                {
                    if (Stopwatch.GetElapsedTime(since, now).TotalSeconds >= payloadSeconds)
                    {
                        // Looked at again after the same time: a demand upgrade may have brought new pixels
                        since = now;
                        _liteUploadsParked += Scene?.ReleaseTexturePayload(texture.Id) == true ? 1 : 0;
                    }

                    _textureUploadsHeld.Enqueue((texture, since));
                }
            }

            var idleAndOnTime = _textureUploadsPromoted.Count == 0
                && _textureUploads.Count == 0
                && _lastFrameMilliseconds > 0f
                && HasRoomForOptionalUploads(_lastFrameMilliseconds, _dynamicLastRenderMilliseconds) == true;
            if (IsHeldUploadDue(drawnLately: false, idleAndOnTime) == true)
            {
                TrickleHeldTextureUpload();
            }

            return true;
        }

        /// <summary>Lets the oldest held texture that still has its pixels upload. The others wait until something draws with them.</summary>
        private void TrickleHeldTextureUpload()
        {
            var scan = Math.Min(_textureUploadsHeld.Count, MaximumHeldUploadScan);
            for (var index = 0; index < scan; index++)
            {
                var held = _textureUploadsHeld.Dequeue();
                if (held.Texture.Compressed is { IsReleased: true })
                {
                    _textureUploadsHeld.Enqueue(held);
                    continue;
                }

                _textureUploadsPromoted.Enqueue(held.Texture);
                _liteUploadsTrickled++;
                return;
            }
        }

        private void ClearHeldTextureUploads()
        {
            _textureUploadsHeld.Clear();
            _textureUploadsPromoted.Clear();
        }

        /// <summary>Lite mode: how far beyond the draw distance a remote avatar is still built.</summary>
        internal const float LiteAvatarMargin = 8f;

        /// <summary>
        /// The draw distance handed to the remote avatar and proxy doll builds. Both add 32 m to it
        /// (<see cref="WorldAvatarLodSelector.DrawDistanceMargin"/>), so at lite mode's 64 m the nearest avatars out
        /// to 96 m were built, posed, baked into cards and given dolls while the world stops at 64 m: in a busy
        /// city 8 of the 12 built avatars stood beyond the drawn world, and cards are not culled by distance. Lite
        /// keeps 8 m, more than an avatar or the camera covers between two avatar builds. The self avatar is not
        /// limited by distance.
        /// </summary>
        internal static float SelectAvatarDrawDistance(bool liteMode, float drawDistance) =>
            liteMode
                ? MathF.Max(0f, drawDistance - (WorldAvatarLodSelector.DrawDistanceMargin - LiteAvatarMargin))
                : drawDistance;

        /// <summary>
        /// Lite mode: the least time between two flexible-prim refreshes. Each refresh sends the whole dynamic vertex
        /// buffer (megabytes in a crowd: every flexible and moving prim and the proxy dolls) for the few kilobytes
        /// that moved, so flexible prims sway at 20 Hz instead of once a frame and the send happens a third as often.
        /// </summary>
        internal const double LiteFlexiblePatchSeconds = 0.05;

        /// <summary>Whether this frame may refresh flexible prims: always outside lite mode.</summary>
        internal static bool IsFlexiblePatchDue(bool liteMode, double secondsSinceLastPatch) =>
            liteMode == false || secondsSinceLastPatch >= LiteFlexiblePatchSeconds;

        internal static bool IsStaticChurn(double secondsFromLastBuildToChange, bool structureChanged, double stationaryInterval)
        {
            return structureChanged == true && secondsFromLastBuildToChange < stationaryInterval;
        }

        /// <summary>A/B switch: carded avatars are posed at the card cadence (default) instead of every tick.</summary>
        public bool LiteCardPoseThrottle
        {
            get => _liteCardPoseThrottle;
            set
            {
                _liteCardPoseThrottle = value;
                PublishLiteCardAvatars();
                RequestNextFrameRendering();
            }
        }

        /// <summary>
        /// Tells the animation tick which avatars are cards (<see cref="WorldScene.CardAvatars"/>): a card shows the
        /// pose of its last bake, so posing its avatar on every tick is wasted work.
        /// </summary>
        private void PublishLiteCardAvatars()
        {
            if (Scene is not { } scene)
            {
                return;
            }

            if (_liteMode == false || _liteCardPoseThrottle == false)
            {
                if (scene.CardAvatars is not null)
                {
                    scene.CardAvatars = null;
                }

                return;
            }

            if (scene.CardAvatars is { } published && published.SetEquals(_impostorActive))
            {
                return;
            }

            scene.CardAvatars = new HashSet<Guid>(_impostorActive);
        }

        /// <summary>
        /// Smallest projected batch radius, in rendered pixels, the lite scene pass still draws (0 = the quality
        /// tier's own cull). Larger than the official 1.6 px: on a small screen a 3 px object is noise.
        /// </summary>
        public float LitePixelCull
        {
            get => _litePixelCull;
            set
            {
                _litePixelCull = MathF.Max(0f, value);
                RequestNextFrameRendering();
            }
        }

        private readonly LiteDetailController _liteDetailController = new();
        private float _liteDetail = 1f;
        private float _liteDetailOverride = -1f;

        /// <summary>Share of the avatar triangle and draw budgets left at detail 0.</summary>
        internal const float LiteDetailMinimumAvatarBudgetScale = 0.25f;

        /// <summary>Share of the draw distance left at detail 0.</summary>
        internal const float LiteDetailMinimumDistanceScale = 0.5f;

        /// <summary>Small-object cull, in rendered pixels of projected radius, at detail 0.</summary>
        internal const float LiteDetailMaximumPixelCull = 16f;

        /// <summary>
        /// Lite scene detail, 1 (everything the mode normally draws) down to 0: the geometry half of what a weak
        /// GPU pays for, where the dynamic resolution only reaches the pixel half. It shrinks the avatar budgets
        /// (to <see cref="LiteDetailMinimumAvatarBudgetScale"/> of them at 0, so more avatars are cards), shortens
        /// the draw distance (to <see cref="LiteDetailMinimumDistanceScale"/> of it at 0) and raises the
        /// small-object cull (to <see cref="LiteDetailMaximumPixelCull"/> px at 0). The culls are tested per batch
        /// at draw time and a card needs one bake, so a change rebuilds no mesh. <see cref="LiteDetailController"/>
        /// drives it; set a value in 0-1 to pin it (<c>liteMode detail=</c>),
        /// negative for automatic.
        /// </summary>
        public float LiteDetailOverride
        {
            get => _liteDetailOverride;
            set
            {
                _liteDetailOverride = float.IsFinite(value) ? MathF.Min(value, 1f) : -1f;
                RequestNextFrameRendering();
            }
        }

        /// <summary>The detail level the scene pass uses this frame.</summary>
        internal float EffectiveLiteDetail => _liteMode == false ? 1f : _liteDetailOverride >= 0f ? _liteDetailOverride : _liteDetail;

        /// <summary>An avatar budget at a detail level; 0 (no limit) stays 0.</summary>
        internal static int ApplyLiteDetailToBudget(float detail, int budget)
        {
            var level = float.IsFinite(detail) ? Math.Clamp(detail, 0f, 1f) : 1f;
            return budget <= 0 || level >= 1f
                ? budget
                : Math.Max(1, (int)(budget * (LiteDetailMinimumAvatarBudgetScale + ((1f - LiteDetailMinimumAvatarBudgetScale) * level))));
        }

        /// <summary>
        /// Feeds the detail controller from the measurements of the resolution controller in use, once per adapted frame.
        /// </summary>
        private void AdaptLiteDetail(DynamicResolutionController frameCost, double timeSeconds, double targetMilliseconds)
        {
            if (_liteMode == false)
            {
                ResetLiteDetail();
                return;
            }

            _liteDetailController.Update(new LiteDetailSample(
                timeSeconds,
                targetMilliseconds,
                frameCost.BudgetMilliseconds,
                frameCost.Mode == DynamicResolutionMode.Gpu && frameCost.GpuSamples >= frameCost.WarmupSamples,
                frameCost.SmoothedGpuMilliseconds,
                frameCost.SmoothedCpuMilliseconds,
                frameCost.Scale <= frameCost.MinimumScale + 1e-6,
                frameCost.SmoothedFrameMilliseconds));
            _liteDetail = (float)_liteDetailController.Detail;

            // Leaves go first: as soon as the render scale has had to leave its maximum (or the detail level is
            // down, also when pinned), and well before the picture is drawn at half resolution.
            var gpuMeasured = frameCost.Mode == DynamicResolutionMode.Gpu
                && frameCost.GpuSamples >= frameCost.WarmupSamples;
            var detail = EffectiveLiteDetail;
            var underPressure = frameCost.Scale < frameCost.MaximumScale - 1e-6 || detail < 1f;
            var changed = _liteLeafGovernor.Update(
                timeSeconds,
                underPressure,
                gpuMeasured,
                frameCost.SmoothedGpuMilliseconds,
                frameCost.BudgetMilliseconds);

            // Second stage with a dead band wider than one detail step (0.125), so a level that hovers does not
            // re-tessellate the trees back and forth.
            var everyTree = detail < LiteLeafEveryTreeBelowDetail
                || (_liteLeafEveryTree == true && detail < LiteLeafEveryTreeAboveDetail);
            if (everyTree != _liteLeafEveryTree)
            {
                _liteLeafEveryTree = everyTree;
                changed = true;
            }

            if (changed == true)
            {
                PublishLiteLeafThinning();
            }
        }

        private void ResetLiteDetail()
        {
            if (_liteDetail != 1f || _liteDetailController.Detail != 1.0)
            {
                _liteDetailController.Reset();
                _liteDetail = 1f;
            }

            if (_liteLeafGovernor.Thinned == true || _liteLeafEveryTree == true)
            {
                _liteLeafGovernor.Reset();
                _liteLeafEveryTree = false;
                PublishLiteLeafThinning();
            }
        }

        /// <summary>Draw distance and small-object cull for a detail level (see <see cref="LiteDetailOverride"/>).</summary>
        internal static (float DrawDistance, float MinimumPixelRadius) ApplyLiteDetail(float detail, float drawDistance, float minimumPixelRadius)
        {
            var level = float.IsFinite(detail) ? Math.Clamp(detail, 0f, 1f) : 1f;
            if (level >= 1f)
            {
                return (drawDistance, minimumPixelRadius);
            }

            return (
                drawDistance * (LiteDetailMinimumDistanceScale + ((1f - LiteDetailMinimumDistanceScale) * level)),
                MathF.Max(minimumPixelRadius, LiteDetailMaximumPixelCull * (1f - level)));
        }

        /// <summary>
        /// A/B switch: lite cards carry their bake's depth and keep blended surfaces' opacity (default). Off, lite
        /// cards are the usual flat ones.
        /// </summary>
        public bool LiteDepthCards
        {
            get => _liteDepthCards;
            set
            {
                _liteDepthCards = value;
                RequestNextFrameRendering();
            }
        }

        /// <summary>
        /// Triangles per frame that full-detail remote avatars may use together (0 = no limit). Avatars are taken
        /// in rank order (largest on screen first); the first one always fits and the ones that do not, and the
        /// ones out of view, become impostor cards.
        /// </summary>
        public int LiteAvatarTriangleBudget
        {
            get => _liteAvatarTriangleBudget;
            set
            {
                _liteAvatarTriangleBudget = Math.Max(0, value);
                RequestNextFrameRendering();
            }
        }

        /// <summary>Draw calls per frame that full-detail remote avatars may use together (0 = no limit).</summary>
        public int LiteAvatarDrawBudget
        {
            get => _liteAvatarDrawBudget;
            set
            {
                _liteAvatarDrawBudget = Math.Max(0, value);
                RequestNextFrameRendering();
            }
        }

        /// <summary>
        /// The in-view avatars that fit the lite budgets, taken in rank order (largest on screen first) from each
        /// avatar's batches and triangles in the remote overlay; null without budgets. The first avatar always
        /// fits. Out-of-view avatars are never in the set: they cost nothing as cards and keep their old picture.
        /// </summary>
        private HashSet<Guid>? LiteFullAvatars(WorldMesh mesh, WorldSkinLayout layout, List<ImpostorRank> ranks)
        {
            if (_liteAvatarTriangleBudget <= 0 && _liteAvatarDrawBudget <= 0)
            {
                _liteFullLimit = int.MaxValue;
                return null;
            }

            if (ReferenceEquals(_liteRootCostMesh, mesh) == false)
            {
                _liteRootCostMesh = mesh;
                var roots = layout.Roots.Count;
                if (_liteRootTriangles.Length < roots)
                {
                    _liteRootTriangles = new int[roots];
                    _liteRootBatches = new int[roots];
                }

                Array.Clear(_liteRootTriangles);
                Array.Clear(_liteRootBatches);
                foreach (var batch in mesh.Batches)
                {
                    if ((uint)batch.SkinRoot < (uint)roots && batch.Material.IsNeverDrawn == false)
                    {
                        _liteRootTriangles[batch.SkinRoot] += batch.IndexCount / 3;
                        _liteRootBatches[batch.SkinRoot]++;
                    }
                }

                _liteRootIndex.Clear();
                for (var index = 0; index < roots; index++)
                {
                    _liteRootIndex[layout.Roots[index]] = index;
                }
            }

            var full = _liteFullAvatars;
            full.Clear();
            var triangles = 0f;
            var draws = 0f;
            var detail = EffectiveLiteDetail;
            var triangleBudget = ApplyLiteDetailToBudget(detail, _liteAvatarTriangleBudget);
            var drawBudget = ApplyLiteDetailToBudget(detail, _liteAvatarDrawBudget);
            foreach (var rank in ranks)
            {
                if (rank.Visible == false)
                {
                    continue;
                }

                var avatarTriangles = 0f;
                var avatarDraws = 0f;
                if (_liteRootIndex.TryGetValue(rank.Id, out var root) == true && root < _liteRootTriangles.Length)
                {
                    avatarTriangles = _liteRootTriangles[root];
                    avatarDraws = _liteRootBatches[root];
                }

                // An avatar that is a card now needs room to spare before it returns to full detail, so one
                // near the limit does not flip between the two.
                var slack = _impostorForced.Contains(rank.Id) ? LiteBudgetReturnSlack : 1f;
                if (full.Count > 0
                    && ((triangleBudget > 0 && triangles + (avatarTriangles * slack) > triangleBudget)
                        || (drawBudget > 0 && draws + (avatarDraws * slack) > drawBudget)))
                {
                    continue;
                }

                full.Add(rank.Id);
                triangles += avatarTriangles;
                draws += avatarDraws;
            }

            _liteFullLimit = full.Count;
            return full;
        }

        /// <summary>
        /// Lite mode: points the bake framebuffer's depth attachment at this card's own depth texture (the back one
        /// on a re-bake), creating it on first use. False outside lite mode: the bake then uses the shared depth
        /// buffer and the card stays flat.
        /// </summary>
        private bool AttachLiteCardDepth(OpenGlApi api, ImpostorCard card, bool rebake)
        {
            if (_liteMode == false
                || _liteDepthCards == false
                || api.BlendFuncSeparate is null
                || EnsureLiteCardProgram(api) == false)
            {
                // Without the program that draws them, a card baked in the depth format could only be drawn wrong.
                return false;
            }

            if (rebake == true)
            {
                if (card.BackDepthTexture == 0)
                {
                    card.BackDepthTexture = CreateLiteCardDepthTexture(api);
                }
            }
            else if (card.DepthTexture == 0)
            {
                card.DepthTexture = CreateLiteCardDepthTexture(api);
            }

            api.FramebufferTexture2D!(
                OpenGlApi.Framebuffer,
                OpenGlApi.DepthAttachment,
                OpenGlApi.Texture2D,
                rebake == true ? card.BackDepthTexture : card.DepthTexture,
                0);
            return true;
        }

        private static uint CreateLiteCardDepthTexture(OpenGlApi api)
        {
            api.GenTextures(1, out var texture);
            api.BindTexture(OpenGlApi.Texture2D, texture);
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
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            return texture;
        }

        /// <summary>Bake planes that hold the avatar (its card half-height, tripled for tails and wings) and little else.</summary>
        internal static (float Near, float Far) LiteCardDepthRange(float distance, float halfExtent)
        {
            var reach = MathF.Max(halfExtent * 3f, 2.5f);
            return (MathF.Max(0.05f, distance - reach), distance + reach);
        }

        private bool EnsureLiteCardProgram(OpenGlApi api)
        {
            if (_liteCardProgram != 0)
            {
                return true;
            }

            if (_liteCardProgramFailed == true)
            {
                return false;
            }

            // The card's picture is a perspective view from the eye, so a texel's baked depth is a distance along
            // the bake's forward axis on (nearly) the ray the card fragment lies on. The fragment moves along its
            // ray to that distance and writes the scene depth it has there. Texels only blended surfaces covered
            // have no depth and stay on the card plane. The card is drawn with (ONE, SRC_ALPHA) blending.
            const string Vertex = """
                in vec3 aPosition;
                in vec2 aTextureCoordinate;
                uniform mat4 uViewProjection;
                out vec2 vTextureCoordinate;
                out vec3 vWorld;
                void main()
                {
                    gl_Position = uViewProjection * vec4(aPosition, 1.0);
                    vTextureCoordinate = aTextureCoordinate;
                    vWorld = aPosition;
                }
                """;
            const string Fragment = """
                uniform sampler2D uImpostorTexture;
                uniform sampler2D uImpostorDepth;
                uniform mat4 uViewProjection;
                uniform vec3 uEye;
                uniform vec3 uBakeForward;
                uniform vec2 uBakeRange;
                in vec2 vTextureCoordinate;
                in vec3 vWorld;
                out vec4 outputColor;
                void main()
                {
                    vec4 color = texture(uImpostorTexture, vTextureCoordinate);
                    float depth = texture(uImpostorDepth, vTextureCoordinate).r;
                    // Opaque surfaces wrote depth and hide the background; elsewhere alpha is the share of the
                    // background the blended surfaces let through, and colour is premultiplied.
                    float transmittance = depth < 0.9999 ? 0.0 : color.a;
                    if (transmittance > 0.99)
                    {
                        discard;
                    }
                    vec3 position = vWorld;
                    vec3 ray = vWorld - uEye;
                    float along = dot(ray, uBakeForward);
                    if (depth < 0.9999 && along > 0.001)
                    {
                        // The bake's projection (System.Numerics) maps near..far to clip z 0..1, which the
                        // viewport stores as 0.5..1.
                        float clipDepth = depth * 2.0 - 1.0;
                        float bakeDistance = uBakeRange.x * uBakeRange.y
                            / (uBakeRange.y - clipDepth * (uBakeRange.y - uBakeRange.x));
                        position = uEye + ray * (bakeDistance / along);
                    }
                    vec4 clip = uViewProjection * vec4(position, 1.0);
                    gl_FragDepth = clamp(clip.z / clip.w * 0.5 + 0.5, 0.0, 1.0);
                    outputColor = vec4(color.rgb, transmittance);
                }
                """;
            (string Name, string VertexShader, string FragmentShader)[] dialects =
            [
                ("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + Vertex, "#version 300 es\nprecision highp float;\nprecision highp sampler2D;\n" + Fragment),
                ("GLSL 1.50", "#version 150\n" + Vertex, "#version 150\n" + Fragment),
            ];
            var errors = new List<string>();
            foreach (var sources in dialects)
            {
                try
                {
                    _liteCardProgram = CreateLinkedProgram(api, sources.VertexShader, sources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    errors.Add($"{sources.Name}: {exception.Message}");
                }
            }

            if (_liteCardProgram == 0)
            {
                _liteCardProgramFailed = true;
                Trace.TraceWarning($"Lite depth card shaders unavailable, cards stay flat: {string.Join(" | ", errors)}");
                return false;
            }

            _liteCardViewProjectionLocation = api.GetUniformLocation(_liteCardProgram, "uViewProjection");
            _liteCardTextureLocation = api.GetUniformLocation(_liteCardProgram, "uImpostorTexture");
            _liteCardDepthLocation = api.GetUniformLocation(_liteCardProgram, "uImpostorDepth");
            _liteCardEyeLocation = api.GetUniformLocation(_liteCardProgram, "uEye");
            _liteCardForwardLocation = api.GetUniformLocation(_liteCardProgram, "uBakeForward");
            _liteCardRangeLocation = api.GetUniformLocation(_liteCardProgram, "uBakeRange");
            return true;
        }

        private void DeleteLiteCardProgram(OpenGlApi api)
        {
            if (_liteCardProgram != 0)
            {
                api.DeleteProgram(_liteCardProgram);
                _liteCardProgram = 0;
            }

            _liteCardProgramFailed = false;
        }

        /// <summary>
        /// How often a lite card of this screen coverage (<see cref="RankImpostorView"/>'s (radius / distance)²)
        /// is re-baked: five times a second when it spans a large part of the view, down to every 1.5 s far away.
        /// </summary>
        internal static float LiteCardRebakeSeconds(float pixelArea)
        {
            var angular = MathF.Sqrt(MathF.Max(pixelArea, 1e-8f));
            return Math.Clamp(0.03f / angular, 0.2f, 1.5f);
        }

        /// <summary>
        /// Avatar geometry is clustered to cells of this many rendered pixels (0 = full detail). See
        /// <see cref="WorldMeshClusterSimplifier"/>.
        /// </summary>
        public float LiteAvatarPixels
        {
            get => _liteAvatarPixels;
            set
            {
                var pixels = float.IsFinite(value) ? Math.Clamp(value, 0f, 8f) : 0f;
                if (pixels == _liteAvatarPixels)
                {
                    return;
                }

                _liteAvatarPixels = pixels;
                RequestNextFrameRendering();
            }
        }

        /// <summary>
        /// Once per frame: turns <see cref="LiteAvatarPixels"/> into the builder's cell angle for the current field
        /// of view and render height. The angle moves in 10% steps so resizing or zooming does not rebuild the crowd
        /// on every pixel of change.
        /// </summary>
        private void UpdateLiteAvatarSimplify(int renderHeight)
        {
            var angle = 0f;
            if (_liteAvatarPixels > 0f && renderHeight > 0)
            {
                var exact = _liteAvatarPixels * 2f * MathF.Tan(Math.Clamp(_currentFieldOfView, 0.05f, 3f) * 0.5f) / renderHeight;
                angle = _liteAvatarAngle > 0f && MathF.Abs(exact - _liteAvatarAngle) < _liteAvatarAngle * 0.1f
                    ? _liteAvatarAngle
                    : exact;
            }

            if (angle == _liteAvatarAngle)
            {
                return;
            }

            _liteAvatarAngle = angle;
            WorldAvatarOverlayBuilder.SimplifyPixelAngle = angle;
            RequestImmediateAvatarOverlayRebuild();
        }

        private int _liteShading = Environment.GetEnvironmentVariable("LIBFOPSLOP_LITE_SHADING") == "0" ? 0 : 1;

        /// <summary>
        /// Lite shading level: 1 (default) draws prims, avatars and terrain with the world shader's lite path (sun,
        /// ambient, diffuse local lights and haze on the vertex normal, approximate sRGB transfer; no highlights,
        /// reflections or normal maps), 0 keeps the official shading, 2 is a diagnostics cost bound (texel and
        /// face colour only). Only applies in lite mode. <c>LIBFOPSLOP_LITE_SHADING=0</c> starts with it off.
        /// </summary>
        public int LiteShading
        {
            get => _liteShading;
            set
            {
                var level = Math.Clamp(value, 0, 3);
                if (_liteShading != level)
                {
                    _liteShading = level;
                    PublishSurfaceMapUse();
                    RequestNextFrameRendering();
                }
            }
        }

        /// <summary>Default <see cref="LitePointLights"/>.</summary>
        public const int DefaultLitePointLights = 4;

        /// <summary>Point lights lite keeps once the scene detail level is below a half.</summary>
        public const int LowDetailLitePointLights = 2;

        private int _litePointLights = DefaultLitePointLights;

        /// <summary>
        /// Most local point lights wanted per frame in lite mode (0-8; the official viewer and the other modes
        /// use 8): every pixel pays for every selected light, wherever it is. The selection is by the official
        /// priority, so the lights dropped are the least important ones, and they fade out like any light that
        /// lost its slot. Below half scene detail at most <see cref="LowDetailLitePointLights"/> stay.
        /// </summary>
        public int LitePointLights
        {
            get => _litePointLights;
            set
            {
                _litePointLights = Math.Clamp(value, 0, 8);
                RequestNextFrameRendering();
            }
        }

        private int EffectiveLitePointLights => _liteMode == false ? FramePointLightSlots
            : EffectiveLiteDetail < 0.5f ? Math.Min(_litePointLights, LowDetailLitePointLights)
            : _litePointLights;

        private bool _liteSurfaceMaps = Environment.GetEnvironmentVariable("LIBFOPSLOP_LITE_MAPS") == "1";
        private bool _surfaceMapsUnread;

        /// <summary>
        /// Diagnostics: true loads and binds the normal, specular, roughness and occlusion maps in the lite modes too, which nothing reads there
        /// (<c>LIBFOPSLOP_LITE_MAPS=1</c>, <c>liteMode surfaceMaps=true</c>).
        /// </summary>
        public bool LiteSurfaceMaps
        {
            get => _liteSurfaceMaps;
            set
            {
                _liteSurfaceMaps = value;
                PublishSurfaceMapUse();
            }
        }

        /// <summary>Tells the scene whether the shading reads the surfaces' maps, and collects the textures in use anew when that changed.</summary>
        private void PublishSurfaceMapUse()
        {
            var isUnread = EffectiveLiteShading != 0 && _liteSurfaceMaps == false;
            if (Scene is { } scene)
            {
                scene.AreSurfaceMapsUnread = isUnread;
            }

            if (_surfaceMapsUnread == isUnread)
            {
                return;
            }

            _surfaceMapsUnread = isUnread;
            _preparedCameraPosition = new System.Numerics.Vector3(float.NaN);
            _flexibleRebuildRequested = true;
            _preparedAvatarGeometryVersion = -1;
            _preparedRemoteAvatarGeometryVersion = -1;
            RequestNextFrameRendering();
        }

        /// <summary>The value of the world shader's <c>uLiteShading</c> this frame.</summary>
        private int EffectiveLiteShading => _liteMode ? _liteShading : 0;

        /// <summary>Lite mode state for <c>/status</c> (<c>renderer.liteMode</c>).</summary>
        public object LiteModeDiagnostics => LiteModeSnapshot();

        private object LiteModeSnapshot()
        {
            var totals = WorldMeshClusterSimplifier.Totals;
            return new
            {
                enabled = _liteMode,
                depthCards = _liteDepthCards,
                pixelCull = _litePixelCull,
                detail = MathF.Round(EffectiveLiteDetail, 3),
                detailOverride = _liteDetailOverride >= 0f ? _liteDetailOverride : (float?)null,
                detailReason = _liteDetailController.Reason,
                detailAdjustments = _liteDetailController.Adjustments,
                staticBuildMargin = StaticBuildMargin,
                skylineDistance = SkylineDistance,
                cutsOutAlpha = CutsOutAlpha,
                nearSearch = new { enabled = NearDepthSearch, unavailable = _nearDepthUnavailable, sharp = SharpWarp },
                skylineShown = _isSkylineShown,
                stillWorld = DescribeStillWorld(),
                textureColors = DescribeTextureColors(),
                ultraLite = _ultraLite,
                restingFrameRate = _restingFrameRate,
                framesRest = _framesRest,
                worldLayer = DescribeWorldLayer(),
                betweenFrames = DescribeBetweenFrames(),
                wornDynamicAvatars = _liteWornDynamicAvatars?.Count ?? -1,
                // Uploads held to 256 px by their demand bucket, and uploads that replaced a smaller resident copy.
                demandUploads = new
                {
                    enabled = LiteDemandUploads,
                    reduced = _liteDemandUploadsReduced,
                    raised = _liteDemandUploadsRaised,
                },
                visibleUploads = new
                {
                    enabled = LiteVisibleUploads,
                    waiting = _textureUploadsHeld.Count,
                    held = _liteUploadsHeld,
                    promoted = _liteUploadsPromoted,
                    trickled = _liteUploadsTrickled,
                    // Held textures whose pixels were let go of, and all reloads that uploaded on arrival (any mode)
                    parked = _liteUploadsParked,
                    reloadsArrived = _textureReloadsArrived,
                },
                leafThinning = _liteLeafThinning,
                leafThinningActive = WorldFoliageMeshBuilder.LiteLeafThinning,
                leafThinningChanges = _liteLeafGovernor.Changes,
                shading = _liteShading,
                pointLights = _litePointLights,
                flatFaces = _liteFlatFaces,
                flatFacesActive = WorldVolumeMeshBuilder.LiteFlatFaces,
                flatFaceMaximumSize = WorldVolumeMeshBuilder.LiteFlatFaceMaximumSize,
                cardPoseThrottle = _liteCardPoseThrottle,
                cadenceScale = _liteCadenceScale,
                cardAvatars = Scene?.CardAvatars?.Count ?? -1,
                avatarTriangleBudget = _liteAvatarTriangleBudget,
                avatarDrawBudget = _liteAvatarDrawBudget,
                fullAvatars = _liteFullLimit == int.MaxValue ? -1 : _liteFullLimit,
                cardBodyOffsets = _impostorBodyOffsets.Count,
                culledAttachments = WorldAvatarOverlayBuilder.SimplifyCulledAttachments,
                avatarPixels = _liteAvatarPixels,
                avatarCellPerMeter = _liteAvatarAngle,
                simplifyCache = new
                {
                    hits = WorldAvatarOverlayBuilder.SimplifyCacheTotals.Hits,
                    misses = WorldAvatarOverlayBuilder.SimplifyCacheTotals.Misses,
                    entries = WorldAvatarOverlayBuilder.SimplifyCacheTotals.Entries,
                },
                simplify = new
                {
                    trianglesIn = totals.TrianglesIn,
                    trianglesOut = totals.TrianglesOut,
                    verticesIn = totals.VerticesIn,
                    verticesOut = totals.VerticesOut,
                    rangesSimplified = totals.RangesSimplified,
                    rangesUnchanged = totals.RangesUnchanged,
                    trianglesUnchanged = totals.TrianglesUnchanged,
                    componentsKept = totals.ComponentsKept,
                    trianglesKept = totals.TrianglesKept,
                    componentsProxied = totals.ComponentsProxied,
                    trianglesProxy = totals.TrianglesProxy,
                    trianglesRefined = totals.TrianglesRefined,
                    milliseconds = Math.Round(totals.Milliseconds, 1),
                },
            };
        }
    }
}
