using System.Diagnostics;
using System.Globalization;
using System.Runtime;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Process memory pressure as judged by <see cref="MemoryBudget"/>.</summary>
    public enum MemoryPressure
    {
        /// <summary>Within budget; caches keep their own caps.</summary>
        Normal = 0,

        /// <summary>Approaching the budget or the machine's high-load mark; trim cold cache entries.</summary>
        Elevated = 1,

        /// <summary>Over the budget or the machine is under high load; trim hard and compact once.</summary>
        Critical = 2,
    }

    /// <summary>
    /// A cache that can give memory back when <see cref="MemoryBudget"/> reports pressure. Trim is
    /// called from the budget's timer thread, so implementations must be thread-safe (or defer the
    /// work to their owning thread and return 0).
    /// </summary>
    public interface ITrimmableCache
    {
        /// <summary>Short stable name for diagnostics.</summary>
        string Name { get; }

        /// <summary>
        /// Trim order: lower values are trimmed first. Cheap-to-rebuild caches (UI images, decoded
        /// copies the scene already holds) come before ones whose loss is visible (scene textures).
        /// </summary>
        int TrimPriority { get; }

        /// <summary>Approximate managed bytes the cache retains (diagnostics only; may be O(n)).</summary>
        long EstimatedBytes { get; }

        /// <summary>Releases entries appropriate for <paramref name="level"/>; returns the bytes released.</summary>
        long Trim(MemoryPressure level);

        /// <summary>
        /// Called every <see cref="MemoryBudget.TidyInterval"/> whatever the pressure: lets go of what was not used for a
        /// while and is soon rebuilt. From the budget's timer thread, like <see cref="Trim"/>.
        /// </summary>
        void TidyIdle()
        {
        }
    }

    /// <summary>One sample of the process and machine memory state.</summary>
    public readonly record struct MemoryStatus(
        long TotalAvailableBytes,
        long MemoryLoadBytes,
        long HighMemoryLoadThresholdBytes,
        long ProcessBytes,
        int Gen2Collections,
        long LargeObjectFragmentedBytes = 0,
        long UnusedCommittedBytes = 0,
        long HeapBytes = 0);

    /// <summary>Supplies <see cref="MemoryStatus"/> samples; replaced in tests.</summary>
    public interface IMemoryStatusProvider
    {
        MemoryStatus Sample();
    }

    /// <summary>
    /// Runtime-backed sampler. GC.GetGCMemoryInfo reflects the last collection, which in this viewer
    /// is at most a few hundred milliseconds old (gen0 runs constantly), and costs no allocation.
    /// The process figure is the larger of the managed committed bytes and the working set: committed
    /// shows the GC's retained-but-free segments, the working set adds native/driver memory (the
    /// integrated GPU shares system RAM).
    /// </summary>
    public sealed class RuntimeMemoryStatusProvider : IMemoryStatusProvider
    {
        public static RuntimeMemoryStatusProvider Instance { get; } = new();

        public MemoryStatus Sample()
        {
            var info = GC.GetGCMemoryInfo();
            return new MemoryStatus(
                info.TotalAvailableMemoryBytes,
                info.MemoryLoadBytes,
                info.HighMemoryLoadThresholdBytes,
                Math.Max(info.TotalCommittedBytes, Environment.WorkingSet),
                GC.CollectionCount(2),
                // GenerationInfo[3] is the large object heap: free space left by released mesh/overlay arrays
                // that only a compacting collection returns.
                info.GenerationInfo.Length > 3 ? info.GenerationInfo[3].FragmentationAfterBytes : 0,
                // Whole regions the collector emptied and keeps: not in the figure above
                Math.Max(0, info.TotalCommittedBytes - info.HeapSizeBytes),
                info.HeapSizeBytes);
        }
    }

    /// <summary>Budget configuration; <see cref="FromEnvironment"/> reads the user overrides.</summary>
    public sealed record MemoryBudgetOptions
    {
        /// <summary>Fraction of physical memory the process may use before trimming starts in earnest.</summary>
        public double PhysicalFraction { get; init; } = 0.40;

        public long MinimumBytes { get; init; } = 2L * 1024 * 1024 * 1024;

        public long MaximumBytes { get; init; } = 8L * 1024 * 1024 * 1024;

        /// <summary>Absolute budget that replaces the fraction/min/max rule when set.</summary>
        public long? OverrideBytes { get; init; }

        /// <summary>False: monitor and report only, never trim or compact.</summary>
        public bool TrimmingEnabled { get; init; } = true;

        public TimeSpan SampleInterval { get; init; } = TimeSpan.FromSeconds(2);

        /// <summary>Minimum spacing of Elevated trims; the caches need a gen2 GC to show the effect.</summary>
        public TimeSpan ElevatedTrimInterval { get; init; } = TimeSpan.FromSeconds(10);

        /// <summary>Minimum spacing of Critical trims.</summary>
        public TimeSpan CriticalTrimInterval { get; init; } = TimeSpan.FromSeconds(4);

        /// <summary>
        /// Base spacing of forced compacting collections; doubles (to the maximum) when one frees little or
        /// leaves the level Critical.
        /// </summary>
        public TimeSpan CompactionInterval { get; init; } = TimeSpan.FromSeconds(30);

        public TimeSpan MaximumCompactionInterval { get; init; } = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Minimum spacing between a requested (opportunistic) compaction and any earlier compaction;
        /// see <see cref="MemoryBudget.RequestCompaction"/>.
        /// </summary>
        public TimeSpan RequestedCompactionInterval { get; init; } = TimeSpan.FromMinutes(2);

        /// <summary>
        /// A requested compaction runs only when the process figure is at least this fraction of the
        /// budget; below it the pause would buy too little.
        /// </summary>
        public double RequestedCompactionMinimumRatio { get; init; } = 0.5;

        /// <summary>
        /// A requested compaction also runs when the large object heap holds at least this much free
        /// space, whatever the process figure: released crowd/static arrays otherwise keep gigabytes
        /// committed until a compacting GC (live: 2 GB freed, working set 5.9 → 4.2 GB).
        /// </summary>
        public long RequestedCompactionFragmentationBytes { get; init; } = 1024L * 1024 * 1024;

        /// <summary>
        /// After this long without user input (<see cref="MemoryBudget.NotifyUserActivity"/>), a large object
        /// heap holding <see cref="RequestedCompactionFragmentationBytes"/> of free space is compacted, once
        /// per idle period. The ~1 s pause then lands while nobody is steering, instead of as a Critical
        /// pressure compaction in the middle of a walk. Zero disables it.
        /// </summary>
        public TimeSpan IdleCompactionDelay { get; init; } = TimeSpan.FromSeconds(20);

        /// <summary>
        /// After this long without user input the heap is tidied whatever its size: a background collection, then a
        /// compaction (0.3-0.7 s) when that leaves enough free space. Zero disables it.
        /// </summary>
        public TimeSpan QuietDelay { get; init; } = TimeSpan.FromMinutes(2);

        /// <summary>Spacing of these rounds while the user stays away; doubles, to an hour, after one that was not worth it.</summary>
        public TimeSpan QuietInterval { get; init; } = TimeSpan.FromMinutes(10);

        /// <summary>
        /// Compacts whenever the process grew by this much since the last time, at most every
        /// <see cref="CompactionInterval"/> (up to <see cref="MaximumCompactionInterval"/> while it grows back at once), and
        /// between two touches of the screen unless it grew by twice as much. Zero, for a desktop, disables it: there the
        /// pause is up to 0.7 s.
        /// </summary>
        public long CompactionGrowthBytes { get; init; }

        /// <summary>
        /// For a phone, where the system closes the largest apps first. Left to itself the heap grew to 1.4 GB with 0.5 GB of it
        /// in use. The shared array pool also lets go only at full collections. A compaction takes 240 ms there,
        /// about two in ten minutes of walking around.
        /// </summary>
        public static MemoryBudgetOptions Phone { get; } = new()
        {
            PhysicalFraction = 0.15,
            MinimumBytes = 800L * 1024 * 1024,
            MaximumBytes = 2L * 1024 * 1024 * 1024,
            CompactionInterval = TimeSpan.FromMinutes(1),
            RequestedCompactionInterval = TimeSpan.FromMinutes(1),
            RequestedCompactionFragmentationBytes = 128L * 1024 * 1024,
            CompactionGrowthBytes = 256L * 1024 * 1024,
        };

        /// <summary>
        /// Environment overrides: <c>LIBFOPSLOP_MEMORY_BUDGET_MB</c> (absolute budget in MB),
        /// <c>LIBFOPSLOP_MEMORY_BUDGET_PERCENT</c> (percent of physical memory, 10–90), and
        /// <c>LIBFOPSLOP_MEMORY_TRIM=0</c> (monitor only).
        /// </summary>
        public static MemoryBudgetOptions FromEnvironment()
        {
            var options = OperatingSystem.IsAndroid() ? MemoryBudgetOptions.Phone : new MemoryBudgetOptions();
            if (long.TryParse(
                    Environment.GetEnvironmentVariable("LIBFOPSLOP_MEMORY_BUDGET_MB"),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var megabytes) == true
                && megabytes > 0)
            {
                options = options with { OverrideBytes = megabytes * 1024 * 1024 };
            }

            if (double.TryParse(
                    Environment.GetEnvironmentVariable("LIBFOPSLOP_MEMORY_BUDGET_PERCENT"),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var percent) == true
                && double.IsFinite(percent) == true)
            {
                options = options with { PhysicalFraction = Math.Clamp(percent, 10, 90) / 100.0 };
            }

            var trim = Environment.GetEnvironmentVariable("LIBFOPSLOP_MEMORY_TRIM");
            if (string.Equals(trim, "0", StringComparison.Ordinal) == true
                || string.Equals(trim, "false", StringComparison.OrdinalIgnoreCase) == true
                || string.Equals(trim, "off", StringComparison.OrdinalIgnoreCase) == true)
            {
                options = options with { TrimmingEnabled = false };
            }

            return options;
        }
    }

    /// <summary>
    /// Process memory budget. Every <see cref="MemoryBudgetOptions.SampleInterval"/> it samples the GC's
    /// view of the machine and the process, derives a <see cref="MemoryPressure"/> level with hysteresis
    /// and asks registered <see cref="ITrimmableCache"/> instances to give memory back:
    /// <list type="bullet">
    /// <item>Normal: nothing; each cache keeps its own fixed caps.</item>
    /// <item>Elevated: caches are trimmed in <see cref="ITrimmableCache.TrimPriority"/> order with their
    /// moderate policy until the released bytes cover the excess over the low watermark (75% of
    /// budget). Bytes released since the last gen2 collection count as already gone, so a trim is not
    /// repeated while the GC has simply not run yet.</item>
    /// <item>Critical: every cache is trimmed with its aggressive policy, then one blocking compacting
    /// gen2 collection (LOH included) runs, at most once per <see cref="MemoryBudgetOptions.CompactionInterval"/>.
    /// When a compaction recovers under 5% of the budget the interval doubles (to 5 min), so a process
    /// whose live set genuinely exceeds the budget does not hitch every 30 s.</item>
    /// </list>
    /// <para>
    /// Thresholds (fraction of budget, process bytes): Elevated enters at 85% and leaves below 75%;
    /// Critical enters at 100% and leaves below 90%. The machine's own signal also counts: Critical when
    /// the memory load reaches the GC's high-load threshold (90% of RAM by default), leaving 3% of RAM
    /// below it; Elevated within 5% of RAM of that threshold, leaving 10% below. The 10-point gaps keep
    /// the level from flapping on the 2.7–5.2 GB heap swings measured between gen2 collections.
    /// </para>
    /// <para>
    /// GC.AddMemoryPressure is deliberately not used: it only hints about native allocations the GC
    /// cannot see and would make collections more frequent, not smaller.
    /// </para>
    /// <para>
    /// <c>System.GC.ConserveMemory</c> (or <c>DOTNET_GCConserveMemory=1..9</c>) was evaluated and is not
    /// enabled: it makes the GC compact gen2 whenever fragmentation exceeds the configured ratio, which
    /// keeps the committed heap close to the ~2.5 GB live set, but every such compaction of a multi-GB
    /// heap is a blocking pause of hundreds of milliseconds that lands at an arbitrary frame. The budget
    /// instead compacts only under real pressure and rate-limits it. Users who prefer the smaller heap can
    /// still set <c>DOTNET_GCConserveMemory=5</c> in the environment without rebuilding.
    /// </para>
    /// <para>
    /// <c>GCSettings.LatencyMode = SustainedLowLatency</c> was measured and is not enabled. A synthetic
    /// heap shaped like live Ahern (2.4 GB live, 1.6 GB of it 0.1–3 MB LOH arrays, ~750 MB/s allocation,
    /// workstation concurrent GC, 8 logical cores, 16 GB) gave in 40 s runs, Interactive vs Sustained:
    /// GC pause 8.2–8.4% vs 7.9–8.0% of wall time (the live figure is 8.8%), peak commit 8.86 vs
    /// 8.81–8.83 GB, and at most one blocking gen2 (139–291 ms) per run in either mode. About 90% of the
    /// pause is gen0/gen1, which the latency mode does not touch; it only defers blocking gen2s, which
    /// background GC already makes rare, at the cost of leaving the LOH uncompacted. The lever is the
    /// allocation rate, not the mode.
    /// </para>
    /// <para>
    /// The same run showed the commit (8.2 GB) is mostly free space the GC keeps, not fragmentation
    /// (95 MB): a <c>Forced</c> compacting gen2 took 801 ms and left commit at 8.2 GB, an
    /// <c>Aggressive</c> one took ~600 ms and dropped it to 2.7 GB. Hence <see cref="CompactHeap"/> uses
    /// Aggressive, and <see cref="RequestCompaction"/> lets the shell run one at a moment where a pause
    /// is hidden (after a teleport or region change) instead of waiting for Critical pressure.
    /// </para>
    /// </summary>
    public sealed class MemoryBudget : IDisposable
    {
        private const string GrowthReason = "growth";
        internal const double ElevatedEnterRatio = 0.85;
        internal const double ElevatedExitRatio = 0.75;
        internal const double CriticalEnterRatio = 1.00;
        internal const double CriticalExitRatio = 0.90;
        internal const double ElevatedLoadEnterMargin = 0.05;
        internal const double ElevatedLoadExitMargin = 0.10;
        internal const double CriticalLoadExitMargin = 0.03;
        internal const double LowWatermarkRatio = 0.75;
        internal const double EffectiveCompactionRatio = 0.05;

        /// <summary>An Elevated trim that released less than this share of the budget found nothing worth another round soon.</summary>
        internal const double EffectiveTrimRatio = 0.01;

        /// <summary>Growth since the last futile trim that makes one worthwhile again before the longer interval is over.</summary>
        internal const double TrimAgainGrowthRatio = 0.02;

        private static readonly Lazy<MemoryBudget> s_shared = new(
            () => new MemoryBudget(MemoryBudgetOptions.FromEnvironment(), RuntimeMemoryStatusProvider.Instance, TrueTime.Provider, compact: null),
            LazyThreadSafetyMode.ExecutionAndPublication);

        private readonly Lock _gate = new();
        private readonly List<Registration> _registrations = [];
        private readonly MemoryBudgetOptions _options;
        private readonly IMemoryStatusProvider _provider;
        private readonly TimeProvider _time;
        private readonly Action _compact;
        private readonly Action _collectInBackground;
        private ITimer? _timer;
        private int _ticking;
        private int _registrationsSincePrune;

        private MemoryPressure _level = MemoryPressure.Normal;
        private MemoryStatus _lastStatus;
        private long _budgetBytes;
        private long _trimsPerformed;
        private long _bytesTrimmed;
        private long _bytesTrimmedSinceGen2;
        private int _gen2AtLastTrim = -1;
        private long _lastTrimTimestamp;
        private bool _hasTrimmed;
        private long _lastCompactionTimestamp;
        private bool _hasCompacted;
        private TimeSpan _compactionInterval;
        private TimeSpan _growthInterval;
        private TimeSpan _elevatedTrimInterval;
        private long _processAtLastTrim;
        private long _compactions;
        private long _backgroundCollections;
        private DateTime? _lastCompactionUtc;
        private double _lastCompactionMilliseconds;
        private long _lastCompactionBeforeBytes;
        private long _lastCompactionAfterBytes;
        private long _levelChanges;
        private string? _requestedCompactionReason;
        private (long From, TimeSpan[] Delays, string Reason, bool WaitsForQuiet)? _plannedCompactions;
        private static readonly TimeSpan s_usedTime = TimeSpan.FromSeconds(20);
        // Again when the array pools have let go of what was unused for a minute
        private static readonly TimeSpan[] s_afterUse = [TimeSpan.Zero, TimeSpan.FromSeconds(66), TimeSpan.FromSeconds(72)];
        private long _smallHeapGrowthBytes;
        private long _lastCompactionAfterHeap;
        internal const long QuietCompactionWorthwhileBytes = 128L * 1024 * 1024;
        // Much more than the collector needs between two collections (250 MB with a crowd in view), or every round would compact
        internal const long QuietUnusedWorthwhileBytes = 512L * 1024 * 1024;
        private static readonly TimeSpan s_backgroundCollectionTime = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan s_untouchedTime = TimeSpan.FromSeconds(3);
        internal static readonly TimeSpan TidyInterval = TimeSpan.FromSeconds(10);
        private long _lastTidy;
        internal static readonly TimeSpan ReleaseCollectionDelay = TimeSpan.FromSeconds(30);
        private long _releasedAt;
        private bool _isReleaseOpen;
        private long _releaseCollections;
        private static readonly TimeSpan s_maximumQuietInterval = TimeSpan.FromHours(1);
        private TimeSpan _quietInterval;
        private long _lastQuietRound;
        private bool _hasQuietRound;
        private bool _isQuietRoundOpen;
        private long _quietRounds;
        private long _requestedCompactionWorthwhileBytes;
        private long _requestedCompactions;
        private readonly long _started;
        private long _lastUserActivity;
        private long _idleCompactionActivity = long.MinValue;
        private long _requestedCompactionsSkipped;
        private string? _lastCompactionReason;

        /// <summary>The process-wide budget. <see cref="Start"/> it once at startup.</summary>
        public static MemoryBudget Shared => s_shared.Value;

        /// <param name="compact">Compaction callback; null uses the runtime's forced compacting collection.</param>
        /// <param name="collectInBackground">Callback that starts a background collection; null uses the runtime's.</param>
        public MemoryBudget(
            MemoryBudgetOptions options,
            IMemoryStatusProvider provider,
            TimeProvider time,
            Action? compact,
            Action? collectInBackground = null)
        {
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(provider);
            ArgumentNullException.ThrowIfNull(time);
            _options = options;
            _provider = provider;
            _time = time;
            _started = time.GetTimestamp();
            _lastUserActivity = _started;
            _compact = compact ?? CompactHeap;
            _collectInBackground = collectInBackground ?? CollectInBackground;
            _quietInterval = options.QuietInterval;
            _compactionInterval = options.CompactionInterval;
            _growthInterval = options.CompactionInterval;
            _elevatedTrimInterval = options.ElevatedTrimInterval;
        }

        public MemoryPressure Level
        {
            get
            {
                lock (_gate)
                {
                    return _level;
                }
            }
        }

        public long BudgetBytes
        {
            get
            {
                lock (_gate)
                {
                    return _budgetBytes;
                }
            }
        }

        public long Compactions
        {
            get
            {
                lock (_gate)
                {
                    return _compactions;
                }
            }
        }

        /// <summary>
        /// Budget from physical memory: <paramref name="fraction"/> of it clamped to [min, max], or the
        /// override. Unknown physical memory (0) yields the minimum.
        /// </summary>
        public static long ComputeBudget(long totalAvailableBytes, MemoryBudgetOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            if (options.OverrideBytes is { } fixedBytes && fixedBytes > 0)
            {
                return fixedBytes;
            }

            var minimum = Math.Max(1, options.MinimumBytes);
            var maximum = Math.Max(minimum, options.MaximumBytes);
            if (totalAvailableBytes <= 0)
            {
                return minimum;
            }

            var share = (long)(totalAvailableBytes * Math.Clamp(options.PhysicalFraction, 0.0, 1.0));
            return Math.Clamp(share, minimum, maximum);
        }

        /// <summary>
        /// The pressure level for one sample given the previous level (hysteresis). A missing high-load
        /// threshold (0) disables the machine-load signal.
        /// </summary>
        public static MemoryPressure ComputePressure(MemoryPressure previous, MemoryStatus status, long budgetBytes)
        {
            var ratio = budgetBytes > 0 ? status.ProcessBytes / (double)budgetBytes : 0.0;
            var hasLoad = status.HighMemoryLoadThresholdBytes > 0 && status.TotalAvailableBytes > 0;
            var load = status.MemoryLoadBytes;
            var high = status.HighMemoryLoadThresholdBytes;
            var total = (double)status.TotalAvailableBytes;

            var critical = previous == MemoryPressure.Critical
                ? ratio >= CriticalExitRatio || (hasLoad && load >= high - (total * CriticalLoadExitMargin))
                : ratio >= CriticalEnterRatio || (hasLoad && load >= high);
            if (critical == true)
            {
                return MemoryPressure.Critical;
            }

            var elevated = previous >= MemoryPressure.Elevated
                ? ratio >= ElevatedExitRatio || (hasLoad && load >= high - (total * ElevatedLoadExitMargin))
                : ratio >= ElevatedEnterRatio || (hasLoad && load >= high - (total * ElevatedLoadEnterMargin));
            return elevated == true ? MemoryPressure.Elevated : MemoryPressure.Normal;
        }

        /// <summary>
        /// Adds a cache. Only a weak reference is kept, so a cache owned by a disposed view is collected
        /// normally; dead registrations are pruned on later registrations and ticks.
        /// </summary>
        public void Register(ITrimmableCache cache)
        {
            ArgumentNullException.ThrowIfNull(cache);
            lock (_gate)
            {
                foreach (var registration in _registrations)
                {
                    if (registration.Cache.TryGetTarget(out var existing) == true && ReferenceEquals(existing, cache) == true)
                    {
                        return;
                    }
                }

                _registrations.Add(new Registration(new WeakReference<ITrimmableCache>(cache)));
                if (++_registrationsSincePrune >= 64)
                {
                    PruneLocked();
                }
            }
        }

        /// <summary>Starts the periodic sampler; repeated calls do nothing.</summary>
        public void Start()
        {
            lock (_gate)
            {
                if (_timer is not null)
                {
                    return;
                }

                _timer = _time.CreateTimer(
                    static state => ((MemoryBudget)state!).Tick(),
                    this,
                    _options.SampleInterval,
                    _options.SampleInterval);
            }
        }

        public void Dispose()
        {
            ITimer? timer;
            lock (_gate)
            {
                timer = _timer;
                _timer = null;
            }

            timer?.Dispose();
        }

        /// <summary>One sample/evaluate/trim pass. Overlapping ticks (a slow compaction) are skipped.</summary>
        internal void Tick()
        {
            if (Interlocked.Exchange(ref _ticking, 1) == 1)
            {
                return;
            }

            try
            {
                Evaluate();
                TidyCaches();
                RequestIdleCompaction();
                CollectReleased();
                TidyWhileQuiet();
                RequestCompactionAfterGrowth();
                PlanAfterUse();
                RunPlannedCompaction();
                RunRequestedCompaction();
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Memory budget tick failed: {exception}");
            }
            finally
            {
                Volatile.Write(ref _ticking, 0);
            }
        }

        private void TidyCaches()
        {
            List<(Registration Registration, ITrimmableCache Cache)> caches;
            lock (_gate)
            {
                var now = _time.GetTimestamp();
                if (_options.TrimmingEnabled == false || _time.GetElapsedTime(_lastTidy, now) < TidyInterval)
                {
                    return;
                }

                _lastTidy = now;
                caches = CollectTargetsLocked();
            }

            foreach (var (_, cache) in caches)
            {
                try
                {
                    cache.TidyIdle();
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"Tidying {cache.Name} failed: {exception.Message}");
                }
            }
        }

        private void Evaluate()
        {
            var status = _provider.Sample();
            var now = _time.GetTimestamp();
            MemoryPressure level;
            List<(Registration Registration, ITrimmableCache Cache)> targets;
            long excess;
            bool compact;
            lock (_gate)
            {
                _budgetBytes = ComputeBudget(status.TotalAvailableBytes, _options);
                var previous = _level;
                level = ComputePressure(previous, status, _budgetBytes);
                if (level != previous)
                {
                    _levelChanges++;
                    _elevatedTrimInterval = _options.ElevatedTrimInterval;
                    DiagnosticsHub.Record("memory", "Memory pressure level changed.", new
                    {
                        from = previous.ToString(),
                        to = level.ToString(),
                        processBytes = status.ProcessBytes,
                        budgetBytes = _budgetBytes,
                        memoryLoadBytes = status.MemoryLoadBytes,
                    });
                }

                _level = level;
                _lastStatus = status;
                if (status.Gen2Collections != _gen2AtLastTrim)
                {
                    // A gen2 collection has run since the last trim, so what was released is now
                    // reflected in the process figure.
                    _bytesTrimmedSinceGen2 = 0;
                }

                if (_options.TrimmingEnabled == false || level == MemoryPressure.Normal)
                {
                    return;
                }

                var trimInterval = _options.CriticalTrimInterval;
                if (level == MemoryPressure.Elevated)
                {
                    trimInterval = status.ProcessBytes - _processAtLastTrim > _budgetBytes * TrimAgainGrowthRatio
                        ? _options.ElevatedTrimInterval
                        : _elevatedTrimInterval;
                }

                var trimDue = _hasTrimmed == false || _time.GetElapsedTime(_lastTrimTimestamp, now) >= trimInterval;
                compact = level == MemoryPressure.Critical
                    && (_hasCompacted == false || _time.GetElapsedTime(_lastCompactionTimestamp, now) >= _compactionInterval);
                if (trimDue == false && compact == false)
                {
                    return;
                }

                excess = level == MemoryPressure.Critical
                    ? long.MaxValue
                    : status.ProcessBytes - _bytesTrimmedSinceGen2 - (long)(_budgetBytes * LowWatermarkRatio);
                targets = trimDue == true
                    ? CollectTargetsLocked()
                    : new List<(Registration Registration, ITrimmableCache Cache)>();
                _hasTrimmed |= trimDue;
                if (trimDue == true)
                {
                    _lastTrimTimestamp = now;
                    _processAtLastTrim = status.ProcessBytes;
                }
            }

            long released = 0;
            if (excess > 0)
            {
                foreach (var (registration, cache) in targets)
                {
                    if (released >= excess)
                    {
                        break;
                    }

                    long freed;
                    try
                    {
                        freed = Math.Max(0, cache.Trim(level));
                    }
                    catch (Exception exception)
                    {
                        Debug.WriteLine($"Memory budget trim of {cache.Name} failed: {exception.Message}");
                        continue;
                    }

                    released += freed;
                    lock (_gate)
                    {
                        registration.Trims++;
                        registration.BytesTrimmed += freed;
                    }
                }
            }

            lock (_gate)
            {
                if (targets.Count > 0 && excess > 0)
                {
                    _trimsPerformed++;
                    _bytesTrimmed += released;
                    _bytesTrimmedSinceGen2 += released;
                    _gen2AtLastTrim = status.Gen2Collections;
                    if (level == MemoryPressure.Elevated)
                    {
                        // A small machine can stay Elevated for good: what is left is in use. A full collection every ten
                        // seconds then only costs processor time.
                        _elevatedTrimInterval = released < _budgetBytes * EffectiveTrimRatio
                            ? TimeSpan.FromTicks(Math.Min(_elevatedTrimInterval.Ticks * 2, _options.MaximumCompactionInterval.Ticks))
                            : _options.ElevatedTrimInterval;
                    }
                }
            }

            if (compact == true)
            {
                RunCompaction(status, now, "pressure", adjustInterval: true);
            }
            else if (level == MemoryPressure.Elevated && targets.Count > 0)
            {
                // Most of the process figure between gen2 collections is garbage, not cache. A background
                // (concurrent, non-compacting) gen2 reclaims it and the bytes just trimmed without the
                // stop-the-world pause of a compaction; it runs at most once per Elevated trim interval.
                _collectInBackground();
                lock (_gate)
                {
                    _backgroundCollections++;
                }
            }
        }

        /// <summary>
        /// Asks for one aggressive compacting collection on the next sample (within
        /// <see cref="MemoryBudgetOptions.SampleInterval"/>), for a moment where a ~0.5 s pause is hidden,
        /// such as right after a teleport or region change once the old region's objects are released.
        /// It is skipped when trimming is disabled, when the process is below
        /// <see cref="MemoryBudgetOptions.RequestedCompactionMinimumRatio"/> of the budget, or when any
        /// compaction ran within <see cref="MemoryBudgetOptions.RequestedCompactionInterval"/>. Safe from
        /// any thread; repeated requests before the next sample collapse into one.
        /// </summary>
        public void RequestCompaction(string reason) => RequestCompaction(reason, _options.RequestedCompactionFragmentationBytes);

        /// <param name="reason">For the diagnostics.</param>
        /// <param name="worthwhileBytes">The free space in the large object heap that is worth the pause.</param>
        private void RequestCompaction(string reason, long worthwhileBytes)
        {
            ArgumentException.ThrowIfNullOrEmpty(reason);
            lock (_gate)
            {
                _requestedCompactionReason = reason;
                _requestedCompactionWorthwhileBytes = worthwhileBytes;
            }
        }

        /// <summary>
        /// A whole region was let go of. The compaction this asks for is mostly skipped, because what was released counts as
        /// free space only after a full collection, and none came for a long time: 1.6 GB of heap with 0.5 GB of it alive.
        /// So one follows in the background, when the renderer and the caches have let go too.
        /// </summary>
        public void NoteRegionReleased()
        {
            RequestCompaction("region-change");
            lock (_gate)
            {
                _releasedAt = _time.GetTimestamp();
                _isReleaseOpen = true;
            }
        }

        private void CollectReleased()
        {
            lock (_gate)
            {
                var now = _time.GetTimestamp();
                if (_isReleaseOpen == false || _time.GetElapsedTime(_releasedAt, now) < ReleaseCollectionDelay)
                {
                    return;
                }

                _isReleaseOpen = false;
                if (_options.TrimmingEnabled == false)
                {
                    return;
                }

                // The next quiet moment is worth a round again, however little the last one found
                _hasQuietRound = false;
                _isQuietRoundOpen = false;
                if (_options.QuietDelay > TimeSpan.Zero && _time.GetElapsedTime(Volatile.Read(ref _lastUserActivity), now) >= _options.QuietDelay)
                {
                    // It is now: that round starts with the same collection
                    return;
                }

                _releaseCollections++;
            }

            _collectInBackground();
        }

        /// <summary>
        /// After a large release at a quiet moment: a background collection finds what is free, and a compaction, asked for
        /// when that is over, gives it back to the system.
        /// </summary>
        public void CollectSoon(string reason)
        {
            _ = Task.Run(async () =>
            {
                _collectInBackground();
                await Task.Delay(s_backgroundCollectionTime).ConfigureAwait(false);
                RequestCompaction(reason, QuietCompactionWorthwhileBytes);
            });
        }

        /// <summary>
        /// One compaction after each of <paramref name="delays"/>, however little it may give back: for a view that was closed, where
        /// what it held is known to be free. Another call replaces the plan, one without times calls it off.
        /// </summary>
        public void CompactAfter(string reason, params TimeSpan[] delays)
        {
            lock (_gate)
            {
                _plannedCompactions = delays.Length > 0 ? (_time.GetTimestamp(), delays, reason, false) : null;
            }
        }

        /// <summary>
        /// For a small heap, as without the 3D world: by how much it may have grown since the last compaction before it is
        /// compacted again, once nothing was touched for a while. 0 for never. Everything else here waits for a hundred times
        /// what looking at one picture leaves behind.
        /// </summary>
        public long SmallHeapGrowthBytes
        {
            get => Volatile.Read(ref _smallHeapGrowthBytes);
            set => Volatile.Write(ref _smallHeapGrowthBytes, value);
        }

        private void PlanAfterUse()
        {
            lock (_gate)
            {
                var now = _time.GetTimestamp();
                if (SmallHeapGrowthBytes <= 0
                    || _hasCompacted == false
                    || _plannedCompactions is not null
                    || _lastStatus.HeapBytes + _lastStatus.UnusedCommittedBytes - _lastCompactionAfterHeap < SmallHeapGrowthBytes
                    || _time.GetElapsedTime(Volatile.Read(ref _lastUserActivity), now) < s_usedTime
                    || _time.GetElapsedTime(_lastCompactionTimestamp, now) < _options.CompactionInterval)
                {
                    return;
                }

                _plannedCompactions = (now, s_afterUse, "used", true);
            }
        }

        private void RunPlannedCompaction()
        {
            string reason;
            MemoryStatus status;
            long now;
            lock (_gate)
            {
                now = _time.GetTimestamp();
                if (_plannedCompactions is not { } planned || _time.GetElapsedTime(planned.From, now) < planned.Delays[0]
                    || (planned.WaitsForQuiet && _time.GetElapsedTime(Volatile.Read(ref _lastUserActivity), now) < s_untouchedTime))
                {
                    return;
                }

                _plannedCompactions = planned.Delays.Length > 1 ? planned with { Delays = planned.Delays[1..] } : null;
                // It does what any other request waits for
                _requestedCompactionReason = null;
                _growthInterval = _options.CompactionInterval;
                if (_options.TrimmingEnabled == false)
                {
                    return;
                }

                reason = planned.Reason;
                status = _lastStatus;
            }

            RunCompaction(status, now, reason, adjustInterval: false);
        }

        /// <summary>
        /// Records user input (pointer, key, wheel). Cheap enough for every pointer move; safe from any thread.
        /// </summary>
        public void NotifyUserActivity()
        {
            Volatile.Write(ref _lastUserActivity, _time.GetTimestamp());
        }

        private void RequestCompactionAfterGrowth()
        {
            lock (_gate)
            {
                var now = _time.GetTimestamp();
                var isTouched = _time.GetElapsedTime(Volatile.Read(ref _lastUserActivity), now) < s_untouchedTime;
                if (_options.CompactionGrowthBytes <= 0
                    || _lastStatus.ProcessBytes - _lastCompactionAfterBytes < _options.CompactionGrowthBytes * (isTouched ? 2 : 1)
                    || _time.GetElapsedTime(_hasCompacted ? _lastCompactionTimestamp : _started, now) < _growthInterval)
                {
                    return;
                }

                _requestedCompactionReason = GrowthReason;
                _requestedCompactionWorthwhileBytes = 0;
            }
        }

        private void RequestIdleCompaction()
        {
            if (_options.IdleCompactionDelay <= TimeSpan.Zero)
            {
                return;
            }

            var activity = Volatile.Read(ref _lastUserActivity);
            lock (_gate)
            {
                var now = _time.GetTimestamp();
                if (_idleCompactionActivity == activity
                    || _requestedCompactionReason is not null
                    || _lastStatus.LargeObjectFragmentedBytes < _options.RequestedCompactionFragmentationBytes
                    || _time.GetElapsedTime(activity, now) < _options.IdleCompactionDelay
                    || (_hasCompacted == true
                        && _time.GetElapsedTime(_lastCompactionTimestamp, now) < _options.RequestedCompactionInterval))
                {
                    return;
                }

                // One attempt per idle period: new input is needed before the next one.
                _idleCompactionActivity = activity;
                _requestedCompactionReason = "idle";
                _requestedCompactionWorthwhileBytes = _options.RequestedCompactionFragmentationBytes;
            }
        }

        /// <summary>
        /// Tidies the heap while the user is away, again and again: a viewer left alone in a crowd grew by a third with the
        /// free space between the avatars' arrays, far below what <see cref="RequestIdleCompaction"/> waits for.
        /// </summary>
        private void TidyWhileQuiet()
        {
            if (_options.QuietDelay <= TimeSpan.Zero || _options.TrimmingEnabled == false)
            {
                return;
            }

            lock (_gate)
            {
                var now = _time.GetTimestamp();
                if (_time.GetElapsedTime(Volatile.Read(ref _lastUserActivity), now) < _options.QuietDelay)
                {
                    _isQuietRoundOpen = false;
                    _quietInterval = _options.QuietInterval;
                    return;
                }

                if (_isQuietRoundOpen)
                {
                    if (_time.GetElapsedTime(_lastQuietRound, now) < s_backgroundCollectionTime)
                    {
                        return;
                    }

                    _isQuietRoundOpen = false;
                    if (IsWorthCompacting(_lastStatus, QuietCompactionWorthwhileBytes) == false)
                    {
                        _quietInterval = TimeSpan.FromTicks(Math.Min(_quietInterval.Ticks * 2, s_maximumQuietInterval.Ticks));
                        return;
                    }

                    _quietInterval = _options.QuietInterval;
                    _requestedCompactionReason ??= "quiet";
                    _requestedCompactionWorthwhileBytes = QuietCompactionWorthwhileBytes;
                    return;
                }

                if (_hasQuietRound && _time.GetElapsedTime(_lastQuietRound, now) < _quietInterval)
                {
                    return;
                }

                _hasQuietRound = true;
                _isQuietRoundOpen = true;
                _lastQuietRound = now;
                _quietRounds++;
            }

            _collectInBackground();
        }

        /// <param name="worthwhileBytes">In the large object heap. What the collector keeps unused counts only for a quiet moment.</param>
        private static bool IsWorthCompacting(MemoryStatus status, long worthwhileBytes)
        {
            return status.LargeObjectFragmentedBytes >= worthwhileBytes
                || (worthwhileBytes == QuietCompactionWorthwhileBytes
                    && (status.UnusedCommittedBytes >= QuietUnusedWorthwhileBytes
                        // A small heap, as without the 3D world: more kept than used
                        || (status.UnusedCommittedBytes >= QuietCompactionWorthwhileBytes && status.UnusedCommittedBytes >= status.HeapBytes)));
        }

        private void RunRequestedCompaction()
        {
            string reason;
            MemoryStatus status;
            long now;
            lock (_gate)
            {
                if (_requestedCompactionReason is not { } pending)
                {
                    return;
                }

                _requestedCompactionReason = null;
                reason = pending;
                status = _lastStatus;
                now = _time.GetTimestamp();
                var recent = _hasCompacted == true
                    && _time.GetElapsedTime(_lastCompactionTimestamp, now) < _options.RequestedCompactionInterval;
                var worthwhile = (_budgetBytes > 0
                        && status.ProcessBytes >= _budgetBytes * _options.RequestedCompactionMinimumRatio)
                    || IsWorthCompacting(status, _requestedCompactionWorthwhileBytes);
                if (_options.TrimmingEnabled == false || recent == true || worthwhile == false)
                {
                    _requestedCompactionsSkipped++;
                    return;
                }

                _requestedCompactions++;
            }

            // A requested compaction does not change the pressure back-off interval: it says nothing
            // about whether the live set exceeds the budget.
            RunCompaction(status, now, reason, adjustInterval: false);
        }

        private void RunCompaction(MemoryStatus before, long now, string reason, bool adjustInterval)
        {
            var started = Stopwatch.GetTimestamp();
            _compact();
            var elapsed = Stopwatch.GetElapsedTime(started);
            var after = _provider.Sample();
            lock (_gate)
            {
                if (reason == GrowthReason)
                {
                    // Grown back soon after the last one: what the view needs, as in a crowd. Each time it costs a stop of
                    // 0.3 s on a phone. Should it grow on, the critical level compacts it
                    var isBackSoon = _hasCompacted && _time.GetElapsedTime(_lastCompactionTimestamp, now) < _growthInterval * 2;
                    _growthInterval = isBackSoon
                        ? TimeSpan.FromTicks(Math.Min(_growthInterval.Ticks * 2, _options.MaximumCompactionInterval.Ticks))
                        : _options.CompactionInterval;
                }

                _hasCompacted = true;
                _lastCompactionTimestamp = now;
                _compactions++;
                _lastCompactionUtc = TrueTime.UtcNow.UtcDateTime;
                _lastCompactionMilliseconds = elapsed.TotalMilliseconds;
                _lastCompactionBeforeBytes = before.ProcessBytes;
                _lastCompactionAfterBytes = after.ProcessBytes;
                _lastCompactionAfterHeap = after.HeapBytes + after.UnusedCommittedBytes;
                _bytesTrimmedSinceGen2 = 0;
                _gen2AtLastTrim = after.Gen2Collections;
                _lastCompactionReason = reason;
                if (adjustInterval == true)
                {
                    // A compaction that leaves the level Critical did not solve anything, however much garbage
                    // it swept up: on a machine whose floor (live data plus driver memory) is above the budget
                    // it recovered 300+ MB every 30 s and the process was back there before the next one, at
                    // the price of a stop-the-world pause each time. Back off as if it had recovered nothing;
                    // the collector's own gen2s reclaim that garbage without the pause.
                    var recovered = before.ProcessBytes - after.ProcessBytes;
                    var stillCritical = ComputePressure(MemoryPressure.Critical, after, _budgetBytes) == MemoryPressure.Critical;
                    _compactionInterval = recovered < _budgetBytes * EffectiveCompactionRatio || stillCritical == true
                        ? TimeSpan.FromTicks(Math.Min(_compactionInterval.Ticks * 2, _options.MaximumCompactionInterval.Ticks))
                        : _options.CompactionInterval;
                }

                _lastStatus = after;
            }

            DiagnosticsHub.Record("memory", "Memory budget compacted the heap.", new
            {
                reason,
                beforeBytes = before.ProcessBytes,
                afterBytes = after.ProcessBytes,
                milliseconds = Math.Round(elapsed.TotalMilliseconds, 1),
            });
        }

        /// <summary>
        /// Blocking, compacting gen2 collection including the large object heap. Aggressive mode also
        /// decommits the freed segments so the working set and commit charge actually drop. This is a
        /// stop-the-world pause (hundreds of ms on a multi-GB heap), hence the rate limit.
        /// </summary>
        private static void CompactHeap()
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }

        private static void CollectInBackground()
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
        }

        /// <summary>Live caches in trim order. Caller holds <see cref="_gate"/>.</summary>
        private List<(Registration Registration, ITrimmableCache Cache)> CollectTargetsLocked()
        {
            PruneLocked();
            var targets = new List<(Registration Registration, ITrimmableCache Cache)>(_registrations.Count);
            foreach (var registration in _registrations)
            {
                if (registration.Cache.TryGetTarget(out var cache) == true)
                {
                    targets.Add((registration, cache));
                }
            }

            // OrderBy is stable, so registration order is kept within one priority.
            return targets
                .OrderBy(target => target.Cache.TrimPriority)
                .ToList();
        }

        private void PruneLocked()
        {
            _registrationsSincePrune = 0;
            _registrations.RemoveAll(registration => registration.Cache.TryGetTarget(out _) == false);
        }

        /// <summary>Diagnostics block for /memory.</summary>
        public object Describe()
        {
            List<(Registration Registration, ITrimmableCache Cache)> targets;
            MemoryStatus status;
            lock (_gate)
            {
                targets = CollectTargetsLocked();
                status = _lastStatus;
            }

            var caches = new List<object>(targets.Count);
            foreach (var (registration, cache) in targets)
            {
                long estimated;
                try
                {
                    estimated = cache.EstimatedBytes;
                }
                catch (Exception)
                {
                    estimated = -1;
                }

                lock (_gate)
                {
                    caches.Add(new
                    {
                        name = cache.Name,
                        priority = cache.TrimPriority,
                        estimatedBytes = estimated,
                        trims = registration.Trims,
                        bytesTrimmed = registration.BytesTrimmed,
                    });
                }
            }

            var gc = DescribeCollector();
            lock (_gate)
            {
                return new
                {
                    running = _timer is not null,
                    trimmingEnabled = _options.TrimmingEnabled,
                    budgetBytes = _budgetBytes,
                    level = _level.ToString(),
                    levelChanges = _levelChanges,
                    thresholds = new
                    {
                        elevatedBytes = (long)(_budgetBytes * ElevatedEnterRatio),
                        criticalBytes = (long)(_budgetBytes * CriticalEnterRatio),
                        lowWatermarkBytes = (long)(_budgetBytes * LowWatermarkRatio),
                    },
                    sample = new
                    {
                        processBytes = status.ProcessBytes,
                        memoryLoadBytes = status.MemoryLoadBytes,
                        highMemoryLoadThresholdBytes = status.HighMemoryLoadThresholdBytes,
                        totalAvailableBytes = status.TotalAvailableBytes,
                        gen2Collections = status.Gen2Collections,
                    },
                    trimsPerformed = _trimsPerformed,
                    bytesTrimmed = _bytesTrimmed,
                    bytesTrimmedSinceGen2 = _bytesTrimmedSinceGen2,
                    compactions = _compactions,
                    backgroundCollections = _backgroundCollections,
                    compactionIntervalSeconds = _compactionInterval.TotalSeconds,
                    growthIntervalSeconds = _growthInterval.TotalSeconds,
                    elevatedTrimIntervalSeconds = _elevatedTrimInterval.TotalSeconds,
                    requestedCompactions = _requestedCompactions,
                    requestedCompactionsSkipped = _requestedCompactionsSkipped,
                    requestedCompactionPending = _requestedCompactionReason,
                    quietRounds = _quietRounds,
                    releaseCollections = _releaseCollections,
                    quietIntervalSeconds = _quietInterval.TotalSeconds,
                    lastCompaction = _lastCompactionUtc is { } at
                        ? new
                        {
                            atUtc = at,
                            reason = _lastCompactionReason,
                            milliseconds = Math.Round(_lastCompactionMilliseconds, 1),
                            beforeBytes = _lastCompactionBeforeBytes,
                            afterBytes = _lastCompactionAfterBytes,
                        }
                        : null,
                    caches,
                    gc,
                };
            }
        }

        /// <summary>
        /// Collector state for judging GC settings live: the latency mode, cumulative pause, collection
        /// counts, and the last blocking full and background collections (pause, generation, compacted).
        /// </summary>
        private static object DescribeCollector()
        {
            var any = GC.GetGCMemoryInfo(GCKind.Any);
            var blocking = GC.GetGCMemoryInfo(GCKind.FullBlocking);
            var background = GC.GetGCMemoryInfo(GCKind.Background);
            return new
            {
                latencyMode = GCSettings.LatencyMode.ToString(),
                isServer = GCSettings.IsServerGC,
                concurrent = AppContext.TryGetSwitch("System.GC.Concurrent", out var concurrent) ? concurrent : (bool?)null,
                pauseTimePercentage = Math.Round(any.PauseTimePercentage, 2),
                totalPauseMilliseconds = Math.Round(GC.GetTotalPauseDuration().TotalMilliseconds, 1),
                gen0Collections = GC.CollectionCount(0),
                gen1Collections = GC.CollectionCount(1),
                gen2Collections = GC.CollectionCount(2),
                committedBytes = any.TotalCommittedBytes,
                heapSizeBytes = any.HeapSizeBytes,
                fragmentedBytes = any.FragmentedBytes,
                lastBlockingFull = DescribeCollection(blocking),
                lastBackground = DescribeCollection(background),
            };
        }

        private static object? DescribeCollection(GCMemoryInfo info)
        {
            if (info.Index == 0)
            {
                return null;
            }

            var pauses = info.PauseDurations;
            return new
            {
                index = info.Index,
                generation = info.Generation,
                compacted = info.Compacted,
                pauseMilliseconds = Math.Round((pauses.Length > 0 ? pauses[0] : TimeSpan.Zero).TotalMilliseconds
                    + (pauses.Length > 1 ? pauses[1] : TimeSpan.Zero).TotalMilliseconds, 1),
                heapSizeBytes = info.HeapSizeBytes,
            };
        }

        private sealed class Registration(WeakReference<ITrimmableCache> cache)
        {
            public WeakReference<ITrimmableCache> Cache { get; } = cache;

            public long Trims { get; set; }

            public long BytesTrimmed { get; set; }
        }
    }
}
