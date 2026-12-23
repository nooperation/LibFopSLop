// Summarises a dotnet-trace .nettrace capture of the viewer: allocation ticks or CPU samples attributed to
// LibFopSLop call sites. Capture with tools/trace-viewer.ps1 (or dotnet-trace collect -p <pid>
// --profile gc-verbose / cpu-sampling), then:
//   dotnet run --project tools/tracewalk -c Release -- alloc <file.nettrace> [top]
//   dotnet run --project tools/tracewalk -c Release -- cpu <file.nettrace> [top] [methodFilter]
//   dotnet run --project tools/tracewalk -c Release -- threads <file.nettrace> [top]
//   dotnet run --project tools/tracewalk -c Release -- stacks <file.nettrace> [top] [methodFilter] [threadId]
//   dotnet run --project tools/tracewalk -c Release -- cpu <file.nettrace> [top] "!A|B"   (stacks without A or B, idle leaves dropped)
//   dotnet run --project tools/tracewalk -c Release -- gaps <file.nettrace> [top] [markerMethod] [minMs]
//   dotnet run --project tools/tracewalk -c Release -- gc <file.nettrace> [top]   (needs Microsoft-Windows-DotNETRuntime:0x1:4)
//   dotnet run --project tools/tracewalk -c Release -- survive <file.nettrace> [top]   (needs Microsoft-Windows-DotNETRuntime:0x400001:5)
//   dotnet run --project tools/tracewalk -c Release -- gcphases <file.nettrace> [top]  (needs Microsoft-Windows-DotNETRuntime:0x1:5)
//   dotnet run --project tools/tracewalk -c Release -- events <file.nettrace> [top]    (what the capture holds)
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: tracewalk alloc|cpu|threads|stacks|gaps|gc|survive|gcphases|events <file.nettrace> [top] [methodFilter] [threadId]");
    return 1;
}

var mode = args[0];
var path = args[1];
var top = args.Length > 2 ? int.Parse(args[2]) : 40;
var filter = args.Length > 3 ? args[3] : null;
var etlxPath = Path.ChangeExtension(path, ".etlx");
if (File.Exists(etlxPath) == false || File.GetLastWriteTimeUtc(etlxPath) < File.GetLastWriteTimeUtc(path))
{
    etlxPath = TraceLog.CreateFromEventPipeDataFile(path, etlxPath);
}

using var log = new TraceLog(etlxPath);

static string Frame(TraceCallStack stack)
{
    var name = stack.CodeAddress.FullMethodName;
    return string.IsNullOrEmpty(name) ? $"?{stack.CodeAddress.ModuleName}" : name;
}

static bool Ours(string method) => method.StartsWith("LibFopSLop", StringComparison.Ordinal);

// The innermost LibFopSLop frames, so a List<T>.Grow or Array.Resize is charged to the code that caused it.
static string OwnerPath(TraceCallStack? stack, int depth)
{
    var frames = new List<string>(depth);
    for (var frame = stack; frame is not null && frames.Count < depth; frame = frame.Caller)
    {
        var name = Frame(frame);
        if (Ours(name))
        {
            frames.Add(Shorten(name));
        }
    }

    return frames.Count == 0 ? "(no LibFopSLop frame)" : string.Join(" < ", frames);
}

static string Shorten(string method)
{
    var paren = method.IndexOf('(');
    var head = paren > 0 ? method[..paren] : method;
    return head.Replace("LibFopSLop.Avalonia.", string.Empty, StringComparison.Ordinal);
}

void Print(string title, IEnumerable<KeyValuePair<string, double>> rows, string unit, double total)
{
    Console.WriteLine($"== {title}");
    foreach (var (key, value) in rows.OrderByDescending(pair => pair.Value).Take(top))
    {
        Console.WriteLine($"{value,12:N1} {unit} {100 * value / Math.Max(1, total),5:N1}%  {key}");
    }
}

