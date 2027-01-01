using System.Numerics;
using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>The renderer-owned copy of one object's signed particle source parameters.</summary>
    public sealed record WorldParticleSystem
    {
        public uint Crc { get; init; }

        public uint SourceFlags { get; init; }

        public byte Pattern { get; init; }

        public float MaxAge { get; init; }

        public float StartAge { get; init; }

        public float InnerAngle { get; init; }

        public float OuterAngle { get; init; }

        public float BurstRate { get; init; } = 0.1f;

        public float BurstRadius { get; init; }

        public float BurstSpeedMinimum { get; init; }

        public float BurstSpeedMaximum { get; init; }

        public byte BurstPartCount { get; init; } = 1;

        public Vector3 AngularVelocity { get; init; }

        public Vector3 Acceleration { get; init; }

        public Guid TextureId { get; init; }

        public Guid TargetId { get; init; }

        public WorldParticleData Particle { get; init; } = new();

        public bool IsObjectRelative => (SourceFlags & 0x01) != 0;

        public bool UsesNewAngle => (SourceFlags & 0x02) != 0;

        public bool EmitsDrop => (Pattern & 0x01) != 0;

        public bool EmitsExplosion => (Pattern & 0x02) != 0;

        public bool EmitsAngle => (Pattern & 0x04) != 0;

        public bool EmitsCone => (Pattern & 0x18) != 0;
    }

    /// <summary>The immutable per-particle template from LLPartData.</summary>
    public sealed record WorldParticleData
    {
        public uint Flags { get; init; }

        public float MaxAge { get; init; }

        public Vector4 StartColor { get; init; } = Vector4.One;

        public Vector4 EndColor { get; init; } = Vector4.One;

        public Vector2 StartScale { get; init; } = Vector2.One;

        public Vector2 EndScale { get; init; } = Vector2.One;

        public float StartGlow { get; init; }

        public float EndGlow { get; init; }

        public byte BlendSource { get; init; } = 7;

        public byte BlendDest { get; init; } = 9;

        public bool InterpolatesColor => (Flags & 0x01) != 0;

        public bool InterpolatesScale => (Flags & 0x02) != 0;

        public bool Bounces => (Flags & 0x04) != 0;

        public bool UsesWind => (Flags & 0x08) != 0;

        public bool FollowsSource => (Flags & 0x10) != 0;

        public bool FollowsVelocity => (Flags & 0x20) != 0;

        public bool TargetsPosition => (Flags & 0x40) != 0;

        public bool TargetsLinear => (Flags & 0x80) != 0;

        public bool IsEmissive => (Flags & 0x100) != 0;

        public bool IsBeam => (Flags & 0x200) != 0;

        public bool IsRibbon => (Flags & 0x400) != 0;
    }

    /// <summary>One object's live emitter in region coordinates.</summary>
    public sealed record WorldParticleEmitter(
        Guid ObjectId,
        Vector3 Position,
        Quaternion Rotation,
        WorldParticleSystem System,
        Vector3 TargetPosition)
    {
        /// <summary>
        /// The simulator that owns the source object. Wind is sampled from this region's lattice
        /// (llviewerpartsim.cpp:347); zero falls back to the agent region's field.
        /// </summary>
        public ulong RegionHandle { get; init; }

        /// <summary>
        /// The source object's owner. The official simulator stops updating a source whose owner is
        /// on the mute list (llviewerpartsim.cpp:743-746); worn attachments carry the avatar's id.
        /// The viewport passes its blocked-resident set to <see
        /// cref="WorldParticleSimulator.SyncEmitters"/>.
        /// </summary>
        public Guid OwnerId { get; init; }

        /// <summary>
        /// True when the source prim is itself an attachment (LLVOVolume::isAttachment). RenderAttachedParticles
        /// off stops these sources (llviewerpartsim.cpp:756); the avatar's own loading-cloud source is not one.
        /// </summary>
        public bool IsAttachment { get; init; }
    }

    /// <summary>A scripted local point light in render coordinates with intensity folded into the colour.</summary>
    public readonly record struct WorldPointLight(Vector3 Position, Vector3 Color, float Radius, float Cutoff, float Falloff)
    {
        /// <summary>Source object id: keys the per-frame selection and its fade (pipeline.cpp calcNearbyLights).</summary>
        public Guid ObjectId { get; init; }

        /// <summary>True for a light on a moving object (calc_light_dist gives ACTIVE drawables priority).</summary>
        public bool IsMoving { get; init; }

        /// <summary>
        /// True when the source prim is itself an attachment (LLVOVolume::isAttachment: its own attachment state
        /// is non-zero). RenderAttachedLights off drops these from the frame selection (pipeline.cpp:5620).
        /// </summary>
        public bool IsAttachment { get; init; }
    }

    /// <summary>One billboard vertex in render coordinates.</summary>
    /// <summary>
    /// One particle billboard vertex in the renderer's final interleaved layout (position, normal,
    /// texture coordinate, colour = 12 floats). The normal is the frame's view direction so the
    /// world shader lights the billboard head-on; keeping it in the vertex lets the renderer upload
    /// the pool arrays directly instead of re-staging every vertex each frame.
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    public readonly record struct WorldParticleVertex(
        Vector3 Position,
        Vector3 Normal,
        Vector2 TextureCoordinate,
        Vector4 Color);

    /// <summary>
    /// One GPU-instanced billboard: center position, half-extent right and up axes (already
    /// scaled), and the final glow-folded colour. 13 floats = 52 bytes, replacing six 12-float
    /// vertices (288 bytes) and the per-vertex billboard expansion on the CPU.
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    public readonly record struct WorldParticleInstance(
        Vector3 Position,
        Vector3 Right,
        Vector3 Up,
        Vector4 Color);

    /// <summary>Particles sharing a texture and blend function, ordered back to front.</summary>
    public sealed record WorldParticleBatch(
        Guid TextureId,
        byte BlendSource,
        byte BlendDest,
        WorldParticleVertex[] Vertices)
    {
        public bool Fullbright { get; init; }

        /// <summary>
        /// Number of valid entries in <see cref="Vertices"/>. The simulator reuses capacity buffers across frames,
        /// so the array may be longer than the vertices written this frame.
        /// </summary>
        public int VertexCount { get; init; } = Vertices.Length;

        /// <summary>
        /// When non-null, this batch is drawn with instancing from a unit quad and these compact
        /// per-billboard records instead of <see cref="Vertices"/>.
        /// </summary>
        public WorldParticleInstance[]? Instances { get; init; }

        /// <summary>Number of valid entries in <see cref="Instances"/>.</summary>
        public int InstanceCount { get; init; }

        /// <summary>
        /// The glowing particles of a vertex batch, redrawn into the glow buffer with glow in the
        /// colour alpha (the official emissive pass); null when nothing in the batch glows.
        /// </summary>
        public WorldParticleVertex[]? GlowVertices { get; init; }

        /// <summary>Number of valid entries in <see cref="GlowVertices"/>.</summary>
        public int GlowVertexCount { get; init; }

        /// <summary>The glowing billboards of an instanced batch, with glow in the colour alpha.</summary>
        public WorldParticleInstance[]? GlowInstances { get; init; }

        /// <summary>Number of valid entries in <see cref="GlowInstances"/>.</summary>
        public int GlowInstanceCount { get; init; }

        public bool HasGlow => GlowVertexCount > 0 || GlowInstanceCount > 0;

        public bool UsesInstancing => Instances is not null;

        /// <summary>
        /// View depth of the run's farthest particle along the camera axis (radial distance when the
        /// capture had no view direction): the run's key in the sorted alpha list.
        /// </summary>
        public float SortDepth { get; init; }

        /// <summary>Lowest and highest render-space height the run's billboards reach (water-plane split).</summary>
        public float MinHeight { get; init; } = float.NegativeInfinity;

        public float MaxHeight { get; init; } = float.PositiveInfinity;
    }

    /// <summary>
    /// A bounded CPU simulation of LLViewerPartSourceScript and LLViewerPartSim. Positions are kept in region
    /// coordinates (Z up); CaptureBatches converts them to the renderer's Y-up frame at billboard time.
    /// </summary>
    /// <summary>Per-capture cost split, so particle-heavy scenes can be attributed to grouping,
    /// depth sorting or billboard geometry without a profiler.</summary>
    public readonly record struct WorldParticleCaptureTimings(
        double CollectMilliseconds,
        double SortMilliseconds,
        double VertexMilliseconds);

    public sealed class WorldParticleSimulator
    {
        /// <summary>RenderMaxPartCount.</summary>
        public const int UsualLimit = 4096;

        private int _limit = UsualLimit;
        // LLViewerPartSim::MAX_PART_COUNT, the hard stop of updatePartBurstRate.
        private const int OfficialMaximumParticles = 8192;
        private const int MaximumBurstsPerUpdate = 8;
        private const uint FollowVelocityFlag = 0x20;
        private const float NearParticleDistanceSquared = 5f * 5f;
        private const float MinimumParticleArea = 0.005f * 0.005f;
        private const uint RibbonFlag = 0x400;
        private const uint BeamFlag = 0x200;
        private static readonly Vector3 s_renderUp = Vector3.UnitY;

        private readonly Dictionary<Guid, EmitterState> _emitters = [];
        private readonly List<Particle> _particles = [];
        // Expired particles, reused by CreateParticle (every field is reassigned) so a steady particle
        // scene does not allocate a ~250-byte object per spawned particle. Bounded by the limit.
        private readonly Stack<Particle> _particlePool = new();
        private readonly WorldParticleCover _cover = new();
        // Emitter snapshot for Update: emitters can expire mid-frame, so the loop iterates a copy
        // instead of the live dictionary. Reused so a busy particle scene does not allocate one
        // array of emitters every frame.
        private readonly List<EmitterState> _emitterSnapshot = [];
        // Per-frame capture scratch. Reused across frames so a 60 FPS crowd does not allocate a fresh
        // grouping dictionary, sort array and vertex buffer for every particle frame.
        private readonly Dictionary<ParticleBatchKey, List<ParticleDraw>> _batchGroups = [];
        // Per-run output pools (run index -> capacity buffer), reused across frames.
        private readonly List<WorldParticleVertex[]> _runVertexPools = [];
        private readonly List<WorldParticleInstance[]> _runInstancePools = [];
        // Emissive-redraw copies of each run's glowing particles only (X3), pooled like the colour streams.
        private readonly List<WorldParticleVertex[]> _runGlowVertexPools = [];
        private readonly List<WorldParticleInstance[]> _runGlowInstancePools = [];
        private int[] _runGlowCounts = new int[16];
        private readonly WorldTransparentRunBuilder _runBuilder = new()
        {
            MaximumDepthSpan = ParticleRunDepthSpan,
            MaximumRuns = MaximumParticleRuns,
            MaximumLookback = 16,
        };
        private int[] _sortRefs = [];
        private int[] _sortRuns = [];
        private float[] _sortDepths = [];
        private WorldScreenBounds[] _sortBounds = [];
        private int[] _runCounts = new int[16];
        private bool[] _runSpecial = new bool[16];
        private float[] _runMinHeights = new float[16];
        private float[] _runMaxHeights = new float[16];
        // Negated distances sorted alongside the draw indices (primitive-key sort: no comparison delegate,
        // no per-frame closure, and no 144-byte ParticleDraw copies per comparison).
        private float[] _sortKeys = [];
        private readonly List<KeyValuePair<ParticleBatchKey, List<ParticleDraw>>> _orderedGroups = [];
        private readonly List<WorldParticleBatch> _batches = [];
        private long _generation = -1;
        private long _sequence;
        // Viewer pose for the source-side throttles (LLViewerCamera origin and pixel/metre ratio);
        // a zero ratio disables them.
        private Vector3 _viewerPositionRender;
        private float _pixelMeterRatio;
        // LLViewerPartSim::sParticleAdaptiveRate and sParticleBurstRate, re-evaluated every 16
        // updates. The official burst rate starts at 0.5 at launch and climbs to 1 within seconds of
        // the first particles; this starts converged so a fresh session does not halve emission.
        private float _adaptiveRate = 0.0625f;
        private float _burstRate = 1f;
        private long _updateFrame;

        // Below the 87.5% at which the distance throttle tightens
        private const float FairShareFill = 0.8f;
        private readonly List<float> _fairShareScratch = [];
        private float _fairShare = float.PositiveInfinity;
        private int _fairShareEmitters = -1;
        private float _fairShareCorrection = 1f;

        /// <summary>
        /// How a low limit is met. The official rule leaves out the same part of every source, and an effect of five particles
        /// is gone before a cloud of five hundred is thin. With this every source may keep the same number instead.
        /// </summary>
        public bool SharesFairly { get; set; }

        /// <summary>
        /// How much of the cloud around an avatar that is still loading is drawn. Its 180 puffs lie on top of each other, up
        /// close each over a large part of the picture: a phone took 50 ms for one cloud, and a quarter of them is white too.
        /// </summary>
        public float CloudShare { get; set; } = 1f;

        /// <summary>
        /// How many times over the particles may cover the picture (<see cref="WorldParticleCover"/>); infinite for no limit. Only
        /// captures that are given the view keep to it.
        /// </summary>
        public float CoverLimit
        {
            get => _cover.Limit;
            set => _cover.Limit = value;
        }

        /// <summary>How many times over all particles would have covered the last picture, and how many times they did.</summary>
        public (float Wanted, float Drawn) Cover => (_cover.Wanted, _cover.Drawn);

        /// <summary>With <see cref="SharesFairly"/>, the most particles one source may keep; infinite when all fit.</summary>
        public float FairShare => SharesFairly ? _fairShare : float.PositiveInfinity;

        /// <summary>LLViewerPartSim::sParticleBurstRate: the share of each burst that is emitted.</summary>
        public float BurstRate => _burstRate;

        /// <summary>LLViewerPartSim::sParticleAdaptiveRate (the distance throttle's reference rate).</summary>
        public float AdaptiveRate => _adaptiveRate;

        /// <summary>
        /// Sets the camera the source-side emission throttles measure against
        /// (llviewerpartsource.cpp:243-300): <paramref name="pixelMeterRatio"/> is the viewport height
        /// in pixels over <c>2 tan(defaultFov / 2)</c> (LLViewerCamera::mPixelMeterRatio). Pass zero to
        /// disable the throttles.
        /// </summary>
        public void SetViewer(Vector3 cameraPositionRender, float pixelMeterRatio)
        {
            _viewerPositionRender = cameraPositionRender;
            _pixelMeterRatio = float.IsFinite(pixelMeterRatio) && pixelMeterRatio > 0f ? pixelMeterRatio : 0f;
        }

        /// <summary>LLViewerCamera::mPixelMeterRatio for a viewport height and vertical field of view.</summary>
        public static float PixelMeterRatio(float viewportHeightPixels, float verticalFieldOfViewRadians)
        {
            var tangent = MathF.Tan(verticalFieldOfViewRadians * 0.5f);
            return viewportHeightPixels > 0f && tangent > 0.0001f ? viewportHeightPixels / (2f * tangent) : 0f;
        }

        /// <summary>
        /// A run's single depth key interleaves it with world alpha, so a run never spans more depth than
        /// this (official particle groups are PART_SIM_BOX_SIDE 16 m spatial boxes, llviewerpartsim.cpp:46).
        /// </summary>
        private const float ParticleRunDepthSpan = 8f;

        /// <summary>Draw budget the overlap slab widens to meet (O7/P7 draw-count control).</summary>
        private const int ParticleRunTarget = 24;

        /// <summary>Hard cap on particle draws: past it particles join their key's latest run (bucket behaviour).</summary>
        private const int MaximumParticleRuns = 64;

        private const float FirstRunOverlapTolerance = 0.125f;

        /// <summary>Particles the last capture left out because they were outside the view.</summary>
        public int LastOutsideView { get; private set; }

        /// <summary>The overlap slab (m) the last capture needed to fit its runs in the draw budget.</summary>
        public float LastRunOverlapTolerance { get; private set; }

        public int ParticleCount => _particles.Count;

        public int EmitterCount => _emitters.Count;

        /// <summary>Cost split of the most recent <see cref="CaptureBatches"/> call.</summary>
        public WorldParticleCaptureTimings CaptureTimings { get; private set; }

        /// <summary>
        /// Finds the nearest live particle whose billboard the ray crosses and returns its source's
        /// owner, like LLViewerWindow's particle pick that fills mParticleOwnerID
        /// (llviewerwindow.cpp:6575-6585). The ray is in region (Z-up) coordinates; each particle is
        /// approximated by a sphere of its largest half-extent at the current age.
        /// </summary>
        public bool TryPickParticleOwner(WorldRay ray, out Guid ownerId)
        {
            ownerId = Guid.Empty;
            if (ray.Direction.LengthSquared() < 0.000001f)
            {
                return false;
            }

            var direction = Vector3.Normalize(ray.Direction);
            var bestDistance = float.PositiveInfinity;
            foreach (var particle in _particles)
            {
                if (_emitters.TryGetValue(particle.EmitterId, out var emitter) == false
                    || emitter.OwnerId == Guid.Empty)
                {
                    continue;
                }

                var fraction = Math.Clamp(particle.Age / MathF.Max(particle.MaxAge, 0.001f), 0f, 1f);
                var scale = Vector2.Lerp(particle.StartScale, particle.EndScale, fraction);
                var radius = MathF.Max(0.05f, MathF.Max(scale.X, scale.Y) * 0.5f);
                var toParticle = particle.Position - ray.Origin;
                var along = Vector3.Dot(toParticle, direction);
                if (along <= 0f || along >= bestDistance)
                {
                    continue;
                }

                if (toParticle.LengthSquared() - (along * along) > radius * radius)
                {
                    continue;
                }

                bestDistance = along;
                ownerId = emitter.OwnerId;
            }

            return ownerId != Guid.Empty;
        }

        public void Clear()
        {
            _emitters.Clear();
            _particles.Clear();
            _generation = -1;
        }

        /// <summary>
        /// Replaces the emitter set, preserving live state for unchanged sources and dropping removed
        /// ones. Sources owned by a muted resident are skipped like the official simulator
        /// (llviewerpartsim.cpp:738-746): an avatar source is dropped when the avatar itself is muted,
        /// and any other source when its owner is muted.
        /// </summary>
        public void SyncEmitters(
            IReadOnlyList<WorldParticleEmitter> emitters,
            long generation,
            IReadOnlySet<Guid>? mutedOwners = null)
        {
            ArgumentNullException.ThrowIfNull(emitters);
            if (_generation != generation)
            {
                _emitters.Clear();
                _particles.Clear();
                _generation = generation;
            }

            var seen = new HashSet<Guid>(emitters.Count);
            foreach (var emitter in emitters)
            {
                if (emitter.OwnerId != Guid.Empty
                    && mutedOwners is { Count: > 0 }
                    && mutedOwners.Contains(emitter.OwnerId))
                {
                    continue;
                }

                if (seen.Add(emitter.ObjectId) == false)
                {
                    continue;
                }

                if (_emitters.TryGetValue(emitter.ObjectId, out var state) == true
                    && (state.System == emitter.System || SystemsEqualIgnoringStartAge(state.System, emitter.System)))
                {
                    // StartAge advances with the source object's age; keep the live particle state
                    // instead of restarting the emitter every time it ticks.
                    state.System = emitter.System;
                    state.Position = emitter.Position;
                    state.ObjectRotation = emitter.Rotation;
                    state.TargetPosition = emitter.TargetPosition;
                    state.OwnerId = emitter.OwnerId;
                    continue;
                }

                _emitters[emitter.ObjectId] = new EmitterState(emitter, ++_sequence);
            }

            foreach (var objectId in _emitters.Keys.Where(id => seen.Contains(id) == false).ToArray())
            {
                _emitters.Remove(objectId);
            }
        }

        /// <summary>
        /// Diagnostics: one row per live source (object, owner, texture, pattern, flags, glow, scale,
        /// blend and live particle count). Allocates; call it from diagnostics only.
        /// </summary>
        public IReadOnlyList<object> DescribeEmitters()
        {
            var counts = new Dictionary<Guid, int>(_emitters.Count);
            foreach (var particle in _particles)
            {
                counts[particle.EmitterId] = counts.GetValueOrDefault(particle.EmitterId) + 1;
            }

            var rows = new List<object>(_emitters.Count);
            foreach (var state in _emitters.Values)
            {
                var system = state.System;
                var data = system.Particle;
                rows.Add(new
                {
                    objectId = state.ObjectId,
                    ownerId = state.OwnerId,
                    textureId = system.TextureId,
                    pattern = system.Pattern,
                    sourceFlags = system.SourceFlags,
                    particleFlags = data.Flags,
                    maxAge = data.MaxAge,
                    startScale = new[] { data.StartScale.X, data.StartScale.Y },
                    endScale = new[] { data.EndScale.X, data.EndScale.Y },
                    startColor = new[] { data.StartColor.X, data.StartColor.Y, data.StartColor.Z, data.StartColor.W },
                    endColor = new[] { data.EndColor.X, data.EndColor.Y, data.EndColor.Z, data.EndColor.W },
                    startGlow = data.StartGlow,
                    endGlow = data.EndGlow,
                    blendSource = data.BlendSource,
                    blendDest = data.BlendDest,
                    position = new[] { state.Position.X, state.Position.Y, state.Position.Z },
                    particles = counts.GetValueOrDefault(state.ObjectId),
                });
            }

            return rows;
        }

        /// <summary>Moves a live source without touching its particles; worn sources follow their avatar every frame.</summary>
        public void MoveEmitter(Guid objectId, Vector3 position, Quaternion rotation)
        {
            if (_emitters.TryGetValue(objectId, out var state) == true)
            {
                state.Position = position;
                state.ObjectRotation = rotation;
                if (state.SelfTargeted == true)
                {
                    // A source with no target object targets its own render position every frame
                    // (llviewerpartsource.cpp:187-190), so live particles follow the moving source
                    // instead of converging on where it used to be.
                    state.TargetPosition = position;
                    foreach (var particle in _particles)
                    {
                        if (particle.EmitterId == objectId)
                        {
                            particle.TargetPosition = position;
                        }
                    }
                }
            }
        }

        private static bool SystemsEqualIgnoringStartAge(WorldParticleSystem left, WorldParticleSystem right)
        {
            return (left with { StartAge = 0 }) == (right with { StartAge = 0 });
        }

        /// <summary>Advances one render frame. Wind is in region coordinates.</summary>
        public void Update(float deltaSeconds, Vector3 wind)
        {
            Update(deltaSeconds, wind, null, null);
        }

        /// <summary>Advances one frame, sampling the agent region wind at each particle's position.</summary>
        public void Update(float deltaSeconds, WorldWindField wind)
        {
            ArgumentNullException.ThrowIfNull(wind);
            Update(deltaSeconds, Vector3.Zero, wind, null);
        }

        /// <summary>The most particles at one time. Fewer than there are now lets the rest live out their time; 0 removes all.</summary>
        public int Limit
        {
            get => _limit;
            set
            {
                _limit = Math.Clamp(value, 0, OfficialMaximumParticles);
                if (_limit == 0 && _particles.Count > 0)
                {
                    foreach (var particle in _particles)
                    {
                        UnlinkRibbonParticle(particle);
                    }

                    _particles.Clear();
                }
            }
        }

        /// <summary>
        /// Advances one frame. Each particle samples the wind lattice of the region that owns its
        /// emitter (llviewerpartsim.cpp:347); sources from a region missing in
        /// <paramref name="regionWinds"/> fall back to the agent region's field.
        /// </summary>
        public void Update(float deltaSeconds, WorldWindField wind, IReadOnlyDictionary<ulong, WorldWindField>? regionWinds)
        {
            ArgumentNullException.ThrowIfNull(wind);
            Update(deltaSeconds, Vector3.Zero, wind, regionWinds);
        }

        private void Update(float deltaSeconds, Vector3 constantWind, WorldWindField? windField, IReadOnlyDictionary<ulong, WorldWindField>? regionWinds)
        {
            if (float.IsFinite(deltaSeconds) == false || deltaSeconds <= 0)
            {
                return;
            }

            var delta = MathF.Min(deltaSeconds, 0.25f);
            UpdateFairShare();
            foreach (var state in _emitters.Values)
            {
                state.Elapsed += delta;
            }

            _emitterSnapshot.Clear();
            _emitterSnapshot.AddRange(_emitters.Values);
            foreach (var state in _emitterSnapshot)
            {
                if (state.System.MaxAge > 0 && state.System.StartAge + state.Elapsed > state.System.MaxAge)
                {
                    _emitters.Remove(state.ObjectId);
                    continue;
                }

                EmitParticles(state, delta);
            }

            for (var index = _particles.Count - 1; index >= 0; index--)
            {
                var particle = _particles[index];
                if (AdvanceParticle(particle, delta, constantWind, windField, regionWinds) == false)
                {
                    UnlinkRibbonParticle(particle);
                    _particles[index] = _particles[^1];
                    _particles.RemoveAt(_particles.Count - 1);
                    if (_particlePool.Count < _limit)
                    {
                        _particlePool.Push(particle);
                    }
                }
            }

            UpdateAdaptiveRates();
        }

        /// <summary>
        /// LLViewerPartSim::updateSimulation's tail and updatePartBurstRate (llviewerpartsim.cpp:818-868):
        /// every 16 updates the distance throttle's reference rate doubles above 87.5% of the cap and
        /// halves below 50%, and the burst rate steers the estimated unthrottled count to 90% of the cap.
        /// </summary>
        private void UpdateAdaptiveRates()
        {
            if ((_updateFrame++ & 0xf) != 0)
            {
                return;
            }

            var count = _particles.Count;
            if (count > _limit * 0.875f && _adaptiveRate < 2f)
            {
                _adaptiveRate *= 2f;
            }
            else if (count < _limit * 0.5f && _adaptiveRate > 0.03125f)
            {
                _adaptiveRate *= 0.5f;
            }

            if (count >= OfficialMaximumParticles)
            {
                _burstRate = 0f;
            }
            else if (count > 0)
            {
                if (_burstRate > 0.0000001f)
                {
                    var totalParticles = count / _burstRate;
                    var newRate = Math.Clamp(0.9f * _limit / totalParticles, 0f, 1f);
                    var threshold = MathF.Min(0.1f * MathF.Max(newRate, _burstRate), 0.1f);
                    var deltaRate = Math.Clamp(newRate - _burstRate, -threshold, threshold);
                    _burstRate = Math.Clamp(_burstRate + 0.5f * deltaRate, 0f, 1f);
                }
                else
                {
                    _burstRate += 0.0000001f;
                }
            }
            else
            {
                _burstRate = MathF.Min(1f, _burstRate + 0.00125f);
            }
        }

        private void UnlinkRibbonParticle(Particle particle)
        {
            var parent = particle.RibbonParent;
            var child = particle.RibbonChild;
            if (parent is not null && ReferenceEquals(parent.RibbonChild, particle))
            {
                parent.RibbonChild = child;
            }
            if (child is not null && ReferenceEquals(child.RibbonParent, particle))
            {
                child.RibbonParent = parent;
            }
            if (_emitters.TryGetValue(particle.EmitterId, out var emitter) && ReferenceEquals(emitter.LastParticle, particle))
            {
                emitter.LastParticle = null;
            }
            particle.RibbonParent = null;
            particle.RibbonChild = null;
        }

        /// <summary>
        /// Builds billboard, beam and ribbon geometry as depth-sorted runs, farthest first: one batch per
        /// run of the same texture/blend key in the global far-to-near order.
        /// </summary>
        /// <param name="viewNormal">
        /// The frame's view direction written into every vertex normal; particles are lit head-on
        /// and the caller usually derives this from the camera pose. Zero falls back to world up so
        /// offline callers and tests still get finite geometry.
        /// </param>
        /// <param name="visible">The view the runs are drawn in; particles wholly outside it are left out. Null keeps them.</param>
        /// <param name="view">Measures what the particles cover, for <see cref="CoverLimit"/>. Null draws them all.</param>
        public IReadOnlyList<WorldParticleBatch> CaptureBatches(
            Vector3 cameraPositionRender,
            float maximumDistance,
            Vector3? viewNormal = null,
            bool instancedBillboards = false,
            WorldFrustum? visible = null,
            WorldParticleView? view = null)
        {
            var vertexNormal = viewNormal is { } provided && provided.LengthSquared() > 0.000001f
                ? Vector3.Normalize(provided)
                : Vector3.UnitY;
            if (_particles.Count == 0)
            {
                CaptureTimings = default;
                return Array.Empty<WorldParticleBatch>();
            }

            var collectStart = System.Diagnostics.Stopwatch.GetTimestamp();
            var maximumDistanceSquared = maximumDistance * maximumDistance;
            foreach (var group in _batchGroups.Values)
            {
                group.Clear();
            }
            // Consecutive particles usually come from the same emitter and share a batch key, so remember the
            // last key's group instead of hashing a Guid-keyed struct for every particle.
            var hasLastKey = false;
            var lastKey = default(ParticleBatchKey);
            List<ParticleDraw>? lastGroup = null;
            var outside = 0;
            var measuresCover = view is not null && float.IsFinite(_cover.Limit);
            if (measuresCover)
            {
                _cover.Begin(view!.Value);
            }

            foreach (var particle in _particles)
            {
                var position = SecondLifeCoordinates.ToRenderPosition(particle.Position);
                var distanceSquared = Vector3.DistanceSquared(position, cameraPositionRender);
                if (distanceSquared > maximumDistanceSquared)
                {
                    continue;
                }

                // llvopartgroup.cpp:326-347: particles beyond 5 m that cover less than 5 mm x 5 mm at
                // 1 m (scale.x * scale.y / dist^2 < 0.005^2) are not drawn. The official group area cap
                // (maxParticles * 0.02) compares the largest single particle area, which a packed
                // particle scale (< 8 m) cannot reach, so it has no counterpart here.
                if (distanceSquared > NearParticleDistanceSquared
                    && particle.Scale.X * particle.Scale.Y < MinimumParticleArea * distanceSquared)
                {
                    continue;
                }

                // A ribbon reaches to its neighbour, which may be in view when it is not
                if (visible is not null
                    && (particle.Flags & RibbonFlag) == 0
                    && visible.IntersectsSphere(position, 0.5f * particle.Scale.Length()) == false)
                {
                    outside++;
                    continue;
                }

                var color = particle.Color;
                var glow = particle.Glow;
                if (measuresCover
                    && (particle.Flags & (RibbonFlag | BeamFlag)) == 0
                    && particle.Source is { } source
                    && _cover.Add(source, particle.Rank, particle.BlendSource, particle.BlendDest, position, particle.Scale, ref color, ref glow) == false)
                {
                    continue;
                }

                var key = new ParticleBatchKey(particle.TextureId, particle.BlendSource, particle.BlendDest, (particle.Flags & 0x100) != 0);
                List<ParticleDraw>? group;
                if (hasLastKey == true && key == lastKey)
                {
                    group = lastGroup!;
                }
                else
                {
                    if (_batchGroups.TryGetValue(key, out group) == false)
                    {
                        group = [];
                        _batchGroups[key] = group;
                    }

                    hasLastKey = true;
                    lastKey = key;
                    lastGroup = group;
                }

                // Ribbon fields are only read by AddRibbon; plain billboards and beams skip the
                // parent transforms and emitter lookup entirely.
                Vector3 parentPosition;
                Vector3 ribbonAxis;
                Vector3 parentAxis;
                float parentScale;
                Vector4 parentColor;
                float parentGlow;
                if ((particle.Flags & RibbonFlag) != 0)
                {
                    parentPosition = particle.RibbonParent is { } parent
                        ? SecondLifeCoordinates.ToRenderPosition(parent.Position)
                        : SecondLifeCoordinates.ToRenderPosition(particle.SourcePosition);
                    ribbonAxis = SecondLifeCoordinates.ToRenderDirection(particle.RibbonAxis);
                    parentAxis = particle.RibbonParent is { } linkedParent
                        ? SecondLifeCoordinates.ToRenderDirection(linkedParent.RibbonAxis)
                        : _emitters.TryGetValue(particle.EmitterId, out var emitter)
                            ? SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitZ, emitter.ObjectRotation))
                            : ribbonAxis;
                    parentScale = particle.RibbonParent?.Scale.X ?? particle.StartScale.X;
                    parentColor = particle.RibbonParent?.Color ?? particle.StartColor;
                    parentGlow = particle.RibbonParent?.Glow ?? particle.StartGlow;
                }
                else
                {
                    parentPosition = Vector3.Zero;
                    ribbonAxis = Vector3.Zero;
                    parentAxis = Vector3.Zero;
                    parentScale = 0;
                    parentColor = Vector4.Zero;
                    parentGlow = 0;
                }

                group.Add(new ParticleDraw(
                    position,
                    distanceSquared,
                    color,
                    particle.Scale,
                    glow,
                    particle.Flags,
                    particle.Velocity,
                    particle.SourcePosition,
                    particle.TargetPosition,
                    parentPosition,
                    ribbonAxis,
                    parentAxis,
                    parentScale,
                    parentColor,
                    parentGlow));
            }

            LastOutsideView = outside;
            _orderedGroups.Clear();
            var total = 0;
            foreach (var pair in _batchGroups)
            {
                if (pair.Value.Count > 0)
                {
                    _orderedGroups.Add(pair);
                    total += pair.Value.Count;
                }
            }

            if (_orderedGroups.Count == 0)
            {
                CaptureTimings = new WorldParticleCaptureTimings(
                    System.Diagnostics.Stopwatch.GetElapsedTime(collectStart).TotalMilliseconds,
                    0,
                    0);
                return Array.Empty<WorldParticleBatch>();
            }

            var collectEnd = System.Diagnostics.Stopwatch.GetTimestamp();

            // One far-to-near order across every texture/blend key, like the official per-group face
            // sort (llvopartgroup.cpp:783-805); a new draw starts only where the key changes and the
            // particle cannot join its key's previous run without crossing a different run that it
            // overlaps on screen (P7). The view depth (along the camera axis) is the same metric the
            // viewport sorts every other alpha entry by, so runs interleave with world transparency.
            var viewDepth = viewNormal is { } normal && normal.LengthSquared() > 0.000001f;
            var forward = -vertexNormal;
            WorldTransparentSort.CreateBasis(forward, out var basisRight, out var basisUp);
            if (_sortKeys.Length < total)
            {
                _sortKeys = new float[Math.Max(total, _sortKeys.Length * 2)];
                _sortRefs = new int[_sortKeys.Length];
                _sortRuns = new int[_sortKeys.Length];
                _sortDepths = new float[_sortKeys.Length];
                _sortBounds = new WorldScreenBounds[_sortKeys.Length];
            }

            var item = 0;
            for (var group = 0; group < _orderedGroups.Count; group++)
            {
                var draws = CollectionsMarshal.AsSpan(_orderedGroups[group].Value);
                for (var index = 0; index < draws.Length; index++)
                {
                    _sortKeys[item] = viewDepth
                        ? -Vector3.Dot(draws[index].Position - cameraPositionRender, forward)
                        : -draws[index].DistanceSquared;
                    _sortRefs[item] = (group << 16) | index;
                    item++;
                }
            }

            _sortKeys.AsSpan(0, total).Sort(_sortRefs.AsSpan(0, total));
            var singleKey = _orderedGroups.Count == 1;
            for (var sorted = 0; sorted < total; sorted++)
            {
                var reference = _sortRefs[sorted];
                ref readonly var draw = ref CollectionsMarshal.AsSpan(_orderedGroups[reference >> 16].Value)[reference & 0xFFFF];
                _sortDepths[sorted] = viewDepth ? -_sortKeys[sorted] : MathF.Sqrt(draw.DistanceSquared);
                // One key has nothing to interleave with: only the depth span splits its runs.
                _sortBounds[sorted] = viewDepth && singleKey == false && (draw.Flags & RibbonFlag) == 0
                    ? WorldTransparentSort.ProjectSphere(
                        draw.Position,
                        0.5f * draw.Scale.Length(),
                        cameraPositionRender,
                        basisRight,
                        basisUp,
                        forward)
                    : WorldScreenBounds.Unbounded;
            }

            // Strict order first; when overlapping emitters of different keys alternate particle by
            // particle (one draw per change, as in the official face list) the slab within which
            // their relative order is ignored widens until the runs fit the draw budget. Degrading
            // evenly over depth keeps the nearest particles as correct as the farthest ones.
            // The search starts below what the last capture needed, so it also finds its way back.
            var runs = _runBuilder;
            var tolerance = LastRunOverlapTolerance > FirstRunOverlapTolerance ? LastRunOverlapTolerance * 0.5f : 0f;
            while (true)
            {
                runs.Reset();
                runs.OverlapTolerance = tolerance;
                // A pass that overshoots the budget is abandoned as soon as it does, so the widening
                // costs little more than the one full pass that fits.
                var lastPass = tolerance >= ParticleRunDepthSpan;
                var completed = true;
                for (var sorted = 0; sorted < total; sorted++)
                {
                    _sortRuns[sorted] = runs.Add(_sortRefs[sorted] >> 16, _sortBounds[sorted], _sortDepths[sorted]);
                    if (lastPass == false && runs.RunCount > ParticleRunTarget)
                    {
                        completed = false;
                        break;
                    }
                }

                if (completed)
                {
                    break;
                }

                tolerance = tolerance == 0f ? FirstRunOverlapTolerance : tolerance * 2f;
            }

            LastRunOverlapTolerance = tolerance;

            var runCount = runs.RunCount;
            while (_runCounts.Length < runCount)
            {
                Array.Resize(ref _runCounts, _runCounts.Length * 2);
                Array.Resize(ref _runSpecial, _runCounts.Length);
                Array.Resize(ref _runMinHeights, _runCounts.Length);
                Array.Resize(ref _runMaxHeights, _runCounts.Length);
                Array.Resize(ref _runGlowCounts, _runCounts.Length);
            }

            Array.Clear(_runCounts, 0, runCount);
            Array.Clear(_runSpecial, 0, runCount);
            Array.Clear(_runGlowCounts, 0, runCount);
            Array.Fill(_runMinHeights, float.PositiveInfinity, 0, runCount);
            Array.Fill(_runMaxHeights, float.NegativeInfinity, 0, runCount);
            for (var sorted = 0; sorted < total; sorted++)
            {
                var reference = _sortRefs[sorted];
                ref readonly var draw = ref CollectionsMarshal.AsSpan(_orderedGroups[reference >> 16].Value)[reference & 0xFFFF];
                var run = _sortRuns[sorted];
                _runCounts[run]++;
                if (HasGlow(in draw))
                {
                    _runGlowCounts[run]++;
                }

                _runSpecial[run] |= (draw.Flags & RibbonFlag) != 0;
                var extent = 0.5f * MathF.Max(draw.Scale.X, draw.Scale.Y);
                _runMinHeights[run] = MathF.Min(_runMinHeights[run], draw.Position.Y - extent);
                _runMaxHeights[run] = MathF.Max(_runMaxHeights[run], draw.Position.Y + extent);
            }

            var sortEnd = System.Diagnostics.Stopwatch.GetTimestamp();
            _batches.Clear();
            while (_runVertexPools.Count < runCount)
            {
                _runVertexPools.Add([]);
                _runInstancePools.Add([]);
                _runGlowVertexPools.Add([]);
                _runGlowInstancePools.Add([]);
            }

            for (var run = 0; run < runCount; run++)
            {
                // Beams and ribbons keep their dedicated CPU expansion; a run mixing them with plain
                // billboards uses the legacy vertex path for the whole run to preserve order.
                var useInstances = instancedBillboards && _runSpecial[run] == false;
                if (useInstances)
                {
                    if (_runInstancePools[run].Length < _runCounts[run])
                    {
                        _runInstancePools[run] = new WorldParticleInstance[Math.Max(_runCounts[run], _runInstancePools[run].Length * 2)];
                    }

                    if (_runGlowInstancePools[run].Length < _runGlowCounts[run])
                    {
                        _runGlowInstancePools[run] = new WorldParticleInstance[Math.Max(_runGlowCounts[run], _runGlowInstancePools[run].Length * 2)];
                    }
                }
                else
                {
                    if (_runVertexPools[run].Length < _runCounts[run] * 6)
                    {
                        _runVertexPools[run] = new WorldParticleVertex[Math.Max(_runCounts[run] * 6, _runVertexPools[run].Length * 2)];
                    }

                    if (_runGlowVertexPools[run].Length < _runGlowCounts[run] * 6)
                    {
                        _runGlowVertexPools[run] = new WorldParticleVertex[Math.Max(_runGlowCounts[run] * 6, _runGlowVertexPools[run].Length * 2)];
                    }
                }

                _runCounts[run] = 0;
                _runGlowCounts[run] = 0;
            }

            for (var sorted = 0; sorted < total; sorted++)
            {
                var reference = _sortRefs[sorted];
                ref readonly var draw = ref CollectionsMarshal.AsSpan(_orderedGroups[reference >> 16].Value)[reference & 0xFFFF];
                var run = _sortRuns[sorted];
                var slot = _runCounts[run]++;
                var glow = HasGlow(in draw);
                if (instancedBillboards && _runSpecial[run] == false)
                {
                    ref var instance = ref _runInstancePools[run][slot];
                    AddBillboardInstance(ref instance, in draw, cameraPositionRender);
                    if (glow)
                    {
                        // The emissive redraw carries glow in the colour alpha; RGB is unused.
                        _runGlowInstancePools[run][_runGlowCounts[run]++] = instance with
                        {
                            Color = new Vector4(0, 0, 0, Math.Clamp(draw.Glow, 0f, 1f)),
                        };
                    }
                }
                else
                {
                    var quad = _runVertexPools[run].AsSpan(slot * 6, 6);
                    AddBillboard(quad, in draw, cameraPositionRender, vertexNormal);
                    if (glow)
                    {
                        WriteGlowQuad(quad, _runGlowVertexPools[run].AsSpan(_runGlowCounts[run] * 6, 6), in draw);
                        _runGlowCounts[run]++;
                    }
                }
            }

            for (var run = 0; run < runCount; run++)
            {
                ref readonly var info = ref runs.GetRun(run);
                var key = _orderedGroups[info.Key].Key;
                var instanced = instancedBillboards && _runSpecial[run] == false;
                _batches.Add(new WorldParticleBatch(
                    key.TextureId,
                    key.BlendSource,
                    key.BlendDest,
                    instanced ? Array.Empty<WorldParticleVertex>() : _runVertexPools[run])
                {
                    Fullbright = key.Fullbright,
                    VertexCount = instanced ? 0 : _runCounts[run] * 6,
                    Instances = instanced ? _runInstancePools[run] : null,
                    InstanceCount = instanced ? _runCounts[run] : 0,
                    GlowVertices = instanced || _runGlowCounts[run] == 0 ? null : _runGlowVertexPools[run],
                    GlowVertexCount = instanced ? 0 : _runGlowCounts[run] * 6,
                    GlowInstances = instanced && _runGlowCounts[run] > 0 ? _runGlowInstancePools[run] : null,
                    GlowInstanceCount = instanced ? _runGlowCounts[run] : 0,
                    SortDepth = info.FirstDepth,
                    MinHeight = _runMinHeights[run],
                    MaxHeight = _runMaxHeights[run],
                });
            }

            var vertexEnd = System.Diagnostics.Stopwatch.GetTimestamp();
            CaptureTimings = new WorldParticleCaptureTimings(
                System.Diagnostics.Stopwatch.GetElapsedTime(collectStart, collectEnd).TotalMilliseconds,
                System.Diagnostics.Stopwatch.GetElapsedTime(collectEnd, sortEnd).TotalMilliseconds,
                System.Diagnostics.Stopwatch.GetElapsedTime(sortEnd, vertexEnd).TotalMilliseconds);
            return _batches;
        }

        /// <summary>
        /// The official glow is the colour-unchanged particle redrawn with the emissive shader, which
        /// adds <c>texture alpha * glow</c> to the glow buffer (llvopartgroup.cpp:613-644,
        /// lldrawpoolalpha.cpp:792-833). A particle contributes when its U8 glow, or a ribbon's parent
        /// glow, is non-zero.
        /// </summary>
        private static bool HasGlow(in ParticleDraw draw)
        {
            const float MinimumGlow = 0.5f / 255f;
            return draw.Glow >= MinimumGlow
                || ((draw.Flags & RibbonFlag) != 0 && draw.RibbonParentGlow >= MinimumGlow);
        }

        /// <summary>
        /// Copies one written quad into the emissive-redraw stream with glow in the colour alpha. Ribbon
        /// vertices 0, 1 and 3 belong to the parent segment end and carry the parent's glow.
        /// </summary>
        private static void WriteGlowQuad(ReadOnlySpan<WorldParticleVertex> quad, Span<WorldParticleVertex> glow, in ParticleDraw draw)
        {
            var own = new Vector4(0, 0, 0, Math.Clamp(draw.Glow, 0f, 1f));
            var parent = (draw.Flags & RibbonFlag) != 0
                ? new Vector4(0, 0, 0, Math.Clamp(draw.RibbonParentGlow, 0f, 1f))
                : own;
            for (var index = 0; index < 6; index++)
            {
                var isParentVertex = index is 0 or 1 or 3;
                glow[index] = quad[index] with { Color = isParentVertex ? parent : own };
            }
        }

        private static void AddBillboard(Span<WorldParticleVertex> vertices, in ParticleDraw draw, Vector3 cameraPosition, Vector3 viewNormal)
        {
            // Colour is unchanged by glow; glow reaches the glow buffer through the emissive redraw.
            // LL_PART_BEAM_MASK is declared but read nowhere (llpartdata.h:111), so beam particles are
            // ordinary billboards.
            var color = draw.Color;
            if ((draw.Flags & RibbonFlag) != 0)
            {
                AddRibbon(vertices, draw, color, cameraPosition, viewNormal);
                return;
            }

            ComputeBillboardAxes(in draw, cameraPosition, out var right, out var up);
            WriteQuad(vertices, draw.Position, right, up, draw.Scale.X * 0.5f, draw.Scale.Y * 0.5f, color, viewNormal);
        }

        private static void AddBillboardInstance(ref WorldParticleInstance instance, in ParticleDraw draw, Vector3 cameraPosition)
        {
            var color = draw.Color;
            ComputeBillboardAxes(in draw, cameraPosition, out var right, out var up);
            instance = new WorldParticleInstance(
                draw.Position,
                right * (draw.Scale.X * 0.5f),
                up * (draw.Scale.Y * 0.5f),
                color);
        }

        private static void ComputeBillboardAxes(in ParticleDraw draw, Vector3 cameraPosition, out Vector3 right, out Vector3 up)
        {
            var toCamera = cameraPosition - draw.Position;
            var forward = toCamera.LengthSquared() > 0.000001f ? Vector3.Normalize(toCamera) : Vector3.UnitZ;
            right = Vector3.Cross(s_renderUp, forward);
            up = Vector3.Cross(forward, right);
            if ((draw.Flags & FollowVelocityFlag) != 0
                && TryGetScreenDirection(SecondLifeCoordinates.ToRenderDirection(draw.Velocity), forward, out var velocityUp) == true)
            {
                up = velocityUp;
                right = Vector3.Cross(up, forward);
            }

            if (right.LengthSquared() < 0.000001f || up.LengthSquared() < 0.000001f)
            {
                right = Vector3.UnitX;
                up = Vector3.UnitY;
            }
            else
            {
                right = Vector3.Normalize(right);
                up = Vector3.Normalize(up);
            }
        }

        private static void AddRibbon(Span<WorldParticleVertex> vertices, in ParticleDraw draw, Vector4 color, Vector3 cameraPosition, Vector3 viewNormal)
        {
            var parentPosition = draw.RibbonParentPosition;
            var particleAxis = draw.RibbonAxis;
            var parentAxis = draw.RibbonParentAxis;
            if (particleAxis.LengthSquared() < 0.000001f || parentAxis.LengthSquared() < 0.000001f)
            {
                AddBillboardFallback(vertices, draw, color, cameraPosition, viewNormal);
                return;
            }

            particleAxis = Vector3.Normalize(particleAxis) * draw.Scale.X;
            parentAxis = Vector3.Normalize(parentAxis) * draw.RibbonParentScale;
            var parentColor = draw.RibbonParentColor;
            var currentPlus = draw.Position + particleAxis * 0.5f;
            var currentMinus = draw.Position - particleAxis * 0.5f;
            var parentPlus = parentPosition + parentAxis * 0.5f;
            var parentMinus = parentPosition - parentAxis * 0.5f;
            // Official quad (llvopartgroup.cpp:465-513,708-731): vertices parent+, parent-, current+,
            // current- with UVs (0,1), (0,0), (1,1), (1,0) and indices (0,1,2), (1,3,2), so both
            // triangles share the parent- / current+ diagonal and U runs along the ribbon.
            var parentPlusVertex = new WorldParticleVertex(parentPlus, viewNormal, new Vector2(0, 1), parentColor);
            var parentMinusVertex = new WorldParticleVertex(parentMinus, viewNormal, new Vector2(0, 0), parentColor);
            var currentPlusVertex = new WorldParticleVertex(currentPlus, viewNormal, new Vector2(1, 1), color);
            var currentMinusVertex = new WorldParticleVertex(currentMinus, viewNormal, new Vector2(1, 0), color);
            vertices[0] = parentPlusVertex;
            vertices[1] = parentMinusVertex;
            vertices[2] = currentPlusVertex;
            vertices[3] = parentMinusVertex;
            vertices[4] = currentMinusVertex;
            vertices[5] = currentPlusVertex;
        }

        private static void AddBillboardFallback(Span<WorldParticleVertex> vertices, in ParticleDraw draw, Vector4 color, Vector3 cameraPosition, Vector3 viewNormal)
        {
            var toCamera = cameraPosition - draw.Position;
            var forward = toCamera.LengthSquared() > 0.000001f ? Vector3.Normalize(toCamera) : Vector3.UnitZ;
            var right = Vector3.Cross(s_renderUp, forward);
            var up = Vector3.Cross(forward, right);
            if (right.LengthSquared() < 0.000001f || up.LengthSquared() < 0.000001f)
            {
                right = Vector3.UnitX;
                up = Vector3.UnitY;
            }
            else
            {
                right = Vector3.Normalize(right);
                up = Vector3.Normalize(up);
            }
            WriteQuad(vertices, draw.Position, right, up, draw.Scale.X * 0.5f, draw.Scale.Y * 0.5f, color, viewNormal);
        }

        private static bool TryGetScreenDirection(Vector3 direction, Vector3 forward, out Vector3 projected)
        {
            projected = direction - forward * Vector3.Dot(direction, forward);
            if (projected.LengthSquared() < 0.000001f)
            {
                return false;
            }

            projected = Vector3.Normalize(projected);
            return true;
        }

        private static void WriteQuad(
            Span<WorldParticleVertex> vertices,
            Vector3 center,
            Vector3 right,
            Vector3 up,
            float halfWidth,
            float halfHeight,
            Vector4 color,
            Vector3 normal)
        {
            var bottomLeft = center - right * halfWidth - up * halfHeight;
            var bottomRight = center + right * halfWidth - up * halfHeight;
            var topRight = center + right * halfWidth + up * halfHeight;
            var topLeft = center - right * halfWidth + up * halfHeight;
            vertices[0] = new WorldParticleVertex(bottomLeft, normal, new Vector2(0, 0), color);
            vertices[1] = new WorldParticleVertex(bottomRight, normal, new Vector2(1, 0), color);
            vertices[2] = new WorldParticleVertex(topRight, normal, new Vector2(1, 1), color);
            vertices[3] = new WorldParticleVertex(bottomLeft, normal, new Vector2(0, 0), color);
            vertices[4] = new WorldParticleVertex(topRight, normal, new Vector2(1, 1), color);
            vertices[5] = new WorldParticleVertex(topLeft, normal, new Vector2(0, 1), color);
        }

        /// <summary>
        /// Source-side throttles (llviewerpartsource.cpp:243-300): false when nothing of the source could be seen from here,
        /// otherwise the share of its particles to leave out. Without a viewer pose (offline callers and tests) nothing is throttled.
        /// </summary>
        private bool TryGetDistanceLimit(EmitterState state, out float limitedRate)
        {
            limitedRate = 0f;
            if (_pixelMeterRatio <= 0f)
            {
                return true;
            }

            var particleData = state.System.Particle;
            var start = particleData.StartScale;
            var end = particleData.EndScale;
            var maximumShortSide = MathF.Max(
                MathF.Max(MathF.Min(start.X, start.Y), MathF.Min(end.X, end.Y)),
                MathF.Min((start.X + end.X) / 2f, (start.Y + end.Y) / 2f));
            // The distance at which a particle's short side still covers a pixel; under a
            // quarter metre the source is useless (sub-pixel even up close) and emits nothing.
            var maximumDistance = maximumShortSide * _pixelMeterRatio;
            if (maximumDistance < 0.25f)
            {
                return false;
            }

            var distance = Vector3.Distance(SecondLifeCoordinates.ToRenderPosition(state.Position), _viewerPositionRender);
            if (distance - maximumDistance <= 0f)
            {
                return true;
            }

            var referenceRate = MathF.Min(_adaptiveRate, 1f);
            if ((distance - maximumDistance) * referenceRate > particleData.MaxAge - 0.2f)
            {
                return false;
            }

            limitedRate = (distance - maximumDistance) * referenceRate / MathF.Max(particleData.MaxAge, 0.0001f);
            return true;
        }

        private float BurstInterval(WorldParticleSystem system)
        {
            var interval = MathF.Max(0.01f, system.BurstRate);
            return system.TextureId == WorldCloudParticleTexture.Id ? interval / CloudShare : interval;
        }

        /// <summary>How many particles of a source would be alive at a time, with the distance throttle and no other.</summary>
        private float ExpectedParticles(WorldParticleSystem system, float limitedRate)
        {
            var burstsAlive = 1f + (MathF.Max(0f, system.Particle.MaxAge) / BurstInterval(system));
            return MathF.Max(1f, burstsAlive * system.BurstPartCount * (1f - Math.Clamp(limitedRate, 0f, 1f)));
        }

        /// <summary>
        /// Finds how many particles each source may keep for all to fit the limit: sources with fewer keep all of theirs, and
        /// what they leave goes to the larger ones.
        /// </summary>
        private void UpdateFairShare()
        {
            if (SharesFairly == false || ((_updateFrame & 0xf) != 0 && _fairShareEmitters == _emitters.Count))
            {
                return;
            }

            // The expectation is on the high side (sources pause, bursts are lost to slow frames): go by what is really alive
            if ((_updateFrame & 0xf) == 0 && float.IsFinite(_fairShare))
            {
                var reached = _limit * FairShareFill / MathF.Max(1f, _particles.Count);
                _fairShareCorrection = Math.Clamp(_fairShareCorrection * Math.Clamp(reached, 0.95f, 1.05f), 1f, 2.5f);
            }

            _fairShareEmitters = _emitters.Count;
            _fairShareScratch.Clear();
            foreach (var state in _emitters.Values)
            {
                if (TryGetDistanceLimit(state, out var limitedRate))
                {
                    _fairShareScratch.Add(ExpectedParticles(state.System, limitedRate));
                }
            }

            _fairShare = FindFairShare(_fairShareScratch, _limit * FairShareFill * _fairShareCorrection);
        }

        internal static float FindFairShare(List<float> wanted, float available)
        {
            wanted.Sort();
            for (var index = 0; index < wanted.Count; index++)
            {
                var share = available / (wanted.Count - index);
                if (wanted[index] > share)
                {
                    return share;
                }

                available -= wanted[index];
            }

            return float.PositiveInfinity;
        }

        private void EmitParticles(EmitterState state, float delta)
        {
            var system = state.System;
            var particleData = system.Particle;
            var firstBurst = state.TotalBursts == 0;
            var updateTime = state.Elapsed - state.LastBurstTime;
            var burstRate = BurstInterval(system);
            var bursts = firstBurst ? 1 : 0;
            while (updateTime >= burstRate && bursts < MaximumBurstsPerUpdate)
            {
                bursts++;
                updateTime -= burstRate;
            }

            if (bursts == 0)
            {
                return;
            }

            if (system.AngularVelocity.LengthSquared() > 0.000001f)
            {
                var angle = system.AngularVelocity.Length() * delta;
                state.Spin = Quaternion.Normalize(state.Spin * Quaternion.CreateFromAxisAngle(Vector3.Normalize(system.AngularVelocity), angle));
            }

            state.LastBurstTime = state.Elapsed;
            state.TotalBursts += bursts;
            // LLViewerPartSourceScript copies mPartAccel unconditionally (llviewerpartsource.cpp:349);
            // LL_PART_SRC_OBJ_REL_MASK is declared but never applied to the acceleration.
            var acceleration = system.Acceleration;
            if (TryGetDistanceLimit(state, out var limitedRate) == false)
            {
                return;
            }

            // Each particle of a burst is skipped when rand < max(1 - burstRate, limitedRate); only
            // draw a random number when that threshold can skip, so unthrottled sources stay
            // deterministic for recorded tests.
            var skipThreshold = SharesFairly
                ? 1f - ((1f - limitedRate) * MathF.Min(1f, _fairShare / ExpectedParticles(system, limitedRate)))
                : MathF.Max(1f - _burstRate, limitedRate);
            for (var burst = 0; burst < bursts; burst++)
            {
                for (var index = 0; index < system.BurstPartCount; index++)
                {
                    if (_particles.Count >= _limit)
                    {
                        return;
                    }

                    if (skipThreshold > 0f)
                    {
                        var random = state.Random;
                        var roll = random.NextFloat();
                        state.Random = random;
                        if (roll < skipThreshold)
                        {
                            continue;
                        }
                    }

                    var particle = CreateParticle(state, acceleration);
                    if ((particle.Flags & RibbonFlag) != 0)
                    {
                        if (state.LastParticle is { } previous)
                        {
                            previous.RibbonParent = particle;
                            particle.RibbonChild = previous;
                        }
                        state.LastParticle = particle;
                    }
                    _particles.Add(particle);
                }
            }
        }

        private Particle CreateParticle(EmitterState state, Vector3 acceleration)
        {
            var system = state.System;
            var data = system.Particle;
            var random = state.Random;
            var sourcePosition = state.Position;
            var position = sourcePosition;
            var velocity = Vector3.Zero;
            var burstRadius = data.FollowsSource == true || data.TargetsLinear == true ? 0 : system.BurstRadius;
            // LLViewerPartSourceScript checks DROP before EXPLODE, so a source carrying both flags emits in place.
            if (system.EmitsDrop == false && system.EmitsExplosion == true)
            {
                var direction = NextDirection(ref random);
                position += direction * burstRadius;
                velocity = direction * NextRange(ref random, system.BurstSpeedMinimum, system.BurstSpeedMaximum);
            }
            else if (system.EmitsDrop == false && (system.EmitsAngle == true || system.EmitsCone == true))
            {
                var direction = Vector3.UnitZ;
                var innerAngle = system.InnerAngle;
                var outerAngle = system.OuterAngle;
                var angle = innerAngle + random.NextFloat() * (outerAngle - innerAngle);
                if (random.NextFloat() < 0.5f)
                {
                    angle = -angle;
                }

                direction = Vector3.Transform(direction, Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle));
                if (system.EmitsCone == true)
                {
                    direction = Vector3.Transform(direction, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, random.NextFloat() * MathF.Tau));
                }

                if (system.UsesNewAngle == false)
                {
                    direction = Vector3.Transform(direction, Quaternion.CreateFromAxisAngle(Vector3.UnitX, outerAngle));
                }

                direction = Vector3.Transform(direction, state.ObjectRotation);
                direction = Vector3.Transform(direction, state.Spin);
                position += direction * burstRadius;
                velocity = direction * NextRange(ref random, system.BurstSpeedMinimum, system.BurstSpeedMaximum);
            }

            state.Random = random;
            var particle = _particlePool.TryPop(out var pooled) ? pooled : new Particle();
            particle.Reset(
                system,
                data,
                state,
                sourcePosition,
                position,
                velocity,
                acceleration);
            return particle;
        }

        private bool AdvanceParticle(
            Particle particle,
            float delta,
            Vector3 constantWind,
            WorldWindField? windField,
            IReadOnlyDictionary<ulong, WorldWindField>? regionWinds)
        {
            particle.Age += delta;
            if (particle.Age > particle.MaxAge)
            {
                return false;
            }

            if (_emitters.TryGetValue(particle.EmitterId, out var emitter) == true)
            {
                particle.SourcePosition = emitter.Position;
                particle.TargetPosition = emitter.TargetPosition;
            }

            if ((particle.Flags & 0x10) != 0)
            {
                particle.Position = particle.SourcePosition + particle.PositionOffset;
            }

            if ((particle.Flags & 0x08) != 0)
            {
                // The owning region's lattice wins; a missing entry uses the agent region field.
                var field = windField;
                if (regionWinds is not null
                    && particle.RegionHandle != 0
                    && regionWinds.TryGetValue(particle.RegionHandle, out var regionWind))
                {
                    field = regionWind;
                }

                var wind = field is not null ? field.VelocityAt(particle.Position) : constantWind;
                particle.Velocity *= 1 - 0.1f * delta;
                particle.Velocity += 0.1f * delta * wind;
            }

            if ((particle.Flags & 0x40) != 0)
            {
                var remaining = MathF.Max(particle.MaxAge - particle.Age, 0.001f);
                var step = Math.Clamp(delta / remaining, 0, 0.1f) * 5;
                var desired = (particle.TargetPosition - particle.Position) / remaining;
                particle.Velocity = particle.Velocity * (1 - step) + desired * step;
            }

            var fraction = Math.Clamp(particle.Age / particle.MaxAge, 0, 1);
            if ((particle.Flags & 0x80) != 0)
            {
                var deltaPosition = particle.TargetPosition - particle.SourcePosition;
                particle.Position = particle.SourcePosition + fraction * deltaPosition;
                particle.Velocity = deltaPosition;
            }
            else
            {
                particle.Position += delta * particle.Velocity;
                particle.Position += 0.5f * delta * delta * particle.Acceleration;
                particle.Velocity += particle.Acceleration * delta;
            }

            if ((particle.Flags & 0x04) != 0)
            {
                var height = particle.Position.Z - particle.SourcePosition.Z;
                if (height < 0)
                {
                    particle.Position = particle.Position with { Z = particle.Position.Z - 2 * height };
                    particle.Velocity = particle.Velocity with { Z = particle.Velocity.Z * -0.75f };
                }
            }

            if ((particle.Flags & 0x10) != 0)
            {
                particle.PositionOffset = particle.Position - particle.SourcePosition;
            }

            if ((particle.Flags & 0x01) != 0)
            {
                particle.Color = Vector4.Lerp(particle.StartColor, particle.EndColor, fraction);
            }

            if ((particle.Flags & 0x02) != 0)
            {
                particle.Scale = Vector2.Lerp(particle.StartScale, particle.EndScale, fraction);
            }

            particle.Glow = particle.StartGlow + (particle.EndGlow - particle.StartGlow) * fraction;
            return float.IsFinite(particle.Position.X) && float.IsFinite(particle.Position.Y) && float.IsFinite(particle.Position.Z);
        }

        private static Vector3 NextDirection(ref ParticleRandom random)
        {
            for (var attempt = 0; attempt < 16; attempt++)
            {
                var candidate = new Vector3(
                    random.NextFloat() * 2 - 1,
                    random.NextFloat() * 2 - 1,
                    random.NextFloat() * 2 - 1);
                var lengthSquared = candidate.LengthSquared();
                if (lengthSquared <= 1 && lengthSquared >= 0.01f)
                {
                    return Vector3.Normalize(candidate);
                }
            }

            return Vector3.UnitZ;
        }

        private static float NextRange(ref ParticleRandom random, float minimum, float maximum)
        {
            return minimum + random.NextFloat() * (maximum - minimum);
        }

        private sealed class EmitterState
        {
            public EmitterState(WorldParticleEmitter emitter, long sequence)
            {
                ObjectId = emitter.ObjectId;
                Position = emitter.Position;
                ObjectRotation = emitter.Rotation;
                Spin = Quaternion.Identity;
                TargetPosition = emitter.TargetPosition;
                OwnerId = emitter.OwnerId;
                // With no target object the official simulator targets the source object's render
                // position every frame (llviewerpartsource.cpp:187-190), so a moving source's
                // particles keep converging on it.
                SelfTargeted = Vector3.DistanceSquared(emitter.TargetPosition, emitter.Position) < 0.0001f;
                System = emitter.System;
                RegionHandle = emitter.RegionHandle;
                Random = new ParticleRandom(unchecked((ulong)emitter.System.Crc * 0x9E3779B97F4A7C15UL) ^ (ulong)sequence);
            }

            public Guid ObjectId { get; }

            public ulong RegionHandle { get; }

            public WorldParticleSystem System { get; set; }

            public Vector3 Position { get; set; }

            public Quaternion ObjectRotation { get; set; }

            public Quaternion Spin { get; set; }

            public Vector3 TargetPosition { get; set; }

            /// <summary>The source's owner, for the particle pick's Block Particle Owner.</summary>
            public Guid OwnerId { get; set; }

            /// <summary>True when the source targets itself, so its target follows the source.</summary>
            public bool SelfTargeted { get; }

            public float Elapsed { get; set; }

            public float LastBurstTime { get; set; }

            public int TotalBursts { get; set; }

            public ParticleRandom Random { get; set; }

            public Particle? LastParticle { get; set; }

            public WorldParticleCover.Source Cover { get; } = new();
        }

        private sealed class Particle
        {
            public Guid TextureId { get; set; }

            public Guid EmitterId { get; set; }

            public WorldParticleCover.Source? Source { get; set; }

            /// <summary>Where it stands among those of its source, for <see cref="WorldParticleCover"/>.</summary>
            public float Rank { get; set; }

            /// <summary>The emitter's simulator, selecting the wind lattice used during the wind flag.</summary>
            public ulong RegionHandle { get; set; }

            public Vector3 SourcePosition { get; set; }

            public Vector3 TargetPosition { get; set; }

            public Vector3 Position { get; set; }

            public Vector3 PositionOffset { get; set; }

            public Vector3 Velocity { get; set; }

            public Vector3 Acceleration { get; set; }

            public uint Flags { get; set; }

            public float Age { get; set; }

            public float MaxAge { get; set; }

            public Vector4 StartColor { get; set; }

            public Vector4 EndColor { get; set; }

            public Vector2 StartScale { get; set; }

            public Vector2 EndScale { get; set; }

            public float StartGlow { get; set; }

            public float EndGlow { get; set; }

            public byte BlendSource { get; set; }

            public byte BlendDest { get; set; }

            public Vector4 Color { get; set; }

            public Vector2 Scale { get; set; }

            public float Glow { get; set; }

            public Vector3 RibbonAxis { get; set; }

            public Particle? RibbonParent { get; set; }

            public Particle? RibbonChild { get; set; }

            /// <summary>(Re)initializes every field for a newly emitted particle, so pooled instances carry no state over.</summary>
            public void Reset(
                WorldParticleSystem system,
                WorldParticleData data,
                EmitterState state,
                Vector3 sourcePosition,
                Vector3 position,
                Vector3 velocity,
                Vector3 acceleration)
            {
                TextureId = system.TextureId;
                EmitterId = state.ObjectId;
                Source = state.Cover;
                Rank = state.Cover.NextRank();
                RegionHandle = state.RegionHandle;
                SourcePosition = sourcePosition;
                TargetPosition = state.TargetPosition;
                Position = position;
                PositionOffset = Vector3.Zero;
                Velocity = velocity;
                Acceleration = acceleration;
                Flags = data.Flags;
                Age = 0;
                MaxAge = MathF.Max(data.MaxAge, 0.01f);
                StartColor = data.StartColor;
                EndColor = data.EndColor;
                StartScale = data.StartScale;
                EndScale = data.EndScale;
                StartGlow = data.StartGlow;
                EndGlow = data.EndGlow;
                BlendSource = data.BlendSource;
                BlendDest = data.BlendDest;
                Color = data.StartColor;
                Scale = data.StartScale;
                Glow = data.StartGlow;
                RibbonAxis = Vector3.Transform(Vector3.UnitZ, state.ObjectRotation);
                RibbonParent = null;
                RibbonChild = null;
            }
        }

        private readonly record struct ParticleDraw(
            Vector3 Position,
            float DistanceSquared,
            Vector4 Color,
            Vector2 Scale,
            float Glow,
            uint Flags,
            Vector3 Velocity,
            Vector3 SourcePosition,
            Vector3 TargetPosition,
            Vector3 RibbonParentPosition,
            Vector3 RibbonAxis,
            Vector3 RibbonParentAxis,
            float RibbonParentScale,
            Vector4 RibbonParentColor,
            float RibbonParentGlow);

        private readonly record struct ParticleBatchKey(Guid TextureId, byte BlendSource, byte BlendDest, bool Fullbright);

        /// <summary>A small deterministic xorshift generator, so recorded particle tests do not depend on Random.</summary>
        private struct ParticleRandom(ulong seed)
        {
            private ulong _state = seed == 0 ? 0x2545F4914F6CDD1DUL : seed;

            public float NextFloat()
            {
                _state ^= _state << 13;
                _state ^= _state >> 7;
                _state ^= _state << 17;
                return (_state >> 40) * (1f / (1 << 24));
            }
        }
    }
}
