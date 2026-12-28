using System.Diagnostics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>How background jobs are paced under the one-or-two-processor policy (WorldWorkBudget.Checkpoint).</summary>
    public enum WorldWorkPacingMode
    {
        Off = 0,
        Sleep = 1,
        Frame = 2,
    }

    /// <summary>Scheduling priority for background CPU work. Lower values run first.</summary>
    public enum WorldWorkPriority
    {
        High = 0,
        Normal = 1,
        Low = 2,
    }

    /// <summary>
    /// A held slot from a work budget. Dispose to return the slot to the next waiter.
    /// </summary>
    public readonly struct WorldWorkLease : IDisposable
    {
        private readonly WorldWorkBudgetCore? _owner;

        internal WorldWorkLease(WorldWorkBudgetCore owner)
        {
            _owner = owner;
        }

        public void Dispose()
        {
            _owner?.Release();
        }
    }

    /// <summary>
    /// One place in the code that asks the work budget for a slot, with what became of its requests: how many
    /// wait now, how many were granted or cancelled, and how long the granted ones waited. /status
    /// <c>workBudget.origins</c>; it answers "what are the thousands of waiting jobs" without a profiler.
    /// </summary>
    public sealed class WorldWorkOrigin
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string File, int Line), WorldWorkOrigin> s_origins = new();

        private int _waiting;
        private long _granted;
        private long _canceled;
        private long _waitTicks;
        private long _longestWaitTicks;
        private long _heldTicks;

        private WorldWorkOrigin(string name)
        {
            Name = name;
        }

        public string Name { get; }

        public int Waiting => Volatile.Read(ref _waiting);

        public long Granted => Interlocked.Read(ref _granted);

        public long Canceled => Interlocked.Read(ref _canceled);

        public static WorldWorkOrigin For(string file, int line)
        {
            return s_origins.GetOrAdd(
                (file, line),
                static key => new WorldWorkOrigin($"{System.IO.Path.GetFileNameWithoutExtension(key.File.Replace('\\', '/'))}:{key.Line}"));
        }

        internal void NoteQueued() => Interlocked.Increment(ref _waiting);

        internal void NoteCanceled()
        {
            Interlocked.Decrement(ref _waiting);
            Interlocked.Increment(ref _canceled);
        }

        /// <summary>A slot was handed over; <paramref name="waitedTicks"/> is 0 for a request that never queued.</summary>
        internal void NoteGranted(long waitedTicks)
        {
            Interlocked.Increment(ref _granted);
            if (waitedTicks > 0)
            {
                Interlocked.Decrement(ref _waiting);
                Interlocked.Add(ref _waitTicks, waitedTicks);
                if (waitedTicks > Volatile.Read(ref _longestWaitTicks))
                {
                    Volatile.Write(ref _longestWaitTicks, waitedTicks);
                }
            }
        }

        /// <summary>A job of this origin had its slot for so long.</summary>
        internal void NoteHeld(long ticks) => Interlocked.Add(ref _heldTicks, ticks);

        public static object[] SnapshotAll()
        {
            var scale = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            return s_origins.Values
                .OrderByDescending(origin => origin.Waiting)
                .ThenByDescending(origin => origin.Granted)
                .Select(origin => (object)new
                {
                    origin = origin.Name,
                    waiting = origin.Waiting,
                    granted = origin.Granted,
                    canceled = origin.Canceled,
                    heldMs = Math.Round(Interlocked.Read(ref origin._heldTicks) * scale),
                    waitMsAverage = origin.Granted == 0 ? 0 : Math.Round(Interlocked.Read(ref origin._waitTicks) * scale / origin.Granted, 1),
                    waitMsLongest = Math.Round(Volatile.Read(ref origin._longestWaitTicks) * scale, 1),
                })
                .ToArray();
        }
    }

    /// <summary>
    /// Bounded CPU worker slot scheduler. Waiters are granted slots in priority order (FIFO within
    /// a priority) and can be cancelled before they start. Exposed as an instance so tests can run
    /// an isolated scheduler; <see cref="WorldWorkBudget"/> owns the process-wide one.
    /// </summary>
    internal sealed class WorldWorkBudgetCore
    {
        private sealed class Waiter
        {
            public required WorldWorkBudgetCore Owner { get; init; }

            public TaskCompletionSource<WorldWorkLease> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public CancellationToken Token { get; init; }

            public int Waiting = 1;
            public bool Canceled;
            public WorldWorkOrigin? Origin;
            public long Enqueued;

            public void Cancel()
            {
                Owner.Cancel(this);
            }
        }

        private readonly object _gate = new();
        private readonly PriorityQueue<Waiter, (int Priority, long Sequence)> _waiters = new();
        private int _capacity;
        private int _inUse;
        private int _waitingCount;
        private long _sequence;

        public WorldWorkBudgetCore(int capacity)
        {
            _capacity = Math.Max(1, capacity);
        }

        public int Capacity
        {
            get
            {
                lock (_gate)
                {
                    return _capacity;
                }
            }
        }

        public int InUse
        {
            get
            {
                lock (_gate)
                {
                    return _inUse;
                }
            }
        }

        public int Waiting => Volatile.Read(ref _waitingCount);

        public ValueTask<WorldWorkLease> AcquireAsync(
            WorldWorkPriority priority,
            CancellationToken cancellationToken = default,
            WorldWorkOrigin? origin = null)
        {
            if (cancellationToken.IsCancellationRequested == true)
            {
                return ValueTask.FromCanceled<WorldWorkLease>(cancellationToken);
            }

            Waiter waiter;
            lock (_gate)
            {
                if (_inUse < _capacity)
                {
                    _inUse++;
                    origin?.NoteGranted(0);
                    return ValueTask.FromResult(new WorldWorkLease(this));
                }

                waiter = new Waiter
                {
                    Owner = this,
                    Token = cancellationToken,
                    Origin = origin,
                    Enqueued = origin is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp(),
                };
                _waiters.Enqueue(waiter, ((int)priority, ++_sequence));
                Interlocked.Increment(ref _waitingCount);
                origin?.NoteQueued();
            }

            return new ValueTask<WorldWorkLease>(AwaitWaiterAsync(waiter, cancellationToken));
        }

        private async Task<WorldWorkLease> AwaitWaiterAsync(Waiter waiter, CancellationToken cancellationToken)
        {
            using var registration = cancellationToken.CanBeCanceled == true
                ? cancellationToken.Register(static state => ((Waiter)state!).Cancel(), waiter)
                : default;
            return await waiter.Completion.Task.ConfigureAwait(false);
        }

        private void Cancel(Waiter waiter)
        {
            lock (_gate)
            {
                if (Interlocked.Exchange(ref waiter.Waiting, 0) == 0)
                {
                    return;
                }

                waiter.Canceled = true;
                Interlocked.Decrement(ref _waitingCount);
                waiter.Origin?.NoteCanceled();
                waiter.Completion.TrySetCanceled(waiter.Token);
            }
        }

        public WorldWorkLease Enter(
            WorldWorkPriority priority,
            CancellationToken cancellationToken = default)
        {
            var pending = AcquireAsync(priority, cancellationToken);
            if (pending.IsCompletedSuccessfully == true)
            {
                return pending.Result;
            }

            return pending.AsTask().GetAwaiter().GetResult();
        }

        /// <summary>
        /// Acquires a slot only if one is free right now. Used by work that already holds a slot and
        /// wants opportunistic helpers without queueing (which could deadlock when every slot waits on
        /// helpers that are themselves queued).
        /// </summary>
        public bool TryAcquire(out WorldWorkLease lease)
        {
            lock (_gate)
            {
                if (_inUse < _capacity)
                {
                    _inUse++;
                    lease = new WorldWorkLease(this);
                    return true;
                }
            }

            lease = default;
            return false;
        }

        public async Task<T> RunAsync<T>(
            WorldWorkPriority priority,
            CancellationToken cancellationToken,
            Func<T> work,
            WorldWorkOrigin? origin = null)
        {
            using var lease = await AcquireAsync(priority, cancellationToken, origin).ConfigureAwait(false);
            var held = Stopwatch.GetTimestamp();
            try
            {
                return await Task.Run(
                    () =>
                    {
                        using var scope = WorldWorkBudget.EnterBackground();
                        return work();
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                origin?.NoteHeld(Stopwatch.GetTimestamp() - held);
            }
        }

        /// <summary>Changes the slot count; raising it grants the new slots to queued waiters at once.</summary>
        public void SetCapacity(int capacity)
        {
            lock (_gate)
            {
                _capacity = Math.Max(1, capacity);
                while (_inUse < _capacity && _waiters.TryDequeue(out var waiter, out _))
                {
                    if (Interlocked.Exchange(ref waiter.Waiting, 0) == 0)
                    {
                        continue;
                    }

                    Interlocked.Decrement(ref _waitingCount);
                    if (waiter.Canceled == true)
                    {
                        continue;
                    }

                    _inUse++;
                    waiter.Origin?.NoteGranted(System.Diagnostics.Stopwatch.GetTimestamp() - waiter.Enqueued);
                    waiter.Completion.TrySetResult(new WorldWorkLease(this));
                }
            }
        }

        public void Release()
        {
            lock (_gate)
            {
                if (_inUse > _capacity)
                {
                    // The capacity was lowered while this slot was out: it is not handed on.
                    _inUse--;
                    return;
                }

                while (_waiters.TryDequeue(out var waiter, out _))
                {
                    if (Interlocked.Exchange(ref waiter.Waiting, 0) == 0)
                    {
                        // Already cancelled and accounted for.
                        continue;
                    }

                    Interlocked.Decrement(ref _waitingCount);
                    if (waiter.Canceled == true)
                    {
                        continue;
                    }

                    // Transfer this slot directly to the waiter; _inUse stays unchanged.
                    waiter.Origin?.NoteGranted(System.Diagnostics.Stopwatch.GetTimestamp() - waiter.Enqueued);
                    waiter.Completion.TrySetResult(new WorldWorkLease(this));
                    return;
                }

                if (_inUse > 0)
                {
                    _inUse--;
                }
            }
        }

        public object Snapshot(object? pacing = null)
        {
            lock (_gate)
            {
                return new
                {
                    lowPriorityWorkers = WorldWorkBudget.LowPriorityWorkers,
                    capacity = _capacity,
                    inUse = _inUse,
                    waiting = Volatile.Read(ref _waitingCount),
                    pacing,
                    // Requests by the code line that made them (process-wide budget only).
                    origins = pacing is null ? null : WorldWorkOrigin.SnapshotAll(),
                };
            }
        }
    }

    /// <summary>
    /// Process-wide bounded scheduler for background CPU work (mesh builds, static-cell workers,
    /// texture/geometry decode/compression). The default capacity leaves two logical cores for the
    /// render thread, UI and GC; waiters are granted slots in priority order and queued work can
    /// be cancelled before it starts.
    /// </summary>
    public static class WorldWorkBudget
    {
        public const int MaximumCapacity = 12;

        private static readonly WorldWorkBudgetCore s_core =
            new(Math.Clamp(Environment.ProcessorCount - 2, 1, MaximumCapacity));

        static WorldWorkBudget()
        {
            // Texture decodes run as budgeted jobs: let the decoder's code-block loop pace itself with them.
            LibFopSLop.Jpeg2000.Jpeg2000Decoder.CodeBlockCheckpoint = Checkpoint;
        }

        /// <summary>Total concurrent CPU work slots shared by scheduled background jobs.</summary>
        public static int Capacity => s_core.Capacity;

        /// <summary>Diagnostics A/B: changes the number of concurrent background jobs.</summary>
        public static void SetCapacity(int capacity)
        {
            s_core.SetCapacity(Math.Clamp(capacity, 1, MaximumCapacity));
        }

        /// <summary>
        /// A/B switch: budget jobs run below normal thread priority, so the render/UI thread is scheduled
        /// ahead of decode and mesh-build workers. Off by default: measured live in London City (i7-1165G7,
        /// 6 slots busy with texture decodes) it changed nothing (2.6 vs 2.5 and 4.0 vs 4.1 FPS back to
        /// back), and neither did 3 or 4 slots; the render thread's own stages were the cost. Enable with
        /// <c>LIBFOPSLOP_WORK_PRIORITY=low</c> or the <c>workBudget</c> diagnostics action.
        /// </summary>
        public static bool LowPriorityWorkers { get; set; } =
            string.Equals(Environment.GetEnvironmentVariable("LIBFOPSLOP_WORK_PRIORITY"), "low", StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>
        /// Lowers the current (pool) thread's priority for one background job and, under the one-or-two-processor
        /// policy, paces it (<see cref="Checkpoint"/>); dispose to restore the priority and end the paced work.
        /// <paramref name="paced"/> false is for helpers of a caller that waits for them (a parallel loop): those
        /// must not be held back, the caller may be a frame thread.
        /// </summary>
        public static BackgroundScope EnterBackground(bool paced = true)
        {
            var fewProcessors = LibFopSLop.Avalonia.Services.FrameThreadPolicy.FewProcessors;
            return new BackgroundScope(
                LowPriorityWorkers || fewProcessors,
                fewProcessors ? ThreadPriority.Lowest : ThreadPriority.BelowNormal,
                paced && fewProcessors && PacingMode != WorldWorkPacingMode.Off);
        }

        public readonly struct BackgroundScope : IDisposable
        {
            private readonly Thread? _thread;
            private readonly ThreadPriority _previous;
            private readonly bool _paced;

            internal BackgroundScope(bool lower, ThreadPriority priority = ThreadPriority.BelowNormal, bool paced = false)
            {
                var thread = Thread.CurrentThread;
                // Pool threads only: the UI thread and dedicated threads are never held back here.
                _paced = paced && thread.IsThreadPoolThread && BeginPacedWork();
                if (lower == false || thread.IsThreadPoolThread == false || thread.Priority <= priority)
                {
                    _thread = null;
                    _previous = ThreadPriority.Normal;
                    return;
                }

                _thread = thread;
                _previous = thread.Priority;
                thread.Priority = priority;
            }

            public void Dispose()
            {
                if (_paced == true)
                {
                    EndPacedWork();
                }

                if (_thread is not null)
                {
                    _thread.Priority = _previous;
                }
            }
        }

        // ---- Pacing background work on one or two processors ----
        //
        // Lowest priority is not enough to keep background work out of the frame's way there. Measured on the
        // settled lite scene restricted to two processors with synthetic load (the cpuStress diagnostics action):
        // one lowest-priority thread computing without a break took the frame from 59 to 52.5 FPS (1.8 s of late
        // frames in 11 s) and two took it to 40 FPS (4.7 s); the same threads computing in pieces of a few
        // milliseconds with a sleep between left it at 59.3 and 56.9 FPS (0.2 and 0.7 s). Yielding the processor
        // instead of sleeping did not help. So budgeted work under that policy runs in pieces. Jobs call
        // Checkpoint() in their loops, and a run of short jobs is paced where each starts. Two ways to cut the
        // pieces:
        //
        //   Frame  The world view says when the UI thread has finished a frame and has nothing queued
        //          (NoteFrameIdle). Work runs from then until shortly before the next frame is due, and waits for
        //          the next such moment. A frame that takes its whole period leaves no room; a job that has waited
        //          PaceFrameWaitMilliseconds without one works for a burst anyway, so loading still ends.
        //   Sleep  After a burst of work, counted across all jobs, the job that notices sleeps for the rest time
        //          (twice that for half a second after a late frame). Independent of the frame, but a sleep is as
        //          coarse as the system timer: about 16 ms on Windows whatever is asked.

        /// <summary>
        /// How budgeted work is paced under the one-or-two-processor policy. <c>LIBFOPSLOP_WORK_PACING</c>
        /// (<c>off</c> / <c>sleep</c> / <c>frame</c>, optionally followed by <c>,burst,rest</c> in milliseconds) or
        /// the <c>workBudget</c> diagnostics action (<c>pacing</c>, <c>burst</c>, <c>rest</c>) changes it for an A/B.
        /// </summary>
        public static WorldWorkPacingMode PacingMode
        {
            get => (WorldWorkPacingMode)Volatile.Read(ref s_paceMode);
            set
            {
                Volatile.Write(ref s_paceMode, (int)value);
                // Let go of anything waiting under the previous mode.
                s_paceWindowGate.Set();
            }
        }

        /// <summary>
        /// Sleep pacing: work between two rests. Frame pacing: work taken when no frame left room for
        /// <see cref="PaceFrameWaitMilliseconds"/>. Milliseconds.
        /// </summary>
        public static double PaceBurstMilliseconds
        {
            get => s_paceBurstTicks * 1000.0 / Stopwatch.Frequency;
            set => s_paceBurstTicks = (long)(Math.Clamp(value, 0.5, 100) * Stopwatch.Frequency / 1000);
        }

        /// <summary>Sleep pacing: length of a rest, in milliseconds, while frames are on time.</summary>
        public static double PaceRestMilliseconds
        {
            get => s_paceRestTicks * 1000.0 / Stopwatch.Frequency;
            set => s_paceRestTicks = (long)(Math.Clamp(value, 0.5, 100) * Stopwatch.Frequency / 1000);
        }

        /// <summary>Sleep pacing: a rest is this many times longer for half a second after a late frame.</summary>
        internal const int PaceLateFrameRestFactor = 2;

        /// <summary>A frame this many milliseconds after the one before counts as late.</summary>
        internal const double PaceLateFrameMilliseconds = 25;

        /// <summary>Frame pacing: work stops this long before the next frame is due.</summary>
        internal const double PaceFrameMarginMilliseconds = 2;

        /// <summary>Frame pacing: the least a window is, however close the next frame.</summary>
        internal const double PaceFrameMinimumWindowMilliseconds = 1;

        /// <summary>Frame pacing: how long a job waits for room in a frame before it takes a burst anyway.</summary>
        internal const int PaceFrameWaitMilliseconds = 33;

        private const int PacePeriodSamples = 9;

        private static readonly ManualResetEventSlim s_paceWindowGate = new(initialState: false, spinCount: 0);
        private static readonly long[] s_pacePeriodRing = new long[PacePeriodSamples];
        private static readonly long[] s_pacePeriodSorted = new long[PacePeriodSamples];
        private static long s_paceBurstTicks = Stopwatch.Frequency * 4 / 1000;
        private static long s_paceRestTicks = Stopwatch.Frequency * 4 / 1000;
        private static int s_paceMode = (int)ApplyPacingOverride(Environment.GetEnvironmentVariable("LIBFOPSLOP_WORK_PACING"));
        private static int s_pacePeriodCount;
        private static long s_pacePeriodTicks = Stopwatch.Frequency / 60;
        private static long s_paceWorkTicks;
        private static long s_paceIdleSince;
        private static long s_paceFrameStart;
        private static long s_paceLateUntil;
        private static long s_paceWindowEnd;
        private static long s_paceRests;
        private static long s_paceRestedTicks;
        private static long s_paceTimeouts;
        private static long s_paceWindows;
        private static long s_paceWindowTicks;

        [ThreadStatic]
        private static long t_paceSegmentStart;

        /// <summary>Reads an environment override: a mode name (or 0), then optional burst and rest milliseconds.</summary>
        internal static WorldWorkPacingMode ApplyPacingOverride(string? value)
        {
            var mode = DefaultPacingMode;
            if (string.IsNullOrWhiteSpace(value) == true)
            {
                return mode;
            }

            var culture = System.Globalization.CultureInfo.InvariantCulture;
            var numbers = 0;
            foreach (var part in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (TryParsePacingMode(part, out var named) == true && numbers == 0)
                {
                    mode = named;
                }
                else if (double.TryParse(part, System.Globalization.NumberStyles.Float, culture, out var number) == true && number > 0)
                {
                    if (numbers == 0)
                    {
                        PaceBurstMilliseconds = number;
                    }
                    else if (numbers == 1)
                    {
                        PaceRestMilliseconds = number;
                    }

                    numbers++;
                }
            }

            return mode;
        }

        internal const WorldWorkPacingMode DefaultPacingMode = WorldWorkPacingMode.Frame;

        internal static bool TryParsePacingMode(string? value, out WorldWorkPacingMode mode)
        {
            switch (value?.Trim().ToLowerInvariant())
            {
                case "0":
                case "off":
                case "false":
                    mode = WorldWorkPacingMode.Off;
                    return true;
                case "sleep":
                    mode = WorldWorkPacingMode.Sleep;
                    return true;
                case "frame":
                case "on":
                case "true":
                    mode = WorldWorkPacingMode.Frame;
                    return true;
                default:
                    mode = DefaultPacingMode;
                    return false;
            }
        }

        /// <summary>
        /// Called by the world view when a render callback starts. Closes the frame's work window, and keeps the
        /// frame period (the median of the last few intervals, so one late or one catch-up frame does not move it).
        /// </summary>
        public static void NoteFrameStart(long timestamp)
        {
            var previous = Volatile.Read(ref s_paceFrameStart);
            Volatile.Write(ref s_paceFrameStart, timestamp);
            if (Volatile.Read(ref s_paceWindowEnd) > timestamp)
            {
                Volatile.Write(ref s_paceWindowEnd, timestamp);
            }

            if (previous == 0 || timestamp <= previous)
            {
                return;
            }

            var interval = timestamp - previous;
            if (interval > (long)(PaceLateFrameMilliseconds * Stopwatch.Frequency / 1000))
            {
                Volatile.Write(ref s_paceLateUntil, timestamp + (Stopwatch.Frequency / 2));
            }

            if (interval < Stopwatch.Frequency / 4)
            {
                s_pacePeriodRing[s_pacePeriodCount % PacePeriodSamples] = interval;
                s_pacePeriodCount++;
                var count = Math.Min(s_pacePeriodCount, PacePeriodSamples);
                Array.Copy(s_pacePeriodRing, s_pacePeriodSorted, count);
                Array.Sort(s_pacePeriodSorted, 0, count);
                Volatile.Write(ref s_pacePeriodTicks, s_pacePeriodSorted[count / 2]);
            }
        }

        /// <summary>
        /// Called by the world view when the UI thread has finished a frame and has nothing else queued: opens the
        /// window in which paced work runs, up to shortly before the next frame is due.
        /// </summary>
        public static void NoteFrameIdle()
        {
            if (PacingMode != WorldWorkPacingMode.Frame)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            var end = SelectFrameWindowEnd(
                now,
                Volatile.Read(ref s_paceFrameStart),
                Volatile.Read(ref s_pacePeriodTicks),
                (long)(PaceFrameMarginMilliseconds * Stopwatch.Frequency / 1000),
                (long)(PaceFrameMinimumWindowMilliseconds * Stopwatch.Frequency / 1000));
            Volatile.Write(ref s_paceWindowEnd, end);
            s_paceWindows++;
            s_paceWindowTicks += end - now;
            s_paceWindowGate.Set();
        }

        /// <summary>
        /// End of a work window opened at <paramref name="now"/>: the margin before the next frame is due, never
        /// less than the minimum from now and never more than one period.
        /// </summary>
        internal static long SelectFrameWindowEnd(long now, long frameStart, long period, long margin, long minimum)
        {
            var due = frameStart + period;
            while (due <= now && period > 0)
            {
                // The frame overran its period: the next one is due a period later.
                due += period;
            }

            return Math.Clamp(due - margin, now + minimum, now + Math.Max(period, minimum));
        }

        /// <summary>
        /// Call from the loops of background jobs (per object, per mesh face, per code block): cheap, and a no-op
        /// outside paced work. It may block for a few tens of milliseconds, so it must not be called while holding
        /// a lock that a frame thread may want.
        /// </summary>
        public static void Checkpoint()
        {
            var started = t_paceSegmentStart;
            if (started == 0)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            switch (PacingMode)
            {
                case WorldWorkPacingMode.Frame:
                    if (now >= Volatile.Read(ref s_paceWindowEnd))
                    {
                        WaitForFrameWindow(now);
                    }

                    break;
                case WorldWorkPacingMode.Sleep:
                    if (Volatile.Read(ref s_paceWorkTicks) + (now - started) >= s_paceBurstTicks)
                    {
                        Rest(now);
                        t_paceSegmentStart = Stopwatch.GetTimestamp();
                    }

                    break;
            }
        }

        /// <summary>
        /// Starts paced work on this thread, for a thread that is not a budgeted pool job (the synthetic load of
        /// the cpuStress diagnostics action). Pair with <see cref="EndPacedWork"/>.
        /// </summary>
        internal static bool BeginPacedWork()
        {
            if (t_paceSegmentStart != 0)
            {
                // Already counting: a nested scope.
                return false;
            }

            var now = Stopwatch.GetTimestamp();
            if (PacingMode == WorldWorkPacingMode.Sleep)
            {
                var idleSince = Volatile.Read(ref s_paceIdleSince);
                if (idleSince != 0 && now - idleSince >= s_paceRestTicks)
                {
                    // Nothing ran for a rest's length: that was the rest.
                    Volatile.Write(ref s_paceWorkTicks, 0);
                }
                else if (Volatile.Read(ref s_paceWorkTicks) >= s_paceBurstTicks)
                {
                    // A run of jobs each shorter than the burst.
                    Rest(now);
                    now = Stopwatch.GetTimestamp();
                }
            }

            t_paceSegmentStart = now;
            if (PacingMode == WorldWorkPacingMode.Frame && now >= Volatile.Read(ref s_paceWindowEnd))
            {
                WaitForFrameWindow(now);
            }

            return true;
        }

        internal static void EndPacedWork()
        {
            var started = t_paceSegmentStart;
            if (started == 0)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            Interlocked.Add(ref s_paceWorkTicks, now - started);
            Volatile.Write(ref s_paceIdleSince, now);
            t_paceSegmentStart = 0;
        }

        /// <summary>Whether there is a frame to make room for: the policy applies and a frame started recently.</summary>
        private static bool FramesAreRunning(long now)
        {
            return LibFopSLop.Avalonia.Services.FrameThreadPolicy.FewProcessors == true
                && now - Volatile.Read(ref s_paceFrameStart) <= Stopwatch.Frequency / 4;
        }

        private static void WaitForFrameWindow(long now)
        {
            if (FramesAreRunning(now) == false)
            {
                return;
            }

            s_paceWindowGate.Reset();
            if (Stopwatch.GetTimestamp() < Volatile.Read(ref s_paceWindowEnd))
            {
                // Opened between the check and the reset.
                return;
            }

            var opened = s_paceWindowGate.Wait(PaceFrameWaitMilliseconds);
            var after = Stopwatch.GetTimestamp();
            Interlocked.Increment(ref s_paceRests);
            Interlocked.Add(ref s_paceRestedTicks, after - now);
            if (opened == false && PacingMode == WorldWorkPacingMode.Frame)
            {
                // No frame left room for that long. Work for a burst anyway.
                Interlocked.Increment(ref s_paceTimeouts);
                Volatile.Write(ref s_paceWindowEnd, after + s_paceBurstTicks);
            }
        }

        private static void Rest(long now)
        {
            Volatile.Write(ref s_paceWorkTicks, 0);
            if (PacingMode != WorldWorkPacingMode.Sleep || FramesAreRunning(now) == false)
            {
                // Switched off meanwhile, or no world frame for a quarter of a second: nothing to make room for.
                return;
            }

            var rest = SelectPaceRestTicks(s_paceRestTicks, now < Volatile.Read(ref s_paceLateUntil));
            var until = now + rest;
            do
            {
                Thread.Sleep(1);
            }
            while (Stopwatch.GetTimestamp() < until);
            Interlocked.Increment(ref s_paceRests);
            Interlocked.Add(ref s_paceRestedTicks, Stopwatch.GetTimestamp() - now);
        }

        internal static long SelectPaceRestTicks(long restTicks, bool frameWasLate)
        {
            return frameWasLate ? restTicks * PaceLateFrameRestFactor : restTicks;
        }

        private static object PacingSnapshot()
        {
            var windows = Volatile.Read(ref s_paceWindows);
            var scale = 1000.0 / Stopwatch.Frequency;
            return new
            {
                mode = PacingMode.ToString().ToLowerInvariant(),
                active = PacingMode != WorldWorkPacingMode.Off && LibFopSLop.Avalonia.Services.FrameThreadPolicy.FewProcessors,
                burstMs = Math.Round(PaceBurstMilliseconds, 2),
                restMs = Math.Round(PaceRestMilliseconds, 2),
                framePeriodMs = Math.Round(Volatile.Read(ref s_pacePeriodTicks) * scale, 2),
                windows,
                windowMsAverage = windows == 0 ? 0 : Math.Round(Volatile.Read(ref s_paceWindowTicks) * scale / windows, 2),
                rests = Interlocked.Read(ref s_paceRests),
                restedMs = Math.Round(Interlocked.Read(ref s_paceRestedTicks) * scale, 1),
                timeouts = Interlocked.Read(ref s_paceTimeouts),
            };
        }

        /// <summary>Slots currently in use (diagnostics / tests).</summary>
        public static int InUse => s_core.InUse;

        /// <summary>Queued waiters not yet granted a slot (diagnostics / tests).</summary>
        public static int Waiting => s_core.Waiting;

        /// <summary>True when no job waits for a slot and at least one slot is free (a hint, not a reservation).</summary>
        public static bool HasIdleSlot => s_core.Waiting == 0 && s_core.InUse < s_core.Capacity;

        public static ValueTask<WorldWorkLease> AcquireAsync(
            WorldWorkPriority priority,
            CancellationToken cancellationToken = default,
            [System.Runtime.CompilerServices.CallerFilePath] string callerFile = "",
            [System.Runtime.CompilerServices.CallerLineNumber] int callerLine = 0)
        {
            return s_core.AcquireAsync(priority, cancellationToken, WorldWorkOrigin.For(callerFile, callerLine));
        }

        /// <summary>Blocking acquire for dedicated worker threads.</summary>
        public static WorldWorkLease Enter(
            WorldWorkPriority priority,
            CancellationToken cancellationToken = default)
        {
            return s_core.Enter(priority, cancellationToken);
        }

        /// <summary>Acquires a slot only if one is free right now; never queues.</summary>
        public static bool TryAcquire(out WorldWorkLease lease)
        {
            return s_core.TryAcquire(out lease);
        }

        /// <summary>
        /// Runs independent indexed items on the calling thread plus up to <paramref name="maximumHelpers"/>
        /// helper tasks that borrow currently free budget slots. Helpers are only started when a slot is
        /// immediately available, so callers already holding a budget slot can split a large job without
        /// deadlocking against queued waiters; when the budget is busy the items run serially inline.
        /// </summary>
        public static void RunIndexed(int itemCount, Action<int> body, int maximumHelpers = 3)
        {
            ArgumentNullException.ThrowIfNull(body);
            if (itemCount <= 0)
            {
                return;
            }

            if (itemCount == 1 || maximumHelpers <= 0)
            {
                for (var index = 0; index < itemCount; index++)
                {
                    body(index);
                }

                return;
            }

            var helperLimit = Math.Min(maximumHelpers, itemCount - 1);
            var leases = new WorldWorkLease[helperLimit];
            var helperCount = 0;
            for (; helperCount < helperLimit; helperCount++)
            {
                if (TryAcquire(out leases[helperCount]) == false)
                {
                    break;
                }
            }

            if (helperCount == 0)
            {
                for (var index = 0; index < itemCount; index++)
                {
                    body(index);
                }

                return;
            }

            var next = -1;
            var tasks = new Task[helperCount];
            try
            {
                for (var helper = 0; helper < helperCount; helper++)
                {
                    var lease = leases[helper];
                    var task = Task.Run(() =>
                    {
                        using var scope = EnterBackground(paced: false);
                        try
                        {
                            while (true)
                            {
                                var index = Interlocked.Increment(ref next);
                                if (index >= itemCount)
                                {
                                    return;
                                }

                                body(index);
                            }
                        }
                        finally
                        {
                            lease.Dispose();
                        }
                    });
                    leases[helper] = default;
                    tasks[helper] = task;
                }
            }
            catch
            {
                for (var helper = 0; helper < helperCount; helper++)
                {
                    leases[helper].Dispose();
                }

                throw;
            }

            Exception? failure = null;
            try
            {
                while (true)
                {
                    var index = Interlocked.Increment(ref next);
                    if (index >= itemCount)
                    {
                        break;
                    }

                    body(index);
                }
            }
            catch (Exception exception)
            {
                Interlocked.Exchange(ref next, itemCount);
                failure = exception;
            }
            finally
            {
                try
                {
                    Task.WaitAll(tasks);
                }
                catch (AggregateException exception)
                {
                    failure ??= exception.Flatten().InnerExceptions[0];
                }
            }

            if (failure is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }

        /// <summary>
        /// Runs one CPU-bound job on a worker thread while holding a budget slot. The job is only
        /// queued in the budget once a slot is available, and the slot is returned when it finishes.
        /// </summary>
        public static Task<T> RunAsync<T>(
            WorldWorkPriority priority,
            CancellationToken cancellationToken,
            Func<T> work,
            [System.Runtime.CompilerServices.CallerFilePath] string callerFile = "",
            [System.Runtime.CompilerServices.CallerLineNumber] int callerLine = 0)
        {
            return s_core.RunAsync(priority, cancellationToken, work, WorldWorkOrigin.For(callerFile, callerLine));
        }

        /// <summary>Diagnostics snapshot used by /status.</summary>
        public static object Snapshot()
        {
            return s_core.Snapshot(PacingSnapshot());
        }
    }
}
