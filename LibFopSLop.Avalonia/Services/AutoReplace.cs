using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>One named replacement list (keyword → replacement), in priority order within <see cref="AutoReplaceSettings"/>.</summary>
    public sealed class AutoReplaceList
    {
        public AutoReplaceList(string name, Dictionary<string, string>? replacements = null)
        {
            Name = name;
            Replacements = replacements ?? new Dictionary<string, string>(StringComparer.Ordinal);
        }

        public string Name { get; set; }

        /// <summary>Keywords match case-sensitively, as the official LLSD map lookup does.</summary>
        public Dictionary<string, string> Replacements { get; }
    }

    /// <summary>
    /// Chat auto-replace (<c>LLAutoReplace</c>/<c>LLAutoReplaceSettings</c>, newview/llautoreplace.cpp). Lists are checked
    /// in order and the first list containing the word wins (<c>replaceWord</c>, :679-708). Defaults are the official
    /// <c>app_settings/autoreplace.xml</c> (Abbreviations, Spelling Corrections); user edits are saved as the same LLSD
    /// array in <c>autoreplace.xml</c> next to the viewer settings (<c>getUserSettingsFileName</c>, :93).
    /// </summary>
    public sealed class AutoReplaceSettings
    {
        public const string FileName = "autoreplace.xml";
        private const string DefaultsResource = "LibFopSLop.Avalonia.Services.Assets.autoreplace.xml";

        public AutoReplaceSettings(IEnumerable<AutoReplaceList>? lists = null)
        {
            Lists = lists?.ToList() ?? [];
        }

        public List<AutoReplaceList> Lists { get; }

        /// <summary>Bumped on every edit so callers can cache derived views.</summary>
        public int Revision { get; private set; }

        public void MarkChanged()
        {
            Revision++;
        }

        public string? ReplacementFor(string word)
        {
            foreach (var list in Lists)
            {
                if (list.Replacements.TryGetValue(word, out var replacement))
                {
                    return replacement;
                }
            }

            return null;
        }

        /// <summary>
        /// <c>LLAutoReplace::autoreplaceCallback</c> (:35-91): runs after a character is typed. When the character
        /// before <paramref name="caret"/> is a space that directly follows a word with a replacement, returns the
        /// edit. Word characters are letters, digits and '_' (<c>LLStringUtil::isPartOfWord</c>).
        /// </summary>
        public bool TryReplaceBeforeCaret(string text, int caret, out int start, out int length, out string replacement)
        {
            start = 0;
            length = 0;
            replacement = string.Empty;
            var wordEnd = caret - 2;
            if (caret < 2 || caret > text.Length || text[caret - 1] != ' ' || IsPartOfWord(text[wordEnd]) == false)
            {
                return false;
            }

            var wordStart = wordEnd;
            while (wordStart > 0 && IsPartOfWord(text[wordStart - 1]))
            {
                wordStart--;
            }

            var word = text.Substring(wordStart, wordEnd - wordStart + 1);
            if (ReplacementFor(word) is not { } found || found == word)
            {
                return false;
            }

            (start, length, replacement) = (wordStart, word.Length, found);
            return true;
        }

        public static bool IsPartOfWord(char character)
        {
            return character == '_' || char.IsLetterOrDigit(character);
        }

        /// <summary>The viewer defaults: the official autoreplace.xml, shipped as an embedded resource.</summary>
        public static AutoReplaceSettings LoadDefaults()
        {
            using var stream = typeof(AutoReplaceSettings).Assembly.GetManifestResourceStream(DefaultsResource)
                ?? throw new InvalidOperationException($"Missing resource {DefaultsResource}.");
            return Parse(stream);
        }

        /// <summary>Loads the user's lists, falling back to the defaults when the file is missing or unreadable.</summary>
        public static AutoReplaceSettings Load(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    using var stream = File.OpenRead(path);
                    return Parse(stream);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or FormatException)
            {
            }

            return LoadDefaults();
        }

        /// <summary>Parses the LLSD array of {name, replacements} maps; malformed lists are skipped (<c>listIsValid</c>).</summary>
        public static AutoReplaceSettings Parse(Stream stream)
        {
            var document = XDocument.Load(stream);
            var array = document.Root?.Element("array") ?? throw new FormatException("autoreplace.xml has no LLSD array.");
            var settings = new AutoReplaceSettings();
            foreach (var map in array.Elements("map"))
            {
                if (ReadList(map) is { } list && settings.Lists.TrueForAll(existing => existing.Name != list.Name))
                {
                    settings.Lists.Add(list);
                }
            }

            return settings;
        }

        /// <summary>Parses one exported list (the official Export writes a single {name, replacements} map).</summary>
        public static AutoReplaceList? ParseList(Stream stream)
        {
            var root = XDocument.Load(stream).Root;
            return root?.Element("map") is { } map ? ReadList(map) : null;
        }

        private static AutoReplaceList? ReadList(XElement map)
        {
            string? name = null;
            Dictionary<string, string>? replacements = null;
            foreach (var (key, value) in Pairs(map))
            {
                if (key == "name" && value.Name == "string")
                {
                    name = value.Value;
                }
                else if (key == "replacements" && value.Name == "map")
                {
                    replacements = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var (keyword, replacement) in Pairs(value))
                    {
                        if (replacement.Name == "string")
                        {
                            replacements[keyword] = replacement.Value;
                        }
                    }
                }
            }

            return string.IsNullOrEmpty(name) || replacements is null ? null : new AutoReplaceList(name, replacements);
        }

        private static IEnumerable<(string Key, XElement Value)> Pairs(XElement map)
        {
            string? key = null;
            foreach (var element in map.Elements())
            {
                if (element.Name == "key")
                {
                    key = element.Value;
                }
                else if (key is not null)
                {
                    yield return (key, element);
                    key = null;
                }
            }
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            using (var stream = File.Create(temporary))
            {
                Write(stream, new XElement("array", Lists.Select(ListElement)));
            }

            File.Move(temporary, path, overwrite: true);
        }

        public static void ExportList(AutoReplaceList list, Stream stream)
        {
            Write(stream, ListElement(list));
        }

        private static void Write(Stream stream, XElement body)
        {
            var settings = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) };
            using var writer = XmlWriter.Create(stream, settings);
            new XDocument(new XElement("llsd", body)).Save(writer);
        }

        private static XElement ListElement(AutoReplaceList list)
        {
            return new XElement(
                "map",
                new XElement("key", "name"),
                new XElement("string", list.Name),
                new XElement("key", "replacements"),
                new XElement("map", list.Replacements
                    .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .SelectMany(pair => new[] { new XElement("key", pair.Key), new XElement("string", pair.Value) })));
        }
    }
}
