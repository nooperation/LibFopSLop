namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Async permit gate whose width follows an <see cref="AdaptiveDownloadConcurrency"/> window. Callers wait
    /// for a permit instead of a fixed semaphore, so the measured link can shrink concurrency without
    /// cancelling downloads that are already in flight.
    /// </summary>
    public sealed class AdaptiveDownloadGate
    {
        private readonly Lock _gate = new();
        private readonly Queue<Waiter> _waiters = new();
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

        public Task AcquireAsync(CancellationToken cancellationToken = default)
        {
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

                var waiter = new Waiter();
                if (cancellationToken.CanBeCanceled)
                {
                    waiter.Registration = cancellationToken.Register(
                        static state => ((Waiter)state!).Cancel(),
                        waiter);
                }

                _waiters.Enqueue(waiter);
                return waiter.Task;
            }
        }

        /// <summary>Releases one permit and feeds the outcome into the adaptive window.</summary>
        public void Release(TimeSpan elapsed, bool succeeded)
        {
            lock (_gate)
            {
                _active--;
                _concurrency.Record(elapsed, succeeded);
                while (_active < _concurrency.Limit && _waiters.TryDequeue(out var waiter))
                {
                    if (waiter.Grant())
                    {
                        _active++;
                    }
                }
            }
        }

        private sealed class Waiter
        {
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
