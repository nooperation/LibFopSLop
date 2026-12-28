using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>The Performance settings the viewport tunes with (AutoTuneFPS and friends, RenderAvatarMaxART).</summary>
    public sealed record WorldPerformanceTuningSettings(
        bool Enabled = false,
        int TargetFps = 15,
        WorldTuningStrategy Strategy = WorldTuningStrategy.SceneAndAvatars,
        bool Locked = false,
        float MinimumDrawDistance = 32f,
        float TargetDrawDistance = 256f,
        bool ImpostorByDistance = false,
        float ImpostorDistance = 64f,
        double MaximumRenderTimeMilliseconds = 0,
        bool Profiling = false);

    /// <summary>What the tuner changed this frame, and the cap to show when it moved (null: unchanged).</summary>
    public readonly record struct WorldPerformanceTuningUpdate(WorldTunerChanges Changes, double? ArtCapMilliseconds);

    /// <summary>One avatar's measured render time for the Performance window and diagnostics.</summary>
    public readonly record struct WorldAvatarRenderTime(Guid AvatarId, double Milliseconds, double CpuMilliseconds, double GpuMilliseconds, bool TooSlow, bool FullDetail)
    {
        /// <summary>Per-frame breakdown (moving averages over the frames the avatar was drawn).</summary>
        public WorldAvatarDrawBreakdown Breakdown { get; init; }
    }

    /// <summary>
    /// One rendered frame split into disjoint CPU stages (milliseconds) for the Performance window graph. Avatars is the
    /// remote-avatar draw time (0 unless avatar profiling runs), taken out of Scene and Shadows; Overlays covers the
    /// post-scene overlay block with the glow mask; Captures the reflection probe and water/mirror reflection renders.
    /// </summary>
    public readonly record struct WorldFrameStageSample(
        float IntervalMilliseconds,
        float RenderMilliseconds,
        float AvatarsMilliseconds,
        float SceneMilliseconds,
        float ShadowsMilliseconds,
        float UploadsMilliseconds,
        float CapturesMilliseconds,
        float OverlaysMilliseconds,
        float PostMilliseconds,
        float OtherMilliseconds);

    /// <summary>
    /// Where one avatar's render time goes, averaged over the frames it was drawn: main-view opaque and blend draws,
    /// other passes (glow, water-exclusion masks, reflections, probes), shadow draws and their CPU time, triangles,
    /// draws that changed a texture binding (ANGLE's expensive case), distance and the avatar's batches in the mesh.
    /// </summary>
    public readonly record struct WorldAvatarDrawBreakdown(
        double MainMilliseconds,
        double ShadowMilliseconds,
        double OpaqueDraws,
        double BlendDraws,
        double OtherDraws,
        double ShadowDraws,
        double Triangles,
        double ShadowTriangles,
        double TextureChanges,
        float Distance,
        int MeshBatches,
        int MeshBlendBatches,
        int MeshTriangles)
    {
        /// <summary>
        /// Time in single draws over 2 ms: ANGLE waiting for the GPU (a full command queue) inside whichever draw came
        /// next, not this avatar's submission cost, so it is kept out of the render time.
        /// </summary>
        public double GpuWaitMilliseconds { get; init; }
    }

    /// <summary>
    /// Avatar render time (ART) and FPS auto-tune (llperfstats.cpp, LLPipeline::profileAvatar at pipeline.cpp:10728).
    /// While tuning, a manual render-time cap or the Performance window needs it:
    /// - CPU: every remote-avatar draw in the frame (all passes, as the official ART includes shadows) is timed and
    ///   attributed to its skin root; the per-avatar cost is a 10% moving average over the frames it was drawn.
    /// - GPU: like the official, one avatar at a time is drawn alone into the impostor bake target under a
    ///   GL_TIME_ELAPSED query, only when no other timer query is open; heavier avatars are re-profiled less often.
    /// The render time is the larger of the two: the official measures GPU only, but our frames are mostly bound by
    /// draw submission on ANGLE. Avatars at or over the cap (updateTooSlow) become impostor cards and stop being drawn,
    /// so their time holds until the cap rises past it. <see cref="WorldPerformanceTuner"/> runs once per frame and
    /// changes draw distance through <see cref="PerformanceTuningChanged"/>, which the host applies. Nothing runs
    /// while tuning, the cap and profiling are all off.
    /// </summary>
    public sealed partial class WorldViewport
    {
        public static readonly StyledProperty<WorldPerformanceTuningSettings> PerformanceTuningProperty =
            AvaloniaProperty.Register<WorldViewport, WorldPerformanceTuningSettings>(nameof(PerformanceTuning), new WorldPerformanceTuningSettings());

        /// <summary>Residents set to Always render: never demoted by the render-time cap (isTooSlow).</summary>
        public static readonly StyledProperty<IReadOnlySet<Guid>?> TuningExemptAvatarsProperty =
            AvaloniaProperty.Register<WorldViewport, IReadOnlySet<Guid>?>(nameof(TuningExemptAvatars));

        /// <summary>Re-measure an avatar after this long (the official re-profiles when its complexity changes).</summary>
        private const double AvatarProfileRefreshSeconds = 5.0;

        /// <summary>Heavier avatars wait longer between GPU profiles (their bake costs a full extra draw of them).</summary>
        private const double AvatarProfileMaximumRefreshSeconds = 60.0;

        /// <summary>Frames an avatar must be drawn before its CPU time can demote it.</summary>
        private const int AvatarCpuMinimumSamples = 10;

        private const double AvatarCpuSmoothing = 0.1;

        /// <summary>At most one avatar profile per this interval, so a 50-avatar crowd costs one bake per 100 ms.</summary>
        private const double AvatarProfileIntervalSeconds = 0.1;

        /// <summary>A pending GPU result older than this many frames is dropped rather than read with a stall (official retries 5).</summary>
        private const int AvatarProfileMaximumWaitFrames = 5;

        private static readonly bool s_autoTuneHandlersRegistered = RegisterAutoTuneHandlers();

        private readonly WorldPerformanceTuner _tuner = new();
        private readonly Dictionary<Guid, AvatarProfile> _avatarProfiles = [];
        private readonly HashSet<Guid> _avatarTooSlow = [];
        private readonly List<Guid> _avatarProfileStale = [];
        private volatile WorldPerformanceTuningSettings _tuningSettings = new();
        private volatile bool _tuningSettingsChanged;
        private volatile bool _tuningActive;
        private volatile WorldAvatarRenderTime[] _avatarRenderTimes = [];
        private long _lastAvatarRenderTimesPublish;
        private long _lastAvatarProfileTimestamp;
        private uint _avatarProfileQuery;
        private bool _avatarProfileQueryFailed;
        private Guid _avatarProfilePendingId;
        private int _avatarProfilePendingFrames;
        private long _avatarProfileCount;
        private long _avatarGpuProfiles;
        private long _avatarProfilesDropped;
        private double _lastAvatarProfileMilliseconds;
        private (double ClearMs, double OpaqueMs, double MaxDrawMs, int OpaqueDraws, int BlendDraws) _lastAvatarProfileBreakdown;
        private double _frameAvatarTotalMilliseconds;
        private double _frameAvatarMaxMilliseconds;
        private int _frameNearbyAvatars;
        private int _tunerNonImpostors;
        private volatile bool _windowInactive;
        private WorldTunerChanges _lastTunerChanges;
        private long _tunerChangeCount;

        private sealed class AvatarProfile
        {
            public double Milliseconds;
            public double CpuMilliseconds;
            public double GpuMilliseconds;
            public double MainMilliseconds;
            public double ShadowMilliseconds;
            public double OpaqueDraws;
            public double BlendDraws;
            public double OtherDraws;
            public double ShadowDraws;
            public double Triangles;
            public double ShadowTriangles;
            public double TextureChanges;
            public double GpuWaitMilliseconds;
            /// <summary>When the GPU profile was last taken (0 never).</summary>
            public long Timestamp;
            public int Samples;
            public int CpuSamples;
        }

        /// <summary>Raised on the UI thread when the tuner changed the draw distance or turned itself off.</summary>
        public event EventHandler<WorldPerformanceTuningUpdate>? PerformanceTuningChanged;

        public WorldPerformanceTuningSettings PerformanceTuning
        {
            get => GetValue(PerformanceTuningProperty);
            set => SetValue(PerformanceTuningProperty, value);
        }

        public IReadOnlySet<Guid>? TuningExemptAvatars
        {
            get => GetValue(TuningExemptAvatarsProperty);
            set => SetValue(TuningExemptAvatarsProperty, value);
        }

        /// <summary>The latest measured avatar render times, slowest first (published twice a second).</summary>
        public IReadOnlyList<WorldAvatarRenderTime> AvatarRenderTimes => _avatarRenderTimes;

        /// <summary>The render-time cap in effect, in milliseconds; 0 is unlimited.</summary>
        public double AvatarRenderTimeCapMilliseconds => Volatile.Read(ref _tunerCapNanoseconds) / 1_000_000.0;

        private long _tunerCapNanoseconds;
        private double _publishedCapMilliseconds = -1;
        private long _lastCapPublishTimestamp;
        private bool _avatarDrawTimingActive;
        // AR10: submit ticks and draws by what changed before the draw (bit 0 a texture binding, bit 1 the shader
        // variant), remote-avatar draws in 0-3 and every other DrawBatch draw in 4-7; since resetPerformance.
        private readonly long[] _drawClassTicks = new long[8];
        private readonly long[] _drawClassCounts = new long[8];
        private static readonly string[] s_drawClassNames = ["uniformsOnly", "texture", "variant", "variantAndTexture"];
        // AR11: the uniformsOnly draws again, by how many uniform writes reached GL before the draw (last bucket: that
        // many or more). The slope is the cost of one uniform write, the first bucket the floor of a draw call.
        private const int DrawWriteBuckets = 10;
        private readonly long[] _drawWriteTicks = new long[DrawWriteBuckets];
        private readonly long[] _drawWriteCounts = new long[DrawWriteBuckets];
        private AvatarDrawCounters[] _avatarDrawCounters = new AvatarDrawCounters[64];
        private int _avatarDrawCountersUsed;
        private WorldMesh? _avatarMeshCensusMesh;
        private (int Batches, int BlendBatches, int Triangles)[] _avatarMeshCensus = [];

        /// <summary>One frame's remote-avatar submissions for one skin root.</summary>
        private struct AvatarDrawCounters
        {
            public long MainTicks;
            public long ShadowTicks;
            public long WaitTicks;
            public int OpaqueDraws;
            public int BlendDraws;
            public int OtherDraws;
            public int ShadowDraws;
            public int Triangles;
            public int ShadowTriangles;
            public int TextureChanges;
        }

        /// <summary>A single draw slower than this was a GPU wait, not submission work (see <see cref="WorldAvatarDrawBreakdown.GpuWaitMilliseconds"/>).</summary>
        private static readonly long s_avatarDrawStallTicks = Stopwatch.Frequency / 500;

        private ref AvatarDrawCounters AvatarCounters(int skinRoot)
        {
            if (skinRoot >= _avatarDrawCounters.Length)
            {
                Array.Resize(ref _avatarDrawCounters, Math.Max(skinRoot + 1, _avatarDrawCounters.Length * 2));
            }

            if (skinRoot >= _avatarDrawCountersUsed)
            {
                _avatarDrawCountersUsed = skinRoot + 1;
            }

            return ref _avatarDrawCounters[skinRoot];
        }

        /// <summary>DrawBatch hook: adds one remote-avatar draw (CPU ticks, pass, triangles, texture change) to its skin root.</summary>
        private void AddAvatarDraw(int skinRoot, long ticks, bool otherPass, bool blend, int triangles, int textureChanges)
        {
            ref var counters = ref AvatarCounters(skinRoot);
            if (ticks > s_avatarDrawStallTicks)
            {
                counters.WaitTicks += ticks;
            }
            else
            {
                counters.MainTicks += ticks;
            }

            counters.Triangles += triangles;
            counters.TextureChanges += textureChanges;
            if (otherPass)
            {
                counters.OtherDraws++;
            }
            else if (blend)
            {
                counters.BlendDraws++;
            }
            else
            {
                counters.OpaqueDraws++;
            }
        }

        /// <summary>Shadow-pass hook: one remote-avatar caster draw (or merged run) for its skin root.</summary>
        // AR12: remote-avatar triangles submitted by pass since resetPerformance (main opaque, main blend, glow,
        // water reflection, probe capture, exclusion mask, shadow casters). Avatar GPU time follows this total.
        private static readonly string[] s_remotePassNames = ["opaque", "blend", "glow", "reflection", "probe", "exclusion", "shadow"];
        private readonly long[] _remotePassTriangles = new long[8];
        private long _remotePassFrameStart;

        private void AddAvatarShadowDraw(int skinRoot, long ticks, int triangles)
        {
            _remotePassTriangles[6] += triangles;
            if (skinRoot < 0)
            {
                return;
            }

            ref var counters = ref AvatarCounters(skinRoot);
            if (ticks > s_avatarDrawStallTicks)
            {
                counters.WaitTicks += ticks;
            }
            else
            {
                counters.ShadowTicks += ticks;
            }

            counters.ShadowDraws++;
            counters.ShadowTriangles += triangles;
        }

        private static double Smooth(double current, double sample, bool first) =>
            first ? sample : current + ((sample - current) * AvatarCpuSmoothing);

        /// <summary>Per-root batch, blend-batch and triangle counts of the remote mesh, recounted only when the mesh changes.</summary>
        private (int Batches, int BlendBatches, int Triangles) AvatarMeshCensus(int root)
        {
            var mesh = _activeRemoteAvatarMesh;
            if (mesh is null)
            {
                return default;
            }

            if (ReferenceEquals(mesh, _avatarMeshCensusMesh) == false)
            {
                _avatarMeshCensusMesh = mesh;
                var roots = _remoteSkin.State.Layout?.Roots.Count ?? 0;
                var census = new (int Batches, int BlendBatches, int Triangles)[Math.Max(roots, 1)];
                foreach (var batch in mesh.Batches)
                {
                    if (batch.SkinRoot < 0 || batch.SkinRoot >= census.Length)
                    {
                        continue;
                    }

                    ref var entry = ref census[batch.SkinRoot];
                    entry.Batches++;
                    entry.BlendBatches += batch.Material.AlphaMode == WorldAlphaMode.Blend ? 1 : 0;
                    entry.Triangles += batch.IndexCount / 3;
                }

                _avatarMeshCensus = census;
            }

            return root >= 0 && root < _avatarMeshCensus.Length ? _avatarMeshCensus[root] : default;
        }

        /// <summary>End of frame: folds the frame's per-root counters into each avatar's moving averages.</summary>
        private void FoldAvatarDrawTicks(WorldSkinLayout? layout)
        {
            var used = _avatarDrawCountersUsed;
            if (used == 0)
            {
                return;
            }

            var counters = _avatarDrawCounters;
            if (layout is not null)
            {
                var cap = _tuner.ArtCapNanoseconds;
                var exempt = TuningExemptAvatarsSnapshot;
                var count = Math.Min(used, layout.Roots.Count);
                for (var root = 0; root < count; root++)
                {
                    ref var frame = ref counters[root];
                    if (frame.MainTicks == 0 && frame.ShadowTicks == 0 && frame.WaitTicks == 0)
                    {
                        continue;
                    }

                    var id = layout.Roots[root];
                    if (id == Guid.Empty)
                    {
                        continue;
                    }

                    if (_avatarProfiles.TryGetValue(id, out var profile) == false)
                    {
                        profile = new AvatarProfile();
                        _avatarProfiles[id] = profile;
                    }

                    // The official ART covers every pass the avatar is drawn in, shadows included.
                    var main = frame.MainTicks * 1000.0 / Stopwatch.Frequency;
                    var shadow = frame.ShadowTicks * 1000.0 / Stopwatch.Frequency;
                    var first = profile.CpuSamples == 0;
                    profile.CpuMilliseconds = Smooth(profile.CpuMilliseconds, main + shadow, first);
                    profile.MainMilliseconds = Smooth(profile.MainMilliseconds, main, first);
                    profile.ShadowMilliseconds = Smooth(profile.ShadowMilliseconds, shadow, first);
                    profile.OpaqueDraws = Smooth(profile.OpaqueDraws, frame.OpaqueDraws, first);
                    profile.BlendDraws = Smooth(profile.BlendDraws, frame.BlendDraws, first);
                    profile.OtherDraws = Smooth(profile.OtherDraws, frame.OtherDraws, first);
                    profile.ShadowDraws = Smooth(profile.ShadowDraws, frame.ShadowDraws, first);
                    profile.Triangles = Smooth(profile.Triangles, frame.Triangles, first);
                    profile.ShadowTriangles = Smooth(profile.ShadowTriangles, frame.ShadowTriangles, first);
                    profile.TextureChanges = Smooth(profile.TextureChanges, frame.TextureChanges, first);
                    profile.GpuWaitMilliseconds = Smooth(profile.GpuWaitMilliseconds, frame.WaitTicks * 1000.0 / Stopwatch.Frequency, first);
                    profile.CpuSamples++;
                    profile.Milliseconds = Math.Max(profile.CpuMilliseconds, profile.GpuMilliseconds);
                    if (profile.CpuSamples >= AvatarCpuMinimumSamples
                        && WorldPerformanceTuner.ExceedsCap(profile.Milliseconds, cap)
                        && (exempt is null || exempt.Contains(id) == false))
                    {
                        _avatarTooSlow.Add(id);
                    }
                }
            }

            Array.Clear(counters, 0, used);
            _avatarDrawCountersUsed = 0;
        }

        private static bool RegisterAutoTuneHandlers()
        {
            PerformanceTuningProperty.Changed.AddClassHandler<WorldViewport>((viewport, change) =>
            {
                var settings = change.GetNewValue<WorldPerformanceTuningSettings>() ?? new WorldPerformanceTuningSettings();
                viewport._tuningSettings = settings;
                viewport._tuningSettingsChanged = true;
                viewport._tuningActive = settings.Enabled || settings.Profiling || settings.MaximumRenderTimeMilliseconds > 0;
                viewport.RequestNextFrameRendering();
            });
            TuningExemptAvatarsProperty.Changed.AddClassHandler<WorldViewport>((viewport, change) =>
            {
                viewport._tuningExemptAvatars = change.GetNewValue<IReadOnlySet<Guid>?>();
                // Re-evaluates the too-slow set on the render thread.
                viewport._tuningSettingsChanged = true;
            });
            return true;
        }

        /// <summary>Render thread: applies settings edits to the tuner (only fields the user changed).</summary>
        private void ApplyTuningSettings(WorldPerformanceTuningSettings? previous, WorldPerformanceTuningSettings settings)
        {
            _tuner.TargetFps = Math.Clamp(settings.TargetFps, 1, 240);
            _tuner.Strategy = settings.Strategy;
            _tuner.Locked = settings.Locked;
            _tuner.MinimumDrawDistance = settings.MinimumDrawDistance;
            _tuner.TargetDrawDistance = settings.TargetDrawDistance;
            _tuner.ImpostorByDistance = settings.ImpostorByDistance;
            _tuner.ImpostorDistance = settings.ImpostorDistance;
            if ((previous is null || previous.MaximumRenderTimeMilliseconds != settings.MaximumRenderTimeMilliseconds)
                && settings.MaximumRenderTimeMilliseconds != Volatile.Read(ref _publishedCapMilliseconds))
            {
                // A user edit; the host echoing a cap the tuner published is ignored, so the echo never rolls the
                // tuner back to an older step.
                // RenderAvatarMaxART: 0 (or the slider's top) is unlimited.
                var nanoseconds = (long)(settings.MaximumRenderTimeMilliseconds * 1_000_000.0);
                _tuner.ArtCapNanoseconds = nanoseconds <= 0 || nanoseconds >= WorldPerformanceTuner.ArtUnlimitedNanoseconds ? 0 : nanoseconds;
            }

            _tuner.Enabled = settings.Enabled;
            if (settings.ImpostorByDistance == false || settings.Enabled == false)
            {
                _tunerNonImpostors = 0;
            }

            RefreshTooSlowAvatars();
        }

        private WorldPerformanceTuningSettings? _appliedTuningSettings;

        /// <summary>The full-detail avatar limit after impostor-by-distance.</summary>
        private int EffectiveFullRemoteAvatars =>
            _tunerNonImpostors > 0 ? Math.Min(_tunerNonImpostors, MaximumFullRemoteAvatars) : MaximumFullRemoteAvatars;

        /// <summary>True when the render-time cap demotes this avatar to an impostor card.</summary>
        private bool IsAvatarTooSlow(Guid avatarId) => _avatarTooSlow.Count > 0 && _avatarTooSlow.Contains(avatarId);

        private void RefreshTooSlowAvatars()
        {
            var cap = _tuner.ArtCapNanoseconds;
            Volatile.Write(ref _tunerCapNanoseconds, cap);
            _avatarTooSlow.Clear();
            if (cap <= 0)
            {
                return;
            }

            var exempt = TuningExemptAvatarsSnapshot;
            foreach (var (id, profile) in _avatarProfiles)
            {
                if ((profile.CpuSamples >= AvatarCpuMinimumSamples || profile.Samples > 0)
                    && WorldPerformanceTuner.ExceedsCap(profile.Milliseconds, cap)
                    && (exempt is null || exempt.Contains(id) == false))
                {
                    _avatarTooSlow.Add(id);
                }
            }
        }

        private volatile IReadOnlySet<Guid>? _tuningExemptAvatars;

        private IReadOnlySet<Guid>? TuningExemptAvatarsSnapshot => _tuningExemptAvatars;

        /// <summary>
        /// Render thread, inside the impostor stage with the world program and scene uniforms bound: collects a pending
        /// GPU profile result and, at most once per interval, profiles the stalest full-detail avatar.
        /// </summary>
        private void ProfileAvatarRenderTimes(OpenGlApi api, Vector3 eye, Vector3 focus, int restoreFramebuffer, int restoreWidth, int restoreHeight)
        {
            if (_snapshotFrame)
            {
                return;
            }

            if (_tuningSettingsChanged)
            {
                _tuningSettingsChanged = false;
                var settings = _tuningSettings;
                ApplyTuningSettings(_appliedTuningSettings, settings);
                _appliedTuningSettings = settings;
            }

            if (_tuningActive == false)
            {
                if (_avatarProfiles.Count > 0 || _avatarTooSlow.Count > 0)
                {
                    _avatarProfiles.Clear();
                    _avatarTooSlow.Clear();
                    _avatarRenderTimes = [];
                }

                return;
            }

            CollectAvatarProfileResult(api);
            if (_impostorsEnabled == false
                || _activeRemoteAvatarMesh is not { Batches.Count: > 0 } remoteMesh
                || _remoteSkin.State.Layout is not { Roots.Count: > 0 } layout
                || _remoteAvatarVertexArray == 0)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            PruneAvatarProfiles(layout);
            // The bake only supplies GPU time (CPU time comes from the frame's own draws), so it needs a free
            // timer query: none while GPU stage timing or the dynamic-resolution frame query is open.
            if (_avatarProfilePendingId != Guid.Empty
                || EnsureAvatarProfileQuery(api) == false
                || _gpuTimingSupported
                || _dynamicGpuQueryActive
                || _gpuSplitFrame
                || RenderedFrameCount - _remoteAvatarUploadFrame < 2
                || (_lastAvatarProfileTimestamp != 0
                    && Stopwatch.GetElapsedTime(_lastAvatarProfileTimestamp, now).TotalSeconds
                        < Math.Max(AvatarProfileIntervalSeconds, _lastAvatarProfileMilliseconds * 0.02)))
            {
                return;
            }

            // Never-measured avatars first, then the stalest; too-slow avatars are not re-profiled (profileAvatar
            // asserts !isTooSlow), so they return only when the cap rises past their last time.
            var hidden = HiddenAvatars;
            var pick = -1;
            var pickTimestamp = long.MaxValue;
            for (var index = 0; index < layout.Roots.Count; index++)
            {
                var id = layout.Roots[index];
                if (id == Guid.Empty
                    || _avatarTooSlow.Contains(id)
                    || (hidden is not null && hidden.Contains(id))
                    || RootHasDrawableBatch(remoteMesh, index) == false
                    || IsCloudedAvatar(id))
                {
                    continue;
                }

                var timestamp = _avatarProfiles.TryGetValue(id, out var profile) ? profile.Timestamp : 0;
                var refreshSeconds = Math.Min(
                    AvatarProfileMaximumRefreshSeconds,
                    AvatarProfileRefreshSeconds * Math.Max(1.0, profile?.CpuMilliseconds ?? 0));
                if (timestamp != 0 && Stopwatch.GetElapsedTime(timestamp, now).TotalSeconds < refreshSeconds)
                {
                    continue;
                }

                if (timestamp < pickTimestamp)
                {
                    pickTimestamp = timestamp;
                    pick = index;
                }
            }

            if (pick < 0)
            {
                return;
            }

            var avatarId = layout.Roots[pick];
            try
            {
                EnsureImpostorBakeResources(api);
                AttachImpostorColorTexture(api, _impostorColorTexture);
                var (centerOffset, halfExtent) = ResolveImpostorBounds(remoteMesh, _remoteSkin, pick);
                var target = _remoteSkin.State.GetRootRenderPosition(pick) + new Vector3(0f, centerOffset, 0f);
                if (Vector3.DistanceSquared(eye, target) < 1e-6f)
                {
                    target = focus;
                }

                var started = Stopwatch.GetTimestamp();
                api.QueryBegin!(OpenGlApi.TimeElapsed, _avatarProfileQuery);
                RenderAvatarBake(api, remoteMesh, _remoteAvatarVertexArray, _remoteSkin, avatarId, eye, target, halfExtent);
                api.QueryEnd!(OpenGlApi.TimeElapsed);

                var cpu = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                _lastAvatarProfileMilliseconds = cpu;
                _lastAvatarProfileBreakdown = (
                    _bakeClearTicks * 1000.0 / Stopwatch.Frequency,
                    _bakeOpaqueTicks * 1000.0 / Stopwatch.Frequency,
                    _bakeMaxDrawTicks * 1000.0 / Stopwatch.Frequency,
                    _bakeOpaqueDraws,
                    _bakeBlendDraws);
                _lastAvatarProfileTimestamp = Stopwatch.GetTimestamp();
                _avatarProfilePendingId = avatarId;
                _avatarProfilePendingFrames = 0;
            }
            catch (Exception exception)
            {
                _impostorsEnabled = false;
                Trace.TraceWarning($"Avatar profiling disabled impostors: {exception.Message}");
            }
            finally
            {
                api.DepthMask(true);
                api.Disable(OpenGlApi.Blend);
                api.Enable(OpenGlApi.DepthTest);
                SetCullFace(api, true);
                api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)restoreFramebuffer));
                api.Viewport(0, 0, restoreWidth, restoreHeight);
            }
        }

        private bool EnsureAvatarProfileQuery(OpenGlApi api)
        {
            if (_avatarProfileQuery != 0)
            {
                return true;
            }

            if (_avatarProfileQueryFailed
                || api.QueryGen is null
                || api.QueryBegin is null
                || api.QueryEnd is null
                || api.QueryResultRead is null
                || _gpuTimingExtensions.Contains("EXT_disjoint_timer_query", StringComparison.Ordinal) == false)
            {
                return false;
            }

            try
            {
                api.QueryGen(1, out _avatarProfileQuery);
            }
            catch (Exception exception) when (exception is NotSupportedException or EntryPointNotFoundException)
            {
                _avatarProfileQuery = 0;
            }

            _avatarProfileQueryFailed = _avatarProfileQuery == 0;
            return _avatarProfileQuery != 0;
        }

        private void DeleteAvatarProfileQuery(OpenGlApi api)
        {
            if (_avatarProfileQuery != 0)
            {
                api.QueryDelete?.Invoke(1, ref _avatarProfileQuery);
            }

            _avatarProfileQuery = 0;
            _avatarProfilePendingId = Guid.Empty;
        }

        private void CollectAvatarProfileResult(OpenGlApi api)
        {
            if (_avatarProfilePendingId == Guid.Empty)
            {
                return;
            }

            api.QueryResultRead!(_avatarProfileQuery, OpenGlApi.QueryResultAvailable, out var available);
            if (available == 0)
            {
                if (++_avatarProfilePendingFrames > AvatarProfileMaximumWaitFrames)
                {
                    // Drop the sample rather than stall the pipeline for it; the avatar is retried later.
                    _avatarProfilesDropped++;
                    if (_avatarProfiles.TryGetValue(_avatarProfilePendingId, out var dropped))
                    {
                        dropped.Timestamp = Stopwatch.GetTimestamp();
                    }

                    _avatarProfilePendingId = Guid.Empty;
                }

                return;
            }

            api.QueryResultRead!(_avatarProfileQuery, OpenGlApi.QueryResult, out var nanoseconds);
            _avatarGpuProfiles++;
            StoreAvatarProfile(_avatarProfilePendingId, nanoseconds / 1_000_000.0);
            _avatarProfilePendingId = Guid.Empty;
        }

        private void StoreAvatarProfile(Guid avatarId, double gpu)
        {
            _avatarProfileCount++;
            if (_avatarProfiles.TryGetValue(avatarId, out var profile) == false)
            {
                profile = new AvatarProfile();
                _avatarProfiles[avatarId] = profile;
            }

            // Half-weight smoothing after the first sample: one slow bake must not demote an avatar on its own.
            profile.GpuMilliseconds = profile.Samples == 0 ? gpu : (profile.GpuMilliseconds + gpu) * 0.5;
            profile.Milliseconds = Math.Max(profile.CpuMilliseconds, profile.GpuMilliseconds);
            profile.Timestamp = Stopwatch.GetTimestamp();
            profile.Samples++;
            var cap = _tuner.ArtCapNanoseconds;
            var exempt = TuningExemptAvatarsSnapshot;
            if (WorldPerformanceTuner.ExceedsCap(profile.Milliseconds, cap) && (exempt is null || exempt.Contains(avatarId) == false))
            {
                _avatarTooSlow.Add(avatarId);
            }
        }

        /// <summary>Drops profiles of avatars that left the overlay.</summary>
        private void PruneAvatarProfiles(WorldSkinLayout layout)
        {
            if (_avatarProfiles.Count <= layout.Roots.Count)
            {
                return;
            }

            var stale = _avatarProfileStale;
            stale.Clear();
            foreach (var id in _avatarProfiles.Keys)
            {
                if (layout.Roots.Contains(id) == false)
                {
                    stale.Add(id);
                }
            }

            foreach (var id in stale)
            {
                _avatarProfiles.Remove(id);
                _avatarTooSlow.Remove(id);
            }

            stale.Clear();
        }

        /// <summary>
        /// Render thread, once per presented frame after the frame time is known: sums the render time of the avatars
        /// drawn at full detail, steps the tuner and publishes its changes.
        /// </summary>
        private void UpdatePerformanceTuner(float frameDelta, Vector3 eye)
        {
            if (_snapshotFrame || _tuningActive == false)
            {
                return;
            }

            var layout = _remoteSkin.State.Layout;
            FoldAvatarDrawTicks(layout);
            var total = 0.0;
            var max = 0.0;
            var nearby = 0;
            var impostorDistance = MathF.Min(GetDrawDistance(), _tuner.ImpostorDistance);
            if (layout is not null)
            {
                for (var index = 0; index < layout.Roots.Count; index++)
                {
                    var id = layout.Roots[index];
                    if (_tuner.ImpostorByDistance
                        && Vector3.DistanceSquared(_remoteSkin.State.GetRootRenderPosition(index), eye) <= impostorDistance * impostorDistance)
                    {
                        nearby++;
                    }

                    if (_impostorActive.Contains(id) || _avatarProfiles.TryGetValue(id, out var profile) == false)
                    {
                        // Cards cost a quad; getGPURenderTime is 0 for muted avatars.
                        continue;
                    }

                    total += profile.Milliseconds;
                    max = Math.Max(max, profile.Milliseconds);
                }
            }

            _frameAvatarTotalMilliseconds = total;
            _frameAvatarMaxMilliseconds = max;
            _frameNearbyAvatars = nearby;
            var maximumFrameRate = EffectiveMaximumFrameRate;
            var displayRate = maximumFrameRate > 0 ? Math.Min(maximumFrameRate, 60) : 60;
            var wasEnabled = _tuner.Enabled;
            var changes = _tuner.Update(new WorldTunerFrame(
                frameDelta * 1000.0,
                _windowInactive,
                total,
                max,
                GetDrawDistance(),
                _avatarTooSlow.Count,
                nearby,
                displayRate));
            if (changes.NonImpostors is { } nonImpostors)
            {
                _tunerNonImpostors = nonImpostors;
            }

            if (changes.ArtCapChanged)
            {
                RefreshTooSlowAvatars();
            }

            if (changes.Any)
            {
                _lastTunerChanges = changes;
                _tunerChangeCount++;
                DiagnosticsHub.Record("perfTune", "Auto-tune changed a setting.", new
                {
                    drawDistance = changes.DrawDistance,
                    artCapMs = changes.ArtCapChanged ? Math.Round(_tuner.ArtCapNanoseconds / 1_000_000.0, 3) : (double?)null,
                    disabled = changes.Disabled,
                    nonImpostors = changes.NonImpostors,
                    frameMs = Math.Round(_tuner.SmoothedFrameMilliseconds, 2),
                    avatarMs = Math.Round(total, 2),
                    tooSlow = _avatarTooSlow.Count,
                });
            }

            // The tuned cap is published like updateSettingsFromRenderCostLimit writes RenderAvatarMaxART, at most
            // twice a second; draw-distance steps and switching off go out at once.
            var capMilliseconds = _tuner.ArtCapNanoseconds / 1_000_000.0;
            var publishCap = capMilliseconds != Volatile.Read(ref _publishedCapMilliseconds)
                && (changes.Disabled || Stopwatch.GetElapsedTime(_lastCapPublishTimestamp).TotalSeconds >= 0.5);
            if (((changes.DrawDistance is not null || changes.Disabled) && wasEnabled) || publishCap)
            {
                if (publishCap)
                {
                    Volatile.Write(ref _publishedCapMilliseconds, capMilliseconds);
                    _lastCapPublishTimestamp = Stopwatch.GetTimestamp();
                }

                var update = new WorldPerformanceTuningUpdate(changes, publishCap ? capMilliseconds : null);
                Dispatcher.UIThread.Post(() => PerformanceTuningChanged?.Invoke(this, update));
            }

            PublishAvatarRenderTimes(layout, eye);
        }

        private readonly Dictionary<Guid, int> _avatarPublishRoots = [];

        private void PublishAvatarRenderTimes(WorldSkinLayout? layout, Vector3 eye)
        {
            var now = Stopwatch.GetTimestamp();
            if (_lastAvatarRenderTimesPublish != 0 && Stopwatch.GetElapsedTime(_lastAvatarRenderTimesPublish, now).TotalSeconds < 0.5)
            {
                return;
            }

            _lastAvatarRenderTimesPublish = now;
            var roots = _avatarPublishRoots;
            roots.Clear();
            if (layout is not null)
            {
                for (var index = 0; index < layout.Roots.Count; index++)
                {
                    roots.TryAdd(layout.Roots[index], index);
                }
            }

            var rows = new WorldAvatarRenderTime[_avatarProfiles.Count];
            var count = 0;
            foreach (var (id, profile) in _avatarProfiles)
            {
                var root = roots.TryGetValue(id, out var found) ? found : -1;
                var census = AvatarMeshCensus(root);
                var distance = root >= 0 ? Vector3.Distance(_remoteSkin.State.GetRootRenderPosition(root), eye) : float.NaN;
                rows[count++] = new WorldAvatarRenderTime(
                    id,
                    profile.Milliseconds,
                    profile.CpuMilliseconds,
                    profile.GpuMilliseconds,
                    _avatarTooSlow.Contains(id),
                    _impostorActive.Contains(id) == false)
                {
                    Breakdown = new WorldAvatarDrawBreakdown(
                        profile.MainMilliseconds,
                        profile.ShadowMilliseconds,
                        profile.OpaqueDraws,
                        profile.BlendDraws,
                        profile.OtherDraws,
                        profile.ShadowDraws,
                        profile.Triangles,
                        profile.ShadowTriangles,
                        profile.TextureChanges,
                        distance,
                        census.Batches,
                        census.BlendBatches,
                        census.Triangles)
                    {
                        GpuWaitMilliseconds = profile.GpuWaitMilliseconds,
                    },
                };
            }

            Array.Sort(rows, static (left, right) => right.Milliseconds.CompareTo(left.Milliseconds));
            _avatarRenderTimes = rows;
        }

        /// <summary>Diagnostics: tuner state, avatar time and profiling counters.</summary>
        internal object AutoTuneDiagnostics
        {
            get
            {
                var settings = _tuningSettings;
                var rows = _avatarRenderTimes;
                return new
                {
                    enabled = _tuner.Enabled,
                    settingsEnabled = settings.Enabled,
                    profiling = _tuningActive,
                    targetFps = settings.TargetFps,
                    strategy = settings.Strategy.ToString(),
                    locked = settings.Locked,
                    minimumDrawDistance = settings.MinimumDrawDistance,
                    targetDrawDistance = settings.TargetDrawDistance,
                    drawDistance = GetDrawDistance(),
                    smoothedFrameMs = Math.Round(_tuner.SmoothedFrameMilliseconds, 2),
                    meanFrameMs = Math.Round(_tuner.MeanFrameMilliseconds, 2),
                    belowTarget = _tuner.BelowTarget,
                    windowInactive = _windowInactive,
                    framesSinceChange = _tuner.FramesSinceLastChange,
                    artCapMs = Math.Round(_tuner.ArtCapNanoseconds / 1_000_000.0, 3),
                    settingsMaxRenderTimeMs = Math.Round(settings.MaximumRenderTimeMilliseconds, 3),
                    tooSlow = _avatarTooSlow.Count,
                    avatarTotalMs = Math.Round(_frameAvatarTotalMilliseconds, 3),
                    avatarMaxMs = Math.Round(_frameAvatarMaxMilliseconds, 3),
                    nearbyAvatars = _frameNearbyAvatars,
                    nonImpostors = _tunerNonImpostors,
                    effectiveFullAvatars = EffectiveFullRemoteAvatars,
                    profiled = rows.Length,
                    profiles = _avatarProfileCount,
                    gpuProfiles = _avatarGpuProfiles,
                    droppedGpuResults = _avatarProfilesDropped,
                    lastProfileCpuMs = Math.Round(_lastAvatarProfileMilliseconds, 3),
                    lastProfileClearMs = Math.Round(_lastAvatarProfileBreakdown.ClearMs, 3),
                    lastProfileOpaqueMs = Math.Round(_lastAvatarProfileBreakdown.OpaqueMs, 3),
                    lastProfileMaxDrawMs = Math.Round(_lastAvatarProfileBreakdown.MaxDrawMs, 3),
                    lastProfileOpaqueDraws = _lastAvatarProfileBreakdown.OpaqueDraws,
                    lastProfileBlendDraws = _lastAvatarProfileBreakdown.BlendDraws,
                    changes = _tunerChangeCount,
                    lastChange = _lastTunerChanges,
                    smallAvatarBatchesCulled = _smallAvatarBatchesCulled,
                    drawClasses = Enumerable.Range(0, 8).Select(index => new
                    {
                        kind = index < 4 ? "remoteAvatar" : "other",
                        changed = s_drawClassNames[index & 3],
                        draws = _drawClassCounts[index],
                        ms = Math.Round(Stopwatch.GetElapsedTime(0, _drawClassTicks[index]).TotalMilliseconds, 2),
                        microsecondsPerDraw = _drawClassCounts[index] == 0
                            ? 0
                            : Math.Round(Stopwatch.GetElapsedTime(0, _drawClassTicks[index]).TotalMilliseconds * 1000.0 / _drawClassCounts[index], 2),
                    }).ToArray(),
                    remoteTrianglesPerFrame = s_remotePassNames
                        .Select((name, index) => new { pass = name, triangles = _remotePassTriangles[index] / Math.Max(1, RenderedFrameCount - _remotePassFrameStart) })
                        .ToArray(),
                    drawUniformWrites = Enumerable.Range(0, DrawWriteBuckets).Select(index => new
                    {
                        writes = index,
                        draws = _drawWriteCounts[index],
                        microsecondsPerDraw = _drawWriteCounts[index] == 0
                            ? 0
                            : Math.Round(Stopwatch.GetElapsedTime(0, _drawWriteTicks[index]).TotalMilliseconds * 1000.0 / _drawWriteCounts[index], 2),
                    }).ToArray(),
                    slowest = rows.Take(12).Select(row => new
                    {
                        id = row.AvatarId,
                        ms = Math.Round(row.Milliseconds, 3),
                        cpuMs = Math.Round(row.CpuMilliseconds, 3),
                        gpuMs = Math.Round(row.GpuMilliseconds, 3),
                        tooSlow = row.TooSlow,
                        fullDetail = row.FullDetail,
                        // Per-frame averages over the frames the avatar was drawn: main-view and shadow CPU time,
                        // draws per pass (other = glow, masks, reflections, probes), triangles, draws that changed a
                        // texture binding, and the avatar's batches/blend batches/triangles in the overlay mesh.
                        mainMs = Math.Round(row.Breakdown.MainMilliseconds, 3),
                        shadowMs = Math.Round(row.Breakdown.ShadowMilliseconds, 3),
                        opaqueDraws = Math.Round(row.Breakdown.OpaqueDraws, 1),
                        blendDraws = Math.Round(row.Breakdown.BlendDraws, 1),
                        otherDraws = Math.Round(row.Breakdown.OtherDraws, 1),
                        shadowDraws = Math.Round(row.Breakdown.ShadowDraws, 1),
                        triangles = Math.Round(row.Breakdown.Triangles),
                        shadowTriangles = Math.Round(row.Breakdown.ShadowTriangles),
                        textureChanges = Math.Round(row.Breakdown.TextureChanges, 1),
                        gpuWaitMs = Math.Round(row.Breakdown.GpuWaitMilliseconds, 3),
                        distance = float.IsFinite(row.Breakdown.Distance) ? MathF.Round(row.Breakdown.Distance, 1) : (float?)null,
                        meshBatches = row.Breakdown.MeshBatches,
                        meshBlendBatches = row.Breakdown.MeshBlendBatches,
                        meshTriangles = row.Breakdown.MeshTriangles,
                    }).ToArray(),
                };
            }
        }
    }
}
