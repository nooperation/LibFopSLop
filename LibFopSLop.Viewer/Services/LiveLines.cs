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

            var leftOut = _waiting.Count - MostAtOnce;
            var text = string.Join("; ", _waiting.Skip(leftOut));
            _waiting.Clear();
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
