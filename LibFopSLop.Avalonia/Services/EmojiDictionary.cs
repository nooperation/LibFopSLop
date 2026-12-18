using System.Globalization;
using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>One emoji from the official dictionary (single code point; LLEmojiDictionary::loadIcon).</summary>
    public sealed record EmojiEntry(int CodePoint, string Character, int Category, string[] ShortCodes, int Index)
    {
        public string Name => ShortCodes[0];
    }

    /// <summary>A picker tab: its icon and the categories it shows. "all" shows every category; "others" collects
    /// categories no other group names (LLEmojiDictionary::loadGroups).</summary>
    public sealed record EmojiGroup(string Icon, string Name, int[] Categories);

    /// <summary>An autocomplete match: the emoji and where the typed text matched inside its first shortcode.</summary>
    public readonly record struct EmojiCompletion(EmojiEntry Emoji, int Begin, int End);

    /// <summary>
    /// The viewer's emoji dictionary (llui/llemojidictionary.cpp) loaded from the embedded <c>emoji.tsv</c>, generated
    /// from the official emoji_groups.xml, emoji_categories.xml and emoji_characters.xml. Loaded once on first use.
    /// </summary>
    public sealed class EmojiDictionary
    {
        private static readonly Lazy<EmojiDictionary> s_instance = new(Load);
        private readonly Dictionary<string, EmojiEntry> _byShortCode;
        private readonly Dictionary<int, EmojiEntry> _byCodePoint;

        private EmojiDictionary(EmojiEntry[] emojis, string[] categories, EmojiGroup[] groups)
        {
            Emojis = emojis;
            Categories = categories;
            Groups = groups;
            _byShortCode = new Dictionary<string, EmojiEntry>(emojis.Length * 2, StringComparer.Ordinal);
            _byCodePoint = new Dictionary<int, EmojiEntry>(emojis.Length);
            var byCategory = new List<EmojiEntry>[categories.Length];
            for (var index = 0; index < byCategory.Length; index++)
            {
                byCategory[index] = [];
            }

            foreach (var emoji in emojis)
            {
                _byCodePoint.TryAdd(emoji.CodePoint, emoji);
                byCategory[emoji.Category].Add(emoji);
                foreach (var code in emoji.ShortCodes)
                {
                    _byShortCode.TryAdd(code, emoji);
                }
            }

            ByCategory = byCategory.Select(list => list.ToArray()).ToArray();
        }

        public static EmojiDictionary Instance => s_instance.Value;

        private bool[]? _renderable;

        /// <summary>
        /// False for emoji the platform colour emoji font has no glyph for (for example Unicode 14 faces on Windows 10).
        /// The official viewer ships its own emoji font; this viewer draws with the system one, so the picker hides
        /// what would show as a placeholder. Computed once from the font's character map.
        /// </summary>
        public bool IsRenderable(EmojiEntry emoji)
        {
            var renderable = _renderable ??= ComputeRenderable();
            return (uint)emoji.Index >= (uint)renderable.Length || renderable[emoji.Index];
        }

        private bool[] ComputeRenderable()
        {
            var result = new bool[Emojis.Count];
            Array.Fill(result, true);
            foreach (var family in new[] { "Segoe UI Emoji", "Noto Color Emoji", "Apple Color Emoji" })
            {
                using var typeface = SkiaSharp.SKTypeface.FromFamilyName(family);
                if (typeface is null || string.Equals(typeface.FamilyName, family, StringComparison.OrdinalIgnoreCase) == false)
                {
                    continue;
                }

                for (var index = 0; index < result.Length; index++)
                {
                    result[index] = typeface.ContainsGlyph(Emojis[index].CodePoint);
                }

                break;
            }

            return result;
        }

        public IReadOnlyList<EmojiEntry> Emojis { get; }

        public IReadOnlyList<string> Categories { get; }

        public IReadOnlyList<EmojiEntry[]> ByCategory { get; }

        public IReadOnlyList<EmojiGroup> Groups { get; }

        /// <summary>Finds an emoji by a full shortcode such as ":smile:" (lower case, as loadShortCodes stores them).</summary>
        public bool TryGetByShortCode(string shortCode, out EmojiEntry emoji) =>
            _byShortCode.TryGetValue(shortCode, out emoji!);

        public bool TryGetByCodePoint(int codePoint, out EmojiEntry emoji) =>
            _byCodePoint.TryGetValue(codePoint, out emoji!);

        /// <summary>
        /// Port of LLEmojiDictionary::searchInShortCode: <paramref name="needle"/> starts with ':'. Its first letter is
        /// found anywhere after the shortcode's leading ':', then the remaining letters must follow in order, with
        /// '-', '_' and '+' in the shortcode skipped. Case-insensitive.
        /// </summary>
        public static bool SearchInShortCode(string shortCode, string needle, out int begin, out int end)
        {
            begin = 0;
            end = 1;
            var index = 1;
            var d = Lower(At(needle, index++));
            while (end < shortCode.Length)
            {
                var s = Lower(shortCode[end++]);
                if (s == d)
                {
                    begin = end - 1;
                    break;
                }
            }

            if (begin == 0)
            {
                return false;
            }

            d = Lower(At(needle, index++));
            if (d == '\0')
            {
                return true;
            }

            while (end < shortCode.Length && index <= needle.Length)
            {
                var s = Lower(shortCode[end++]);
                if (s == d)
                {
                    if (index == needle.Length)
                    {
                        return true;
                    }

                    d = Lower(At(needle, index++));
                    continue;
                }

                if (s is '-' or '_' or '+')
                {
                    continue;
                }

                break;
            }

            return false;
        }

        /// <summary>
        /// Port of LLEmojiHelper::isCursorInEmojiCode (llemojihelper.cpp:58): true when the text before
        /// <paramref name="caret"/> is ':' and at least two shortcode characters ('-', '_', '+' or alphanumeric), or such
        /// a code with its closing ':' just typed. A digit before the ':' ("12:30") does not count. <paramref name="start"/>
        /// is the index of the opening ':'.
        /// </summary>
        public static bool IsCursorInEmojiCode(string text, int caret, out int start)
        {
            start = -1;
            if (caret < 2 || caret > text.Length)
            {
                return false;
            }

            var position = text[caret - 1] != ':' ? caret : caret - 1;
            while (position > 1 && IsShortCodeCharacter(text[position - 1]))
            {
                position--;
            }

            if (caret - position < 2 || text[position - 1] != ':')
            {
                return false;
            }

            if (position >= 2 && char.IsAsciiDigit(text[position - 2]))
            {
                return false;
            }

            start = position - 1;
            return true;
        }

        private static bool IsShortCodeCharacter(char value) => value is '-' or '_' or '+' || char.IsLetterOrDigit(value);

        /// <summary>
        /// Port of LLEmojiDictionary::findByShortCode (llemojidictionary.cpp:191): emojis whose first shortcode matches
        /// <paramref name="needle"/> (':' + typed text), grouped by match position (earlier first) and in dictionary order
        /// inside a group. <paramref name="renderableOnly"/> drops emoji the system font cannot draw, as the picker does.
        /// </summary>
        public void FindByShortCode(string needle, List<EmojiCompletion> results, bool renderableOnly = true)
        {
            results.Clear();
            if (needle.Length == 0 || needle[0] != ':')
            {
                return;
            }

            foreach (var emoji in Emojis)
            {
                var code = emoji.ShortCodes[0];
                if (code.Length >= needle.Length
                    && code[0] == ':'
                    && SearchInShortCode(code, needle, out var begin, out var end)
                    && (renderableOnly == false || IsRenderable(emoji)))
                {
                    results.Add(new EmojiCompletion(emoji, begin, end));
                }
            }

            // Stable by construction: ties keep dictionary order through the index comparison.
            results.Sort(static (a, b) => a.Begin != b.Begin ? a.Begin.CompareTo(b.Begin) : a.Emoji.Index.CompareTo(b.Emoji.Index));
        }

        private static char At(string text, int index) => index < text.Length ? text[index] : '\0';

        private static char Lower(char value) => value is >= 'A' and <= 'Z' ? (char)(value + 32) : value;

        /// <summary>
        /// Emojis of the given categories whose shortcodes match the filter (':' + typed text). An empty filter returns
        /// whole categories. Each emoji appears once, with its first matching shortcode.
        /// </summary>
        public void Search(IReadOnlyList<int> categories, string filter, List<(EmojiEntry Emoji, string ShortCode)> results)
        {
            results.Clear();
            foreach (var category in categories)
            {
                foreach (var emoji in ByCategory[category])
                {
                    if (filter.Length <= 1)
                    {
                        results.Add((emoji, emoji.Name));
                        continue;
                    }

                    foreach (var code in emoji.ShortCodes)
                    {
                        if (code.Length >= filter.Length && SearchInShortCode(code, filter, out _, out _))
                        {
                            results.Add((emoji, code));
                            break;
                        }
                    }
                }
            }
        }

        private static EmojiDictionary Load()
        {
            using var stream = typeof(EmojiDictionary).Assembly.GetManifestResourceStream("LibFopSLop.Avalonia.Services.Assets.emoji.tsv")
                ?? throw new InvalidOperationException("The emoji dictionary resource is missing.");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return Parse(reader);
        }

        internal static EmojiDictionary Parse(TextReader reader)
        {
            var emojis = new List<EmojiEntry>(1500);
            var categories = new List<string>();
            var rawGroups = new List<(string Icon, string Name, string[] Categories)>();
            while (reader.ReadLine() is { } line)
            {
                if (line.Length < 2 || line[0] == '#')
                {
                    continue;
                }

                var fields = line.Split('\t');
                switch (fields[0])
                {
                    case "G" when fields.Length >= 4:
                        rawGroups.Add((char.ConvertFromUtf32(int.Parse(fields[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture)),
                            fields[2], fields[3].Length == 0 ? [] : fields[3].Split('|')));
                        break;
                    case "C" when fields.Length >= 3:
                        categories.Add(fields[2]);
                        break;
                    case "E" when fields.Length >= 4:
                        var codePoint = int.Parse(fields[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                        emojis.Add(new EmojiEntry(codePoint, char.ConvertFromUtf32(codePoint),
                            int.Parse(fields[2], CultureInfo.InvariantCulture), fields[3].Split(' '), emojis.Count));
                        break;
                }
            }

            var named = new HashSet<string>(rawGroups.SelectMany(group => group.Categories), StringComparer.Ordinal);
            var all = Enumerable.Range(0, categories.Count).ToArray();
            var others = all.Where(index => named.Contains(categories[index]) == false).ToArray();
            var groups = rawGroups.Select(group => new EmojiGroup(group.Icon, group.Name, group.Name switch
            {
                "all" => all,
                "others" => others,
                _ => group.Categories.Select(name => categories.IndexOf(name)).Where(index => index >= 0).ToArray(),
            })).Where(group => group.Categories.Length > 0).ToArray();
            return new EmojiDictionary(emojis.ToArray(), categories.ToArray(), groups);
        }
    }
}
