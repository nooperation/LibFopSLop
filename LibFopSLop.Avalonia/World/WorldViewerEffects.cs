using System.Diagnostics;
using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>The LLHUDObject type ordinals the simulator packs into ViewerEffect's Type byte.</summary>
    public static class WorldViewerEffectKinds
    {
        public const byte Beam = 7;
        public const byte Point = 9;
        public const byte Sphere = 11;
        public const byte Spiral = 12;
        public const byte Edit = 13;

        /// <summary>The types rendered through LLHUDEffectSpiral / LLViewerPartSource*.</summary>
        public static bool IsSpiralFamily(byte type)
        {
            return type is Beam or Point or Sphere or Spiral or Edit;
        }
    }

    /// <summary>
    /// One received viewer effect in the agent region's scene frame. Positions of source and target
    /// objects are re-resolved every frame so spirals follow a moving avatar; Position is the packed
    /// global position (already shifted into the scene frame) for effects with no source object.
    /// </summary>
    public sealed record WorldViewerEffect
    {
        public required Guid EffectId { get; init; }

        public required byte Type { get; init; }

        public required float Duration { get; init; }

        public required Vector4 Color { get; init; }

        public Guid SourceId { get; init; }

        public Guid TargetId { get; init; }

        public Vector3 Position { get; init; }

        public bool HasPosition { get; init; }
    }

    /// <summary>
    /// Thread-safe inbox of received viewer effects. The UI thread adds rows; the render thread
    /// captures the current snapshot each frame and expires effects once their particle trail is done.
    /// </summary>
    public sealed class WorldViewerEffectStore
    {
        private const double TrailGraceSeconds = 2.5;

        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, Entry> _entries = [];
        private WorldViewerEffect[] _snapshot = [];

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _entries.Count;
                }
            }
        }

        public void Add(WorldViewerEffect effect)
        {
            ArgumentNullException.ThrowIfNull(effect);
            lock (_gate)
            {
                Prune(NowSeconds());
                _entries[effect.EffectId] = new Entry(effect, NowSeconds());
                Rebuild();
            }
        }

        /// <summary>Drops every effect without waiting for expiry (region change, disconnect).</summary>
        public void Clear()
        {
            lock (_gate)
            {
                if (_entries.Count == 0)
                {
                    return;
                }

                _entries.Clear();
                Rebuild();
            }
        }

        /// <summary>The immutable current set; the array is replaced on change, never mutated in place.</summary>
        public WorldViewerEffect[] Capture()
        {
            lock (_gate)
            {
                Prune(NowSeconds());
                return _snapshot;
            }
        }

        private void Prune(double now)
        {
            if (_entries.Count == 0)
            {
                return;
            }

            List<Guid>? expired = null;
            foreach (var (id, entry) in _entries)
            {
                if (now - entry.AddedAt > Math.Max(0, entry.Effect.Duration) + TrailGraceSeconds)
                {
                    (expired ??= []).Add(id);
                }
            }

            if (expired is null)
            {
                return;
            }

            foreach (var id in expired)
            {
                _entries.Remove(id);
            }

            Rebuild();
        }

        private void Rebuild()
        {
            if (_entries.Count == 0)
            {
                _snapshot = [];
                return;
            }

            var snapshot = new WorldViewerEffect[_entries.Count];
            var index = 0;
            foreach (var entry in _entries.Values)
            {
                snapshot[index++] = entry.Effect;
            }

            _snapshot = snapshot;
        }

        private static double NowSeconds()
        {
            return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        }

        private sealed record Entry(WorldViewerEffect Effect, double AddedAt);
    }

    /// <summary>A single billboard corner for the effect draw; the corner cuts the quad into a soft dot.</summary>
    public readonly record struct WorldViewerEffectVertex(Vector3 Position, Vector2 Corner, Vector4 Color);

    /// <summary>
    /// The renderer-side copy of LLHUDEffectSpiral's particle trail. The official viewer spawns
    /// LLViewerPartSourceSpiral/Beam particles at 40 Hz: a one-metre helix around the source for the
    /// POINT/SPIRAL/SPHERE/EDIT families, and a source-to-target stream for BEAM. Positions are kept
    /// in the agent region's scene frame (Z up) and converted at billboard time.
    /// </summary>
    public sealed class WorldViewerEffectSimulator
    {
        private const int MaximumParticles = 2048;
        private const float SpawnInterval = 0.025f;
        // llviewerpartsource.cpp caps one source update at 10 * RATE seconds of catch-up.
        private const float MaximumSpawnCatchUp = 10 * SpawnInterval;
        private const float SpiralParticleLifetime = 1f;
        private const float BeamParticleLifetime = 0.5f;
        private const float SpiralHalfSize = 0.125f;
        private const float BeamHalfSize = 0.05f;
        private static readonly Vector3 s_renderUp = Vector3.UnitY;

        private readonly Dictionary<Guid, EffectState> _effects = [];
        private readonly HashSet<Guid> _seen = [];
        private readonly List<Guid> _expired = [];
        private readonly List<Particle> _particles = [];
        private readonly List<Draw> _draws = [];
        private WorldViewerEffectVertex[] _vertices = [];
        private ulong _sequence;

        public int ParticleCount => _particles.Count;

        public int ActiveEffectCount => _effects.Count;

        public void Clear()
        {
            _effects.Clear();
            _particles.Clear();
        }

        /// <summary>
        /// Advances one render frame: resolves the source/target objects, emits particles while each
        /// effect is inside its packed duration, and expires old particles. A zero delta (frozen time)
        /// keeps the trail static.
        /// </summary>
        public void Sync(IReadOnlyList<WorldViewerEffect> effects, Func<Guid, Vector3?> resolvePosition, float deltaSeconds)
        {
            ArgumentNullException.ThrowIfNull(effects);
            ArgumentNullException.ThrowIfNull(resolvePosition);
            if (effects.Count == 0 && _effects.Count == 0 && _particles.Count == 0)
            {
                return;
            }

            var delta = float.IsFinite(deltaSeconds) && deltaSeconds > 0 ? MathF.Min(deltaSeconds, 0.25f) : 0;

            _seen.Clear();
            foreach (var effect in effects)
            {
                if (WorldViewerEffectKinds.IsSpiralFamily(effect.Type) == false || _seen.Add(effect.EffectId) == false)
                {
                    continue;
                }

                var source = effect.SourceId != Guid.Empty ? resolvePosition(effect.SourceId) : null;
                if (source is null && effect.HasPosition == true)
                {
                    source = effect.Position;
                }

                // The official effect kills itself when its source object is unknown (llhudeffecttrail.cpp).
                if (source is not { } sourcePosition)
                {
                    continue;
                }

                Vector3? target = null;
                if (effect.Type == WorldViewerEffectKinds.Beam)
                {
                    target = effect.TargetId != Guid.Empty ? resolvePosition(effect.TargetId) : null;
                    if (target is null && effect.HasPosition == true)
                    {
                        target = effect.Position;
                    }
                }

                if (_effects.TryGetValue(effect.EffectId, out var state) == false)
                {
                    state = new EffectState(effect.EffectId, Seed(effect.EffectId), ++_sequence);
                    _effects.Add(effect.EffectId, state);
                }

                state.Source = sourcePosition;
                state.Target = target ?? sourcePosition;
                state.HasTarget = target is not null;

                if (delta > 0 && state.Elapsed <= MathF.Max(0, effect.Duration))
                {
                    state.SpawnAccumulator = MathF.Min(state.SpawnAccumulator + delta, MaximumSpawnCatchUp);
                    while (state.SpawnAccumulator >= SpawnInterval && _particles.Count < MaximumParticles)
                    {
                        state.SpawnAccumulator -= SpawnInterval;
                        _particles.Add(new Particle
                        {
                            EffectId = effect.EffectId,
                            Color = effect.Color,
                            Parameter = state.Random.NextFloat() * MathF.Tau,
                            MaxAge = effect.Type == WorldViewerEffectKinds.Beam ? BeamParticleLifetime : SpiralParticleLifetime,
                            Source = sourcePosition,
                            Target = target ?? sourcePosition,
                            IsBeam = effect.Type == WorldViewerEffectKinds.Beam,
                        });
                    }
                }

                state.Elapsed += delta;
            }

            _expired.Clear();
            foreach (var id in _effects.Keys)
            {
                if (_seen.Contains(id) == false)
                {
                    _expired.Add(id);
                }
            }

            foreach (var id in _expired)
            {
                _effects.Remove(id);
            }

            for (var index = _particles.Count - 1; index >= 0; index--)
            {
                var particle = _particles[index];
                particle.Age += delta;
                if (particle.Age > particle.MaxAge)
                {
                    _particles[index] = _particles[^1];
                    _particles.RemoveAt(_particles.Count - 1);
                    continue;
                }

                if (_effects.TryGetValue(particle.EffectId, out var state) == true)
                {
                    particle.Source = state.Source;
                    particle.Target = state.Target;
                }
            }
        }

        /// <summary>
        /// Builds back-to-front camera-facing quads for every live particle. The returned array can be
        /// longer than <paramref name="vertexCount"/>; only the first that many vertices are valid.
        /// </summary>
        public WorldViewerEffectVertex[] CaptureVertices(Vector3 cameraPositionRender, float maximumDistance, out int vertexCount)
        {
            vertexCount = 0;
            if (_particles.Count == 0)
            {
                return _vertices;
            }

            _draws.Clear();
            var maximumDistanceSquared = maximumDistance * maximumDistance;
            foreach (var particle in _particles)
            {
                var regionPosition = ParticlePosition(particle, out var fraction);
                var position = SecondLifeCoordinates.ToRenderPosition(regionPosition);
                var distanceSquared = Vector3.DistanceSquared(position, cameraPositionRender);
                if (distanceSquared > maximumDistanceSquared)
                {
                    continue;
                }

                // Spiral particles fade to transparent; beam particles stop at 40% alpha
                // (llviewerpartsource.cpp sets the end colour).
                var alpha = particle.IsBeam ? 1f - 0.6f * fraction : 1f - fraction;
                var color = particle.Color with { W = particle.Color.W * alpha };
                var halfSize = particle.IsBeam ? BeamHalfSize : SpiralHalfSize;
                _draws.Add(new Draw(position, distanceSquared, color, halfSize));
            }

            if (_draws.Count == 0)
            {
                return _vertices;
            }

            _draws.Sort(static (left, right) => right.DistanceSquared.CompareTo(left.DistanceSquared));
            var required = _draws.Count * 6;
            if (_vertices.Length < required)
            {
                _vertices = new WorldViewerEffectVertex[Math.Max(required, _vertices.Length * 2)];
            }

            var offset = 0;
            foreach (var draw in _draws)
            {
                var forward = cameraPositionRender - draw.Position;
                forward = forward.LengthSquared() > 0.000001f ? Vector3.Normalize(forward) : Vector3.UnitZ;
                var right = Vector3.Cross(s_renderUp, forward);
                var up = Vector3.Cross(forward, right);
                if (right.LengthSquared() < 0.000001f || up.LengthSquared() < 0.000001f)
                {
                    right = Vector3.UnitX * draw.HalfSize;
                    up = Vector3.UnitY * draw.HalfSize;
                }
                else
                {
                    right = Vector3.Normalize(right) * draw.HalfSize;
                    up = Vector3.Normalize(up) * draw.HalfSize;
                }

                var a = draw.Position - right - up;
                var b = draw.Position + right - up;
                var c = draw.Position + right + up;
                var d = draw.Position - right + up;
                _vertices[offset++] = new WorldViewerEffectVertex(a, new Vector2(-1, -1), draw.Color);
                _vertices[offset++] = new WorldViewerEffectVertex(b, new Vector2(1, -1), draw.Color);
                _vertices[offset++] = new WorldViewerEffectVertex(c, new Vector2(1, 1), draw.Color);
                _vertices[offset++] = new WorldViewerEffectVertex(a, new Vector2(-1, -1), draw.Color);
                _vertices[offset++] = new WorldViewerEffectVertex(c, new Vector2(1, 1), draw.Color);
                _vertices[offset++] = new WorldViewerEffectVertex(d, new Vector2(-1, 1), draw.Color);
            }

            vertexCount = offset;
            return _vertices;
        }

        /// <summary>One particle's region-space position at its current age (llviewerpartsource.cpp updatePart).</summary>
        private static Vector3 ParticlePosition(Particle particle, out float fraction)
        {
            fraction = Math.Clamp(particle.Age / particle.MaxAge, 0, 1);
            if (particle.IsBeam == true)
            {
                return Vector3.Lerp(particle.Source, particle.Target, fraction);
            }

            var angle = MathF.Tau * fraction + particle.Parameter;
            return particle.Source + new Vector3(MathF.Sin(angle), MathF.Cos(angle), -0.5f + fraction);
        }

        private static ulong Seed(Guid effectId)
        {
            Span<byte> bytes = stackalloc byte[16];
            effectId.TryWriteBytes(bytes, bigEndian: true, out _);
            var seed = BitConverter.ToUInt64(bytes) ^ BitConverter.ToUInt64(bytes[8..]);
            return seed == 0 ? 0x2545F4914F6CDD1DUL : seed;
        }

        private sealed class EffectState(Guid effectId, ulong seed, ulong sequence)
        {
            public Guid EffectId { get; } = effectId;

            public ParticleRandom Random { get; } = new(seed ^ (sequence * 0x9E3779B97F4A7C15UL));

            public float Elapsed { get; set; }

            public float SpawnAccumulator { get; set; }

            public Vector3 Source { get; set; }

            public Vector3 Target { get; set; }

            public bool HasTarget { get; set; }
        }

        private sealed class Particle
        {
            public Guid EffectId { get; init; }

            public Vector4 Color { get; init; }

            public float Parameter { get; init; }

            public float MaxAge { get; init; }

            public bool IsBeam { get; init; }

            public float Age { get; set; }

            public Vector3 Source { get; set; }

            public Vector3 Target { get; set; }
        }

        private readonly record struct Draw(Vector3 Position, float DistanceSquared, Vector4 Color, float HalfSize);

        /// <summary>The deterministic generator used for particle phases, independent of System.Random.</summary>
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
