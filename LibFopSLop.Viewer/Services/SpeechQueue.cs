namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// What waits to be read aloud. In a busy chat more is written than can be said, so the oldest lines are left out, and
    /// that is said too: the voice stays with the talk instead of falling minutes behind.
    /// </summary>
    internal sealed class SpeechQueue
    {
        private const double CharactersPerSecond = 15;
        private const double MaximumSeconds = 20;

        private readonly LinkedList<(string Text, bool IsUrgent)> _waiting = [];
        private int _leftOut;

        /// <summary>-10 to 10, as the voice has it: a third of the usual speed to three times.</summary>
        public int Rate { get; set; }

        public int Count => _waiting.Count;

        /// <summary>Lines left out since the start, for the diagnostics.</summary>
        public long LeftOutTotal { get; private set; }

        public void Add(string text, bool isUrgent)
        {
            ArgumentNullException.ThrowIfNull(text);
            if (isUrgent)
            {
                // Behind the urgent ones that wait already
                var last = _waiting.Last;
                while (last is not null && last.Value.IsUrgent == false)
                {
                    last = last.Previous;
                }

                if (last is null)
                {
                    _waiting.AddFirst((text, true));
                }
                else
                {
                    _waiting.AddAfter(last, (text, true));
                }
            }
            else
            {
                _waiting.AddLast((text, false));
            }

            var most = MaximumSeconds * CharactersPerSecond * Math.Pow(3, Rate / 10.0);
            var length = _waiting.Sum(static line => line.Text.Length);
            for (var line = _waiting.First; line is not null && length > most && _waiting.Count > 1;)
            {
                var next = line.Next;
                // The newest is always read, however long
                if (line.Value.IsUrgent == false && next is not null)
                {
                    length -= line.Value.Text.Length;
                    _waiting.Remove(line);
                    _leftOut++;
                    LeftOutTotal++;
                }

                line = next;
            }
        }

        /// <summary>The next text to read; null when there is none.</summary>
        public string? Next()
        {
            if (_waiting.First is not { } first)
            {
                return null;
            }

            if (_leftOut > 0 && first.Value.IsUrgent == false)
            {
                var text = _leftOut == 1 ? "1 line left out." : $"{_leftOut} lines left out.";
                _leftOut = 0;
                return text;
            }

            _waiting.RemoveFirst();
            return first.Value.Text;
        }

        public void Clear()
        {
            _waiting.Clear();
            _leftOut = 0;
        }
    }
}
