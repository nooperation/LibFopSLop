// Summarises a dotnet-trace .nettrace capture of the viewer: allocation ticks or CPU samples attributed to
// LibFopSLop call sites. Capture with tools/trace-viewer.ps1 (or dotnet-trace collect -p <pid>
// --profile gc-verbose / cpu-sampling), then:
//   dotnet run --project tools/tracewalk -c Release -- alloc <file.nettrace> [top]
//   dotnet run --project tools/tracewalk -c Release -- cpu <file.nettrace> [top] [methodFilter]
//   dotnet run --project tools/tracewalk -c Release -- threads <file.nettrace> [top]
//   dotnet run --project tools/tracewalk -c Release -- stacks <file.nettrace> [top] [methodFilter] [threadId]
//   dotnet run --project tools/tracewalk -c Release -- gaps <file.nettrace> [top] [markerMethod] [minMs]
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: tracewalk alloc|cpu|threads|stacks|gaps <file.nettrace> [top] [methodFilter] [threadId]");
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
    double total = 0;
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
    }

    Console.WriteLine($"sampled {total:N0} MB over {log.SessionDuration.TotalSeconds:N1} s");
    Print("by owner (innermost LibFopSLop frames)", byOwner, "MB", total);
    Print("by type", byType, "MB", total);
    Print("by type @ owner", byTypeOwner, "MB", total);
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

        if (filter is not null)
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
