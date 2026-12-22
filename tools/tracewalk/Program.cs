// Summarises a dotnet-trace .nettrace capture of the viewer: allocation ticks or CPU samples attributed to
// LibFopSLop call sites. Capture with tools/trace-viewer.ps1 (or dotnet-trace collect -p <pid>
// --profile gc-verbose / cpu-sampling), then:
//   dotnet run --project tools/tracewalk -c Release -- alloc <file.nettrace> [top]
//   dotnet run --project tools/tracewalk -c Release -- cpu <file.nettrace> [top] [methodFilter]
//   dotnet run --project tools/tracewalk -c Release -- threads <file.nettrace> [top]
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: tracewalk alloc|cpu|threads <file.nettrace> [top] [methodFilter]");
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
