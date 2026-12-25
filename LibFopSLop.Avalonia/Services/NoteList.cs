using System.Text.Json;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Where a note was made. The position is in the region.</summary>
    public sealed record NotePlace(string Region, float X, float Y, float Z);

    /// <summary>Something the user wrote down, about a place or about nothing in particular.</summary>
    public sealed record Note(Guid Id, string Text, NotePlace? Place, DateTimeOffset Changed)
    {
        private const int LongestTitle = 80;

        /// <summary>The first line with something on it.</summary>
        public string Title
        {
            get
            {
                var line = Text.Split('\n').Select(static part => part.Trim()).FirstOrDefault(static part => part.Length > 0) ?? "Empty note";
                return line.Length > LongestTitle ? line[..(LongestTitle - 1)] + "…" : line;
            }
        }
    }

    /// <summary>The notes of one account, the one changed last first. UI thread only.</summary>
    public sealed class NoteList
    {
        public const string FileName = "notes.json";

        /// <summary>The most characters of a note.</summary>
        public const int LongestText = 20_000;

        private readonly List<Note> _notes = [];

        public int Count => _notes.Count;

        /// <summary>True when something changed since the last <see cref="Load"/> or <see cref="Save"/>.</summary>
        public bool IsChanged { get; private set; }

        public Note Add(string text, NotePlace? place, DateTimeOffset now)
        {
            var note = new Note(Guid.NewGuid(), Shorten(text), place, now);
            _notes.Insert(0, note);
            IsChanged = true;
            return note;
        }

        /// <summary>Changes the text of a note, which puts it first. False when it is gone or already says so.</summary>
        public bool Change(Guid id, string text, DateTimeOffset now)
        {
            text = Shorten(text);
            var index = _notes.FindIndex(note => note.Id == id);
            if (index < 0 || _notes[index].Text == text)
            {
                return false;
            }

            var changed = _notes[index] with { Text = text, Changed = now };
            _notes.RemoveAt(index);
            _notes.Insert(0, changed);
            IsChanged = true;
            return true;
        }

        public bool Remove(Guid id)
        {
            var isRemoved = _notes.RemoveAll(note => note.Id == id) > 0;
            IsChanged |= isRemoved;
            return isRemoved;
        }

        public void Clear()
        {
            _notes.Clear();
            IsChanged = false;
        }

        /// <summary>The notes with every word of <paramref name="search"/> in their text or the name of their region.</summary>
        public IReadOnlyList<Note> Find(string? search)
        {
            var words = (search ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return [.. _notes.Where(note => words.All(word => note.Text.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                || note.Place?.Region.Contains(word, StringComparison.CurrentCultureIgnoreCase) == true))];
        }

        public IReadOnlyList<Note> InRegion(string region)
        {
            return [.. _notes.Where(note => string.Equals(note.Place?.Region, region, StringComparison.OrdinalIgnoreCase))];
        }

        /// <exception cref="JsonException">The file is damaged.</exception>
        public void Load(string path)
        {
            Clear();
            if (File.Exists(path))
            {
                var read = JsonSerializer.Deserialize<Note[]>(File.ReadAllText(path)) ?? [];
                _notes.AddRange(read.Where(static note => note is { Text: not null } && note.Place is null or { Region: not null })
                    .OrderByDescending(static note => note.Changed));
            }
        }

        /// <summary>Writes beside the file first, so that a crash leaves the old one whole.</summary>
        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var draft = path + ".new";
            File.WriteAllText(draft, JsonSerializer.Serialize(_notes));
            File.Move(draft, path, overwrite: true);
            IsChanged = false;
        }

        private static string Shorten(string text) => text.Length > LongestText ? text[..LongestText] : text;
    }
}
