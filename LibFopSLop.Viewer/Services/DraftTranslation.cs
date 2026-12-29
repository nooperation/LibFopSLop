using LibFopSLop.Avalonia.Models;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Which parts of a line that is being written go to the translation service.</summary>
    public static class DraftTranslation
    {
        /// <param name="IsKept">Stays as it is: "/me", links, mentions and the spaces around the words.</param>
        public readonly record struct Part(string Text, bool IsKept);

        /// <summary>A line that starts with a slash is for a script or a gesture, except "/me".</summary>
        public static bool IsCommand(string draft) => draft.StartsWith('/') && Emote.Is(draft) == false;

        public static IReadOnlyList<Part> Split(string draft, IEnumerable<string> mentionedNames)
        {
            var parts = new List<Part>();
            var links = SlUrlMatcher.FindAll(draft);
            var start = Emote.Is(draft) ? 3 : 0;
            Add(parts, draft[..start], isKept: true);
            var index = start;
            while (index < draft.Length)
            {
                var length = links.FirstOrDefault(link => link.Start == index) is { } found
                    ? found.End - found.Start
                    : Mentions.NameAt(draft, index, mentionedNames) is { } name ? name.Length + 1 : 0;
                if (length == 0)
                {
                    index++;
                    continue;
                }

                AddWords(parts, draft[start..index]);
                Add(parts, draft.Substring(index, length), isKept: true);
                index += length;
                start = index;
            }

            AddWords(parts, draft[start..]);
            return parts;
        }

        private static void AddWords(List<Part> parts, string text)
        {
            if (text.Any(char.IsLetter) == false)
            {
                Add(parts, text, isKept: true);
                return;
            }

            // The services drop the spaces at the ends
            var words = text.Trim();
            var lead = text.IndexOf(words, StringComparison.Ordinal);
            Add(parts, text[..lead], isKept: true);
            Add(parts, words, isKept: false);
            Add(parts, text[(lead + words.Length)..], isKept: true);
        }

        private static void Add(List<Part> parts, string text, bool isKept)
        {
            if (text.Length > 0)
            {
                parts.Add(new Part(text, isKept));
            }
        }
    }
}