if (mode == "alloc")
{
    var byOwner = new Dictionary<string, double>();
    var byType = new Dictionary<string, double>();
    var byTypeOwner = new Dictionary<string, double>();
    var byLargeOwner = new Dictionary<string, double>();
    double total = 0, large = 0;
    foreach (var tick in log.Events.ByEventType<GCAllocationTickTraceData>())
    {
        var megabytes = tick.AllocationAmount64 / 1048576.0;
        var stack = tick.CallStack();
        var owner = OwnerPath(stack, 3);
        total += megabytes;
        byOwner[owner] = byOwner.GetValueOrDefault(owner) + megabytes;
        byType[tick.TypeName] = byType.GetValueOrDefault(tick.TypeName) + megabytes;
        var key = $"{tick.TypeName} @ {OwnerPath(stack, 2)}";
        byTypeOwner[key] = byTypeOwner.GetValueOrDefault(key) + megabytes;
        if (tick.AllocationKind == GCAllocationKind.Large)
        {
            // The large-object heap is only collected with gen2: what allocates there decides how often that runs.
            large += megabytes;
            byLargeOwner[key] = byLargeOwner.GetValueOrDefault(key) + megabytes;
        }
    }

    Console.WriteLine($"sampled {total:N0} MB over {log.SessionDuration.TotalSeconds:N1} s");
    Print("by owner (innermost LibFopSLop frames)", byOwner, "MB", total);
    Print("by type", byType, "MB", total);
    Print("by type @ owner", byTypeOwner, "MB", total);
    Console.WriteLine($"large-object heap: {large:N0} MB of the {total:N0}");
    Print("large objects by type @ owner", byLargeOwner, "MB", large);
    return 0;
}

if (mode == "cpu")
{
    // SampleProfiler samples every managed thread each millisecond; threads blocked in waits show up too, so
    // exclusive time in wait/sleep frames is idle, not work.
    var exclusive = new Dictionary<string, double>();
    var inclusive = new Dictionary<string, double>();
    var ownerExclusive = new Dictionary<string, double>();
    double samples = 0;
    var seen = new HashSet<string>();
    string[] idleLeaves =
    [
        "WaitHandle.Wait", "LowLevelLifoSemaphore", "IOCompletionPoller.Poll", "recvfrom", "GetMessage", "WaitForVBlank",
        "Monitor.Wait", "Thread.Sleep", "SocketAsyncEngine", "WaitForSingleObject", "LowLevelMonitor",
    ];
    foreach (var data in log.Events)
    {
        if (data.ProviderName != "Microsoft-DotNETCore-SampleProfiler" || data.EventName?.Contains("Sample") != true)
        {
            continue;
        }

        var stack = data.CallStack();
        if (stack is null)
        {
            continue;
        }

        if (filter is not null && filter.StartsWith('!'))
        {
            // "!A|B": only stacks with no frame containing A or B, and no idle leaf (waits, polls, the message
            // loop), i.e. the work that runs outside the named owners: "!WorldWorkBudgetCore|Program.Main" is
            // what the pool runs outside the background budget and off the UI thread.
            var leafName = Frame(stack);
            if (idleLeaves.Any(idle => leafName.Contains(idle, StringComparison.Ordinal)))
            {
                continue;
            }

            var excluded = false;
            var exclusions = filter[1..].Split('|', StringSplitOptions.RemoveEmptyEntries);
            for (var frame = stack; frame is not null && excluded == false; frame = frame.Caller)
            {
                var name = Frame(frame);
                excluded = exclusions.Any(exclusion => name.Contains(exclusion, StringComparison.Ordinal));
            }

            if (excluded)
            {
                continue;
            }
        }
        else if (filter is not null)
        {
            var matched = false;
            for (var frame = stack; frame is not null; frame = frame.Caller)
            {
                if (Frame(frame).Contains(filter, StringComparison.Ordinal))
                {
                    matched = true;
                    break;
                }
            }

            if (matched == false)
            {
                continue;
            }
        }

        samples++;
        var leaf = Shorten(Frame(stack));
        exclusive[leaf] = exclusive.GetValueOrDefault(leaf) + 1;
        var owner = OwnerPath(stack, 2);
        var ownerKey = $"{leaf} @ {owner}";
        ownerExclusive[ownerKey] = ownerExclusive.GetValueOrDefault(ownerKey) + 1;
        seen.Clear();
        for (var frame = stack; frame is not null; frame = frame.Caller)
        {
            var name = Frame(frame);
            if (Ours(name) && seen.Add(name))
            {
                var shortName = Shorten(name);
                inclusive[shortName] = inclusive.GetValueOrDefault(shortName) + 1;
            }
        }
    }

    Console.WriteLine($"{samples:N0} samples over {log.SessionDuration.TotalSeconds:N1} s{(filter is null ? string.Empty : $" with a frame containing '{filter}'")}");
    Print("exclusive (leaf frame)", exclusive, "smp", samples);
    Print("inclusive LibFopSLop methods", inclusive, "smp", samples);
    Print("leaf @ innermost LibFopSLop frames", ownerExclusive, "smp", samples);
    return 0;
}

