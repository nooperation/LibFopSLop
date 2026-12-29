namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Messages of people who may not reach the user, until a chat with them is opened. Bounded, because strangers fill it.</summary>
    internal sealed class HeldMessages<T>
    {
        internal const int MostPerSender = 50;
        internal const int MostSenders = 200;

        private readonly Dictionary<Guid, List<T>> _held = [];
        private readonly HashSet<Guid> _overflowed = [];

        /// <summary>Keeps a message. False when there is no more room for this sender.</summary>
        /// <param name="isFirstLost">True for the first message of the sender that found no room.</param>
        public bool TryAdd(Guid sender, T message, out bool isFirstLost)
        {
            isFirstLost = false;
            if (_held.TryGetValue(sender, out var messages) == false && _held.Count < MostSenders)
            {
                _held[sender] = messages = [];
            }

            if (messages?.Count < MostPerSender)
            {
                messages.Add(message);
                return true;
            }

            // The set is bounded as well; past that nobody is told, only the log has them
            isFirstLost = _overflowed.Count < MostSenders && _overflowed.Add(sender);
            return false;
        }

        public int Count(Guid sender) => _held.GetValueOrDefault(sender)?.Count ?? 0;

        public IReadOnlyList<T> Take(Guid sender)
        {
            _overflowed.Remove(sender);
            return _held.Remove(sender, out var messages) ? messages : [];
        }

        public void Clear()
        {
            _held.Clear();
            _overflowed.Clear();
        }
    }
}
