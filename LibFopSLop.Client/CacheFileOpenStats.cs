using System.Diagnostics;

namespace LibFopSLop.Client
{
    /// <summary>
    /// What opening cache files costs, process-wide. Opening a file is the expensive part of a small cached
    /// read: a file the system has not opened since it started (or since the file changed) is checked by the
    /// platform's on-access scanner inside the open call, in the opening thread, where a read of cached pages
    /// is a copy. Measured on this project's Windows machine: 3.3 ms mean (p90 7 ms, 20 ms worst) for the
    /// first open of a decoded texture entry against 0.15 ms for the second and 0.05 ms for its first read.
    /// The counters split by whether the opening thread ran at normal priority or above, because such a thread
    /// runs ahead of the frame's threads where those are lowered (one or two processors).
    /// </summary>
    public static class CacheFileOpenStats
    {
        /// <summary>An open at least this long counts as slow.</summary>
        public const double SlowMilliseconds = 8;

        private static long s_opens;
        private static long s_ticks;
        private static long s_slowOpens;
        private static long s_slowTicks;
        private static long s_normalPriorityOpens;
        private static long s_normalPriorityTicks;
        private static long s_maximumTicks;
        private static readonly long[] s_opensByKind = new long[3];
        private static readonly long[] s_ticksByKind = new long[3];

        /// <summary>Call before the open; hand the value to <see cref="Opened"/> after it.</summary>
        public static long Start() => Stopwatch.GetTimestamp();

        /// <summary>Records one open (successful or not) that began at <paramref name="start"/>.</summary>
        public static void Opened(long start, CacheFileKind kind)
        {
            var ticks = Stopwatch.GetTimestamp() - start;
            Interlocked.Increment(ref s_opens);
            Interlocked.Add(ref s_ticks, ticks);
            Interlocked.Increment(ref s_opensByKind[(int)kind]);
            Interlocked.Add(ref s_ticksByKind[(int)kind], ticks);
            if (ticks >= (long)(SlowMilliseconds * Stopwatch.Frequency / 1000))
            {
                Interlocked.Increment(ref s_slowOpens);
                Interlocked.Add(ref s_slowTicks, ticks);
            }

            if (Thread.CurrentThread.Priority >= ThreadPriority.Normal)
            {
                Interlocked.Increment(ref s_normalPriorityOpens);
                Interlocked.Add(ref s_normalPriorityTicks, ticks);
            }

            long maximum;
            while (ticks > (maximum = Interlocked.Read(ref s_maximumTicks))
                && Interlocked.CompareExchange(ref s_maximumTicks, ticks, maximum) != maximum)
            {
            }
        }

        /// <summary>Totals since the process started.</summary>
        public static CacheFileOpenTotals Totals => new(
            Interlocked.Read(ref s_opens),
            Milliseconds(Interlocked.Read(ref s_ticks)),
            Interlocked.Read(ref s_slowOpens),
            Milliseconds(Interlocked.Read(ref s_slowTicks)),
            Interlocked.Read(ref s_normalPriorityOpens),
            Milliseconds(Interlocked.Read(ref s_normalPriorityTicks)),
            Milliseconds(Interlocked.Read(ref s_maximumTicks)),
            Interlocked.Read(ref s_opensByKind[(int)CacheFileKind.Asset]),
            Milliseconds(Interlocked.Read(ref s_ticksByKind[(int)CacheFileKind.Asset])),
            Interlocked.Read(ref s_opensByKind[(int)CacheFileKind.MeshBlocks]),
            Milliseconds(Interlocked.Read(ref s_ticksByKind[(int)CacheFileKind.MeshBlocks])),
            Interlocked.Read(ref s_opensByKind[(int)CacheFileKind.DecodedTexture]),
            Milliseconds(Interlocked.Read(ref s_ticksByKind[(int)CacheFileKind.DecodedTexture])));

        private static double Milliseconds(long ticks) => Math.Round(ticks * 1000.0 / Stopwatch.Frequency, 1);
    }

    /// <summary>Which cache a file belongs to.</summary>
    public enum CacheFileKind
    {
        /// <summary>The asset cache: downloaded assets as they came from the grid.</summary>
        Asset = 0,

        /// <summary>The viewer's mesh block cache: a mesh asset's header and fetched blocks.</summary>
        MeshBlocks = 1,

        /// <summary>The viewer's decoded texture cache.</summary>
        DecodedTexture = 2,
    }

    /// <summary>Cache file opens: all, those of <see cref="CacheFileOpenStats.SlowMilliseconds"/> or more, those made at normal thread priority or above, and by cache.</summary>
    public readonly record struct CacheFileOpenTotals(
        long Opens,
        double Milliseconds,
        long SlowOpens,
        double SlowMilliseconds,
        long NormalPriorityOpens,
        double NormalPriorityMilliseconds,
        double MaximumMilliseconds,
        long AssetOpens,
        double AssetMilliseconds,
        long MeshBlockOpens,
        double MeshBlockMilliseconds,
        long DecodedTextureOpens,
        double DecodedTextureMilliseconds);
}
