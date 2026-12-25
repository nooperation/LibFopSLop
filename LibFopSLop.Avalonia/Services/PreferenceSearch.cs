namespace LibFopSLop.Avalonia.Services
{
    /// <summary>One thing that can be set in Preferences: what it is called, its page, and the words around it.</summary>
    public sealed record PreferenceEntry(string Label, string Page, string Words, object? Target = null)
    {
        // Read out by screen readers for the row
        public override string ToString() => $"{Label}, {Page}";
    }

    /// <summary>
    /// The search in Preferences. The official one hides the pages and dims the rows without the text
    /// (LLFloaterPreference::onUpdateFilterTerm, llfloaterpreference.cpp:3538); this one lists what fits and goes there.
    /// </summary>
    public static class PreferenceSearch
    {
        /// <summary>The entries that have every typed word: first those that have them all in their name.</summary>
        public static IReadOnlyList<PreferenceEntry> Find(IReadOnlyList<PreferenceEntry> entries, string typed)
        {
            var words = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words.Length == 0)
            {
                return [];
            }

            return
            [
                .. entries
                    .Select(entry => (Entry: entry, Rank: Rank(entry, words)))
                    .Where(static found => found.Rank < int.MaxValue)
                    .OrderBy(static found => found.Rank)
                    .Select(static found => found.Entry)
            ];
        }

        private static int Rank(PreferenceEntry entry, string[] words)
        {
            if (words.All(word => Has(entry.Label, word)))
            {
                return entry.Label.StartsWith(words[0], StringComparison.CurrentCultureIgnoreCase) ? 0 : 1;
            }

            return words.All(word => Has(entry.Label, word) || Has(entry.Page, word) || Has(entry.Words, word)) ? 2 : int.MaxValue;
        }

        private static bool Has(string text, string word) => text.Contains(word, StringComparison.CurrentCultureIgnoreCase);
    }
}
