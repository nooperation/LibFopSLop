namespace LibFopSLop.Avalonia.Models
{
    /// <summary>The lines sent in one conversation, for Ctrl+Up and Ctrl+Down (llchatentry.cpp:132-240). Not kept after closing.</summary>
    public sealed class SentLines
    {
        private const int Largest = 100;
        private readonly List<string> _lines = [];
        private string _typed = string.Empty;
        private int _at;

        public void Clear()
        {
            _lines.Clear();
            _typed = string.Empty;
            _at = 0;
        }

        public void Add(string line)
        {
            if (line.Length > 0 && (_lines.Count == 0 || _lines[^1] != line))
            {
                _lines.Add(line);
                if (_lines.Count > Largest)
                {
                    _lines.RemoveAt(0);
                }
            }

            _at = _lines.Count;
            _typed = string.Empty;
        }

        /// <summary>The line before the shown one, or null at the oldest. What was being typed is kept for the way back.</summary>
        public string? Older(string shown)
        {
            if (_at == 0)
            {
                return null;
            }

            if (_at == _lines.Count)
            {
                _typed = shown;
            }

            return _lines[--_at];
        }

        /// <summary>The line after the shown one, then what was being typed, then null.</summary>
        public string? Newer()
        {
            if (_at >= _lines.Count)
            {
                return null;
            }

            _at++;
            return _at == _lines.Count ? _typed : _lines[_at];
        }
    }
}
