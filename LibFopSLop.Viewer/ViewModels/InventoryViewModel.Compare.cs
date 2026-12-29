using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Reads two folders, with all below them, to compare them.</summary>
    public sealed partial class InventoryViewModel
    {
        public static bool CanCompareFolder(InventoryTreeNodeViewModel node) => node is { IsFolder: true, IsFolderLink: false };

        /// <returns>The items, links as what they lead to, and how many folders could not be read.</returns>
        internal async Task<(IReadOnlyList<ComparedItem> Items, int Unread)> ReadForComparisonAsync(InventoryTreeNodeViewModel root, CancellationToken token)
        {
            var folders = new List<(InventoryTreeNodeViewModel Folder, string Path)>();
            AddFolders(root, string.Empty, folders);
            var items = new List<ComparedItem>();
            var unread = 0;
            foreach (var part in folders.Chunk(FoldersReadAtOnce))
            {
                var contents = await Task.WhenAll(part.Select(entry => ReadFolderForComparisonAsync(entry.Folder, token))).ConfigureAwait(true);
                for (var index = 0; index < part.Length; index++)
                {
                    if (contents[index] is not { } found)
                    {
                        unread++;
                        continue;
                    }

                    items.AddRange(found.Select(item => new ComparedItem(item, part[index].Path)));
                }
            }

            return (items, unread);
        }

        private static void AddFolders(InventoryTreeNodeViewModel folder, string path, List<(InventoryTreeNodeViewModel Folder, string Path)> folders)
        {
            folders.Add((folder, path));
            foreach (var child in folder.Subfolders)
            {
                AddFolders(child, path.Length == 0 ? child.Name : $"{path} › {child.Name}", folders);
            }
        }

        private async Task<IReadOnlyList<InventoryItem>?> ReadFolderForComparisonAsync(InventoryTreeNodeViewModel folder, CancellationToken token)
        {
            IReadOnlyList<InventoryItem>? items = folder.IsLoaded ? folder.AllItems.ToArray() : _owner.InventoryCache.FindFolderItems(folder.Id, folder.Source, static _ => true);
            IReadOnlyList<InventoryLink>? links = folder.IsLoaded ? folder.AllLinks.ToArray() : _owner.InventoryCache.FindFolderLinks(folder.Id, folder.Source);
            if (items is null || links is null || (folder.IsLoaded == false && _owner.InventoryCache.IsOutdated(folder.Id, folder.Source)))
            {
                if (_owner.Client is not { } client)
                {
                    return null;
                }

                try
                {
                    var contents = await client.Inventory.FetchFolderAsync(folder.Id, folder.Source, token).ConfigureAwait(true);
                    _owner.InventoryCache.Store(contents, folder.Source);
                    items = contents.Items;
                    links = contents.Links;
                }
                catch (Exception exception) when (exception is not OperationCanceledException || token.IsCancellationRequested == false)
                {
                    DiagnosticsHub.Record("folder-compare", "A folder could not be read.", new { folder.Id, error = exception.Message });
                    return null;
                }
            }

            // An outfit holds links. One whose original is gone has nothing to compare
            return [.. items, .. links.Where(static link => link.IsFolderLink == false).Select(OriginalOf).OfType<InventoryItem>()];
        }

        private InventoryItem? OriginalOf(InventoryLink link) =>
            _owner.InventoryCache.TryGetItem(link.TargetId, out var item) ? item : link.Item;
    }
}
