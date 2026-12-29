using System.Text;

namespace LibFopSLop.Avalonia.Models
{
    /// <summary>Someone who can be mentioned in a chat, with the names a typed "@" is compared with.</summary>
    public sealed record MentionPerson(Guid AgentId, string Name, string Username);

    /// <summary>
    /// Mentions as they are typed (LLChatMentionHelper, llchatmentionhelper.cpp). The box holds "@Name"; the link other viewers
    /// highlight, secondlife:///app/agent/ID/mention, takes its place when the line is sent.
    /// </summary>
    public static class Mentions
    {
        /// <summary>The word before the caret when it begins with "@" (isCursorInNameMention).</summary>
        public static bool TryGetQuery(string text, int caret, out int start, out string query)
        {
            start = 0;
            query = string.Empty;
            if (caret <= 0 || caret > text.Length || char.IsWhiteSpace(text[caret - 1]))
            {
                return false;
            }

            start = caret - 1;
            while (start > 0 && char.IsWhiteSpace(text[start - 1]) == false)
            {
                start--;
            }

            if (text[start] != '@')
            {
                return false;
            }

            query = text[(start + 1)..caret];
            return true;
        }

        /// <summary>Who the query may mean: names that begin with it, then names with a later word that does.</summary>
        public static List<MentionPerson> Find(IReadOnlyList<MentionPerson> people, string query)
        {
            if (query.Length == 0)
            {
                return [.. people];
            }

            var found = new List<MentionPerson>();
            var later = new List<MentionPerson>();
            foreach (var person in people)
            {
                if (person.Name.StartsWith(query, StringComparison.CurrentCultureIgnoreCase)
                    || person.Username.StartsWith(query, StringComparison.CurrentCultureIgnoreCase))
                {
                    found.Add(person);
                }
                else if (person.Name.Contains(" " + query, StringComparison.CurrentCultureIgnoreCase))
                {
                    later.Add(person);
                }
            }

            found.AddRange(later);
            return found;
        }

        /// <summary>
        /// Puts the link in place of every "@Name" that was picked from the list. A name typed by hand stays text, and so does
        /// one that goes on, such as "@Annabel" after picking "Anna".
        /// </summary>
        public static string ToLinks(string text, IReadOnlyDictionary<string, Guid> picked)
        {
            if (picked.Count == 0 || text.Contains('@') == false)
            {
                return text;
            }

            var names = picked.Keys;
            var result = new StringBuilder(text.Length + 64);
            for (var index = 0; index < text.Length; index++)
            {
                if (NameAt(text, index, names) is { } match)
                {
                    result.Append("secondlife:///app/agent/").Append(picked[match].ToString("D")).Append("/mention");
                    index += match.Length;
                    continue;
                }

                result.Append(text[index]);
            }

            return result.ToString();
        }

        /// <summary>The longest of <paramref name="names"/> that is mentioned with an "@" at <paramref name="index"/>, or null.</summary>
        internal static string? NameAt(string text, int index, IEnumerable<string> names)
        {
            return text[index] == '@' && (index == 0 || char.IsLetterOrDigit(text[index - 1]) == false)
                ? names.Where(name => IsNameAt(text, index + 1, name)).MaxBy(static name => name.Length)
                : null;
        }

        private static bool IsNameAt(string text, int start, string name)
        {
            var end = start + name.Length;
            return string.CompareOrdinal(text, start, name, 0, name.Length) == 0
                && (end >= text.Length || char.IsLetterOrDigit(text[end]) == false);
        }
    }
}
