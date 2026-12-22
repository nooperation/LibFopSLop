namespace LibFopSLop.Avalonia.World
{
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
            CancellationToken cancellationToken = default)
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
                    return ValueTask.FromResult(new WorldWorkLease(this));
                }

                waiter = new Waiter { Owner = this, Token = cancellationToken };
                _waiters.Enqueue(waiter, ((int)priority, ++_sequence));
                Interlocked.Increment(ref _waitingCount);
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
            Func<T> work)
        {
            using var lease = await AcquireAsync(priority, cancellationToken).ConfigureAwait(false);
            return await Task.Run(
                () =>
                {
                    using var scope = WorldWorkBudget.EnterBackground();
                    return work();
                },
                cancellationToken).ConfigureAwait(false);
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
                    waiter.Completion.TrySetResult(new WorldWorkLease(this));
                }
            }
        }

        public void Release()
        {
            lock (_gate)
            {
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
                    waiter.Completion.TrySetResult(new WorldWorkLease(this));
                    return;
                }

                if (_inUse > 0)
                {
                    _inUse--;
                }
            }
        }

        public object Snapshot()
        {
            lock (_gate)
            {
                return new
                {
                    lowPriorityWorkers = WorldWorkBudget.LowPriorityWorkers,
                    capacity = _capacity,
                    inUse = _inUse,
                    waiting = Volatile.Read(ref _waitingCount),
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

        /// <summary>Lowers the current (pool) thread's priority for one background job; dispose to restore it.</summary>
        public static BackgroundScope EnterBackground()
        {
            var fewProcessors = LibFopSLop.Avalonia.Services.FrameThreadPolicy.FewProcessors;
            return new BackgroundScope(
                LowPriorityWorkers || fewProcessors,
                fewProcessors ? ThreadPriority.Lowest : ThreadPriority.BelowNormal);
        }

        public readonly struct BackgroundScope : IDisposable
        {
            private readonly Thread? _thread;
            private readonly ThreadPriority _previous;

            internal BackgroundScope(bool lower, ThreadPriority priority = ThreadPriority.BelowNormal)
            {
                var thread = Thread.CurrentThread;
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
                if (_thread is not null)
                {
                    _thread.Priority = _previous;
                }
            }
        }

        /// <summary>Slots currently in use (diagnostics / tests).</summary>
        public static int InUse => s_core.InUse;

        /// <summary>Queued waiters not yet granted a slot (diagnostics / tests).</summary>
        public static int Waiting => s_core.Waiting;

        /// <summary>True when no job waits for a slot and at least one slot is free (a hint, not a reservation).</summary>
        public static bool HasIdleSlot => s_core.Waiting == 0 && s_core.InUse < s_core.Capacity;

        public static ValueTask<WorldWorkLease> AcquireAsync(
            WorldWorkPriority priority,
            CancellationToken cancellationToken = default)
        {
            return s_core.AcquireAsync(priority, cancellationToken);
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
                        using var scope = EnterBackground();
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
            Func<T> work)
        {
            return s_core.RunAsync(priority, cancellationToken, work);
        }

        /// <summary>Diagnostics snapshot used by /status.</summary>
        public static object Snapshot()
        {
            return s_core.Snapshot();
        }
    }
}
