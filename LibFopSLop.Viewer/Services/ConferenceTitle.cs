namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A chat with several people is called after them, so that two of them can be told apart.</summary>
    public static class ConferenceTitle
    {
        private const int MostNames = 3;

        /// <summary>"Ann, Bob and 2 more". The account name behind a display name is left out.</summary>
        public static string Of(IEnumerable<string> names)
        {
            ArgumentNullException.ThrowIfNull(names);
            var people = names.Select(WithoutAccountName).Where(static name => name.Length > 0).ToArray();
            // Instead of "1 more" the last name itself is as short
            var shown = people.Length <= MostNames ? people : people[..(MostNames - 1)];
            return shown.Length == people.Length
                ? people.Length < 2 ? string.Concat(people) : $"{string.Join(", ", people[..^1])} and {people[^1]}"
                : $"{string.Join(", ", shown)} and {people.Length - shown.Length} more";
        }

        private static string WithoutAccountName(string name)
        {
            var text = name.Trim();
            var account = text.EndsWith(')') ? text.LastIndexOf(" (", StringComparison.Ordinal) : -1;
            return account > 0 ? text[..account].TrimEnd() : text;
        }
    }
}
