namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// One selection change and the frames that followed it, for UI-thread stall attribution. The input
    /// half is measured inside the pointer handler (focus, picks, selection commit, the point-at/look-at
    /// view-model handlers), the gap is the UI-thread time between the end of the handler and the next
    /// render callback (layout, other dispatcher work), and the render half is the first two frames.
    /// All durations are milliseconds; -1 means "not observed".
    /// </summary>
    internal sealed class WorldSelectionTimingSample
    {
        public long Sequence { get; set; }

        public bool FirstOfSession { get; set; }

        /// <summary>press-left, press-right, release-left, programmatic, ...</summary>
        public string Kind { get; set; } = string.Empty;

        public int SelectedRoots { get; set; }

        public double InputMs { get; set; }

        public double FocusMs { get; set; }

        public double PickMs { get; set; }

        public int PickCount { get; set; }

        public double CommitMs { get; set; }

        public double EventsMs { get; set; }

        public double InputJitMs { get; set; }

        public long InputJitMethods { get; set; }

        public long InputAllocatedBytes { get; set; }

        /// <summary>Input end to the first completed layout pass, or -1 when no layout ran before the render.</summary>
        public double LayoutAfterInputMs { get; set; } = -1;

        /// <summary>Input end to the start of the next render callback.</summary>
        public double GapToRenderMs { get; set; } = -1;

        public double RenderMs { get; set; } = -1;

        public double IntervalMs { get; set; } = -1;

        /// <summary>Selection silhouette extraction + upload inside the first frame (part of <see cref="OverlayMs"/>).</summary>
        public double HighlightBuildMs { get; set; }

        /// <summary>The overlay block of the first frame: silhouettes, manipulator, beam, beacons and the warm-up.</summary>
        public double OverlayMs { get; set; }

        public double RenderJitMs { get; set; }

        public double NextRenderMs { get; set; } = -1;

        public double NextIntervalMs { get; set; } = -1;

        public int GcCollections { get; set; }

        public int Gen2Collections { get; set; }

        public double GcPauseMs { get; set; }

        /// <summary>Stopwatch timestamp of the end of the input handler (not reported).</summary>
        public long InputEndTimestamp { get; set; }

        /// <summary>GC counters at the start of the input handler (not reported; deltas are).</summary>
        public int GcCountAtStart { get; set; }

        public int Gen2CountAtStart { get; set; }

        public TimeSpan GcPauseAtStart { get; set; }

        /// <summary>
        /// Splits the measured time into named stages and returns the largest, so a live reading says
        /// directly where a first-selection hitch went. Derived "other" stages are clamped at zero.
        /// </summary>
        public (string Stage, double Milliseconds) DominantStage()
        {
            var best = ("none", 0.0);
            foreach (var stage in Stages())
            {
                if (stage.Milliseconds > best.Item2)
                {
                    best = stage;
                }
            }

            return best;
        }

        public IEnumerable<(string Stage, double Milliseconds)> Stages()
        {
            yield return ("input-focus", Math.Max(0, FocusMs));
            yield return ("input-pick", Math.Max(0, PickMs));
            yield return ("input-commit", Math.Max(0, CommitMs));
            yield return ("input-events", Math.Max(0, EventsMs));
            yield return ("input-other", Math.Max(0, InputMs - FocusMs - PickMs - CommitMs - EventsMs));
            if (GapToRenderMs >= 0)
            {
                if (LayoutAfterInputMs >= 0 && LayoutAfterInputMs <= GapToRenderMs)
                {
                    yield return ("ui-until-layout", LayoutAfterInputMs);
                    yield return ("ui-after-layout", GapToRenderMs - LayoutAfterInputMs);
                }
                else
                {
                    yield return ("ui-gap", GapToRenderMs);
                }
            }

            if (RenderMs >= 0)
            {
                yield return ("render-highlight-build", Math.Max(0, HighlightBuildMs));
                yield return ("render-overlay-other", Math.Max(0, OverlayMs - HighlightBuildMs));
                yield return ("render-other", Math.Max(0, RenderMs - OverlayMs));
            }

            if (NextIntervalMs >= 0 && NextRenderMs >= 0)
            {
                // A driver-side compile or present stall of the first frame lands in the next interval.
                yield return ("next-frame-outside-render", Math.Max(0, NextIntervalMs - NextRenderMs));
            }
        }
    }

    /// <summary>
    /// A small fixed ring of <see cref="WorldSelectionTimingSample"/>s. The first sample of the session
    /// is kept separately because the first selection is the one that pays first-use costs.
    /// </summary>
    internal sealed class WorldSelectionTimingRing
    {
        private readonly WorldSelectionTimingSample?[] _samples;
        private readonly Lock _gate = new();
        private int _next;
        private int _count;
        private long _total;
        private WorldSelectionTimingSample? _first;

        public WorldSelectionTimingRing(int capacity)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), "The ring needs at least one slot.");
            }

            _samples = new WorldSelectionTimingSample?[capacity];
        }

        public int Capacity => _samples.Length;

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _count;
                }
            }
        }

        public long TotalRecorded
        {
            get
            {
                lock (_gate)
                {
                    return _total;
                }
            }
        }

        /// <summary>The first sample recorded since construction or <see cref="Clear"/>.</summary>
        public WorldSelectionTimingSample? First
        {
            get
            {
                lock (_gate)
                {
                    return _first;
                }
            }
        }

        public void Add(WorldSelectionTimingSample sample)
        {
            ArgumentNullException.ThrowIfNull(sample);
            lock (_gate)
            {
                _total++;
                sample.Sequence = _total;
                sample.FirstOfSession = _total == 1;
                _first ??= sample;
                _samples[_next] = sample;
                _next = (_next + 1) % _samples.Length;
                _count = Math.Min(_count + 1, _samples.Length);
            }
        }

        /// <summary>The retained samples, oldest first.</summary>
        public WorldSelectionTimingSample[] Snapshot()
        {
            lock (_gate)
            {
                var result = new WorldSelectionTimingSample[_count];
                for (var index = 0; index < _count; index++)
                {
                    var slot = (_next - _count + index + _samples.Length) % _samples.Length;
                    result[index] = _samples[slot]!;
                }

                return result;
            }
        }

        /// <summary>The retained sample with the longest first-frame interval, or null when empty.</summary>
        public WorldSelectionTimingSample? Worst()
        {
            WorldSelectionTimingSample? worst = null;
            foreach (var sample in Snapshot())
            {
                if (worst is null || sample.IntervalMs > worst.IntervalMs)
                {
                    worst = sample;
                }
            }

            return worst;
        }

        public void Clear()
        {
            lock (_gate)
            {
                Array.Clear(_samples);
                _next = 0;
                _count = 0;
                _total = 0;
                _first = null;
            }
        }
    }
}
