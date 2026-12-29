namespace LibFopSLop.Avalonia.Services
{
    public sealed record PlayedSong(DateTimeOffset When, string Title);

    /// <summary>The songs the parcel music has named since the viewer started, the latest first.</summary>
    public sealed class SongHistory
    {
        public const int Largest = 200;

        private readonly List<PlayedSong> _songs = [];

        public event EventHandler? Changed;

        public IReadOnlyList<PlayedSong> Songs => _songs;

        /// <summary>Notes a title. A station repeats the title while the song plays, and again after a pause.</summary>
        public bool Add(string title, DateTimeOffset when)
        {
            title = title.Trim();
            if (title.Length == 0 || (_songs.Count > 0 && string.Equals(_songs[0].Title, title, StringComparison.Ordinal)))
            {
                return false;
            }

            _songs.Insert(0, new PlayedSong(when, title));
            if (_songs.Count > Largest)
            {
                _songs.RemoveAt(_songs.Count - 1);
            }

            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }

        public void Clear()
        {
            _songs.Clear();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
