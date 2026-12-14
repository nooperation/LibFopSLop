using System.Text.RegularExpressions;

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

        private static readonly Regex s_pattern = new(
            string.Join("|", s_emoji.Keys.OrderByDescending(trigger => trigger.Length).Select(Regex.Escape)),
            RegexOptions.Compiled | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));

        /// <summary>Expands the known text triggers in one chat line.</summary>
        public static string Replace(string text)
        {
            return string.IsNullOrEmpty(text)
                ? text
                : s_pattern.Replace(text, match => s_emoji[match.Value]);
        }

        /// <summary>The trigger-to-emoji table, exposed for diagnostics and tests.</summary>
        public static IReadOnlyDictionary<string, string> Triggers => s_emoji;
    }
}