if (mode == "stacks")
{
    // Whole stacks (innermost first, framework frames included) of the samples that contain the filter: who a
    // wait or a lock is waiting for when the caller is toolkit code with no LibFopSLop frame near the leaf.
    // An optional fifth argument limits the samples to one thread id (as printed by `threads`).
    const int Depth = 14;
    var threadFilter = args.Length > 4 ? int.Parse(args[4]) : -1;
    var stacks = new Dictionary<string, double>();
    double samples = 0;
    foreach (var data in log.Events)
    {
        if (data.ProviderName != "Microsoft-DotNETCore-SampleProfiler" || data.EventName?.Contains("Sample") != true)
        {
            continue;
        }

        var stack = data.CallStack();
        if (stack is null || (threadFilter >= 0 && data.ThreadID != threadFilter))
        {
            continue;
        }

        var frames = new List<string>(Depth);
        var matched = filter is null;
        for (var frame = stack; frame is not null; frame = frame.Caller)
        {
            var name = Frame(frame);
            matched |= filter is not null && name.Contains(filter, StringComparison.Ordinal);
            if (frames.Count < Depth)
            {
                frames.Add(Shorten(name));
            }
        }

        if (matched == false)
        {
            continue;
        }

        samples++;
        var key = string.Join("\n        < ", frames);
        stacks[key] = stacks.GetValueOrDefault(key) + 1;
    }

    Console.WriteLine($"{samples:N0} samples over {log.SessionDuration.TotalSeconds:N1} s{(filter is null ? string.Empty : $" with a frame containing '{filter}'")}{(threadFilter >= 0 ? $" on thread {threadFilter}" : string.Empty)}");
    foreach (var row in stacks.OrderByDescending(row => row.Value).Take(top))
    {
        Console.WriteLine($"{row.Value,10:N0} smp {100 * row.Value / Math.Max(1, samples),5:N1}%  {row.Key}");
    }

    return 0;
}

