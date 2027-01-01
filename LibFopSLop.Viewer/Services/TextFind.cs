using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Looks for words as somebody types them on a phone: without regard to capitals and accents.</summary>
    public static class TextFind
    {
        private const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

        /// <summary>What is looked for when this is typed; empty for nothing yet.</summary>
        public static string Wanted(string? typed) => typed?.Trim() ?? string.Empty;

        public static bool Has(string text, string wanted) => IndexOf(text, wanted, out _) >= 0;

        /// <summary>The text in pieces, to show the places where it was found.</summary>
        public static IEnumerable<(string Text, bool IsFound)> Split(string text, string wanted)
        {
            var from = 0;
            while (from < text.Length && IndexOf(text.AsSpan(from), wanted, out var length) is >= 0 and var at)
            {
                if (at > 0)
                {
                    yield return (text.Substring(from, at), false);
                }

                yield return (text.Substring(from + at, length), true);
                from += at + length;
            }

            if (from < text.Length)
            {
                yield return (text[from..], false);
            }
        }

        /// <summary>A glimpse on one line that has the first place in it, however long the text is.</summary>
        public static string Around(string text, string wanted)
        {
            const int mostBefore = 30;
            const int kept = 15;
            ArgumentNullException.ThrowIfNull(text);
            var line = text.ReplaceLineEndings(" ");
            var at = IndexOf(line, wanted, out _);
            if (at <= mostBefore)
            {
                return line;
            }

            // From the start of a word, if one starts soon enough
            var from = line.IndexOf(' ', at - kept, kept);
            from = from < 0 ? at - kept : from + 1;
            if (char.IsLowSurrogate(line[from]))
            {
                from--;
            }

            return $"…{line[from..]}";
        }

        private static int IndexOf(ReadOnlySpan<char> text, string wanted, out int length)
        {
            length = 0;
            var at = wanted.Length == 0 ? -1 : CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, wanted, Loose, out length);
            // Nothing but signs without a weight of their own "is" everywhere, with no length
            return length > 0 ? at : -1;
        }
    }
}
