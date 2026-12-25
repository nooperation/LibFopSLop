using System.Globalization;
using System.Text;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>The own inventory as a list for a spreadsheet: one line for each item, links left out.</summary>
    public static class InventoryListFile
    {
        private const uint Modify = 0x4000;
        private const uint Copy = 0x8000;
        private const uint Transfer = 0x2000;

        public static readonly string Header = CsvText.Row("Folder", "Name", "Type", "Description", "Acquired", "Copy", "Modify", "Transfer", "Creator UUID", "Item UUID");

        /// <param name="itemsOf">The items of a folder, or null when the folder has not been read.</param>
        /// <returns>The items written, and the folders that were not read.</returns>
        public static (int Items, int UnreadFolders) Write(TextWriter writer, IReadOnlyList<InventoryFolder> folders, Func<Guid, IReadOnlyList<InventoryItem>?> itemsOf)
        {
            var byId = folders.ToDictionary(static folder => folder.Id);
            var count = 0;
            var unread = 0;
            writer.WriteLine(Header);
            foreach (var (folder, path) in folders.Select(folder => (folder, Path: PathOf(folder, byId))).OrderBy(static entry => entry.Path, StringComparer.CurrentCultureIgnoreCase))
            {
                if (itemsOf(folder.Id) is not { } items)
                {
                    unread++;
                    continue;
                }

                foreach (var item in items.OrderBy(static item => item.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    count++;
                    writer.WriteLine(CsvText.Row(
                        path,
                        item.Name,
                        InventoryText.AssetKind(item.AssetType, item.InventoryType),
                        item.Description,
                        item.CreatedAt is { } created and > 0 ? DateTimeOffset.FromUnixTimeSeconds(created).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : string.Empty,
                        Has(item, Copy),
                        Has(item, Modify),
                        Has(item, Transfer),
                        item.CreatorId?.ToString("D") ?? string.Empty,
                        item.Id.ToString("D")));
                }
            }

            return (count, unread);
        }

        private static string Has(InventoryItem item, uint right) =>
            item.OwnerMask is { } mask ? (mask & right) != 0 ? "yes" : "no" : string.Empty;

        private static string PathOf(InventoryFolder folder, Dictionary<Guid, InventoryFolder> byId)
        {
            var path = new StringBuilder(folder.Name);
            // Broken inventories exist: a folder can be its own parent
            var seen = new HashSet<Guid> { folder.Id };
            while (byId.TryGetValue(folder.ParentId, out var parent) && seen.Add(parent.Id))
            {
                path.Insert(0, $"{parent.Name}/");
                folder = parent;
            }

            return path.ToString();
        }
    }
}
