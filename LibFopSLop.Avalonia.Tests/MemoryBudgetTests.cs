using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MemoryBudgetTests
{
    private const long GiB = 1024L * 1024 * 1024;

    private sealed class ManualTime : TimeProvider
    {
        public TimeSpan Now { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Now.Ticks;
    }

    private sealed class FixedStatus : IMemoryStatusProvider
    {
        public MemoryStatus Status { get; set; }

        public MemoryStatus Sample() => Status;
    }

    private sealed class RecordingCache(string name, int priority, long freed, List<string> calls) : ITrimmableCache
    {
        public string Name { get; } = name;

        public int TrimPriority { get; } = priority;

        public long EstimatedBytes => freed;

        public List<MemoryPressure> Levels { get; } = [];

        public long Trim(MemoryPressure level)
        {
            calls.Add(Name);
            Levels.Add(level);
            return freed;
        }
    }

    private static MemoryStatus Process(long processBytes, int gen2 = 0)
    {
        // No machine-load signal: only the process ratio drives the level.
        return new MemoryStatus(16 * GiB, 0, 0, processBytes, gen2);
    }

    private static MemoryBudget CreateBudget(
        FixedStatus status,
        ManualTime time,
        long budgetBytes,
        Action? compact = null,
        bool trimming = true)
    {
        var options = new MemoryBudgetOptions
        {
            OverrideBytes = budgetBytes,
            TrimmingEnabled = trimming,
        };
        return new MemoryBudget(options, status, time, compact ?? (() => { }));
    }

    [Fact]
    public void BudgetIsFortyPercentOfPhysicalMemoryClampedToTwoAndEightGigabytes()
    {
        var options = new MemoryBudgetOptions();

        Assert.Equal((long)(16 * GiB * 0.4), MemoryBudget.ComputeBudget(16 * GiB, options));
        Assert.Equal(2 * GiB, MemoryBudget.ComputeBudget(4 * GiB, options));
        Assert.Equal(8 * GiB, MemoryBudget.ComputeBudget(64 * GiB, options));
        Assert.Equal(2 * GiB, MemoryBudget.ComputeBudget(0, options));
        Assert.Equal(3 * GiB, MemoryBudget.ComputeBudget(64 * GiB, options with { OverrideBytes = 3 * GiB }));
    }

    [Fact]
    public void ProcessRatioUsesHysteresisBetweenLevels()
    {
        var budget = 10 * GiB;
        MemoryPressure Next(MemoryPressure previous, double gigabytes) =>
            MemoryBudget.ComputePressure(previous, Process((long)(gigabytes * GiB)), budget);

        // Elevated enters at 85% and holds until below 75%.
        Assert.Equal(MemoryPressure.Normal, Next(MemoryPressure.Normal, 8.0));
        Assert.Equal(MemoryPressure.Elevated, Next(MemoryPressure.Normal, 8.6));
        Assert.Equal(MemoryPressure.Elevated, Next(MemoryPressure.Elevated, 8.0));
        Assert.Equal(MemoryPressure.Normal, Next(MemoryPressure.Elevated, 7.4));

        // Critical enters at 100% and holds until below 90%, then falls back to Elevated.
        Assert.Equal(MemoryPressure.Elevated, Next(MemoryPressure.Elevated, 9.6));
        Assert.Equal(MemoryPressure.Critical, Next(MemoryPressure.Elevated, 10.0));
        Assert.Equal(MemoryPressure.Critical, Next(MemoryPressure.Critical, 9.2));
        Assert.Equal(MemoryPressure.Elevated, Next(MemoryPressure.Critical, 8.9));
        Assert.Equal(MemoryPressure.Normal, Next(MemoryPressure.Critical, 7.0));
    }

    [Fact]
    public void MachineMemoryLoadRaisesPressureWithHysteresis()
    {
        var total = 100 * GiB;
        var high = 90 * GiB;
        MemoryPressure Next(MemoryPressure previous, long loadGigabytes) =>
            MemoryBudget.ComputePressure(
                previous,
                new MemoryStatus(total, loadGigabytes * GiB, high, 1 * GiB, 0),
                8 * GiB);

        Assert.Equal(MemoryPressure.Critical, Next(MemoryPressure.Normal, 90));
        Assert.Equal(MemoryPressure.Critical, Next(MemoryPressure.Critical, 88));
        Assert.Equal(MemoryPressure.Elevated, Next(MemoryPressure.Critical, 86));
        Assert.Equal(MemoryPressure.Normal, Next(MemoryPressure.Normal, 84));
        Assert.Equal(MemoryPressure.Elevated, Next(MemoryPressure.Normal, 86));
        Assert.Equal(MemoryPressure.Elevated, Next(MemoryPressure.Elevated, 81));
        Assert.Equal(MemoryPressure.Normal, Next(MemoryPressure.Elevated, 79));

        // Without a high-load threshold the machine signal is ignored.
        Assert.Equal(
            MemoryPressure.Normal,
            MemoryBudget.ComputePressure(MemoryPressure.Normal, new MemoryStatus(total, 99 * GiB, 0, 1 * GiB, 0), 8 * GiB));
    }

    [Fact]
    public void CriticalTrimsEveryCacheInPriorityOrderAndCompacts()
    {
        var status = new FixedStatus { Status = Process(1100) };
        var time = new ManualTime();
        var compactions = 0;
        using var budget = CreateBudget(status, time, 1000, () => compactions++);
        var calls = new List<string>();
        var scene = new RecordingCache("scene", 40, 10, calls);
        var ui = new RecordingCache("ui", 0, 10, calls);
        var geometry = new RecordingCache("geometry", 20, 10, calls);
        var textures = new RecordingCache("textures", 10, 10, calls);
        budget.Register(scene);
        budget.Register(ui);
        budget.Register(geometry);
        budget.Register(textures);
        budget.Register(ui);

        budget.Tick();

        Assert.Equal(MemoryPressure.Critical, budget.Level);
        Assert.Equal(new[] { "ui", "textures", "geometry", "scene" }, calls);
        Assert.All(ui.Levels, level => Assert.Equal(MemoryPressure.Critical, level));
        Assert.Equal(1, compactions);
        GC.KeepAlive(scene);
        GC.KeepAlive(geometry);
        GC.KeepAlive(textures);
    }

    [Fact]
    public void ElevatedStopsOnceTheExcessOverTheLowWatermarkIsReleased()
    {
        // 900 of 1000: Elevated; the low watermark is 750, so 150 bytes must go.
        var status = new FixedStatus { Status = Process(900) };
        var time = new ManualTime();
        var compactions = 0;
        using var budget = CreateBudget(status, time, 1000, () => compactions++);
        var calls = new List<string>();
        var cheap = new RecordingCache("cheap", 0, 200, calls);
        var costly = new RecordingCache("costly", 40, 200, calls);
        budget.Register(costly);
        budget.Register(cheap);

        budget.Tick();

        Assert.Equal(MemoryPressure.Elevated, budget.Level);
        Assert.Equal(new[] { "cheap" }, calls);
        Assert.Equal(MemoryPressure.Elevated, cheap.Levels.Single());
        Assert.Equal(0, compactions);
        GC.KeepAlive(costly);
    }

    [Fact]
    public void ElevatedDoesNotRetrimUntilAGen2CollectionReflectsTheLastTrim()
    {
        var status = new FixedStatus { Status = Process(900, gen2: 5) };
        var time = new ManualTime();
        using var budget = CreateBudget(status, time, 1000);
        var calls = new List<string>();
        var cache = new RecordingCache("cache", 0, 200, calls);
        budget.Register(cache);

        budget.Tick();
        Assert.Single(calls);

        // Within the Elevated trim interval: nothing.
        time.Now = TimeSpan.FromSeconds(5);
        budget.Tick();
        Assert.Single(calls);

        // Interval passed but no gen2 yet: the 200 bytes already released cover the 150 excess.
        time.Now = TimeSpan.FromSeconds(12);
        budget.Tick();
        Assert.Single(calls);

        // A gen2 ran and the process is still over the watermark: trim again.
        status.Status = Process(900, gen2: 6);
        time.Now = TimeSpan.FromSeconds(24);
        budget.Tick();
        Assert.Equal(2, calls.Count);
    }

    [Fact]
    public void AnElevatedTrimThatFindsNothingBacksOffUntilTheProcessGrows()
    {
        var status = new FixedStatus { Status = Process(900) };
        var time = new ManualTime();
        var calls = new List<string>();
        var collections = 0;
        using var budget = new MemoryBudget(
            new MemoryBudgetOptions { OverrideBytes = 1000, QuietDelay = TimeSpan.Zero },
            status,
            time,
            () => { },
            () => collections++);
        var cache = new RecordingCache("cache", 0, 1, calls);
        budget.Register(cache);

        void TickAt(int seconds, int expected)
        {
            time.Now = TimeSpan.FromSeconds(seconds);
            budget.Tick();
            Assert.Equal(expected, calls.Count);
        }

        TickAt(0, 1);
        TickAt(12, 1);
        TickAt(20, 2);
        TickAt(50, 2);
        TickAt(60, 3);

        // 30 more of 1000: worth a look before the 80 s are over
        status.Status = Process(930);
        TickAt(72, 4);
        TickAt(84, 4);
        Assert.Equal(4, collections);
        GC.KeepAlive(cache);
    }

    [Fact]
    public void CompactionIsRateLimitedAndBacksOffWhenItRecoversLittle()
    {
        var status = new FixedStatus { Status = Process(1100) };
        var time = new ManualTime();
        var compactions = 0;
        using var budget = CreateBudget(status, time, 1000, () => compactions++);

        budget.Tick();
        Assert.Equal(1, compactions);

        time.Now = TimeSpan.FromSeconds(2);
        budget.Tick();
        time.Now = TimeSpan.FromSeconds(29);
        budget.Tick();
        Assert.Equal(1, compactions);

        // Nothing was recovered, so the 30 s interval doubled to 60 s.
        time.Now = TimeSpan.FromSeconds(31);
        budget.Tick();
        Assert.Equal(1, compactions);

        time.Now = TimeSpan.FromSeconds(60);
        budget.Tick();
        Assert.Equal(2, compactions);

        // Next interval is 120 s.
        time.Now = TimeSpan.FromSeconds(150);
        budget.Tick();
        Assert.Equal(2, compactions);
        time.Now = TimeSpan.FromSeconds(180);
        budget.Tick();
        Assert.Equal(3, compactions);
    }

    [Fact]
    public void EffectiveCompactionKeepsTheBaseInterval()
    {
        var status = new FixedStatus { Status = Process(1100) };
        var time = new ManualTime();
        var compactions = 0;
        using var budget = CreateBudget(status, time, 1000, () =>
        {
            compactions++;
            status.Status = Process(600);
        });

        budget.Tick();
        Assert.Equal(1, compactions);

        status.Status = Process(1100);
        time.Now = TimeSpan.FromSeconds(30);
        budget.Tick();
        Assert.Equal(2, compactions);
    }

    [Fact]
    public void CompactionThatLeavesTheLevelCriticalBacksOffEvenWhenItRecoversALot()
    {
        // The floor (1100) is above the budget: each compaction sweeps 200 bytes of garbage and changes nothing.
        var status = new FixedStatus { Status = Process(1300) };
        var time = new ManualTime();
        var compactions = 0;
        using var budget = CreateBudget(status, time, 1000, () =>
        {
            compactions++;
            status.Status = Process(1100);
        });

        budget.Tick();
        Assert.Equal(1, compactions);

        status.Status = Process(1300);
        time.Now = TimeSpan.FromSeconds(31);
        budget.Tick();
        Assert.Equal(1, compactions);

        time.Now = TimeSpan.FromSeconds(60);
        budget.Tick();
        Assert.Equal(2, compactions);
        Assert.Equal(MemoryPressure.Critical, budget.Level);
    }

    [Fact]
    public void CriticalSceneTrimSparesTexturesThatJustArrived()
    {
        var scene = new WorldScene();
        var drawn = Guid.NewGuid();
        var arrival = Guid.NewGuid();
        scene.ApplyTexture(new WorldTextureAsset(drawn, 4, 4, new byte[64], false));
        scene.ApplyTexture(new WorldTextureAsset(arrival, 4, 4, new byte[64], false));
        scene.SetActiveTextureIds(new HashSet<Guid> { drawn });
        var second = System.Diagnostics.Stopwatch.Frequency;

        // First sighting starts the clock; inside the grace nothing goes.
        Assert.Equal(0, scene.TrimInactiveTextures(0, 100 * second, 6));
        Assert.Equal(0, scene.TrimInactiveTextures(0, 104 * second, 6));
        Assert.True(scene.TryGetTexture(arrival, out _));

        // Still undrawn after the grace: dropped, and gated until a frame draws it.
        Assert.True(scene.TrimInactiveTextures(0, 106 * second, 6) > 0);
        Assert.False(scene.TryGetTexture(arrival, out _));
        Assert.True(scene.TryGetTexture(drawn, out _));
        Assert.True(scene.IsInactiveEvictedTexture(arrival));

        // The budget's Critical trim uses the grace: a fresh arrival survives it.
        var late = Guid.NewGuid();
        scene.ApplyTexture(new WorldTextureAsset(late, 4, 4, new byte[64], false));
        Assert.Equal(0, ((ITrimmableCache)scene).Trim(MemoryPressure.Critical));
        Assert.True(scene.TryGetTexture(late, out _));
    }

    [Fact]
    public void DeferredTexturesLoadWhenAMeshFirstReferencesThem()
    {
        var scene = new WorldScene();
        var held = Guid.NewGuid();
        var drawn = Guid.NewGuid();
        var far = Guid.NewGuid();
        var later = Guid.NewGuid();
        scene.ApplyTexture(new WorldTextureAsset(held, 4, 4, new byte[64], false));

        // Before the renderer reports anything, nothing is referenced: unknown textures wait.
        Assert.False(scene.DeferTextureUntilReferenced(held));
        Assert.True(scene.DeferTextureUntilReferenced(far));
        Assert.True(scene.DeferTextureUntilReferenced(later));
        Assert.True(scene.DeferTextureUntilReferenced(later));
        Assert.Equal(2, scene.TexturesDeferred);
        Assert.Equal(2, scene.DeferredTextureCount);

        // A texture a built mesh already references is loaded at once.
        scene.SetActiveTextureIds(new HashSet<Guid> { held, drawn });
        Assert.False(scene.DeferTextureUntilReferenced(drawn));
        var reloads = new List<Guid>();
        scene.DrainTextureReloadRequests(reloads);
        Assert.Empty(reloads);

        // A mesh that uses a waiting texture is built: its load is queued once.
        scene.SetActiveTextureIds(new HashSet<Guid> { held, drawn, later });
        scene.DrainTextureReloadRequests(reloads);
        Assert.Equal([later], reloads);
        Assert.Equal(1, scene.DeferredTexturesActivated);
        Assert.Equal(1, scene.DeferredTextureCount);
        reloads.Clear();
        scene.SetActiveTextureIds(new HashSet<Guid> { held, drawn, later });
        scene.DrainTextureReloadRequests(reloads);
        Assert.Empty(reloads);

        // Leaving lite mode loads whatever is still waiting.
        Assert.Equal(1, scene.ReleaseDeferredTextures());
        scene.DrainTextureReloadRequests(reloads);
        Assert.Equal([far], reloads);
        Assert.Equal(0, scene.DeferredTextureCount);
    }

    [Fact]
    public void AnArrivingTextureIsNoLongerDeferred()
    {
        var scene = new WorldScene();
        var texture = Guid.NewGuid();
        Assert.True(scene.DeferTextureUntilReferenced(texture));
        scene.ApplyTexture(new WorldTextureAsset(texture, 4, 4, new byte[64], false));
        Assert.Equal(0, scene.DeferredTextureCount);
        Assert.Equal(0, scene.ReleaseDeferredTextures());
    }

    [Fact]
    public void RequestedCompactionRunsOnceOnTheNextSampleWhenWorthwhile()
    {
        // 600 of 1000 is Normal pressure but above the 50% floor for a requested compaction.
        var status = new FixedStatus { Status = Process(600) };
        var time = new ManualTime();
        var compactions = 0;
        using var budget = CreateBudget(status, time, 1000, () => compactions++);

        budget.Tick();
        Assert.Equal(0, compactions);

        budget.RequestCompaction("teleport");
        budget.RequestCompaction("region-change");
        time.Now = TimeSpan.FromSeconds(2);
        budget.Tick();
        Assert.Equal(1, compactions);
        Assert.Equal(MemoryPressure.Normal, budget.Level);

        // Collapsed into one; the next sample does nothing.
        time.Now = TimeSpan.FromSeconds(4);
        budget.Tick();
        Assert.Equal(1, compactions);
    }

    [Fact]
    public void RequestedCompactionIsSkippedWhenSmallRecentOrMonitorOnly()
    {
        var status = new FixedStatus { Status = Process(400) };
        var time = new ManualTime();
        var compactions = 0;
        using var budget = CreateBudget(status, time, 1000, () => compactions++);

        // Below half the budget: not worth a pause.
        budget.RequestCompaction("teleport");
        budget.Tick();
        Assert.Equal(0, compactions);

        status.Status = Process(700);
        time.Now = TimeSpan.FromSeconds(2);
        budget.RequestCompaction("teleport");
        budget.Tick();
        Assert.Equal(1, compactions);

        // Within the 2 min spacing of the previous compaction.
        time.Now = TimeSpan.FromSeconds(60);
        budget.RequestCompaction("teleport");
        budget.Tick();
        Assert.Equal(1, compactions);

        time.Now = TimeSpan.FromSeconds(125);
        budget.RequestCompaction("teleport");
        budget.Tick();
        Assert.Equal(2, compactions);

        var monitorCompactions = 0;
        using var monitor = CreateBudget(
            new FixedStatus { Status = Process(900) },
            new ManualTime(),
            1000,
            () => monitorCompactions++,
            trimming: false);
        monitor.RequestCompaction("teleport");
        monitor.Tick();
        Assert.Equal(0, monitorCompactions);
    }

    [Fact]
    public void RequestedCompactionRunsForLargeObjectHeapFragmentationBelowTheRatio()
    {
        // 300 of 1000 is below the 50% floor, but 1 GB of LOH free space is worth the pause on its own.
        var status = new FixedStatus { Status = Process(300) with { LargeObjectFragmentedBytes = 1024L * 1024 * 1024 } };
        var time = new ManualTime();
        var compactions = 0;
        using var budget = CreateBudget(status, time, 1000, () => compactions++);

        budget.RequestCompaction("region-change");
        budget.Tick();
        Assert.Equal(1, compactions);

        status.Status = Process(300) with { LargeObjectFragmentedBytes = 100L * 1024 * 1024 };
        time.Now = TimeSpan.FromMinutes(3);
        budget.RequestCompaction("region-change");
        budget.Tick();
        Assert.Equal(1, compactions);
    }

    [Fact]
    public void IdleCompactionWaitsForQuietInputAndRunsOncePerIdlePeriod()
    {
        var status = new FixedStatus { Status = Process(300) with { LargeObjectFragmentedBytes = 1536L * 1024 * 1024 } };
        var time = new ManualTime();
        var compactions = 0;
        using var budget = CreateBudget(status, time, 1000, () => compactions++);

        // Input keeps arriving: no compaction however fragmented the heap is.
        time.Now = TimeSpan.FromSeconds(15);
        budget.NotifyUserActivity();
        time.Now = TimeSpan.FromSeconds(30);
        budget.Tick();
        Assert.Equal(0, compactions);

        // 20 s of quiet: one compaction.
        time.Now = TimeSpan.FromSeconds(36);
        budget.Tick();
        Assert.Equal(1, compactions);

        // Still idle (and past the 2 min spacing): no second compaction without new input.
        time.Now = TimeSpan.FromMinutes(5);
        budget.Tick();
        Assert.Equal(1, compactions);

        // New input, then quiet again: the next idle period compacts once more.
        budget.NotifyUserActivity();
        time.Now = TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(21);
        budget.Tick();
        Assert.Equal(2, compactions);

        // Below the fragmentation threshold an idle period does nothing.
        status.Status = Process(300) with { LargeObjectFragmentedBytes = 100L * 1024 * 1024 };
        budget.NotifyUserActivity();
        time.Now = TimeSpan.FromMinutes(9);
        budget.Tick();
        Assert.Equal(2, compactions);
    }

    [Fact]
    public void OnAPhoneGrowthIsCompactedWhateverThePressure()
    {
        const long MiB = 1024 * 1024;
        var status = new FixedStatus { Status = Process(500 * MiB) };
        var time = new ManualTime();
        var compactions = 0;
        using var budget = new MemoryBudget(MemoryBudgetOptions.Phone, status, time, () => compactions++);

        void Check(double minutes, long megabytes, int expected, bool touched = false)
        {
            time.Now = TimeSpan.FromMinutes(minutes);
            if (touched)
            {
                budget.NotifyUserActivity();
            }

            status.Status = Process(megabytes * MiB);
            budget.Tick();
            Assert.Equal(expected, compactions);
        }

        Check(0.5, 500, 0);
        Check(1.1, 500, 1);

        // Little growth, then much, then much again too soon
        Check(5, 700, 1);
        Check(6, 800, 2);
        Check(6.5, 1200, 2);
        Check(7.1, 1200, 3);

        // What it could not give back is in use and does not count again
        Check(20, 1300, 3);

        // With a finger on the screen it waits, but not for ever
        Check(22, 1600, 3, touched: true);
        Check(22.02, 1600, 3);
        Check(22.1, 1600, 4);
        Check(30, 2150, 5, touched: true);
    }

    [Fact]
    public void GrowthThatComesBackAtOnceIsCompactedMoreAndMoreSeldom()
    {
        const long MiB = 1024 * 1024;
        var status = new FixedStatus { Status = Process(900 * MiB) };
        var time = new ManualTime();
        var at = new List<double>();
        using var budget = new MemoryBudget(MemoryBudgetOptions.Phone, status, time, () =>
        {
            at.Add(time.Now.TotalMinutes);
            status.Status = Process(900 * MiB);
        });

        void Run(int fromSecond, int toSecond)
        {
            for (var second = fromSecond; second < toSecond; second += 2)
            {
                time.Now = TimeSpan.FromSeconds(second);
                budget.Tick();
                // Back within a few seconds
                status.Status = Process(1300 * MiB);
            }
        }

        Run(0, 20 * 60);
        Assert.Equal([1, 2, 4, 8, 13, 18], at.Select(minutes => Math.Round(minutes)));

        // The view was closed: as at the start
        at.Clear();
        budget.CompactAfter("closed", TimeSpan.Zero);
        Run(20 * 60, (22 * 60) + 30);
        Assert.Equal([20, 21], at.Select(minutes => Math.Round(minutes)));
    }

    [Fact]
    public void AClosedViewIsCompactedOnceHoweverLittleItGivesBack()
    {
        const long MiB = 1024 * 1024;
        var status = new FixedStatus { Status = Process(300 * MiB) };
        var time = new ManualTime();
        var compactions = 0;
        using var budget = new MemoryBudget(MemoryBudgetOptions.Phone, status, time, () => compactions++);

        void Check(double seconds, int expected)
        {
            time.Now = TimeSpan.FromSeconds(seconds);
            budget.Tick();
            Assert.Equal(expected, compactions);
        }

        budget.CompactAfter("closed", TimeSpan.FromSeconds(12));
        Check(11, 0);
        Check(12, 1);
        Check(13, 1);

        // So soon after another one too
        budget.CompactAfter("closed", TimeSpan.FromSeconds(12));
        Check(26, 2);

        // Opened again before
        budget.CompactAfter("closed", TimeSpan.FromSeconds(12));
        budget.CompactAfter("opened");
        Check(50, 2);

        // More than once, each time counted from now
        budget.CompactAfter("closed", TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(80));
        Check(58, 3);
        Check(129, 3);
        Check(130, 4);
        Check(300, 4);
    }

    [Fact]
    public void ASmallHeapIsCompactedAfterUseButNotUnderAFinger()
    {
        const long MiB = 1024 * 1024;
        var status = new FixedStatus { Status = Process(300 * MiB) with { HeapBytes = 40 * MiB } };
        var time = new ManualTime();
        var compactions = 0;
        using var budget = new MemoryBudget(MemoryBudgetOptions.Phone, status, time, () => compactions++) { SmallHeapGrowthBytes = 10 * MiB };

        void Check(double seconds, int expected, long heap, bool touched = false)
        {
            time.Now = TimeSpan.FromSeconds(seconds);
            if (touched)
            {
                budget.NotifyUserActivity();
            }

            status.Status = Process(300 * MiB) with { HeapBytes = 30 * MiB, UnusedCommittedBytes = (heap - 30) * MiB };
            budget.Tick();
            Assert.Equal(expected, compactions);
        }

        budget.CompactAfter("signed in", TimeSpan.Zero);
        Check(1, 1, 40);
        Check(200, 1, 49);
        Check(210, 1, 60, touched: true);
        Check(229, 1, 60);
        Check(231, 2, 60);

        // What the array pools kept, but not while something is touched
        Check(296, 2, 60);
        Check(298, 2, 60, touched: true);
        Check(302, 3, 45);
        Check(304, 4, 45);

        // From then on nothing, until it has grown again
        Check(900, 4, 50);
        Check(901, 5, 56);

        budget.CompactAfter("the 3D world is shown");
        budget.SmallHeapGrowthBytes = 0;
        Check(2000, 5, 90);
    }

    [Fact]
    public void AViewerLeftAloneTidiesItsHeapAgainAndAgain()
    {
        const long Worthwhile = MemoryBudget.QuietCompactionWorthwhileBytes;
        var status = new FixedStatus { Status = Process(300) with { LargeObjectFragmentedBytes = Worthwhile } };
        var time = new ManualTime();
        var collections = 0;
        var compactions = 0;
        using var budget = new MemoryBudget(
            new MemoryBudgetOptions { OverrideBytes = 1000 }, status, time, () => compactions++, () => collections++);
        void TickAt(double minutes)
        {
            time.Now = TimeSpan.FromMinutes(minutes);
            budget.Tick();
        }

        TickAt(1.9);
        Assert.Equal((0, 0), (collections, compactions));

        // First the background collection, which finds the free space; the compaction when it is over
        TickAt(2);
        TickAt(2.1);
        Assert.Equal((1, 0), (collections, compactions));
        TickAt(2.3);
        Assert.Equal((1, 1), (collections, compactions));

        // Again after ten minutes, without any input. Nothing to gain this time: the next one waits twice as long
        TickAt(11.9);
        Assert.Equal(1, collections);
        status.Status = Process(300);
        TickAt(12);
        TickAt(12.3);
        Assert.Equal((2, 1), (collections, compactions));
        TickAt(31);
        Assert.Equal(2, collections);
        TickAt(32);
        Assert.Equal(3, collections);

        // The user is back before the compaction: no pause
        status.Status = Process(300) with { LargeObjectFragmentedBytes = Worthwhile };
        budget.NotifyUserActivity();
        TickAt(32.3);
        Assert.Equal((3, 1), (collections, compactions));
    }

    [Fact]
    public void ARegionLetGoOfIsCollectedSoonAndTidiedAtTheNextQuietMoment()
    {
        var status = new FixedStatus { Status = Process(300) };
        var time = new ManualTime();
        var collections = 0;
        var compactions = 0;
        using var budget = new MemoryBudget(
            new MemoryBudgetOptions { OverrideBytes = 1000 }, status, time, () => compactions++, () => collections++);
        void TickAt(double minutes)
        {
            time.Now = TimeSpan.FromMinutes(minutes);
            budget.Tick();
        }

        // Someone is steering: only the collection in the background, once
        TickAt(1);
        budget.NotifyUserActivity();
        budget.NoteRegionReleased();
        TickAt(1.4);
        Assert.Equal(0, collections);
        TickAt(1.5);
        TickAt(2);
        Assert.Equal((1, 0), (collections, compactions));

        // Nobody for two minutes: the round, which finds nothing, so the next one is far off
        TickAt(3);
        TickAt(3.3);
        Assert.Equal((2, 0), (collections, compactions));

        // A script teleports them on: one round, not a collection and a round
        budget.NoteRegionReleased();
        status.Status = Process(300) with { LargeObjectFragmentedBytes = MemoryBudget.QuietCompactionWorthwhileBytes };
        TickAt(3.8);
        Assert.Equal((3, 0), (collections, compactions));
        TickAt(4.1);
        Assert.Equal((3, 1), (collections, compactions));
    }

    [Fact]
    public void CachesAreTidiedEveryTenSecondsWithoutAnyPressure()
    {
        var time = new ManualTime();
        using var budget = CreateBudget(new FixedStatus { Status = Process(300) }, time, 1000, () => { });
        var cache = new TidiedCache();
        budget.Register(cache);
        foreach (var seconds in (int[])[2, 10, 12, 19, 20])
        {
            time.Now = TimeSpan.FromSeconds(seconds);
            budget.Tick();
        }

        Assert.Equal((2, 0), (cache.Tidied, cache.Trimmed));
    }

    private sealed class TidiedCache : ITrimmableCache
    {
        public int Tidied { get; private set; }

        public int Trimmed { get; private set; }

        public string Name => "tidied";

        public int TrimPriority => 0;

        public long EstimatedBytes => 0;

        public long Trim(MemoryPressure level)
        {
            Trimmed++;
            return 0;
        }

        public void TidyIdle() => Tidied++;
    }

    [Theory]
    [InlineData(512, 900, 1)]
    [InlineData(300, 600, 0)]
    [InlineData(150, 130, 1)]
    [InlineData(100, 50, 0)]
    public void WhatTheCollectorKeepsUnusedIsGivenBackAtAQuietMomentOnly(long unusedMegabytes, long heapMegabytes, int expected)
    {
        var status = new FixedStatus { Status = Process(300) with { UnusedCommittedBytes = unusedMegabytes << 20, HeapBytes = heapMegabytes << 20 } };
        var time = new ManualTime();
        var compactions = 0;
        using var budget = new MemoryBudget(
            new MemoryBudgetOptions { OverrideBytes = 1000 }, status, time, () => compactions++, () => { });
        time.Now = TimeSpan.FromMinutes(1);
        budget.NotifyUserActivity();
        budget.RequestCompaction("region-change");
        budget.Tick();
        Assert.Equal(0, compactions);

        time.Now = TimeSpan.FromMinutes(3);
        budget.Tick();
        time.Now = TimeSpan.FromMinutes(3.3);
        budget.Tick();
        Assert.Equal(expected, compactions);
    }

    [Fact]
    public void RequestedCompactionDoesNotChangeThePressureBackOff()
    {
        // Critical pressure compacts at 0 s; a requested compaction at 125 s recovers nothing, but the
        // pressure interval must stay at its base 30 s rather than doubling.
        var status = new FixedStatus { Status = Process(700) };
        var time = new ManualTime();
        var compactions = 0;
        using var budget = CreateBudget(status, time, 1000, () => compactions++);

        budget.RequestCompaction("teleport");
        budget.Tick();
        Assert.Equal(1, compactions);

        status.Status = Process(1100);
        time.Now = TimeSpan.FromSeconds(10);
        budget.Tick();
        Assert.Equal(1, compactions);
        time.Now = TimeSpan.FromSeconds(30);
        budget.Tick();
        Assert.Equal(2, compactions);
    }

    [Fact]
    public void DescribeReportsCollectorState()
    {
        using var budget = CreateBudget(new FixedStatus { Status = Process(100) }, new ManualTime(), 1000);
        budget.Tick();

        var json = System.Text.Json.JsonSerializer.Serialize(budget.Describe());

        Assert.Contains("\"gc\":", json, StringComparison.Ordinal);
        Assert.Contains("\"latencyMode\":", json, StringComparison.Ordinal);
        Assert.Contains("\"requestedCompactions\":0", json, StringComparison.Ordinal);
    }

    [Fact]
    public void MonitorOnlyModeNeverTrimsOrCompacts()
    {
        var status = new FixedStatus { Status = Process(1100) };
        var time = new ManualTime();
        var compactions = 0;
        using var budget = CreateBudget(status, time, 1000, () => compactions++, trimming: false);
        var calls = new List<string>();
        var cache = new RecordingCache("cache", 0, 200, calls);
        budget.Register(cache);

        budget.Tick();

        Assert.Equal(MemoryPressure.Critical, budget.Level);
        Assert.Empty(calls);
        Assert.Equal(0, compactions);
    }

    [Fact]
    public void NormalPressureLeavesCachesAlone()
    {
        var status = new FixedStatus { Status = Process(500) };
        var time = new ManualTime();
        using var budget = CreateBudget(status, time, 1000);
        var calls = new List<string>();
        var cache = new RecordingCache("cache", 0, 200, calls);
        budget.Register(cache);

        budget.Tick();

        Assert.Equal(MemoryPressure.Normal, budget.Level);
        Assert.Empty(calls);
        Assert.NotNull(budget.Describe());
    }

    [Fact]
    public async Task UiImageCacheTrimToEvictsLeastRecentlyUsedCompletedEntries()
    {
        var cache = new UiImageCache<string, byte[]>(16, 1024, value => value.LongLength);
        await cache.GetOrAdd("old", _ => Task.FromResult<byte[]?>(new byte[100]));
        await cache.GetOrAdd("middle", _ => Task.FromResult<byte[]?>(new byte[100]));
        await cache.GetOrAdd("new", _ => Task.FromResult<byte[]?>(new byte[100]));
        await cache.GetOrAdd("old", _ => Task.FromResult<byte[]?>(new byte[1]));

        var released = cache.TrimTo(150);

        Assert.Equal(200L, released);
        Assert.Equal(100L, cache.RetainedBytes);
        Assert.Equal(1, cache.Count);
        Assert.Equal(100, (await cache.GetOrAdd("old", _ => Task.FromResult<byte[]?>(new byte[1])))!.Length);
    }

    [Fact]
    public void InactiveEvictedTexturesAreSkippedUntilDrawnThenQueuedForReload()
    {
        var scene = new WorldScene();
        var offscreen = Guid.NewGuid();
        var visible = Guid.NewGuid();
        scene.ApplyTexture(new WorldTextureAsset(offscreen, 4, 4, new byte[64], false));
        scene.ApplyTexture(new WorldTextureAsset(visible, 4, 4, new byte[64], false));
        scene.SetActiveTextureIds(new HashSet<Guid> { visible });

        scene.TrimInactiveTextures(0);
        Assert.False(scene.TryGetTexture(offscreen, out _));
        // An object update must not load it again while nothing draws it.
        Assert.True(scene.IsInactiveEvictedTexture(offscreen));
        Assert.False(scene.IsInactiveEvictedTexture(visible));

        // Once an active mesh references it, the scene queues the reload itself.
        scene.SetActiveTextureIds(new HashSet<Guid> { visible, offscreen });
        Assert.False(scene.IsInactiveEvictedTexture(offscreen));
        var reloads = new List<Guid>();
        scene.DrainTextureReloadRequests(reloads);
        Assert.Equal([offscreen], reloads);
        Assert.Equal(1, scene.InactiveEvictedTexturesReactivated);

        // An arrival clears the mark, so a later re-reference does not queue a second reload.
        scene.ApplyTexture(new WorldTextureAsset(offscreen, 4, 4, new byte[64], false));
        scene.SetActiveTextureIds(new HashSet<Guid> { visible });
        scene.SetActiveTextureIds(new HashSet<Guid> { visible, offscreen });
        reloads.Clear();
        scene.DrainTextureReloadRequests(reloads);
        Assert.Empty(reloads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnIdleEvictedTexturesCompressedChainIsDroppedForEveryHolder(bool release)
    {
        // A built mesh keeps the texture map of its snapshot and the texture service keeps its result: the
        // record leaving the scene freed nothing while they still held the same chain.
        var scene = new WorldScene { ReleaseEvictedTextureChains = release };
        var offscreen = Guid.NewGuid();
        var drawn = Guid.NewGuid();
        var chain = new WorldCompressedTexture(WorldTextureCompression.Bc1, 8, 8, [new byte[32], new byte[8]]);
        var keptChain = new WorldCompressedTexture(WorldTextureCompression.Bc1, 8, 8, [new byte[32], new byte[8]]);
        var asset = new WorldTextureAsset(offscreen, 8, 8, [], false) { Compressed = chain };
        scene.ApplyTexture(asset);
        scene.ApplyTexture(new WorldTextureAsset(drawn, 8, 8, [], false) { Compressed = keptChain });
        scene.MarkTextureReloadable(offscreen);
        scene.MarkTextureReloadable(drawn);
        var heldByAMesh = scene.Capture().Textures;
        var notified = new List<Guid>();
        scene.TexturePayloadReleased += notified.Add;

        var second = System.Diagnostics.Stopwatch.Frequency;
        scene.SetActiveTextureIds(new HashSet<Guid> { drawn });
        scene.EvictIdleInactiveTextures(0, 20);
        Assert.True(scene.EvictIdleInactiveTextures(20 * second, 20) > 0);

        Assert.False(scene.TryGetTexture(offscreen, out _));
        Assert.Same(asset, heldByAMesh[offscreen]);
        Assert.Equal(release, chain.IsReleased);
        Assert.Equal(release ? 0 : 40, chain.ByteCount);
        Assert.Equal(2, chain.Levels.Count);
        Assert.Equal(release ? [offscreen] : [], notified);
        Assert.Equal(release ? (1, 40) : (0, 0), scene.IdleInactiveChainsReleased);
        Assert.False(keptChain.IsReleased);
    }

    [Fact]
    public void AMemoryTrimReleasesTheChainAMeshStillHoldsOnTheRenderThread()
    {
        var scene = new WorldScene();
        var gone = Guid.NewGuid();
        var back = Guid.NewGuid();
        var drawnLater = Guid.NewGuid();
        var chains = new Dictionary<Guid, WorldCompressedTexture>();
        foreach (var id in new[] { gone, back, drawnLater })
        {
            chains[id] = new WorldCompressedTexture(WorldTextureCompression.Bc1, 8, 8, [new byte[32], new byte[8]]);
            scene.ApplyTexture(new WorldTextureAsset(id, 8, 8, [], false) { Compressed = chains[id] });
            scene.MarkTextureReloadable(id);
        }

        var heldByAMesh = scene.Capture().Textures;
        var notified = new List<Guid>();
        scene.TexturePayloadReleased += notified.Add;
        scene.SetActiveTextureIds(new HashSet<Guid>());
        Assert.Equal(120, scene.TrimInactiveTextures(0));

        // The trim is on another thread than the uploads: it leaves the chains alone.
        Assert.All(chains.Values, static chain => Assert.False(chain.IsReleased));
        scene.ApplyTexture(heldByAMesh[back]);
        scene.SetActiveTextureIds(new HashSet<Guid> { drawnLater });

        scene.EvictIdleInactiveTextures(0, 20);
        Assert.True(chains[gone].IsReleased);
        Assert.False(chains[back].IsReleased);
        Assert.False(chains[drawnLater].IsReleased);
        Assert.Equal([gone], notified);
        Assert.Equal((1, 40), scene.OrphanedChainsReleased);

        // No longer drawn: now it goes too.
        scene.SetActiveTextureIds(new HashSet<Guid>());
        scene.EvictIdleInactiveTextures(1, 20);
        Assert.True(chains[drawnLater].IsReleased);
        Assert.False(chains[back].IsReleased);
    }

    [Fact]
    public void AReplacedVersionsChainIsReleased()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var small = new WorldCompressedTexture(WorldTextureCompression.Bc1, 4, 4, [new byte[8]]);
        var large = new WorldCompressedTexture(WorldTextureCompression.Bc1, 8, 8, [new byte[32], new byte[8]]);
        scene.ApplyTexture(new WorldTextureAsset(id, 4, 4, [], false) { Compressed = small });
        scene.MarkTextureReloadable(id);
        scene.ApplyTexture(new WorldTextureAsset(id, 8, 8, [], false) { Compressed = large });

        scene.EvictIdleInactiveTextures(0, 20);

        Assert.True(small.IsReleased);
        Assert.False(large.IsReleased);
    }

    [Fact]
    public void AViewLongOutOfSightKeepsOnlyWhatCannotBeLoadedAgain()
    {
        var scene = new WorldScene();
        var compressed = Guid.NewGuid();
        var plain = Guid.NewGuid();
        var bake = Guid.NewGuid();
        scene.ApplyTexture(new WorldTextureAsset(compressed, 8, 8, new byte[256], true)
        {
            Compressed = new WorldCompressedTexture(WorldTextureCompression.Bc1, 8, 8, [new byte[32], new byte[8]]),
        });
        scene.ApplyTexture(new WorldTextureAsset(plain, 4, 4, new byte[64], false));
        scene.ApplyTexture(new WorldTextureAsset(bake, 4, 4, new byte[64], false));
        scene.MarkTextureReloadable(compressed);
        scene.MarkTextureReloadable(plain);
        // Drawn before the view went: that does not keep them
        scene.SetActiveTextureIds(new HashSet<Guid> { compressed, plain, bake });
        Assert.True(scene.TryGetTexture(bake, out var bakeAsset));

        var (count, bytes) = scene.ReleaseUnseenTextures();

        Assert.Equal(2, count);
        Assert.True(bytes >= 256 + 40 + 64);
        Assert.True(scene.TryGetTexture(compressed, out var kept));
        Assert.Empty(kept!.Rgba);
        Assert.True(kept.HasAlpha);
        Assert.True(scene.IsTextureUploaded(compressed));
        Assert.False(scene.TryGetTexture(plain, out _));
        Assert.Equal(bakeAsset!.RetainedByteCount + kept.RetainedByteCount, scene.TextureBytes);
        Assert.Same(bakeAsset, scene.Capture().Textures[bake]);

        // The renderer asks for what it draws
        scene.RequestTextureReload(compressed);
        var reloads = new List<Guid>();
        scene.DrainTextureReloadRequests(reloads);
        Assert.Equal([compressed], reloads);
        Assert.Equal((0, 0L), scene.ReleaseUnseenTextures());
    }

    [Fact]
    public void IdleInactiveTexturesAreEvictedAfterTheTimeoutAndReloadWhenDrawn()
    {
        var scene = new WorldScene();
        var offscreen = Guid.NewGuid();
        var visible = Guid.NewGuid();
        var flicker = Guid.NewGuid();
        var bake = Guid.NewGuid();
        foreach (var id in (Guid[])[offscreen, visible, flicker, bake])
        {
            scene.ApplyTexture(new WorldTextureAsset(id, 4, 4, new byte[64], false));
        }

        scene.MarkTextureReloadable(offscreen);
        scene.MarkTextureReloadable(visible);
        scene.MarkTextureReloadable(flicker);
        // bake is not reloadable by id, so it must never be evicted here.
        var second = System.Diagnostics.Stopwatch.Frequency;
        scene.SetActiveTextureIds(new HashSet<Guid> { visible });
        Assert.Equal(0, scene.EvictIdleInactiveTextures(0, 20));
        Assert.Equal(0, scene.EvictIdleInactiveTextures(10 * second, 20));

        // Drawn for one sweep: its idle clock restarts.
        scene.SetActiveTextureIds(new HashSet<Guid> { visible, flicker });
        Assert.Equal(0, scene.EvictIdleInactiveTextures(15 * second, 20));
        scene.SetActiveTextureIds(new HashSet<Guid> { visible });

        Assert.Equal(64, scene.EvictIdleInactiveTextures(20 * second, 20));
        Assert.False(scene.TryGetTexture(offscreen, out _));
        Assert.True(scene.TryGetTexture(visible, out _));
        Assert.True(scene.TryGetTexture(flicker, out _));
        Assert.True(scene.TryGetTexture(bake, out _));
        Assert.True(scene.IsInactiveEvictedTexture(offscreen));
        Assert.Equal(1, scene.IdleInactiveTexturesEvicted);

        Assert.Equal(64, scene.EvictIdleInactiveTextures(40 * second, 20));
        Assert.False(scene.TryGetTexture(flicker, out _));

        // Drawn again: the scene queues the reload itself.
        scene.SetActiveTextureIds(new HashSet<Guid> { visible, offscreen });
        var reloads = new List<Guid>();
        scene.DrainTextureReloadRequests(reloads);
        Assert.Equal([offscreen], reloads);
    }

    [Fact]
    public void SceneTrimKeepsActiveAndRetainedTextures()
    {
        var scene = new WorldScene();
        var cold = Guid.NewGuid();
        var active = Guid.NewGuid();
        var retained = Guid.NewGuid();
        var recent = Guid.NewGuid();
        scene.ApplyTexture(new WorldTextureAsset(cold, 4, 4, new byte[64], false));
        scene.ApplyTexture(new WorldTextureAsset(active, 4, 4, new byte[64], false));
        scene.ApplyTexture(new WorldTextureAsset(retained, 4, 4, new byte[64], false) { Retain = true });
        scene.ApplyTexture(new WorldTextureAsset(recent, 4, 4, new byte[64], false));

        // Before the renderer reports its active set nothing is evicted.
        Assert.Equal(0, scene.TrimInactiveTextures(0));
        Assert.Equal(4, scene.TextureCount);

        scene.SetActiveTextureIds(new HashSet<Guid> { active });
        var perTexture = scene.TextureBytes / 4;

        // Least recently used first: the cold texture goes before the recent one.
        Assert.Equal(perTexture, scene.TrimInactiveTextures(scene.TextureBytes - 1));
        Assert.False(scene.TryGetTexture(cold, out _));
        Assert.True(scene.TryGetTexture(recent, out _));

        scene.TrimInactiveTextures(0);
        Assert.Equal(2, scene.TextureCount);
        Assert.True(scene.TryGetTexture(active, out _));
        Assert.True(scene.TryGetTexture(retained, out _));
    }

    [Fact]
    public async Task TextureServiceTrimReleasesPixelsAndReloadsAtTheSameDimension()
    {
        var service = new WorldTextureAssetService();
        var id = Guid.NewGuid();
        var dimensions = new List<int>();
        Task<WorldTextureAsset?> Download(int dimension)
        {
            lock (dimensions)
            {
                dimensions.Add(dimension);
            }

            return Task.FromResult<WorldTextureAsset?>(new WorldTextureAsset(id, 256, 256, new byte[256 * 256 * 4], false));
        }

        var first = await service.GetForTestAsync(id, bake: false, Download);
        Assert.NotNull(first);
        // The completion continuation records the bytes off-thread.
        for (var attempt = 0; attempt < 200 && service.CachedBytes == 0; attempt++)
        {
            await Task.Delay(5);
        }

        Assert.True(service.CachedBytes > 0);
        Assert.True(service.TrimCompletedTo(0) > 0);
        Assert.Equal(0, service.CachedBytes);
        Assert.Equal(0, service.LiveResultBytes);
        // A second trim has nothing left to release.
        Assert.Equal(0, service.TrimCompletedTo(0));

        var second = await service.GetForTestAsync(id, bake: false, Download);
        Assert.NotNull(second);
        Assert.Equal(1, service.ReleasedReloads);
        Assert.Equal(2, dimensions.Count);
        // The reload never asks for less than the released entry had reached (its 256 px result).
        Assert.True(dimensions[1] >= 256);
    }

    [Fact]
    public void ScenePreviewNeverReplacesTheFullTexture()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var full = new WorldTextureAsset(id, 8, 8, new byte[256], false);
        scene.ApplyTexture(full);
        var revision = scene.Capture().TextureRevision;

        scene.ApplyTexture(new WorldTextureAsset(id, 4, 4, new byte[64], false) { Preview = true });
        Assert.Equal(1, scene.TexturePreviewDowngradesIgnored);
        Assert.Equal(revision, scene.Capture().TextureRevision);
        Assert.True(scene.TryGetTexture(id, out var resident));
        Assert.Equal(8, resident!.Width);

        // A preview may still replace another preview, and a full texture always replaces a preview.
        var other = Guid.NewGuid();
        scene.ApplyTexture(new WorldTextureAsset(other, 4, 4, new byte[64], false) { Preview = true });
        scene.ApplyTexture(new WorldTextureAsset(other, 8, 8, new byte[256], false));
    }

    [Fact]
    public void SceneReleasesAnUploadedPayloadAndAsksForItAgain()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var compressed = new WorldCompressedTexture(WorldTextureCompression.Bc1, 8, 8, [new byte[32], new byte[8]]);
        var released = new List<Guid>();
        scene.TexturePayloadReleased += released.Add;
        scene.ApplyTexture(new WorldTextureAsset(id, 8, 8, [], false) { Compressed = compressed });

        // Only textures the service can load again give up their payload.
        Assert.False(scene.ReleaseTexturePayload(id));
        Assert.False(scene.IsTextureUploaded(id));
        scene.RequestTextureReload(id);
        var requests = new List<Guid>();
        scene.DrainTextureReloadRequests(requests);
        Assert.Empty(requests);

        scene.MarkTextureReloadable(id);
        var before = scene.Capture().TextureRevision;
        Assert.True(scene.ReleaseTexturePayload(id));
        Assert.True(compressed.IsReleased);
        Assert.Equal(0, compressed.ByteCount);
        Assert.True(scene.IsTextureUploaded(id));
        Assert.Equal([id], released);
        Assert.Equal(40, scene.TexturePayloadBytesReleased);
        // The record stays (dimensions, alpha state) and nothing is republished.
        Assert.True(scene.TryGetTexture(id, out var resident));
        Assert.Equal(8, resident!.Width);
        Assert.Equal(before, scene.Capture().TextureRevision);
        Assert.False(scene.ReleaseTexturePayload(id));

        scene.RequestTextureReload(id);
        scene.RequestTextureReload(id);
        scene.DrainTextureReloadRequests(requests);
        Assert.Equal([id], requests);
        Assert.Equal(1, scene.TextureReloadsRequested);

        // The reloaded asset carries a fresh payload and replaces the released one.
        var reloaded = new WorldCompressedTexture(WorldTextureCompression.Bc1, 8, 8, [new byte[32], new byte[8]]);
        scene.ApplyTexture(new WorldTextureAsset(id, 8, 8, [], false) { Compressed = reloaded });
        Assert.False(scene.IsTextureUploaded(id));
        Assert.True(scene.TryGetTexture(id, out resident));
        Assert.Same(reloaded, resident!.Compressed);
    }

    [Fact]
    public void GpuEvictionDropsReleasedRecordsOnly()
    {
        var scene = new WorldScene();
        var released = Guid.NewGuid();
        var resident = Guid.NewGuid();
        foreach (var id in new[] { released, resident })
        {
            scene.ApplyTexture(new WorldTextureAsset(id, 8, 8, [], false)
            {
                Compressed = new WorldCompressedTexture(WorldTextureCompression.Bc1, 8, 8, [new byte[32], new byte[8]]),
            });
            scene.MarkTextureReloadable(id);
        }

        Assert.True(scene.ReleaseTexturePayload(released));
        var before = scene.TextureRecordCount;

        // A record that still holds its payload is kept; a released one has nothing left once the GPU copy is gone.
        Assert.Equal(1, scene.ForgetEvictedTextures([released, resident]));
        Assert.Equal(before - 1, scene.TextureRecordCount);
        Assert.False(scene.TryGetTexture(released, out _));
        Assert.True(scene.TryGetTexture(resident, out _));
        Assert.Equal(0, scene.ForgetEvictedTextures([released]));
    }

    [Fact]
    public void AuxiliaryPassLimiterHoldsBackExpensivePassesOnly()
    {
        var limiter = new LibFopSLop.Avalonia.Controls.WorldViewport.AuxiliaryPassLimiter(0.10);
        var frequency = System.Diagnostics.Stopwatch.Frequency;
        Assert.True(limiter.Due(0));

        // A cheap run leaves the pass due on the next frame.
        limiter.Ran(1000, 2.0);
        Assert.True(limiter.Due(1001));

        // A 40 ms run may take 10% of the wall time: next run 400 ms after it started.
        limiter.Ran(frequency, 40.0);
        Assert.False(limiter.Due(frequency + (frequency * 399 / 1000)));
        Assert.True(limiter.Due(frequency + (frequency * 401 / 1000)));
        Assert.Equal(1, limiter.Skips);

        // A run that found nothing to do does not count and stays due.
        limiter.Ran(frequency * 3, 0.01);
        Assert.Equal(2, limiter.Runs);
        Assert.True(limiter.Due(frequency * 3));
    }

    [Fact]
    public async Task WorkBudgetCapacityIncreaseGrantsQueuedWaiters()
    {
        var budget = new WorldWorkBudgetCore(1);
        var first = await budget.AcquireAsync(WorldWorkPriority.Normal);
        var second = budget.AcquireAsync(WorldWorkPriority.Normal).AsTask();
        Assert.False(second.IsCompleted);

        budget.SetCapacity(2);
        using var granted = await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, budget.InUse);
        first.Dispose();
        Assert.Equal(1, budget.InUse);
    }
}
