using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Finds items that are in the inventory more than once. The grid names the content of clothing, textures, notecards and
    /// the like, so those are the same for certain. It names no content for objects and scripts, nor for what may not be copied
    /// or changed: those only look alike by kind, name, maker and description.
    /// </summary>
    public static class InventoryCopies
    {
        /// <param name="Same">Whether the content is known to be the same.</param>
        public sealed record Group(bool Same, IReadOnlyList<InventoryItem> Items);

        /// <summary>The groups of two or more: first those that are the same for certain, each part by name.</summary>
        public static IReadOnlyList<Group> Find(IEnumerable<InventoryItem> items)
        {
            var same = new Dictionary<(Guid, int?, int), List<InventoryItem>>();
            var alike = new Dictionary<(Guid?, int?, int?, string, string), List<InventoryItem>>();
            foreach (var item in items)
            {
                if (item.AssetId is { } asset && asset != Guid.Empty)
                {
                    // The low byte is the kind of clothing or body part
                    Add(same, (asset, item.AssetType, (item.Flags ?? 0) & 0xFF), item);
                }
                else
                {
                    Add(alike, (item.CreatorId, item.AssetType, item.InventoryType, item.Name, item.Description), item);
                }
            }

            return [.. Groups(same.Values, same: true), .. Groups(alike.Values, same: false)];
        }

        /// <summary>What the row of one of them says; <paramref name="otherFolders"/> are the places of the others.</summary>
        public static string Describe(bool same, int count, IEnumerable<string> otherFolders)
        {
            const int MostFolders = 3;
            var folders = otherFolders.Distinct().ToArray();
            var places = string.Join("; ", folders.Take(MostFolders));
            if (folders.Length > MostFolders)
            {
                places += $"; {Counted(folders.Length - MostFolders)}";
            }

            return $"{(same ? $"One of {count:N0} that are the same" : $"One of {count:N0} that look alike")}. Others in: {places}";
        }

        private static string Counted(int folders) => folders == 1 ? "1 more folder" : $"{folders:N0} more folders";

        private static IEnumerable<Group> Groups(IEnumerable<List<InventoryItem>> found, bool same)
        {
            return found.Where(static group => group.Count > 1)
                .OrderBy(static group => group[0].Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(group => new Group(same, group));
        }

        private static void Add<TKey>(Dictionary<TKey, List<InventoryItem>> groups, TKey key, InventoryItem item)
            where TKey : notnull
        {
            if (groups.TryGetValue(key, out var group) == false)
            {
                groups[key] = group = [];
            }

            group.Add(item);
        }
    }
}