if (mode == "gaps")
{
    // Hitch attribution: on the thread whose stacks contain `Program.Main` (the UI thread), every stretch of at
    // least [minMs] (fifth argument, default 50) without a sample inside the filter method (default
    // OnOpenGlRender, i.e. between two rendered frames), and what that thread was doing during those stretches,
    // by leaf, its two callers and the innermost LibFopSLop frames.
    var marker = filter ?? "OnOpenGlRender";
    var minimum = args.Length > 4 ? double.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture) : 50.0;
    var rows = new List<(double Time, bool Marked, string Key)>();
    foreach (var data in log.Events)
    {
        if (data.ProviderName != "Microsoft-DotNETCore-SampleProfiler" || data.EventName?.Contains("Sample") != true)
        {
            continue;
        }

        var stack = data.CallStack();
        if (stack is null)
        {
            continue;
        }

        var ui = false;
        var marked = false;
        for (var frame = stack; frame is not null; frame = frame.Caller)
        {
            var name = Frame(frame);
            ui |= name.Contains("Program.Main", StringComparison.Ordinal);
            marked |= name.Contains(marker, StringComparison.Ordinal);
        }

        if (ui == false)
        {
            continue;
        }

        var callers = new List<string>(3);
        for (var frame = stack; frame is not null && callers.Count < 3; frame = frame.Caller)
        {
            callers.Add(Shorten(Frame(frame)));
        }

        rows.Add((data.TimeStampRelativeMSec, marked, $"{string.Join(" < ", callers)}  @ {OwnerPath(stack, 2)}"));
    }

    rows.Sort((left, right) => left.Time.CompareTo(right.Time));
    var blame = new Dictionary<string, double>();
    var pending = new List<(double Weight, string Key)>();
    var gaps = new List<(double Start, double Length)>();
    double lastMarked = double.NaN, previous = double.NaN, gapTotal = 0;
    foreach (var (time, marked, key) in rows)
    {
        if (double.IsNaN(lastMarked))
        {
            if (marked)
            {
                lastMarked = time;
            }

            previous = time;
            continue;
        }

        if (marked)
        {
            var length = time - lastMarked;
            if (length >= minimum)
            {
                gaps.Add((lastMarked, length));
                gapTotal += length;
                foreach (var (weight, pendingKey) in pending)
                {
                    blame[pendingKey] = blame.GetValueOrDefault(pendingKey) + weight;
                }
            }

            pending.Clear();
            lastMarked = time;
        }
        else
        {
            pending.Add((time - previous, key));
        }

        previous = time;
    }

    // Stretches in which the UI thread was not sampled at all: the runtime had every thread suspended (a
    // garbage collection) or the sampler itself did not run. A stack that follows one carries its whole length
    // in the table below, so read these first.
    var silent = new List<(double Start, double Length)>();
    for (var index = 1; index < rows.Count; index++)
    {
        var length = rows[index].Time - rows[index - 1].Time;
        if (length >= minimum)
        {
            silent.Add((rows[index - 1].Time, length));
        }
    }

    // Suspensions of the runtime (needs the GC keyword in the capture: Microsoft-Windows-DotNETRuntime:0x1:4).
    var suspensions = new List<(double Start, double Length, string Reason)>();
    double suspendStart = double.NaN;
    var suspendReason = string.Empty;
    var collections = new Dictionary<int, int>();
    foreach (var data in log.Events)
    {
        if (data.ProviderName != "Microsoft-Windows-DotNETRuntime")
        {
            continue;
        }

        switch (data.EventName)
        {
            case "GC/SuspendEEStart":
                suspendStart = data.TimeStampRelativeMSec;
                suspendReason = data.PayloadByName("Reason")?.ToString() ?? string.Empty;
                break;
            case "GC/RestartEEStop" when double.IsNaN(suspendStart) == false:
                suspensions.Add((suspendStart, data.TimeStampRelativeMSec - suspendStart, suspendReason));
                suspendStart = double.NaN;
                break;
            case "GC/Start":
                var generation = Convert.ToInt32(data.PayloadByName("Depth") ?? -1, System.Globalization.CultureInfo.InvariantCulture);
                collections[generation] = collections.GetValueOrDefault(generation) + 1;
                break;
        }
    }

    Console.WriteLine($"{rows.Count:N0} UI thread samples over {log.SessionDuration.TotalSeconds:N1} s; {gaps.Count} stretches of {minimum:N0} ms or more without '{marker}', {gapTotal / 1000:N1} s in all");
    Console.WriteLine($"not sampled for {minimum:N0} ms or more: {silent.Count} times, {silent.Sum(gap => gap.Length) / 1000:N1} s; longest: "
        + string.Join("  ", silent.OrderByDescending(gap => gap.Length).Take(8).Select(gap => $"{gap.Length:N0} ms at {gap.Start / 1000:N1} s")));
    if (suspensions.Count > 0 || collections.Count > 0)
    {
        Console.WriteLine($"runtime suspended {suspensions.Count} times, {suspensions.Sum(gap => gap.Length):N0} ms; collections by generation: "
            + string.Join(" ", collections.OrderBy(pair => pair.Key).Select(pair => $"gen{pair.Key}={pair.Value}"))
            + "; longest: " + string.Join("  ", suspensions.OrderByDescending(gap => gap.Length).Take(8).Select(gap => $"{gap.Length:N0} ms at {gap.Start / 1000:N1} s ({gap.Reason})")));
        // SuspendOther is mostly the sample profiler itself (one suspension a sample): a capture with samples
        // perturbs what it measures, on few processors by a lot. SuspendForGC is the application's own.
        Console.WriteLine("  by reason: " + string.Join("; ", suspensions.GroupBy(gap => gap.Reason).OrderByDescending(group => group.Sum(gap => gap.Length))
            .Select(group => $"{group.Key} {group.Count()} times {group.Sum(gap => gap.Length):N0} ms (max {group.Max(gap => gap.Length):N0})")));
    }
    else
    {
        Console.WriteLine("no runtime suspension events in this capture (add Microsoft-Windows-DotNETRuntime:0x1:4 to the providers)");
    }

    Console.WriteLine("longest: " + string.Join("  ", gaps.OrderByDescending(gap => gap.Length).Take(10).Select(gap => $"{gap.Length:N0} ms at {gap.Start / 1000:N1} s")));
    Print("UI thread during those stretches", blame, "ms", gapTotal);
    return 0;
}

