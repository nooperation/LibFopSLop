namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// What a question is about to do, in one word for its button: "Leave" is understood without reading the question,
    /// "Yes" is not.
    /// </summary>
    internal static class QuestionVerb
    {
        private static readonly HashSet<string> s_verbs = new(StringComparer.Ordinal)
        {
            "Add", "Ban", "Block", "Buy", "Delete", "Eject", "Empty", "Give", "Invite", "Join", "Leave", "Move", "Remove", "Return", "Send", "Take", "Teleport", "Upload",
        };

        /// <summary>The verb that the title begins with, or null when it begins with none that is known.</summary>
        public static string? Of(string title)
        {
            const string Forever = "Permanently ";
            if (title.StartsWith(Forever, StringComparison.Ordinal))
            {
                var rest = title[Forever.Length..];
                return rest.Length == 0 ? null : Of(char.ToUpperInvariant(rest[0]) + rest[1..]);
            }

            var end = title.IndexOf(' ');
            var first = end < 0 ? title : title[..end];
            return s_verbs.Contains(first) ? first : null;
        }
    }
}
