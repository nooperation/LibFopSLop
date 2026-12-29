using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Diagnostics (D4): attributes the process's committed memory without external tools. Walks the address space
    /// with <c>VirtualQuery</c>, groups regions by allocation base, sums the Win32 heaps with <c>HeapSummary</c> and
    /// subtracts the GC's committed bytes, so the remainder is direct <c>VirtualAlloc</c> users (graphics driver
    /// and ANGLE staging, Skia, thread stacks). Windows only; returns null elsewhere. Costs a few milliseconds and
    /// briefly takes each heap's lock, so it runs only on request.
    /// </summary>
    public static class NativeMemoryCensus
    {
        private const uint MemCommit = 0x1000;
        private const uint MemFree = 0x10000;
        private const uint MemPrivate = 0x20000;
        private const uint MemMapped = 0x40000;
        private const uint MemImage = 0x1000000;

        public static object? Capture(int top = 16)
        {
            if (OperatingSystem.IsWindows() == false)
            {
                return null;
            }

            var started = Stopwatch.GetTimestamp();
            long privateCommitted = 0;
            long mappedCommitted = 0;
            long imageCommitted = 0;
            var allocations = new Dictionary<nint, Allocation>();
            nint address = 0;
            var size = (nuint)Marshal.SizeOf<MemoryBasicInformation>();
            while (VirtualQuery(address, out var info, size) != 0)
            {
                if (info.State != MemFree)
                {
                    ref var allocation = ref CollectionsMarshal.GetValueRefOrAddDefault(allocations, info.AllocationBase, out _);
                    allocation.Type = info.Type;
                    allocation.ReservedBytes += (long)info.RegionSize;
                    if (info.State == MemCommit)
                    {
                        allocation.CommittedBytes += (long)info.RegionSize;
                        allocation.Protect |= info.Protect;
                        switch (info.Type)
                        {
                            case MemPrivate:
                                privateCommitted += (long)info.RegionSize;
                                break;
                            case MemMapped:
                                mappedCommitted += (long)info.RegionSize;
                                break;
                            case MemImage:
                                imageCommitted += (long)info.RegionSize;
                                break;
                        }
                    }
                }

                var next = (nint)((nuint)info.BaseAddress + info.RegionSize);
                if (next <= address)
                {
                    break;
                }

                address = next;
            }

            long heapCommitted = 0;
            long heapAllocated = 0;
            var heapCount = 0;
            var heaps = new nint[256];
            var heapTotal = GetProcessHeaps((uint)heaps.Length, heaps);
            var heapRows = new List<object>();
            for (var index = 0; index < Math.Min((int)heapTotal, heaps.Length); index++)
            {
                var summary = new HeapSummaryInfo { Size = (uint)Marshal.SizeOf<HeapSummaryInfo>() };
                if (HeapSummary(heaps[index], 0, ref summary) == false)
                {
                    continue;
                }

                heapCount++;
                heapCommitted += (long)summary.Committed;
                heapAllocated += (long)summary.Allocated;
                if ((long)summary.Committed >= 4L * 1024 * 1024)
                {
                    heapRows.Add(new
                    {
                        handle = $"0x{heaps[index]:x}",
                        committedBytes = (long)summary.Committed,
                        allocatedBytes = (long)summary.Allocated,
                    });
                }
            }

            var gc = GC.GetGCMemoryInfo();
            long privateBuckets0 = 0, privateBuckets1 = 0, privateBuckets2 = 0, privateBuckets3 = 0;
            var privateAllocations = 0;
            foreach (var allocation in allocations.Values)
            {
                if (allocation.Type != MemPrivate || allocation.CommittedBytes == 0)
                {
                    continue;
                }

                privateAllocations++;
                switch (allocation.CommittedBytes)
                {
                    case < 1L << 20: privateBuckets0 += allocation.CommittedBytes; break;
                    case < 16L << 20: privateBuckets1 += allocation.CommittedBytes; break;
                    case < 64L << 20: privateBuckets2 += allocation.CommittedBytes; break;
                    default: privateBuckets3 += allocation.CommittedBytes; break;
                }
            }

            var largest = allocations
                .Where(pair => pair.Value.CommittedBytes > 0)
                .OrderByDescending(pair => pair.Value.CommittedBytes)
                .Take(Math.Clamp(top, 1, 64))
                .Select(pair => new
                {
                    allocationBase = $"0x{pair.Key:x}",
                    type = pair.Value.Type switch { MemPrivate => "private", MemMapped => "mapped", MemImage => "image", _ => "?" },
                    committedBytes = pair.Value.CommittedBytes,
                    reservedBytes = pair.Value.ReservedBytes,
                    protect = $"0x{pair.Value.Protect:x}",
                })
                .ToArray();

            using var process = Process.GetCurrentProcess();
            return new
            {
                privateBytes = process.PrivateMemorySize64,
                workingSetBytes = process.WorkingSet64,
                committed = new
                {
                    privateBytes = privateCommitted,
                    mappedBytes = mappedCommitted,
                    imageBytes = imageCommitted,
                },
                gcCommittedBytes = gc.TotalCommittedBytes,
                heaps = new
                {
                    count = heapCount,
                    committedBytes = heapCommitted,
                    allocatedBytes = heapAllocated,
                    large = heapRows,
                },
                // Private commit that is neither GC nor a Win32 heap: VirtualAlloc users (driver/ANGLE, Skia, stacks).
                otherPrivateBytes = privateCommitted - gc.TotalCommittedBytes - heapCommitted,
                privateAllocations,
                privateBySize = new
                {
                    under1MB = privateBuckets0,
                    under16MB = privateBuckets1,
                    under64MB = privateBuckets2,
                    atLeast64MB = privateBuckets3,
                },
                threads = process.Threads.Count,
                largest,
                milliseconds = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1),
            };
        }

        private const int MostBlockSizes = 200_000;
        private const long HistogramNoGcBytes = 32L * 1024 * 1024;

        /// <summary>
        /// The blocks in use of the largest Win32 heap by size, the sizes that take the most first, with the start of one
        /// block of each: that tells whose they are. Every other thread that needs the heap waits meanwhile.
        /// </summary>
        public static object? CaptureBlocks(int top)
        {
            if (OperatingSystem.IsWindows() == false)
            {
                return null;
            }

            var heaps = new nint[256];
            var count = Math.Min((int)GetProcessHeaps((uint)heaps.Length, heaps), heaps.Length);
            nint heap = 0;
            nint smallest = 0;
            nuint most = 0;
            var least = nuint.MaxValue;
            for (var index = 0; index < count; index++)
            {
                var summary = new HeapSummaryInfo { Size = (uint)Marshal.SizeOf<HeapSummaryInfo>() };
                if (HeapSummary(heaps[index], 0, ref summary) == false)
                {
                    continue;
                }

                if (summary.Allocated > most)
                {
                    most = summary.Allocated;
                    heap = heaps[index];
                }

                if (summary.Allocated < least)
                {
                    least = summary.Allocated;
                    smallest = heaps[index];
                }
            }

            if (heap == 0 || heap == smallest)
            {
                return null;
            }

            var started = Stopwatch.GetTimestamp();
            var sizes = new Dictionary<uint, (int Count, nint Example)>(MostBlockSizes);
            // Compiles all of it: the compiler's other thread may hold a lock and wait for the heap
            Walk(smallest, sizes);
            sizes.Clear();
            // The runtime itself allocates from this heap: a collection while it is locked would wait for this thread for ever
            var holdsCollections = GC.TryStartNoGCRegion(HistogramNoGcBytes);
            var ended = false;
            try
            {
                if (holdsCollections == false)
                {
                    return null;
                }

                ended = Walk(heap, sizes);
            }
            finally
            {
                if (holdsCollections && System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion)
                {
                    GC.EndNoGCRegion();
                }
            }

            return new
            {
                heap = $"0x{heap:x}",
                ended,
                milliseconds = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1),
                blocks = sizes.Values.Sum(static row => row.Count),
                bytes = sizes.Sum(static pair => pair.Key * (long)pair.Value.Count),
                // Up to 32 bytes, 64, 128 and so on
                ranges = sizes
                    .GroupBy(static pair => System.Numerics.BitOperations.RoundUpToPowerOf2(Math.Max(pair.Key, 32u)))
                    .OrderBy(static range => range.Key)
                    .Select(static range => new
                    {
                        upTo = range.Key,
                        count = range.Sum(static pair => pair.Value.Count),
                        total = range.Sum(static pair => pair.Key * (long)pair.Value.Count),
                    })
                    .ToArray(),
                sizes = sizes
                    .OrderByDescending(static pair => pair.Key * (long)pair.Value.Count)
                    .Take(Math.Clamp(top, 1, 200))
                    .Select(static pair => new
                    {
                        size = pair.Key,
                        count = pair.Value.Count,
                        total = pair.Key * (long)pair.Value.Count,
                        address = $"0x{pair.Value.Example:x}",
                        start = ReadStart(pair.Value.Example, pair.Key),
                    })
                    .ToArray(),
            };
        }

        /// <summary>True when it came to the end of the heap.</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
        private static bool Walk(nint heap, Dictionary<uint, (int Count, nint Example)> sizes)
        {
            if (HeapLock(heap) == false)
            {
                return false;
            }

            try
            {
                var entry = default(HeapEntry);
                while (HeapWalk(heap, ref entry))
                {
                    if ((entry.Flags & HeapEntryBusy) == 0 || sizes.Count >= MostBlockSizes)
                    {
                        continue;
                    }

                    sizes.TryGetValue(entry.Bytes, out var row);
                    sizes[entry.Bytes] = (row.Count + 1, entry.Data);
                }

                return Marshal.GetLastPInvokeError() == ErrorNoMoreItems;
            }
            finally
            {
                HeapUnlock(heap);
            }
        }

        /// <summary>The block may be free by now, so it is read the way that can fail.</summary>
        private static string ReadStart(nint block, uint size)
        {
            var start = new byte[Math.Min(size, 32)];
            return ReadProcessMemory(-1, block, start, (nuint)start.Length, out var read) ? Convert.ToHexString(start, 0, (int)read) : string.Empty;
        }

        private struct Allocation
        {
            public uint Type;
            public uint Protect;
            public long ReservedBytes;
            public long CommittedBytes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryBasicInformation
        {
            public nint BaseAddress;
            public nint AllocationBase;
            public uint AllocationProtect;
            public ushort PartitionId;
            public nuint RegionSize;
            public uint State;
            public uint Protect;
            public uint Type;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HeapSummaryInfo
        {
            public uint Size;
            public nuint Allocated;
            public nuint Committed;
            public nuint Reserved;
            public nuint MaxReserve;
        }

        private const ushort HeapEntryBusy = 0x4;
        private const int ErrorNoMoreItems = 259;

        /// <summary>PROCESS_HEAP_ENTRY; the union at the end is not read.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct HeapEntry
        {
            public nint Data;
            public uint Bytes;
            public byte Overhead;
            public byte Region;
            public ushort Flags;
            public nint Union0;
            public nint Union1;
            public nint Union2;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool HeapWalk(nint heap, ref HeapEntry entry);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool HeapLock(nint heap);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool HeapUnlock(nint heap);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReadProcessMemory(nint process, nint address, [Out] byte[] buffer, nuint size, out nuint read);

        [DllImport("kernel32.dll")]
        private static extern nuint VirtualQuery(nint address, out MemoryBasicInformation buffer, nuint length);

        [DllImport("kernel32.dll")]
        private static extern uint GetProcessHeaps(uint numberOfHeaps, [Out] nint[] processHeaps);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool HeapSummary(nint heap, uint flags, ref HeapSummaryInfo summary);
    }
}
