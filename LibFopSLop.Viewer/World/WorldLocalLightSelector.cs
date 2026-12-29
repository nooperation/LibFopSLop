using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Per-frame priority of one light candidate. <see cref="Priority"/> is the official
    /// calc_light_dist value (smaller is more important); a negative priority excludes the light.
    /// </summary>
    public readonly record struct WorldLightKey(Guid Id, float Priority)
    {
        public static WorldLightKey Excluded(Guid id) => new(id, -1f);

        public bool IsCandidate => Priority >= 0f;

        /// <summary>
        /// Excludes every candidate but the <paramref name="limit"/> with the best (lowest) priority. Candidates
        /// tied with the last one kept stay, so the result does not depend on their order.
        /// </summary>
        public static void KeepBest(Span<WorldLightKey> keys, int limit)
        {
            if (limit <= 0)
            {
                for (var index = 0; index < keys.Length; index++)
                {
                    keys[index] = Excluded(keys[index].Id);
                }

                return;
            }

            // Keep the best `limit` priorities seen so far, sorted.
            Span<float> best = stackalloc float[Math.Min(limit, 64)];
            var kept = 0;
            foreach (var key in keys)
            {
                if (key.IsCandidate == false || (kept == best.Length && key.Priority >= best[kept - 1]))
                {
                    continue;
                }

                var position = Math.Min(kept, best.Length - 1);
                while (position > 0 && best[position - 1] > key.Priority)
                {
                    best[position] = best[position - 1];
                    position--;
                }

                best[position] = key.Priority;
                kept = Math.Min(kept + 1, best.Length);
            }

            if (kept < best.Length)
            {
                return;
            }

            var threshold = best[kept - 1];
            for (var index = 0; index < keys.Length; index++)
            {
                if (keys[index].IsCandidate == true && keys[index].Priority > threshold)
                {
                    keys[index] = Excluded(keys[index].Id);
                }
            }
        }
    }

    /// <summary>
    /// Chooses the local lights the forward shader receives, every frame, by the official rules
    /// (pipeline.cpp calcNearbyLights / setupHWLights): candidates are ranked by
    /// <see cref="LightPriority"/>, the best <see cref="Capacity"/> are wanted, and a light entering or
    /// leaving the set ramps its colour over LIGHT_FADE_TIME (0.2 s) instead of popping. A light that is
    /// still fading out keeps its slot, so a newly wanted light waits for a free slot, as the official
    /// forward path does when MAX_LOCAL_LIGHTS are in use. No allocation after construction.
    /// </summary>
    public sealed class WorldLocalLightSelector<TLight>
        where TLight : struct
    {
        /// <summary>lllightconstants.h LIGHT_FADE_TIME.</summary>
        public const float FadeSeconds = 0.2f;

        private readonly Slot[] _slots;
        private readonly int[] _desired;
        private readonly float[] _desiredPriority;
        private readonly int[] _order;
        private readonly bool _sortByPriority;
        private int _desiredCount;
        private int _outputCount;

        public WorldLocalLightSelector(int capacity, bool sortByPriority)
        {
            Capacity = Math.Max(1, capacity);
            _slots = new Slot[Capacity];
            _desired = new int[Capacity];
            _desiredPriority = new float[Capacity];
            _order = new int[Capacity];
            _sortByPriority = sortByPriority;
        }

        public int Capacity { get; }

        /// <summary>Lights to upload this frame (fading ones included).</summary>
        public int Count => _outputCount;

        /// <summary>The i-th selected light, by priority (point lights) or by stable slot (projectors).</summary>
        public TLight LightAt(int index) => _slots[_order[index]].Light;

        /// <summary>Colour scale of the i-th selected light: 0..1 while fading in or out, else 1.</summary>
        public float VisibilityAt(int index) => _slots[_order[index]].Visibility;

        public Guid IdAt(int index) => _slots[_order[index]].Id;

        public float PriorityAt(int index) => _slots[_order[index]].Priority;

        public bool IsWantedAt(int index) => _slots[_order[index]].Wanted;

        /// <summary>
        /// pipeline.cpp calc_light_dist plus the deferred loop's rejections: lights with no colour
        /// (intensity or linear colour magnitude squared below 0.001), no size (radius * 1.5 <= 0.001),
        /// beyond the far clip, or whose radius * 1.5 box is outside the view frustum (ignoring the far
        /// plane, AABBInFrustumNoFarClip) are excluded; otherwise the priority is
        /// max(distance - radius, 0), and lights on moving objects get max(d - radius * 0.25, 0).
        /// </summary>
        public static float LightPriority(
            Vector3 cameraPosition,
            Vector3 lightPosition,
            float radius,
            Vector3 color,
            bool moving,
            float maximumDistance,
            WorldFrustum? frustum)
        {
            if (color.LengthSquared() < 0.001f
                || float.IsFinite(radius) == false
                || radius * 1.5f <= 0.001f
                || float.IsFinite(lightPosition.X) == false
                || float.IsFinite(lightPosition.Y) == false
                || float.IsFinite(lightPosition.Z) == false)
            {
                return -1f;
            }

            if (frustum is not null && frustum.IntersectsBoxNoFarClip(lightPosition, radius * 1.5f) == false)
            {
                return -1f;
            }

            var distance = MathF.Max(Vector3.Distance(cameraPosition, lightPosition) - radius, 0f);
            if (moving)
            {
                // "moving lights get a little higher priority (too much causes artifacts)"
                distance = MathF.Max(distance - radius * 0.25f, 0f);
            }

            return distance < maximumDistance ? distance : -1f;
        }

        /// <summary>
        /// Advances the selection by one frame. <paramref name="keys"/> holds one key per light in
        /// <paramref name="lights"/>; <paramref name="instant"/> skips the fade (frozen clock captures).
        /// </summary>
        public void Update(IReadOnlyList<TLight> lights, ReadOnlySpan<WorldLightKey> keys, float deltaSeconds, bool instant)
        {
            var count = Math.Min(lights.Count, keys.Length);
            // The wanted set: the Capacity best candidates, kept sorted by priority.
            _desiredCount = 0;
            for (var index = 0; index < count; index++)
            {
                var key = keys[index];
                if (key.IsCandidate == false)
                {
                    continue;
                }

                if (_desiredCount == Capacity && key.Priority >= _desiredPriority[Capacity - 1])
                {
                    continue;
                }

                var position = Math.Min(_desiredCount, Capacity - 1);
                while (position > 0 && _desiredPriority[position - 1] > key.Priority)
                {
                    if (position < Capacity)
                    {
                        _desired[position] = _desired[position - 1];
                        _desiredPriority[position] = _desiredPriority[position - 1];
                    }
                    position--;
                }
                _desired[position] = index;
                _desiredPriority[position] = key.Priority;
                if (_desiredCount < Capacity)
                {
                    _desiredCount++;
                }
            }

            var step = instant ? 1f : Math.Clamp(deltaSeconds / FadeSeconds, 0f, 1f);
            // Existing slots: refresh the light data, then fade toward wanted / unwanted.
            for (var slot = 0; slot < _slots.Length; slot++)
            {
                ref var entry = ref _slots[slot];
                if (entry.Active == false)
                {
                    continue;
                }

                entry.Wanted = false;
                for (var wanted = 0; wanted < _desiredCount; wanted++)
                {
                    var index = _desired[wanted];
                    if (keys[index].Id == entry.Id)
                    {
                        entry.Wanted = true;
                        entry.Light = lights[index];
                        entry.Priority = _desiredPriority[wanted];
                        break;
                    }
                }
                if (entry.Wanted == false)
                {
                    // Still a candidate (just outranked or culled): keep its data current while it fades.
                    for (var index = 0; index < count; index++)
                    {
                        if (keys[index].Id == entry.Id)
                        {
                            entry.Light = lights[index];
                            break;
                        }
                    }
                }

                entry.Visibility = entry.Wanted
                    ? MathF.Min(entry.Visibility + step, 1f)
                    : MathF.Max(entry.Visibility - step, 0f);
                if (entry.Wanted == false && entry.Visibility <= 0f)
                {
                    entry = default;
                }
            }

            // Newly wanted lights take free slots and start fading in.
            for (var wanted = 0; wanted < _desiredCount; wanted++)
            {
                var index = _desired[wanted];
                var id = keys[index].Id;
                var present = false;
                var free = -1;
                for (var slot = 0; slot < _slots.Length; slot++)
                {
                    if (_slots[slot].Active == false)
                    {
                        if (free < 0)
                        {
                            free = slot;
                        }
                        continue;
                    }
                    if (_slots[slot].Id == id)
                    {
                        present = true;
                        break;
                    }
                }
                if (present || free < 0)
                {
                    continue;
                }

                _slots[free] = new Slot
                {
                    Active = true,
                    Wanted = true,
                    Id = id,
                    Light = lights[index],
                    Priority = _desiredPriority[wanted],
                    Visibility = step,
                };
            }

            _outputCount = 0;
            for (var slot = 0; slot < _slots.Length; slot++)
            {
                if (_slots[slot].Active == false)
                {
                    continue;
                }

                var position = _outputCount;
                if (_sortByPriority)
                {
                    while (position > 0 && _slots[_order[position - 1]].Priority > _slots[slot].Priority)
                    {
                        _order[position] = _order[position - 1];
                        position--;
                    }
                }
                _order[position] = slot;
                _outputCount++;
            }
        }

        /// <summary>Drops every slot (context loss, scene change).</summary>
        public void Clear()
        {
            Array.Clear(_slots);
            _desiredCount = 0;
            _outputCount = 0;
        }

        private struct Slot
        {
            public bool Active;
            public bool Wanted;
            public Guid Id;
            public TLight Light;
            public float Priority;
            public float Visibility;
        }
    }
}
