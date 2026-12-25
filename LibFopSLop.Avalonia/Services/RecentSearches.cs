namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A search of the directory that was made before; the category by its place in the list of the search window.</summary>
    public sealed record RecentSearch(int Category, string Text);

    /// <summary>The last searches of the directory, the newest first.</summary>
    public static class RecentSearches
    {
        public const int Most = 15;

        /// <summary>The list with this search at its head, once.</summary>
        public static List<RecentSearch> With(IEnumerable<RecentSearch> searches, RecentSearch latest)
        {
            var text = latest.Text.Trim();
            if (text.Length == 0)
            {
                return Repair(searches);
            }

            return Repair([latest with { Text = text }, .. searches]);
        }

        /// <summary>Without empty ones, repeats and what is too much; also for a settings file that was written by hand.</summary>
        public static List<RecentSearch> Repair(IEnumerable<RecentSearch>? searches)
        {
            return
            [
                .. (searches ?? [])
                    .Where(static search => search is { Category: >= 0 and <= 4 } && string.IsNullOrWhiteSpace(search.Text) == false)
                    .DistinctBy(static search => (search.Category, search.Text.ToUpperInvariant()))
                    .Take(Most),
            ];
        }
    }
}
