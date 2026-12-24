namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Decides when an id whose lookup failed may be asked for again, so one lost answer does not leave a link on
    /// "Loading..." for the session and an id that has no name is not asked for on every redraw.
    /// </summary>
    internal sealed class LookupRetry
    {
        private static readonly TimeSpan[] Delays = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)];
        private static readonly TimeSpan LongDelay = TimeSpan.FromMinutes(10);

        private readonly Dictionary<Guid, State> _states = [];

        /// <summary>True when the caller should ask for the id now; it then counts as asked until <see cref="Fail"/>.</summary>
        public bool TryBegin(Guid id, TimeSpan now)
        {
            if (_states.TryGetValue(id, out var state) == false)
            {
                _states[id] = new State(0, null);
                return true;
            }

            if (state.RetryAt is not { } retryAt || now < retryAt)
            {
                return false;
            }

            _states[id] = state with { RetryAt = null };
            return true;
        }

        /// <summary>
        /// Notes a failed lookup. Returns how long to wait before redrawing to ask again, or null when the id has failed
        /// often enough that only a later redraw should.
        /// </summary>
        public TimeSpan? Fail(Guid id, TimeSpan now)
        {
            var failures = _states.GetValueOrDefault(id)?.Failures ?? 0;
            var delay = failures < Delays.Length ? Delays[failures] : LongDelay;
            _states[id] = new State(failures + 1, now + delay);
            return failures < Delays.Length ? delay : null;
        }

        public void Clear()
        {
            _states.Clear();
        }

        /// <param name="RetryAt">When the id may be asked for again, or null while an answer is awaited or has come.</param>
        private sealed record State(int Failures, TimeSpan? RetryAt);
    }
}
