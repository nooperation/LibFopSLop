using Microsoft.Diagnostics.Runtime;

// Usage: heapwalk <pid> [depth=3] [top=50] [type substrings...]
//        heapwalk <pid> <depth> <top> --types    every live type by bytes (count, bytes), no owner chains
//        --without=<type name part>              as if objects of that type were gone (may be repeated)
// Marks live objects from GC roots (first-discovered parent kept) and sums the retained-by-parent-chain
// size of the target array types.
var without = args.Where(static argument => argument.StartsWith("--without=", StringComparison.Ordinal)).Select(static argument => argument[10..]).ToArray();
args = args.Where(static argument => argument.StartsWith("--without=", StringComparison.Ordinal) == false).ToArray();
var pid = int.Parse(args[0]);
var depth = args.Length > 1 ? int.Parse(args[1]) : 3;
var top = args.Length > 2 ? int.Parse(args[2]) : 50;
var targets = args.Length > 3 ? args[3..] : ["System.UInt32[]", "System.Byte[]", "System.Int32[]", "WorldVertex[]", "WorldVertexSkin[]"];

using var target = DataTarget.AttachToProcess(pid, suspend: true);
var runtime = target.ClrVersions[0].CreateRuntime();
var heap = runtime.Heap;
var parent = new Dictionary<ulong, ulong>(1 << 22);
var stack = new Stack<ulong>();
foreach (var root in heap.EnumerateRoots())
{
    var address = root.Object.Address;
    if (address != 0 && parent.TryAdd(address, 0))
    {
        stack.Push(address);
    }
}

while (stack.Count > 0)
{
    var address = stack.Pop();
    var obj = heap.GetObject(address);
    if (obj.Type is null || without.Any(part => obj.Type.Name?.Contains(part, StringComparison.Ordinal) == true))
    {
        continue;
    }

    foreach (var child in obj.EnumerateReferenceAddresses(carefully: false, considerDependantHandles: true))
    {
        if (child != 0 && parent.TryAdd(child, address))
        {
            stack.Push(child);
        }
    }
}

Console.WriteLine($"live objects {parent.Count:N0}");
if (targets.Contains("--types"))
{
    var byType = new Dictionary<string, (long Bytes, int Count)>();
    long liveBytes = 0;
    foreach (var (address, _) in parent)
    {
        var obj = heap.GetObject(address);
        var name = obj.Type?.Name ?? "?";
        var size = (long)obj.Size;
        liveBytes += size;
        var entry = byType.GetValueOrDefault(name);
        byType[name] = (entry.Bytes + size, entry.Count + 1);
    }

    Console.WriteLine($"live bytes {liveBytes / 1048576.0:F1} MB");
    foreach (var pair in byType.OrderByDescending(pair => pair.Value.Bytes).Take(top))
    {
        Console.WriteLine($"{pair.Value.Bytes / 1048576.0,9:F1} MB {pair.Value.Count,9:N0}  {pair.Key}");
    }

    return;
}

var totals = new Dictionary<string, (long Bytes, int Count)>();
var typeTotals = new Dictionary<string, long>();
foreach (var (address, _) in parent)
{
    var obj = heap.GetObject(address);
    var name = obj.Type?.Name;
    if (name is null || targets.Any(t => name.EndsWith(t, StringComparison.Ordinal)) == false)
    {
        continue;
    }

    var size = (long)obj.Size;
    typeTotals[name] = typeTotals.GetValueOrDefault(name) + size;
    var chain = name.Split('.')[^1];
    var cursor = address;
    var hops = 0;
    while (hops < depth)
    {
        cursor = parent[cursor];
        if (cursor == 0)
        {
            chain += " <- [root]";
            break;
        }

        var parentName = heap.GetObject(cursor).Type?.Name ?? "?";
        // Collapse collection plumbing so the chain names the owning type.
        if (parentName.StartsWith("System.Collections.Generic.List<", StringComparison.Ordinal)
            || parentName.EndsWith("[]", StringComparison.Ordinal) && parentName.Contains("<") == false && heap.GetObject(cursor).Type?.ComponentType?.IsObjectReference == true)
        {
            chain += " <- " + Short(parentName) + "*";
            hops++;
            continue;
        }

        chain += " <- " + Short(parentName);
        hops++;
    }

    var current = totals.GetValueOrDefault(chain);
    totals[chain] = (current.Bytes + size, current.Count + 1);
}

foreach (var (name, bytes) in typeTotals.OrderByDescending(x => x.Value))
{
    Console.WriteLine($"{bytes / 1e6,9:F1} MB  {name}");
}

Console.WriteLine();
foreach (var (chain, value) in totals.OrderByDescending(x => x.Value.Bytes).Take(top))
{
    Console.WriteLine($"{value.Bytes / 1e6,9:F1} MB {value.Count,8:N0}  {chain}");
}

static string Short(string name)
{
    var generic = name.IndexOf('<');
    var head = generic >= 0 ? name[..generic] : name;
    var tail = generic >= 0 ? name[generic..] : "";
    head = head.Split('.')[^1];
    if (tail.Length > 60)
    {
        tail = tail[..60] + "…";
    }

    return head + tail;
}