if (mode == "gcphases")
{
    // Where a blocking collection's pause goes. With server GC the heaps' threads meet at fixed points (joins);
    // the restart after each join is one moment for the whole collection, so the time from one restart to the
    // next is one phase: mark (roots, handles, the old generations' cards), the weak and finalization scans,
    // plan, relocate (every reference to a moved object is rewritten) and compact (the copying itself).
    // GC/MarkWithType adds what each kind of root kept alive. Needs Microsoft-Windows-DotNETRuntime:0x1:5.
    string[] joinNames =
    [
        "init_cpu_mapping", "done", "generation_determined", "begin_mark_phase", "scan_dependent_handles",
        "rescan_dependent_handles", "scan_sizedref_done", "null_dead_short_weak", "scan_finalization",
        "null_dead_long_weak", "null_dead_syncblk", "decide_on_compaction", "rearrange_segs_compaction",
        "adjust_handle_age_compact", "adjust_handle_age_sweep", "begin_relocate_phase", "relocate_phase_done",
        "verify_objects_done", "start_bgc", "restart_ee", "concurrent_overflow", "suspend_ee", "bgc_after_ephemeral",
        "allow_fgc", "bgc_sweep", "suspend_ee_verify", "restart_ee_verify", "set_state_free", "r_join_update_card_bundle",
        "after_absorb", "verify_copy_table", "after_reset", "after_ephemeral_sweep", "after_profiler_heap_walk",
        "minimal_gc", "after_commit_soh_no_gc", "expand_loh_no_gc", "final_no_gc", "disable_software_write_watch",
    ];
    string[] rootNames = ["stacks", "finalization queue", "handles", "older generations (cards)", "sized refs", "overflow", "dependent handles", "new finalization", "8", "9"];
    var phaseMs = new Dictionary<string, double>();
    var rootMb = new Dictionary<string, double>();
    var perGeneration = new Dictionary<string, (int Count, double Ms)>();
    double suspendEnd = -1, last = -1;
    var generation = -1;
    var background = false;
    double total = 0;
    var joinId = -1;
    foreach (var data in log.Events)
    {
        if (data.ProviderName != "Microsoft-Windows-DotNETRuntime" || data.EventName is null)
        {
            continue;
        }

        switch (data.EventName)
        {
            case "GC/SuspendEEStop":
                suspendEnd = data.TimeStampRelativeMSec;
                last = suspendEnd;
                generation = -1;
                background = false;
                break;
            case "GC/Start":
                generation = Convert.ToInt32(data.PayloadByName("Depth") ?? -1);
                background = (data.PayloadByName("Type")?.ToString() ?? string.Empty).Contains("Background", StringComparison.Ordinal);
                break;
            case "GC/Join" when suspendEnd >= 0 && background == false && generation >= 0:
            {
                // The last heap to arrive names the join; the restart that follows (heap 100, no id) ends the phase.
                var time = data.PayloadByName("JoinTime")?.ToString() ?? string.Empty;
                var type = data.PayloadByName("JoinType")?.ToString() ?? string.Empty;
                if (type.Contains("LastJoin", StringComparison.Ordinal) == true)
                {
                    joinId = Convert.ToInt32(data.PayloadByName("ID") ?? -1);
                    break;
                }

                if (type.Contains("Restart", StringComparison.Ordinal) == false || time.Contains("Start", StringComparison.Ordinal) == false)
                {
                    break;
                }

                var id = joinId;
                var name = $"gen{generation} up to {(id >= 0 && id < joinNames.Length ? joinNames[id] : id.ToString())}";
                phaseMs[name] = phaseMs.GetValueOrDefault(name) + (data.TimeStampRelativeMSec - last);
                last = data.TimeStampRelativeMSec;
                break;
            }
            case "GC/MarkWithType" when background == false && generation >= 0:
            {
                var type = Convert.ToInt32(data.PayloadByName("Type") ?? -1);
                var name = $"gen{generation} {(type >= 0 && type < rootNames.Length ? rootNames[type] : type.ToString())}";
                rootMb[name] = rootMb.GetValueOrDefault(name) + (Convert.ToDouble(data.PayloadByName("Promoted") ?? 0) / 1048576.0);
                break;
            }
            case "GC/RestartEEStart" when suspendEnd >= 0:
                if (background == false && generation >= 0)
                {
                    var tail = $"gen{generation} after the last join";
                    phaseMs[tail] = phaseMs.GetValueOrDefault(tail) + (data.TimeStampRelativeMSec - last);
                    var key = $"gen{generation}";
                    var entry = perGeneration.GetValueOrDefault(key);
                    perGeneration[key] = (entry.Count + 1, entry.Ms + (data.TimeStampRelativeMSec - suspendEnd));
                    total += data.TimeStampRelativeMSec - suspendEnd;
                }

                suspendEnd = -1;
                break;
        }
    }

    foreach (var (key, entry) in perGeneration.OrderBy(pair => pair.Key))
    {
        Console.WriteLine($"{key}: {entry.Count} blocking collections, {entry.Ms:N0} ms");
    }

    Print("pause by phase (time up to each join's restart)", phaseMs, "ms", total);
    Print("marked alive by root kind", rootMb, "MB", rootMb.Values.Sum());
    return 0;
}

if (mode == "events")
{
    // What a capture holds: events by provider and name.
    var counts = new Dictionary<string, double>();
    foreach (var data in log.Events)
    {
        var key = $"{data.ProviderName} {data.EventName}";
        counts[key] = counts.GetValueOrDefault(key) + 1;
    }

    Print("events", counts, "  ", counts.Values.Sum());
    return 0;
}

