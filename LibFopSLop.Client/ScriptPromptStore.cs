using System.Collections.Concurrent;

namespace LibFopSLop.Client
{
    internal sealed class ScriptPromptStore<TKey, TPrompt> where TKey : notnull where TPrompt : class
    {
        private const int PendingLimit = 64;
        private const int TrackingLimit = 4096;
        // The viewer keeps a prompt until it is answered. This only bounds what an unattended session collects.
        private static readonly TimeSpan s_lifetime = TimeSpan.FromMinutes(30);
        private readonly ConcurrentDictionary<Guid, Entry> _pending = new();
        private readonly Dictionary<TKey, uint> _sequences = new();
        private readonly string _prefix;
        private readonly TimeProvider _time;
        private readonly Func<TimeSpan> _now;
        private readonly Action<Guid, string> _closed;
        private readonly Action<string> _diagnostic;
        private readonly bool _supersedeExisting;
        private bool _pendingLimitReported;
        private bool _trackingLimitReported;

        public ScriptPromptStore(string prefix, TimeProvider time, Func<TimeSpan> now, Action<Guid, string> closed, Action<string> diagnostic, bool supersedeExisting = true)
        {
            _prefix = prefix;
            _time = time;
            _now = now;
            _closed = closed;
            _diagnostic = diagnostic;
            _supersedeExisting = supersedeExisting;
        }

        public IReadOnlyList<TPrompt> Snapshot => Array.AsReadOnly(_pending.Values.Select(entry => entry.Prompt).ToArray());

        public bool Observe(TKey key, uint sequence, Func<Guid, DateTimeOffset, TPrompt>? create, out TPrompt prompt)
        {
            prompt = null!;
            if (_sequences.TryGetValue(key, out var previousSequence) == true)
            {
                if (unchecked((int)(sequence - previousSequence)) <= 0)
                {
                    return false;
                }
            }
            else if (_sequences.Count >= TrackingLimit)
            {
                if (_trackingLimitReported == false)
                {
                    _trackingLimitReported = true;
                    _diagnostic(_prefix + "TrackingLimit");
                }
                return false;
            }
            _sequences[key] = sequence;

            if (_supersedeExisting == true)
            {
                var previous = _pending.FirstOrDefault(pair => EqualityComparer<TKey>.Default.Equals(pair.Value.Key, key));
                Close(previous.Key, "Superseded");
            }

            Expire();
            if (create is null)
            {
                return false;
            }

            prompt = Add(key, create);
            return true;
        }

        /// <summary>Puts a prompt in the list. The oldest one makes room when the list is full, so prompts nobody answers never keep new ones out.</summary>
        public TPrompt Add(TKey key, Func<Guid, DateTimeOffset, TPrompt> create)
        {
            if (_pending.Count >= PendingLimit)
            {
                var wasReported = _pendingLimitReported;
                Close(_pending.MinBy(static pair => pair.Value.ExpiresAt).Key, "Superseded");
                _pendingLimitReported = true;
                if (wasReported == false)
                {
                    _diagnostic(_prefix + "PendingLimit");
                }
            }

            var id = Guid.NewGuid();
            var prompt = create(id, _time.GetUtcNow() + s_lifetime);
            _pending[id] = new Entry(key, prompt, _now() + s_lifetime);
            return prompt;
        }

        public bool TryGet(Guid id, out TPrompt prompt)
        {
            Expire();
            prompt = null!;
            if (_pending.TryGetValue(id, out var entry) == false)
            {
                return false;
            }
            prompt = entry.Prompt;
            return true;
        }

        public void Expire()
        {
            var now = _now();
            foreach (var pair in _pending)
            {
                if (now >= pair.Value.ExpiresAt)
                {
                    Close(pair.Key, "Expired");
                }
            }
        }

        public void Close(Guid id, string code)
        {
            if (_pending.TryRemove(id, out _) == true)
            {
                _pendingLimitReported = false;
                _closed(id, code);
            }
        }

        public void Clear()
        {
            foreach (var id in _pending.Keys)
            {
                Close(id, "SessionClosed");
            }
            _sequences.Clear();
        }

        private sealed record Entry(TKey Key, TPrompt Prompt, TimeSpan ExpiresAt);
    }
}
