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
    }

    /// <summary>A scripted local point light in render coordinates with intensity folded into the colour.</summary>
    public readonly record struct WorldPointLight(Vector3 Position, Vector3 Color, float Radius, float Cutoff, float Falloff);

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

        public bool UsesInstancing => Instances is not null;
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
        private const int MaximumParticles = 4096;
        private const int MaximumBurstsPerUpdate = 8;
        private const uint FollowVelocityFlag = 0x20;
        private const uint BeamFlag = 0x200;
        private const uint RibbonFlag = 0x400;
        private static readonly Vector3 s_renderUp = Vector3.UnitY;

        private readonly Dictionary<Guid, EmitterState> _emitters = [];
        private readonly List<Particle> _particles = [];
        // Expired particles, reused by CreateParticle (every field is reassigned) so a steady particle
        // scene does not allocate a ~250-byte object per spawned particle. Bounded by MaximumParticles.
        private readonly Stack<Particle> _particlePool = new();
        // Emitter snapshot for Update: emitters can expire mid-frame, so the loop iterates a copy
        // instead of the live dictionary. Reused so a busy particle scene does not allocate one
        // array of emitters every frame.
        private readonly List<EmitterState> _emitterSnapshot = [];
        // Per-frame capture scratch. Reused across frames so a 60 FPS crowd does not allocate a fresh
        // grouping dictionary, sort array and vertex buffer for every particle frame.
        private readonly Dictionary<ParticleBatchKey, List<ParticleDraw>> _batchGroups = [];
        private readonly Dictionary<ParticleBatchKey, float> _batchMaxDistances = [];
        private readonly Dictionary<ParticleBatchKey, WorldParticleVertex[]> _batchVertexPools = [];
        private readonly Dictionary<ParticleBatchKey, WorldParticleInstance[]> _batchInstancePools = [];
        private readonly Dictionary<ParticleBatchKey, int[]> _batchIndexPools = [];
        // Negated distances sorted alongside the draw indices (primitive-key sort: no comparison delegate,
        // no per-frame closure, and no 144-byte ParticleDraw copies per comparison).
        private float[] _sortKeys = [];
        private readonly List<KeyValuePair<ParticleBatchKey, List<ParticleDraw>>> _orderedGroups = [];
        private readonly List<WorldParticleBatch> _batches = [];
        private readonly Comparison<KeyValuePair<ParticleBatchKey, List<ParticleDraw>>> _compareGroupDistance;
        private long _generation = -1;
        private long _sequence;

        public WorldParticleSimulator()
        {
            // Cached once so particle capture does not allocate a closure delegate every frame.
            _compareGroupDistance = CompareGroupDistance;
        }

        private int CompareGroupDistance(
            KeyValuePair<ParticleBatchKey, List<ParticleDraw>> left,
            KeyValuePair<ParticleBatchKey, List<ParticleDraw>> right)
        {
            return _batchMaxDistances[right.Key].CompareTo(_batchMaxDistances[left.Key]);
        }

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
                    if (_particlePool.Count < MaximumParticles)
                    {
                        _particlePool.Push(particle);
                    }
                }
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

        /// <summary>Builds billboard, beam and ribbon geometry grouped by texture/blend, farthest first.</summary>
        /// <param name="viewNormal">
        /// The frame's view direction written into every vertex normal; particles are lit head-on
        /// and the caller usually derives this from the camera pose. Zero falls back to world up so
        /// offline callers and tests still get finite geometry.
        /// </param>
        public IReadOnlyList<WorldParticleBatch> CaptureBatches(
            Vector3 cameraPositionRender,
            float maximumDistance,
            Vector3? viewNormal = null,
            bool instancedBillboards = false)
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
            _batchMaxDistances.Clear();
            // Consecutive particles usually come from the same emitter and share a batch key, so remember the
            // last key's group instead of hashing a Guid-keyed struct for every particle.
            var hasLastKey = false;
            var lastKey = default(ParticleBatchKey);
            List<ParticleDraw>? lastGroup = null;
            foreach (var particle in _particles)
            {
                var position = SecondLifeCoordinates.ToRenderPosition(particle.Position);
                var distanceSquared = Vector3.DistanceSquared(position, cameraPositionRender);
                if (distanceSquared > maximumDistanceSquared)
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
                    particle.Color,
                    particle.Scale,
                    particle.Glow,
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

            _orderedGroups.Clear();
            foreach (var pair in _batchGroups)
            {
                if (pair.Value.Count > 0)
                {
                    _orderedGroups.Add(pair);
                    var maximum = 0f;
                    foreach (ref readonly var draw in CollectionsMarshal.AsSpan(pair.Value))
                    {
                        maximum = MathF.Max(maximum, draw.DistanceSquared);
                    }

                    _batchMaxDistances[pair.Key] = maximum;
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
            _orderedGroups.Sort(_compareGroupDistance);
            var sortEnd = System.Diagnostics.Stopwatch.GetTimestamp();
            _batches.Clear();
            foreach (var (key, drawList) in _orderedGroups)
            {
                // Sort small indices instead of the 144-byte ParticleDraw values, keyed by the negated
                // distance (farthest first) so the sort compares primitive floats only.
                var draws = CollectionsMarshal.AsSpan(drawList);
                if (_batchIndexPools.TryGetValue(key, out var indices) == false || indices.Length < draws.Length)
                {
                    indices = new int[Math.Max(draws.Length, (indices?.Length ?? 0) * 2)];
                    _batchIndexPools[key] = indices;
                }

                if (_sortKeys.Length < draws.Length)
                {
                    _sortKeys = new float[Math.Max(draws.Length, _sortKeys.Length * 2)];
                }

                for (var index = 0; index < draws.Length; index++)
                {
                    indices[index] = index;
                    _sortKeys[index] = -draws[index].DistanceSquared;
                }

                _sortKeys.AsSpan(0, draws.Length).Sort(indices.AsSpan(0, draws.Length));
                var useInstances = instancedBillboards;
                if (useInstances == true)
                {
                    // Beams and ribbons keep their dedicated CPU expansion; a batch mixing them
                    // with plain billboards falls back to the legacy vertex path to preserve order.
                    foreach (ref readonly var draw in draws)
                    {
                        if ((draw.Flags & (BeamFlag | RibbonFlag)) != 0)
                        {
                            useInstances = false;
                            break;
                        }
                    }
                }

                if (useInstances == true)
                {
                    var requiredInstances = draws.Length;
                    if (_batchInstancePools.TryGetValue(key, out var instances) == false
                        || instances.Length < requiredInstances)
                    {
                        instances = new WorldParticleInstance[Math.Max(requiredInstances, (instances?.Length ?? 0) * 2)];
                        _batchInstancePools[key] = instances;
                    }

                    var instanceSpan = instances.AsSpan(0, requiredInstances);
                    for (var index = 0; index < draws.Length; index++)
                    {
                        AddBillboardInstance(ref instanceSpan[index], in draws[indices[index]], cameraPositionRender);
                    }

                    _batches.Add(new WorldParticleBatch(key.TextureId, key.BlendSource, key.BlendDest, Array.Empty<WorldParticleVertex>())
                    {
                        Fullbright = key.Fullbright,
                        VertexCount = 0,
                        Instances = instances,
                        InstanceCount = requiredInstances,
                    });
                    continue;
                }

                var requiredVertices = draws.Length * 6;
                if (_batchVertexPools.TryGetValue(key, out var vertices) == false
                    || vertices.Length < requiredVertices)
                {
                    vertices = new WorldParticleVertex[Math.Max(requiredVertices, (vertices?.Length ?? 0) * 2)];
                    _batchVertexPools[key] = vertices;
                }

                var vertexSpan = vertices.AsSpan(0, requiredVertices);
                for (var index = 0; index < draws.Length; index++)
                {
                    AddBillboard(vertexSpan.Slice(index * 6, 6), in draws[indices[index]], cameraPositionRender, vertexNormal);
                }

                _batches.Add(new WorldParticleBatch(key.TextureId, key.BlendSource, key.BlendDest, vertices)
                {
                    Fullbright = key.Fullbright,
                    VertexCount = requiredVertices,
                });
            }

            var vertexEnd = System.Diagnostics.Stopwatch.GetTimestamp();
            CaptureTimings = new WorldParticleCaptureTimings(
                System.Diagnostics.Stopwatch.GetElapsedTime(collectStart, collectEnd).TotalMilliseconds,
                System.Diagnostics.Stopwatch.GetElapsedTime(collectEnd, sortEnd).TotalMilliseconds,
                System.Diagnostics.Stopwatch.GetElapsedTime(sortEnd, vertexEnd).TotalMilliseconds);
            return _batches;
        }

        private static void AddBillboard(Span<WorldParticleVertex> vertices, in ParticleDraw draw, Vector3 cameraPosition, Vector3 viewNormal)
        {
            var color = draw.Color;
            var glow = Math.Clamp(draw.Glow, 0, 1);
            var rgb = color with { W = 1 } * (1 + glow * 2);
            color = new Vector4(rgb.X, rgb.Y, rgb.Z, color.W);
            if ((draw.Flags & BeamFlag) != 0 && TryAddBeam(vertices, draw, cameraPosition, color, viewNormal) == true)
            {
                return;
            }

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
            var glow = Math.Clamp(draw.Glow, 0, 1);
            var rgb = color with { W = 1 } * (1 + glow * 2);
            color = new Vector4(rgb.X, rgb.Y, rgb.Z, color.W);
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
            var parentRgb = parentColor with { W = 1 } * (1 + Math.Clamp(draw.RibbonParentGlow, 0, 1) * 2);
            parentColor = new Vector4(parentRgb.X, parentRgb.Y, parentRgb.Z, parentColor.W);
            var currentPlus = draw.Position + particleAxis * 0.5f;
            var currentMinus = draw.Position - particleAxis * 0.5f;
            var parentPlus = parentPosition + parentAxis * 0.5f;
            var parentMinus = parentPosition - parentAxis * 0.5f;
            vertices[0] = new WorldParticleVertex(parentPlus, viewNormal, new Vector2(0, 0), parentColor);
            vertices[1] = new WorldParticleVertex(parentMinus, viewNormal, new Vector2(1, 0), parentColor);
            vertices[2] = new WorldParticleVertex(currentPlus, viewNormal, new Vector2(0, 1), color);
            vertices[3] = new WorldParticleVertex(parentPlus, viewNormal, new Vector2(0, 0), parentColor);
            vertices[4] = new WorldParticleVertex(currentPlus, viewNormal, new Vector2(0, 1), color);
            vertices[5] = new WorldParticleVertex(currentMinus, viewNormal, new Vector2(1, 1), color);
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

        private static bool TryAddBeam(Span<WorldParticleVertex> vertices, in ParticleDraw draw, Vector3 cameraPosition, Vector4 color, Vector3 viewNormal)
        {
            var start = SecondLifeCoordinates.ToRenderPosition(draw.SourcePosition);
            var end = SecondLifeCoordinates.ToRenderPosition(draw.TargetPosition);
            var axis = end - start;
            var length = axis.Length();
            if (length < 0.0001f)
            {
                return false;
            }

            var center = (start + end) * 0.5f;
            var toCamera = cameraPosition - center;
            var forward = toCamera.LengthSquared() > 0.000001f ? Vector3.Normalize(toCamera) : Vector3.UnitZ;
            if (TryGetScreenDirection(axis, forward, out var up) == false)
            {
                return false;
            }

            var right = Vector3.Cross(up, forward);
            if (right.LengthSquared() < 0.000001f)
            {
                return false;
            }

            right = Vector3.Normalize(right);
            WriteQuad(vertices, center, right, up, MathF.Max(draw.Scale.X, 0.001f) * 0.5f, length * 0.5f, color, viewNormal);
            return true;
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

        private void EmitParticles(EmitterState state, float delta)
        {
            var system = state.System;
            var particleData = system.Particle;
            var firstBurst = state.TotalBursts == 0;
            var updateTime = state.Elapsed - state.LastBurstTime;
            var burstRate = MathF.Max(0.01f, system.BurstRate);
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
            var acceleration = system.Acceleration;
            if (system.IsObjectRelative == true)
            {
                acceleration = Vector3.Transform(acceleration, state.ObjectRotation);
            }

            for (var burst = 0; burst < bursts; burst++)
            {
                for (var index = 0; index < system.BurstPartCount; index++)
                {
                    if (_particles.Count >= MaximumParticles)
                    {
                        return;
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
        }

        private sealed class Particle
        {
            public Guid TextureId { get; set; }

            public Guid EmitterId { get; set; }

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