if (mode == "survive")
{
    // What a young collection has to copy. A pause is made of the objects that were still alive, not of the
    // garbage, so the question is which allocations outlive their first collection (and their second, out of
    // gen1). Each allocation tick is one sampled object standing for about 100 KB of its kind; the collector
    // reports the address ranges it kept in place or moved (GCHeapSurvivalAndMovement), so a sampled object is
    // followed by address from collection to collection. Large objects are never copied and are left out.
    var tracked = new List<(ulong Address, int Generation, string Key, double Megabytes)>();
    var allocated = new Dictionary<string, double>();
    var outOfGen0 = new Dictionary<string, double>();
    var outOfGen1 = new Dictionary<string, double>();
    var moved = new List<(ulong Old, ulong New, ulong Length)>();
    var kept = new List<(ulong Base, ulong Length)>();
    var depth = -1;
    double totalAllocated = 0, totalGen0 = 0, totalGen1 = 0;
    int collections = 0, rangeEvents = 0;
    foreach (var data in log.Events)
    {
        if (data.ProviderName != "Microsoft-Windows-DotNETRuntime")
        {
            continue;
        }

        switch (data)
        {
            case GCAllocationTickTraceData tick when tick.AllocationKind == GCAllocationKind.Small:
            {
                var megabytes = tick.AllocationAmount64 / 1048576.0;
                var key = $"{tick.TypeName} @ {OwnerPath(tick.CallStack(), 2)}";
                allocated[key] = allocated.GetValueOrDefault(key) + megabytes;
                totalAllocated += megabytes;
                tracked.Add(((ulong)tick.Address, 0, key, megabytes));
                break;
            }
            case GCStartTraceData start:
                // A background collection moves nothing; the young collections that run during it are their own events.
                if (start.Type != GCType.BackgroundGC)
                {
                    depth = start.Depth;
                    moved.Clear();
                    kept.Clear();
                }

                break;
            case GCBulkMovedObjectRangesTraceData movedRanges when depth >= 0:
                rangeEvents++;
                for (var index = 0; index < movedRanges.Count; index++)
                {
                    var range = movedRanges.Values(index);
                    moved.Add(((ulong)range.OldRangeBase, (ulong)range.NewRangeBase, (ulong)range.RangeLength));
                }

                break;
            case GCBulkSurvivingObjectRangesTraceData keptRanges when depth >= 0:
                rangeEvents++;
                for (var index = 0; index < keptRanges.Count; index++)
                {
                    var range = keptRanges.Values(index);
                    kept.Add(((ulong)range.RangeBase, (ulong)range.RangeLength));
                }

                break;
            case GCEndTraceData when depth >= 0:
            {
                collections++;
                moved.Sort((a, b) => a.Old.CompareTo(b.Old));
                kept.Sort((a, b) => a.Base.CompareTo(b.Base));
                var next = new List<(ulong Address, int Generation, string Key, double Megabytes)>(tracked.Count);
                foreach (var sample in tracked)
                {
                    if (sample.Generation > depth)
                    {
                        next.Add(sample);
                        continue;
                    }

                    var address = sample.Address;
                    var alive = false;
                    int low = 0, high = moved.Count - 1;
                    while (low <= high)
                    {
                        var middle = (low + high) / 2;
                        if (address < moved[middle].Old)
                        {
                            high = middle - 1;
                        }
                        else if (address >= moved[middle].Old + moved[middle].Length)
                        {
                            low = middle + 1;
                        }
                        else
                        {
                            address = moved[middle].New + (address - moved[middle].Old);
                            alive = true;
                            break;
                        }
                    }

                    low = 0;
                    high = kept.Count - 1;
                    while (alive == false && low <= high)
                    {
                        var middle = (low + high) / 2;
                        if (address < kept[middle].Base)
                        {
                            high = middle - 1;
                        }
                        else if (address >= kept[middle].Base + kept[middle].Length)
                        {
                            low = middle + 1;
                        }
                        else
                        {
                            alive = true;
                        }
                    }

                    if (alive == false)
                    {
                        continue;
                    }

                    if (sample.Generation == 0)
                    {
                        outOfGen0[sample.Key] = outOfGen0.GetValueOrDefault(sample.Key) + sample.Megabytes;
                        totalGen0 += sample.Megabytes;
                    }
                    else if (sample.Generation == 1)
                    {
                        outOfGen1[sample.Key] = outOfGen1.GetValueOrDefault(sample.Key) + sample.Megabytes;
                        totalGen1 += sample.Megabytes;
                    }

                    next.Add((address, Math.Min(sample.Generation + 1, 2), sample.Key, sample.Megabytes));
                }

                tracked = next;
                depth = -1;
                break;
            }
        }
    }

    Console.WriteLine($"{collections} young or blocking collections, {rangeEvents} range events over {log.SessionDuration.TotalSeconds:N1} s");
    Console.WriteLine($"small objects sampled {totalAllocated:N0} MB; outlived their first collection {totalGen0:N0} MB ({100 * totalGen0 / Math.Max(1, totalAllocated):N0}%); their second {totalGen1:N0} MB");
    if (rangeEvents == 0)
    {
        Console.WriteLine("no range events: capture with --providers Microsoft-Windows-DotNETRuntime:0x400001:5");
        return 1;
    }

    Console.WriteLine("== copied out of gen0, by type @ owner (MB copied, share, and how much of what that site allocated survived)");
    foreach (var (key, value) in outOfGen0.OrderByDescending(pair => pair.Value).Take(top))
    {
        Console.WriteLine($"{value,10:N1} MB {100 * value / Math.Max(1, totalGen0),5:N1}%  survived {100 * value / Math.Max(0.001, allocated[key]),3:N0}% of {allocated[key],7:N1}  {key}");
    }

    Print("copied out of gen1, by type @ owner", outOfGen1, "MB", totalGen1);
    return 0;
}

