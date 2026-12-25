using System.Text.Json;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What the user wrote down about things in the inventory, by item. Kept on this computer. UI thread only.</summary>
    public sealed class ItemNotes
    {
        public const string FileName = "item-notes.json";
        public const int LongestText = 2000;

        private Dictionary<Guid, string> _notes = [];

        public int Count => _notes.Count;

        public string? Find(Guid item) => _notes.GetValueOrDefault(item);

        /// <summary>An empty text takes the note away. False when nothing changed.</summary>
        public bool Set(Guid item, string text)
        {
            text = text.Trim();
            text = text.Length > LongestText ? text[..LongestText] : text;
            if (text.Length == 0)
            {
                return _notes.Remove(item);
            }

            if (Find(item) == text)
            {
                return false;
            }

            _notes[item] = text;
            return true;
        }

        public void Clear() => _notes = [];

        /// <exception cref="JsonException">The file is damaged.</exception>
        public void Load(string path)
        {
            Clear();
            if (File.Exists(path))
            {
                var read = JsonSerializer.Deserialize<Dictionary<Guid, string?>>(File.ReadAllText(path)) ?? [];
                foreach (var (item, text) in read)
                {
                    Set(item, text ?? string.Empty);
                }
            }
        }

        /// <summary>Writes beside the file first, so that a crash leaves the old one whole.</summary>
        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var draft = path + ".new";
            File.WriteAllText(draft, JsonSerializer.Serialize(_notes));
            File.Move(draft, path, overwrite: true);
        }
    }
}
