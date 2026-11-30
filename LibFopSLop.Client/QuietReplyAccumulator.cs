namespace LibFopSLop.Client
{
    /// <summary>
    /// Accumulates reply packets for one query id and completes after the viewer's 0.5-second quiet window. The
    /// legacy directory UI appends every packet and treats 0.5 s without another as the end of results
    /// (llpaneldirbrowser.cpp:113,465); the avatar picker and PlacesReply have no explicit end marker either.
    /// </summary>
    internal sealed class QuietReplyAccumulator<TKey, TRow> where TKey : notnull
    {
        private static readonly TimeSpan s_quietPeriod = TimeSpan.FromMilliseconds(500);
        private readonly TimeProvider _time;
        private readonly Lock _gate = new();
        private readonly Dictionary<TKey, Entry> _pending = [];

        public QuietReplyAccumulator(TimeProvider time)
        {
            ArgumentNullException.ThrowIfNull(time);
            _time = time;
        }

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _pending.Count;
                }
            }
        }

        public bool Contains(TKey key)
        {
            lock (_gate)
            {
                return _pending.ContainsKey(key);
            }
        }

        /// <summary>Registers a query. Returns false when the id is already awaiting a reply.</summary>
        public bool Begin(TKey key, TaskCompletionSource<IReadOnlyList<TRow>> completion)
        {
            ArgumentNullException.ThrowIfNull(completion);
            lock (_gate)
            {
                if (_pending.ContainsKey(key) == true)
                {
                    return false;
                }

                _pending.Add(key, new Entry(completion));
                return true;
            }
        }

        /// <summary>Appends one packet's rows and restarts the quiet window. Returns false for an unregistered or finished id.</summary>
        public bool Add(TKey key, IEnumerable<TRow> rows)
        {
            ArgumentNullException.ThrowIfNull(rows);
            lock (_gate)
            {
                if (_pending.TryGetValue(key, out var entry) == false)
                {
                    return false;
                }

                entry.Rows.AddRange(rows);
                if (entry.Timer is null)
                {
                    entry.Timer = _time.CreateTimer(_ => Complete(key, entry), null, s_quietPeriod,
                        Timeout.InfiniteTimeSpan);
                }
                else
                {
                    entry.Timer.Change(s_quietPeriod, Timeout.InfiniteTimeSpan);
                }

                return true;
            }
        }

        /// <summary>Stops waiting for a query; a later packet for the id is ignored.</summary>
        public void Cancel(TKey key)
        {
            lock (_gate)
            {
                if (_pending.Remove(key, out var entry) == true)
                {
                    entry.Timer?.Dispose();
                }
            }
        }

        private void Complete(TKey key, Entry entry)
        {
            lock (_gate)
            {
                if (_pending.TryGetValue(key, out var current) == false || ReferenceEquals(current, entry) == false)
                {
                    return;
                }

                _pending.Remove(key);
            }

            entry.Timer?.Dispose();
            entry.Completion.TrySetResult(entry.Rows.AsReadOnly());
        }

        private sealed class Entry(TaskCompletionSource<IReadOnlyList<TRow>> completion)
        {
            public TaskCompletionSource<IReadOnlyList<TRow>> Completion { get; } = completion;
            public List<TRow> Rows { get; } = [];
            public ITimer? Timer { get; set; }
        }
    }
}
