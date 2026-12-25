using System.Text.Json;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A chat message the user wants to find again.</summary>
    public sealed record KeptMessage(DateTimeOffset When, string Conversation, Guid SenderId, string Sender, string Text)
    {
        /// <summary>The names may have changed since: a display name that arrived later renames the sender.</summary>
        public bool IsSameAs(KeptMessage other) => When == other.When && SenderId == other.SenderId && Text == other.Text;
    }

    /// <summary>The messages one account keeps, newest first. UI thread only.</summary>
    public sealed class KeptMessages
    {
        public const string FileName = "kept_messages.json";

        /// <summary>The most messages that are kept; the oldest go first.</summary>
        public const int Largest = 1000;

        private readonly List<KeptMessage> _messages = [];

        public int Count => _messages.Count;

        public bool Contains(KeptMessage message) => _messages.Exists(message.IsSameAs);

        public bool Add(KeptMessage message)
        {
            if (Contains(message))
            {
                return false;
            }

            var index = _messages.FindIndex(other => other.When <= message.When);
            _messages.Insert(index < 0 ? _messages.Count : index, message);
            if (_messages.Count > Largest)
            {
                _messages.RemoveAt(_messages.Count - 1);
            }

            return true;
        }

        public bool Remove(KeptMessage message) => _messages.RemoveAll(message.IsSameAs) > 0;

        public void Clear() => _messages.Clear();

        /// <summary>The messages with every word of <paramref name="search"/> in their text, sender or conversation.</summary>
        public IReadOnlyList<KeptMessage> Find(string? search)
        {
            var words = (search ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return _messages.Where(message => words.All(word => message.Text.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                || message.Sender.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                || message.Conversation.Contains(word, StringComparison.CurrentCultureIgnoreCase))).ToArray();
        }

        /// <exception cref="JsonException">The file is damaged.</exception>
        public void Load(string path)
        {
            _messages.Clear();
            if (File.Exists(path))
            {
                var read = JsonSerializer.Deserialize<KeptMessage[]>(File.ReadAllText(path)) ?? [];
                _messages.AddRange(read.Where(static message => message is { Text: not null, Sender: not null, Conversation: not null })
                    .OrderByDescending(static message => message.When).Take(Largest));
            }
        }

        /// <summary>Writes beside the file first, so that a crash leaves the old one whole.</summary>
        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var draft = path + ".new";
            File.WriteAllText(draft, JsonSerializer.Serialize(_messages));
            File.Move(draft, path, overwrite: true);
        }
    }
}
