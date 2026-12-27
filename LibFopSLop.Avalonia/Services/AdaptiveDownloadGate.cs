namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Async permit gate whose width follows an <see cref="AdaptiveDownloadConcurrency"/> window. Callers wait
    /// for a permit instead of a fixed semaphore, so the measured link can shrink concurrency without
    /// cancelling downloads that are already in flight. The nearest waiting download goes first, and of two
    /// equally near ones the one that came first.
    /// </summary>
    public sealed class AdaptiveDownloadGate
    {
        private readonly Lock _gate = new();
        private readonly List<Waiter> _waiters = [];
        private long _sequence;
        private readonly AdaptiveDownloadConcurrency _concurrency;
        private int _active;

        public AdaptiveDownloadGate(AdaptiveDownloadConcurrency concurrency)
        {
            ArgumentNullException.ThrowIfNull(concurrency);
            _concurrency = concurrency;
        }

        /// <summary>The window's current permit count.</summary>
        public int Limit => _concurrency.Limit;

        /// <summary>Downloads currently holding a permit.</summary>
        public int Active
        {
            get
            {
                lock (_gate)
                {
                    return _active;
                }
            }
        }

        /// <summary>Downloads waiting for a permit.</summary>
        public int Waiting
        {
            get
            {
                lock (_gate)
                {
                    return _waiters.Count;
                }
            }
        }

        public Task AcquireAsync(CancellationToken cancellationToken = default) => AcquireAsync(new DownloadUrgency(0), cancellationToken);

        /// <param name="urgency">May come nearer while the download waits.</param>
        public Task AcquireAsync(DownloadUrgency urgency, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(urgency);
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled(cancellationToken);
            }

            lock (_gate)
            {
                if (_active < _concurrency.Limit && _waiters.Count == 0)
                {
                    _active++;
                    return Task.CompletedTask;
                }

                var waiter = new Waiter(urgency, ++_sequence);
                if (cancellationToken.CanBeCanceled)
                {
                    waiter.Registration = cancellationToken.Register(
                        static state => ((Waiter)state!).Cancel(),
                        waiter);
                }

                _waiters.Add(waiter);
                return waiter.Task;
            }
        }

        /// <summary>Releases one permit and feeds the outcome into the adaptive window.</summary>
        public void Release(TimeSpan elapsed, bool succeeded)
        {
            lock (_gate)
            {
                _concurrency.Record(elapsed, succeeded);
                ReleaseLocked();
            }
        }

        /// <summary>Releases one permit of a download that was called off, which says nothing about the connection.</summary>
        public void ReleaseUnmeasured()
        {
            lock (_gate)
            {
                ReleaseLocked();
            }
        }

        private void ReleaseLocked()
        {
            _active--;
            while (_active < _concurrency.Limit && TakeNearestLocked() is { } waiter)
            {
                if (waiter.Grant())
                {
                    _active++;
                }
            }
        }

        private Waiter? TakeNearestLocked()
        {
            var nearest = -1;
            var nearestDistance = float.PositiveInfinity;
            for (var index = _waiters.Count - 1; index >= 0; index--)
            {
                var waiter = _waiters[index];
                if (waiter.Task.IsCompleted)
                {
                    // Called off while it waited
                    RemoveLocked(index);
                    if (nearest == _waiters.Count)
                    {
                        nearest = index;
                    }

                    continue;
                }

                var distance = waiter.Urgency.Distance;
                if (nearest < 0 || distance < nearestDistance || (distance == nearestDistance && waiter.Sequence < _waiters[nearest].Sequence))
                {
                    nearest = index;
                    nearestDistance = distance;
                }
            }

            if (nearest < 0)
            {
                return null;
            }

            var taken = _waiters[nearest];
            RemoveLocked(nearest);
            return taken;
        }

        private void RemoveLocked(int index)
        {
            _waiters[index] = _waiters[^1];
            _waiters.RemoveAt(_waiters.Count - 1);
        }

        private sealed class Waiter(DownloadUrgency urgency, long sequence)
        {
            public DownloadUrgency Urgency { get; } = urgency;

            public long Sequence { get; } = sequence;

            private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public CancellationTokenRegistration Registration { get; set; }

            public Task Task => _completion.Task;

            public bool Grant()
            {
                Registration.Dispose();
                return _completion.TrySetResult();
            }

            public void Cancel()
            {
                _completion.TrySetCanceled();
            }
        }
    }
}
