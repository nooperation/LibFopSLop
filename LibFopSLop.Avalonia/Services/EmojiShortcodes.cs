using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Text activation triggers for chat emoji, in the spirit of the viewer's shortcode dictionary
    /// (llui/llemojidictionary.cpp + emoji_characters.xml, whose entries are like ":smile:"). Typing a
    /// trigger in the composer expands it to the Unicode emoji before the line is sent and echoed.
    /// The set is intentionally small and common; the official dictionary has thousands of entries and
    /// is loaded from viewer assets this client does not ship.
    /// </summary>
    public static class EmojiShortcodes
    {
        private static readonly Dictionary<string, string> s_emoji = new(StringComparer.Ordinal)
        {
            [":)"] = "😊",
            [":-)"] = "😊",
            [":("] = "🙁",
            [":-("] = "🙁",
            [":D"] = "😃",
            [":-D"] = "😃",
            [":P"] = "😛",
            [":-P"] = "😛",
            [":p"] = "😛",
            [";)"] = "😉",
            [";-)"] = "😉",
            ["<3"] = "❤️",
            [":heart:"] = "❤️",
            [":smile:"] = "😄",
            [":grin:"] = "😁",
            [":laugh:"] = "😂",
            [":joy:"] = "😂",
            [":wink:"] = "😉",
            [":cry:"] = "😢",
            [":sob:"] = "😭",
            [":angry:"] = "😠",
            [":heart_eyes:"] = "😍",
            [":thinking:"] = "🤔",
            [":thumbsup:"] = "👍",
            [":+1:"] = "👍",
            [":thumbsdown:"] = "👎",
            [":wave:"] = "👋",
            [":clap:"] = "👏",
            [":fire:"] = "🔥",
            [":sparkles:"] = "✨",
            [":star:"] = "⭐",
            [":sunny:"] = "☀️",
            [":moon:"] = "🌙",
            [":rose:"] = "🌹",
            [":cake:"] = "🎂",
            [":coffee:"] = "☕",
            [":beer:"] = "🍺",
            [":cat:"] = "🐱",
            [":dog:"] = "🐶",
            [":eyes:"] = "👀",
            [":100:"] = "💯",
        };

        private static readonly string[] s_emoticons = s_emoji.Keys
            .Where(trigger => trigger.Length < 3 || trigger[0] != ':' || trigger[^1] != ':')
            .OrderByDescending(trigger => trigger.Length)
            .ToArray();

        /// <summary>
        /// Expands one chat line in a single pass: a ":name:" token becomes its emoji from the table above or from the
        /// full viewer dictionary (unknown names stay as typed), then emoticons such as ":)" are matched longest first.
        /// The line is returned unchanged, without allocating, when nothing expands.
        /// </summary>
        public static string Replace(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text;
            }

            StringBuilder? builder = null;
            var copied = 0;
            var index = 0;
            while (index < text.Length)
            {
                var c = text[index];
                if (c is not (':' or ';' or '<'))
                {
                    index++;
                    continue;
                }

                string? emoji = null;
                var length = 0;
                if (c == ':' && TryShortCode(text, index, out emoji, out length) == false)
                {
                    emoji = null;
                }

                if (emoji is null)
                {
                    foreach (var trigger in s_emoticons)
                    {
                        if (string.CompareOrdinal(text, index, trigger, 0, trigger.Length) == 0)
                        {
                            emoji = s_emoji[trigger];
                            length = trigger.Length;
                            break;
                        }
                    }
                }

                if (emoji is null)
                {
                    index++;
                    continue;
                }

                builder ??= new StringBuilder(text.Length);
                builder.Append(text, copied, index - copied).Append(emoji);
                index += length;
                copied = index;
            }

            return builder is null ? text : builder.Append(text, copied, text.Length - copied).ToString();
        }

        private static bool TryShortCode(string text, int start, out string? emoji, out int length)
        {
            emoji = null;
            length = 0;
            var end = start + 1;
            while (end < text.Length && IsShortCodeChar(text[end]))
            {
                end++;
            }

            if (end == start + 1 || end >= text.Length || text[end] != ':')
            {
                return false;
            }

            var code = text.Substring(start, end - start + 1);
            if (s_emoji.TryGetValue(code, out emoji) == false)
            {
                if (EmojiDictionary.Instance.TryGetByShortCode(code.ToLowerInvariant(), out var entry) == false)
                {
                    return false;
                }

                emoji = entry.Character;
            }

            length = code.Length;
            return true;
        }

        private static bool IsShortCodeChar(char c) =>
            c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or '+' or '-';

        /// <summary>The trigger-to-emoji table, exposed for diagnostics and tests.</summary>
        public static IReadOnlyDictionary<string, string> Triggers => s_emoji;
    }
}
