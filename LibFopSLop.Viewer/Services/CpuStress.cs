using System.Diagnostics;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Diagnostics only: busy threads that stand in for background work, so the effect of a saturated processor
    /// on the frame can be measured in a settled scene, repeatably, instead of only while a region streams in
    /// (the <c>cpuStress</c> diagnostics action; the CPU counterpart of <c>gpuStress</c>).
    /// <para>
    /// Each thread computes for <c>duty</c> percent of every 10 ms and sleeps for the rest (with <c>yield</c> it
    /// also yields the processor every that many milliseconds while it computes), at the given priority:
    /// <c>normal</c> is what thread-pool work that is not under the background budget runs at, <c>lowest</c> what
    /// budgeted decode and mesh-build jobs run at under the one-or-two-processor policy
    /// (<see cref="FrameThreadPolicy"/>).
    /// </para>
    /// </summary>
    internal static class CpuStress
    {
        public const int MaximumThreads = 8;
        private const double PeriodMilliseconds = 10;

        private static readonly Lock Gate = new();
        private static CancellationTokenSource? s_stop;
        private static int s_threads;
        private static int s_duty = 100;
        private static double s_yield;
        private static bool s_paced;
        private static long s_units;
        private static long s_unitsSince = Stopwatch.GetTimestamp();
        private static ThreadPriority s_priority = ThreadPriority.Normal;

        /// <summary>Replaces the running stress threads; zero threads stops them.</summary>
        public static object Set(int threads, ThreadPriority priority, int dutyPercent, double yieldMilliseconds = 0, bool paced = false)
        {
            threads = Math.Clamp(threads, 0, MaximumThreads);
            dutyPercent = Math.Clamp(dutyPercent, 1, 100);
            yieldMilliseconds = Math.Clamp(yieldMilliseconds, 0, 100);
            lock (Gate)
            {
                s_stop?.Cancel();
                s_stop = null;
                s_threads = threads;
                s_priority = priority;
                s_duty = dutyPercent;
                s_yield = yieldMilliseconds;
                s_paced = paced;
                Interlocked.Exchange(ref s_units, 0);
                s_unitsSince = Stopwatch.GetTimestamp();
                if (threads > 0)
                {
                    var stop = new CancellationTokenSource();
                    s_stop = stop;
                    for (var index = 0; index < threads; index++)
                    {
                        var thread = new Thread(() => Run(stop.Token, dutyPercent, yieldMilliseconds, paced))
                        {
                            IsBackground = true,
                            Name = "CPU stress",
                            Priority = priority,
                        };
                        thread.Start();
                    }
                }
            }

            return Snapshot();
        }

        public static object Snapshot()
        {
            lock (Gate)
            {
                var seconds = Math.Max(0.001, Stopwatch.GetElapsedTime(s_unitsSince).TotalSeconds);
                return new
                {
                    threads = s_threads,
                    priority = s_priority.ToString(),
                    duty = s_duty,
                    yieldMs = s_yield,
                    paced = s_paced,
                    // Work done since the last change, in thousands of loop rounds a second: compare with an
                    // unpaced run of the same threads for the share of the processor a pacing mode leaves them.
                    unitsPerSecond = Math.Round(Interlocked.Read(ref s_units) / seconds / 1000.0, 1),
                };
            }
        }

        internal static ThreadPriority ParsePriority(string? value)
        {
            return value?.Trim().ToLowerInvariant() switch
            {
                "lowest" => ThreadPriority.Lowest,
                "belownormal" or "below" => ThreadPriority.BelowNormal,
                "abovenormal" or "above" => ThreadPriority.AboveNormal,
                _ => ThreadPriority.Normal,
            };
        }

        private static void Run(CancellationToken stop, int dutyPercent, double yieldMilliseconds, bool paced)
        {
            // paced: the thread behaves like a budgeted background job (WorldWorkBudget.Checkpoint in its loop).
            paced = paced && LibFopSLop.Avalonia.World.WorldWorkBudget.BeginPacedWork();
            var busyTicks = (long)(Stopwatch.Frequency * PeriodMilliseconds / 1000 * dutyPercent / 100);
            var yieldTicks = (long)(Stopwatch.Frequency * yieldMilliseconds / 1000);
            var lastYield = Stopwatch.GetTimestamp();
            var sink = 1.0;
            var units = 0L;
            while (stop.IsCancellationRequested == false)
            {
                var started = Stopwatch.GetTimestamp();
                while (Stopwatch.GetTimestamp() - started < busyTicks)
                {
                    for (var step = 0; step < 2000; step++)
                    {
                        sink = (sink * 1.0000001) + 0.5;
                    }

                    units++;
                    if (paced == true)
                    {
                        LibFopSLop.Avalonia.World.WorldWorkBudget.Checkpoint();
                    }

                    // yield > 0: hand the processor to any thread that is ready every so many milliseconds,
                    // without sleeping (what a background job's checkpoint does).
                    if (yieldTicks > 0 && Stopwatch.GetTimestamp() - lastYield >= yieldTicks)
                    {
                        Thread.Yield();
                        lastYield = Stopwatch.GetTimestamp();
                    }
                }

                Interlocked.Add(ref s_units, units);
                units = 0;
                if (dutyPercent < 100)
                {
                    Thread.Sleep(TimeSpan.FromMilliseconds(PeriodMilliseconds * (100 - dutyPercent) / 100));
                }
            }

            if (paced == true)
            {
                LibFopSLop.Avalonia.World.WorldWorkBudget.EndPacedWork();
            }

            GC.KeepAlive(sink);
        }
    }
}
