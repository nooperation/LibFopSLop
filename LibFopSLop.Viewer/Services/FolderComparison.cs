using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    public enum FolderDifference
    {
        OnlyFirst,
        OnlySecond,
        OtherContent,
        Both,
    }

    /// <summary>An item of a folder that is compared, with its place below that folder.</summary>
    public sealed record ComparedItem(InventoryItem Item, string Path);

    /// <param name="Item">Of the first folder, except for what only the second has.</param>
    /// <param name="Other">Its counterpart in the second folder.</param>
    /// <param name="IsCertain">False when the grid names no content, as for objects and scripts: then they only look the same.</param>
    public sealed record FolderComparisonRow(FolderDifference Kind, ComparedItem Item, ComparedItem? Other, bool IsCertain);

    /// <summary>
    /// What two folders have in common. An item counts as in both when the other folder has it at least once, wherever it lies
    /// there; the same rules for "the same" as in <see cref="InventoryCopies"/>.
    /// </summary>
    public static class FolderComparison
    {
        public static IReadOnlyList<FolderComparisonRow> Compare(IReadOnlyList<ComparedItem> first, IReadOnlyList<ComparedItem> second)
        {
            var ids = new Lookup<Guid>(second, static item => item.Id);
            var contents = new Lookup<(Guid, int?, int)>(second.Where(static entry => HasContent(entry.Item)), Content);
            var looks = new Lookup<(Guid?, int?, int?, string, string)>(second.Where(static entry => HasContent(entry.Item) == false), Looks);
            var names = new Lookup<(int?, string)>(second, Name);
            var rows = new List<FolderComparisonRow>();
            var taken = new HashSet<Guid>();

            foreach (var entry in first)
            {
                var same = ids.Find(entry.Item.Id) ?? (HasContent(entry.Item) ? contents.Find(Content(entry.Item)) : null);
                if (same is not null)
                {
                    rows.Add(new FolderComparisonRow(FolderDifference.Both, entry, same, IsCertain: true));
                }
                else if (HasContent(entry.Item) == false && looks.Find(Looks(entry.Item)) is { } alike)
                {
                    rows.Add(new FolderComparisonRow(FolderDifference.Both, entry, alike, IsCertain: false));
                }
                else if (names.Find(Name(entry.Item)) is { } named)
                {
                    taken.Add(named.Item.Id);
                    rows.Add(new FolderComparisonRow(FolderDifference.OtherContent, entry, named, HasContent(entry.Item) && HasContent(named.Item)));
                }
                else
                {
                    rows.Add(new FolderComparisonRow(FolderDifference.OnlyFirst, entry, null, IsCertain: true));
                }
            }

            var ownIds = first.Select(static entry => entry.Item.Id).ToHashSet();
            var ownContents = first.Where(static entry => HasContent(entry.Item)).Select(static entry => Content(entry.Item)).ToHashSet();
            var ownLooks = first.Where(static entry => HasContent(entry.Item) == false).Select(static entry => Looks(entry.Item)).ToHashSet();
            foreach (var entry in second)
            {
                var isKnown = taken.Contains(entry.Item.Id) || ownIds.Contains(entry.Item.Id)
                    || (HasContent(entry.Item) ? ownContents.Contains(Content(entry.Item)) : ownLooks.Contains(Looks(entry.Item)));
                if (isKnown == false)
                {
                    rows.Add(new FolderComparisonRow(FolderDifference.OnlySecond, entry, null, IsCertain: true));
                }
            }

            return [.. rows.OrderBy(static row => row.Kind)
                .ThenBy(static row => row.Item.Item.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(static row => row.Item.Path, StringComparer.CurrentCultureIgnoreCase)];
        }

        private static bool HasContent(InventoryItem item) => item.AssetId is { } asset && asset != Guid.Empty;

        // The low byte is the kind of clothing or body part
        private static (Guid, int?, int) Content(InventoryItem item) => (item.AssetId ?? Guid.Empty, item.AssetType, (item.Flags ?? 0) & 0xFF);

        private static (Guid?, int?, int?, string, string) Looks(InventoryItem item) => (item.CreatorId, item.AssetType, item.InventoryType, item.Name, item.Description);

        private static (int?, string) Name(InventoryItem item) => (item.AssetType, item.Name);

        /// <summary>The first item for each key.</summary>
        private sealed class Lookup<TKey>
            where TKey : notnull
        {
            private readonly Dictionary<TKey, ComparedItem> _entries = [];

            public Lookup(IEnumerable<ComparedItem> items, Func<InventoryItem, TKey> key)
            {
                foreach (var item in items)
                {
                    _entries.TryAdd(key(item.Item), item);
                }
            }

            public ComparedItem? Find(TKey key) => _entries.GetValueOrDefault(key);
        }
    }
}
