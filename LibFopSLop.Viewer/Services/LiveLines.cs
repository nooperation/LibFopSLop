namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// The texts for one live region. A screen reader is told that the region changed and then asks what it says: when two lines
    /// arrive together it gets the second one twice. So each text stays for a moment, and what arrives meanwhile follows as one.
    /// </summary>
    /// <param name="show">Puts a text into the region.</param>
    /// <param name="later">Calls back after a time, on the same thread.</param>
    public sealed class LiveLines(Action<string> show, Action<Action, TimeSpan> later)
    {
        /// <summary>Time enough to be asked, also while the viewer is busy.</summary>
        public static readonly TimeSpan Stay = TimeSpan.FromMilliseconds(500);

        /// <summary>Nobody can listen to more than this from half a second.</summary>
        public const int MostAtOnce = 8;

        private readonly List<string> _waiting = [];
        private bool _isStaying;
        private char _suffix = '\u200b';

        public void Add(string text)
        {
            _waiting.Add(text);
            if (_isStaying == false)
            {
                ShowWaiting();
            }
        }

        public void Clear()
        {
            _waiting.Clear();
            show(string.Empty);
        }

        private void ShowWaiting()
        {
            if (_waiting.Count == 0)
            {
                return;
            }

            // An object that says the same again and again is heard once
            var lines = new List<(string Text, int Times)>();
            foreach (var line in _waiting)
            {
                if (lines.Count > 0 && lines[^1].Text == line)
                {
                    lines[^1] = (line, lines[^1].Times + 1);
                }
                else
                {
                    lines.Add((line, 1));
                }
            }

            _waiting.Clear();
            var leftOut = lines.Count - MostAtOnce;
            var text = string.Join("; ", lines.Skip(leftOut).Select(static line => line.Times == 1 ? line.Text : $"{line.Text}, {line.Times} times"));
            // The same text again would be no change, and not be read
            _suffix = _suffix == '\u200b' ? '\u200c' : '\u200b';
            show((leftOut > 0 ? $"{leftOut} lines left out. " : string.Empty) + text + _suffix);
            _isStaying = true;
            later(
                () =>
                {
                    _isStaying = false;
                    ShowWaiting();
                },
                Stay);
        }
    }
}
