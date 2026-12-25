namespace LibFopSLop.Avalonia.Models
{
    /// <summary>What was said below while somebody reads further up in a chat (<c>mMoreChatPanel</c>, llchathistory.cpp:1340-1375).</summary>
    public sealed class LinesBelow
    {
        private const int MostNames = 2;
        private readonly List<string> _names = [];

        public int Count { get; private set; }

        /// <summary>"3 new messages from Alex and Sam"; empty when there are none.</summary>
        public string Text
        {
            get
            {
                if (Count == 0)
                {
                    return string.Empty;
                }

                var text = Count == 1 ? "1 new message" : $"{Count} new messages";
                return _names.Count is 0 or > MostNames ? text : $"{text} from {string.Join(" and ", _names)}";
            }
        }

        public void Add(string sender)
        {
            Count++;
            var name = sender.Trim();
            if (name.Length > 0 && _names.Count <= MostNames && _names.Contains(name) == false)
            {
                _names.Add(name);
            }
        }

        public void Clear()
        {
            Count = 0;
            _names.Clear();
        }
    }
}