if (mode == "gc")
{
    // Every stop of the managed threads: how long the runtime took to bring them to a safe point (suspend), how
    // long they then stood still, and for which collection. A collection's own work is short on a small heap; a
    // long suspend is a thread that could not be stopped promptly, and the usual cause is a low-priority thread
    // that gets no processor to run to its safe point while the machine is saturated.
    var pauses = new List<(double Start, double Suspend, double Total, int Generation, string Reason, string Type)>();
    // After each collection the runtime reports what it promoted out of every generation (GC/HeapStats): the
    // bytes a gen0 or gen1 collection had to copy, which is what its pause is made of.
    var promoted = new List<(double At, double Gen0, double Gen1, double Gen2, double Large)>();
    var starts = new Dictionary<string, int>();
    var backgroundStarts = new Dictionary<int, double>();
    var backgroundRuns = new List<double>();
    double suspendStart = -1, suspendEnd = -1;
    var generation = -1;
    var reason = string.Empty;
    var type = string.Empty;
    foreach (var data in log.Events)
    {
        if (data.ProviderName != "Microsoft-Windows-DotNETRuntime" || data.EventName is null)
        {
            continue;
        }

        switch (data.EventName)
        {
            case "GC/SuspendEEStart":
                suspendStart = data.TimeStampRelativeMSec;
                suspendEnd = -1;
                generation = -1;
                reason = data.PayloadByName("Reason")?.ToString() ?? string.Empty;
                type = string.Empty;
                break;
            case "GC/SuspendEEStop":
                suspendEnd = data.TimeStampRelativeMSec;
                break;
            case "GC/Start":
            {
                generation = Math.Max(generation, Convert.ToInt32(data.PayloadByName("Depth") ?? -1));
                type = data.PayloadByName("Type")?.ToString() ?? string.Empty;
                // Why the runtime started it: AllocSmall is the gen0 budget, AllocLarge the large-object heap's.
                var why = $"gen{Convert.ToInt32(data.PayloadByName("Depth") ?? -1)} {type} because {data.PayloadByName("Reason")}";
                starts[why] = starts.GetValueOrDefault(why) + 1;
                if (type.Contains("Background", StringComparison.Ordinal) == true)
                {
                    backgroundStarts[Convert.ToInt32(data.PayloadByName("Count") ?? -1)] = data.TimeStampRelativeMSec;
                }

                break;
            }
            case "GC/Stop":
                // A background collection runs beside the program from its start to its stop, on its own thread.
                if (backgroundStarts.Remove(Convert.ToInt32(data.PayloadByName("Count") ?? -1), out var backgroundStart) == true)
                {
                    backgroundRuns.Add(data.TimeStampRelativeMSec - backgroundStart);
                }

                break;
            case "GC/HeapStats":
                promoted.Add((
                    data.TimeStampRelativeMSec,
                    Convert.ToDouble(data.PayloadByName("TotalPromotedSize0") ?? 0) / 1048576.0,
                    Convert.ToDouble(data.PayloadByName("TotalPromotedSize1") ?? 0) / 1048576.0,
                    Convert.ToDouble(data.PayloadByName("TotalPromotedSize2") ?? 0) / 1048576.0,
                    Convert.ToDouble(data.PayloadByName("TotalPromotedSize3") ?? 0) / 1048576.0));
                break;
            case "GC/RestartEEStop":
                if (suspendStart >= 0 && suspendEnd >= suspendStart)
                {
                    pauses.Add((suspendStart, suspendEnd - suspendStart, data.TimeStampRelativeMSec - suspendStart, generation, reason, type));
                }

                suspendStart = -1;
                break;
        }
    }

    if (pauses.Count == 0)
    {
        Console.WriteLine("no GC suspend events: capture with --providers Microsoft-Windows-DotNETRuntime:0x1:4");
        return 0;
    }

    Console.WriteLine($"{pauses.Count} stops of the managed threads over {log.SessionDuration.TotalSeconds:N1} s: {pauses.Sum(pause => pause.Total):N0} ms stopped, of which {pauses.Sum(pause => pause.Suspend):N0} ms getting the threads to a safe point");
    foreach (var group in pauses.GroupBy(pause => pause.Generation < 0 ? pause.Reason : $"gen{pause.Generation} {pause.Type}").OrderByDescending(group => group.Sum(pause => pause.Total)))
    {
        var suspends = group.Select(pause => pause.Suspend).OrderBy(value => value).ToArray();
        Console.WriteLine($"  {group.Key,-28} {group.Count(),4} stops  {group.Sum(pause => pause.Total),8:N0} ms stopped (longest {group.Max(pause => pause.Total):N1})  suspend {group.Sum(pause => pause.Suspend),7:N0} ms (median {suspends[suspends.Length / 2]:N2}, longest {suspends[^1]:N1})");
    }

    if (backgroundRuns.Count > 0)
    {
        Console.WriteLine($"  background collections: {backgroundRuns.Count} finished, running for {backgroundRuns.Sum() / 1000:N1} s of the {log.SessionDuration.TotalSeconds:N1} s (longest {backgroundRuns.Max() / 1000:N2} s)");
    }

    Console.WriteLine("  collections started: " + string.Join("; ", starts.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Value} {pair.Key}")));
    if (promoted.Count > 0)
    {
        Console.WriteLine("  promoted at each collection (MB out of gen0, gen1, gen2, large objects), with the stop that held it:");
        foreach (var stats in promoted)
        {
            var stop = pauses.Where(pause => pause.Start <= stats.At && stats.At <= pause.Start + pause.Total + 1).Select(pause => (double?)pause.Total).FirstOrDefault();
            var kind = pauses.Where(pause => pause.Start <= stats.At && stats.At <= pause.Start + pause.Total + 1).Select(pause => $"gen{pause.Generation} {pause.Type}").FirstOrDefault() ?? "(background, running)";
            Console.WriteLine($"    at {stats.At / 1000,7:N2} s  gen0 {stats.Gen0,6:N1}  gen1 {stats.Gen1,6:N1}  gen2 {stats.Gen2,7:N1}  large {stats.Large,7:N1}  stopped {(stop is { } ms ? ms.ToString("N1") : "-"),6} ms  {kind}");
        }
    }

    Console.WriteLine("  longest:");
    foreach (var pause in pauses.OrderByDescending(pause => pause.Total).Take(top))
    {
        Console.WriteLine($"    at {pause.Start / 1000,7:N2} s  stopped {pause.Total,7:N1} ms  suspend {pause.Suspend,7:N1} ms  gen{pause.Generation} {pause.Type} {pause.Reason}");
    }

    return 0;
}

if (mode == "threads")
{
    // Per OS thread: samples, the outermost frame (what the thread is) and its most frequent leaves. Match the
    // thread ids against per-thread CPU time (Get-Process .Threads) to see which managed threads really burn
    // CPU; a busy OS thread that is missing here is native (driver, ANGLE, audio).
    var perThread = new Dictionary<int, (double Samples, string Root, Dictionary<string, double> Leaves)>();
    foreach (var data in log.Events)
    {
        if (data.ProviderName != "Microsoft-DotNETCore-SampleProfiler" || data.EventName?.Contains("Sample") != true)
        {
            continue;
        }

        var stack = data.CallStack();
        if (stack is null)
        {
            continue;
        }

        var root = stack;
        var ours = string.Empty;
        for (var frame = stack; frame is not null; frame = frame.Caller)
        {
            root = frame;
            var name = Frame(frame);
            if (Ours(name))
            {
                ours = Shorten(name);
            }
        }

        if (perThread.TryGetValue(data.ThreadID, out var entry) == false)
        {
            entry = (0, ours.Length > 0 ? ours : Shorten(Frame(root)), new Dictionary<string, double>());
        }

        var leaf = Shorten(Frame(stack));
        entry.Leaves[leaf] = entry.Leaves.GetValueOrDefault(leaf) + 1;
        perThread[data.ThreadID] = (entry.Samples + 1, entry.Root, entry.Leaves);
    }

    foreach (var (thread, entry) in perThread.OrderByDescending(pair => pair.Value.Samples).Take(top))
    {
        var leaves = string.Join("; ", entry.Leaves.OrderByDescending(pair => pair.Value).Take(4).Select(pair => $"{pair.Key} {pair.Value / entry.Samples:P0}"));
        Console.WriteLine($"thread {thread,6}  {entry.Samples,7:N0} smp  outermost LibFopSLop frame: {entry.Root}\n               leaves: {leaves}");
    }

    return 0;
}

Console.Error.WriteLine($"unknown mode {mode}");
return 1;
