namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Holds back work that has not started while it is closed; what runs already goes on.</summary>
    internal sealed class PauseGate
    {
        private readonly Lock _lock = new();
        private TaskCompletionSource? _reopened;

        public bool IsPaused => Volatile.Read(ref _reopened) is not null;

        /// <returns>Whether that changed anything.</returns>
        public bool Set(bool isPaused)
        {
            TaskCompletionSource? release;
            lock (_lock)
            {
                if (isPaused == IsPaused)
                {
                    return false;
                }

                release = _reopened;
                _reopened = isPaused ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : null;
            }

            release?.TrySetResult();
            return true;
        }

        public Task WaitAsync() => Volatile.Read(ref _reopened)?.Task ?? Task.CompletedTask;
    }
}
