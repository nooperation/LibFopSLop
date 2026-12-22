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
    }

    /// <summary>One sample of the process and machine memory state.</summary>
    public readonly record struct MemoryStatus(
        long TotalAvailableBytes,
        long MemoryLoadBytes,
        long HighMemoryLoadThresholdBytes,
        long ProcessBytes,
        int Gen2Collections,
        long LargeObjectFragmentedBytes = 0);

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
                info.GenerationInfo.Length > 3 ? info.GenerationInfo[3].FragmentationAfterBytes : 0);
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
        /// Environment overrides: <c>LIBFOPSLOP_MEMORY_BUDGET_MB</c> (absolute budget in MB),
        /// <c>LIBFOPSLOP_MEMORY_BUDGET_PERCENT</c> (percent of physical memory, 10–90), and
        /// <c>LIBFOPSLOP_MEMORY_TRIM=0</c> (monitor only).
        /// </summary>
        public static MemoryBudgetOptions FromEnvironment()
        {
            var options = new MemoryBudgetOptions();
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
        internal const double ElevatedEnterRatio = 0.85;
        internal const double ElevatedExitRatio = 0.75;
        internal const double CriticalEnterRatio = 1.00;
        internal const double CriticalExitRatio = 0.90;
        internal const double ElevatedLoadEnterMargin = 0.05;
        internal const double ElevatedLoadExitMargin = 0.10;
        internal const double CriticalLoadExitMargin = 0.03;
        internal const double LowWatermarkRatio = 0.75;
        internal const double EffectiveCompactionRatio = 0.05;

        private static readonly Lazy<MemoryBudget> s_shared = new(
            () => new MemoryBudget(MemoryBudgetOptions.FromEnvironment(), RuntimeMemoryStatusProvider.Instance, TimeProvider.System, compact: null),
            LazyThreadSafetyMode.ExecutionAndPublication);

        private readonly Lock _gate = new();
        private readonly List<Registration> _registrations = [];
        private readonly MemoryBudgetOptions _options;
        private readonly IMemoryStatusProvider _provider;
        private readonly TimeProvider _time;
        private readonly Action _compact;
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
        private long _compactions;
        private long _backgroundCollections;
        private DateTime? _lastCompactionUtc;
        private double _lastCompactionMilliseconds;
        private long _lastCompactionBeforeBytes;
        private long _lastCompactionAfterBytes;
        private long _levelChanges;
        private string? _requestedCompactionReason;
        private long _requestedCompactions;
        private long _lastUserActivity;
        private long _idleCompactionActivity = long.MinValue;
        private long _requestedCompactionsSkipped;
        private string? _lastCompactionReason;

        /// <summary>The process-wide budget. <see cref="Start"/> it once at startup.</summary>
        public static MemoryBudget Shared => s_shared.Value;

        /// <param name="compact">Compaction callback; null uses the runtime's forced compacting collection.</param>
        public MemoryBudget(
            MemoryBudgetOptions options,
            IMemoryStatusProvider provider,
            TimeProvider time,
            Action? compact)
        {
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(provider);
            ArgumentNullException.ThrowIfNull(time);
            _options = options;
            _provider = provider;
            _time = time;
            _lastUserActivity = time.GetTimestamp();
            _compact = compact ?? CompactHeap;
            _compactionInterval = options.CompactionInterval;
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
                RequestIdleCompaction();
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

                var trimInterval = level == MemoryPressure.Critical
                    ? _options.CriticalTrimInterval
                    : _options.ElevatedTrimInterval;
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
                GC.Collect(2, GCCollectionMode.Forced, blocking: false, compacting: false);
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
        public void RequestCompaction(string reason)
        {
            ArgumentException.ThrowIfNullOrEmpty(reason);
            lock (_gate)
            {
                _requestedCompactionReason = reason;
            }
        }

        /// <summary>
        /// Records user input (pointer, key, wheel). Cheap enough for every pointer move; safe from any thread.
        /// </summary>
        public void NotifyUserActivity()
        {
            Volatile.Write(ref _lastUserActivity, _time.GetTimestamp());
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
            }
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
                    || status.LargeObjectFragmentedBytes >= _options.RequestedCompactionFragmentationBytes;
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
                _hasCompacted = true;
                _lastCompactionTimestamp = now;
                _compactions++;
                _lastCompactionUtc = DateTime.UtcNow;
                _lastCompactionMilliseconds = elapsed.TotalMilliseconds;
                _lastCompactionBeforeBytes = before.ProcessBytes;
                _lastCompactionAfterBytes = after.ProcessBytes;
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
                    requestedCompactions = _requestedCompactions,
                    requestedCompactionsSkipped = _requestedCompactionsSkipped,
                    requestedCompactionPending = _requestedCompactionReason,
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
