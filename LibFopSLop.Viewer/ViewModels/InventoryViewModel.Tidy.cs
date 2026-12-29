using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The finds of the Search tab that help to tidy up: items that are there more than once, and links that lead nowhere.</summary>
    public sealed partial class InventoryViewModel
    {
        private const string NoOriginalNote = "What it leads to is gone.";

        /// <summary>The rows that belong together after <see cref="FindCopies"/>.</summary>
        private readonly List<(bool Same, List<InventoryTreeNodeViewModel> Rows)> _copies = [];

        /// <summary>Lists items that are in the inventory more than once. The words, kind, age, permissions and Trash choices count.</summary>
        public void FindCopies()
        {
            var search = CurrentSearch();
            var found = new List<(InventoryItem Item, InventoryTreeNodeViewModel Folder)>();
            var missing = 0;
            foreach (var root in Roots.Where(static root => root.Source == InventorySource.Personal))
            {
                SearchFolder(root, search.Matches, found, ref missing, []);
            }

            ClearSearchRows();
            _showsSearch = false;
            var folders = new Dictionary<Guid, InventoryTreeNodeViewModel>();
            foreach (var (item, folder) in found)
            {
                folders.TryAdd(item.Id, folder);
            }

            var same = 0;
            var alike = 0;
            foreach (var group in InventoryCopies.Find(found.Select(static entry => entry.Item).DistinctBy(static item => item.Id)))
            {
                same += group.Same ? group.Items.Count : 0;
                alike += group.Same ? 0 : group.Items.Count;
                // A group is shown whole or not at all
                if (_copies.Count > 0 && SearchRows.Count + group.Items.Count > MaximumSearchRows)
                {
                    continue;
                }

                var rows = new List<InventoryTreeNodeViewModel>(group.Items.Count);
                foreach (var item in group.Items)
                {
                    var row = InventoryTreeNodeViewModel.ItemNode(this, item, folders[item.Id].Source, isLink: false, Guid.Empty, folders[item.Id]);
                    ApplyWornMark(row);
                    rows.Add(row);
                }

                _copies.Add((group.Same, rows));
                NoteCopies(group.Same, rows);
                foreach (var row in rows)
                {
                    SearchRows.Add(row);
                }
            }

            SearchStatus = (same + alike == 0 ? "Nothing is there twice" : $"{same:N0} items have the same content as another, {alike:N0} only look alike")
                + (SearchRows.Count < same + alike ? $". Showing {SearchRows.Count:N0}; words or a kind above narrow it down" : string.Empty)
                + (missing > 0 ? $". {missing:N0} folders have not been read yet" : string.Empty) + ".";
            _owner.Announcer.Announce(SearchStatus, AnnouncementPriority.Polite);
            DiagnosticsHub.Record("inventory-copies", "Looked for copies.", new { items = found.Count, same, alike, missing, rows = SearchRows.Count });
        }

        private static void NoteCopies(bool same, List<InventoryTreeNodeViewModel> rows)
        {
            foreach (var row in rows)
            {
                row.SearchNote = rows.Count == 1
                    ? "The only one left."
                    : InventoryCopies.Describe(
                        same,
                        rows.Count,
                        rows.Where(other => ReferenceEquals(other, row) == false)
                            .Select(other => ReferenceEquals(other.ParentFolder, row.ParentFolder) ? "this folder" : other.ParentFolder?.PathText ?? string.Empty));
            }
        }

        /// <summary>Drops the copies that were thrown away or moved to Trash since, and tells the others how many are left.</summary>
        private void RefreshCopies()
        {
            var left = SearchRows.Count;
            foreach (var (same, rows) in _copies)
            {
                var gone = rows.Where(row => _owner.InventoryCache.TryGetItem(row.TargetId, out var item) == false || (row.IsInTrash == false && FindFolder(item.ParentId) is null or { IsInTrash: true })).ToArray();
                if (gone.Length == 0)
                {
                    continue;
                }

                foreach (var row in gone)
                {
                    rows.Remove(row);
                    SearchRows.Remove(row);
                }

                NoteCopies(same, rows);
            }

            if (SearchRows.Count < left)
            {
                SearchStatus = $"{SearchRows.Count:N0} rows left.";
            }
        }

        /// <summary>Moves the chosen rows of a search to Trash together, after a question. What is worn stays.</summary>
        public async Task TrashSearchRowsAsync(IReadOnlyList<InventoryTreeNodeViewModel> rows)
        {
            var targets = rows.Where(static row => IsTrashTarget(row) && row.IsWorn == false).ToList();
            if (targets.Count == 0)
            {
                _owner.Announcer.Announce("Nothing here can go to Trash.", AnnouncementPriority.Assertive);
                return;
            }

            var isCopies = _copies.Count > 0;
            var gone = await TrashAsync(targets).ConfigureAwait(true);
            RefreshCopies();
            if (isCopies == false)
            {
                foreach (var row in gone)
                {
                    SearchRows.Remove(row);
                    row.SearchNote = string.Empty;
                }

                if (_trashableFinds == DeepSearchKind.Folders && SearchRows.Count == 0)
                {
                    _trashableFinds = DeepSearchKind.None;
                    RaiseDeepSearch();
                }
            }
        }

        /// <summary>Finds links whose original is gone or in Trash. The grid is asked about each original that is not known here.</summary>
        public async Task FindBrokenLinksAsync()
        {
            var words = new InventorySearch(SearchText, 0, null);
            var links = new List<(InventoryLink Link, InventoryTreeNodeViewModel Folder)>();
            var missing = 0;
            foreach (var root in Roots.Where(static root => root.Source == InventorySource.Personal))
            {
                CollectLinks(root, links, ref missing);
            }

            links.RemoveAll(entry => words.HasWords(entry.Link.Name, entry.Link.Description) == false);
            var suspects = links.Where(entry => OriginalFolderOf(entry.Link) is not { } folder || folder.IsInTrash).ToList();
            var answers = new Dictionary<Guid, Task<string?>>();
            await RunDeepSearchAsync(
                DeepSearchKind.Links,
                suspects,
                missing,
                async (client, entry, token) =>
                {
                    if (OriginalFolderOf(entry.Link) is not null)
                    {
                        return "What it leads to is in Trash.";
                    }

                    if (answers.TryGetValue(entry.Link.TargetId, out var known) == false)
                    {
                        known = DescribeOriginalAsync(client, entry.Link, token);
                        answers[entry.Link.TargetId] = known;
                    }

                    return await known.ConfigureAwait(true);
                },
                entry => InventoryTreeNodeViewModel.ItemNode(
                    this,
                    entry.Link.Item ?? new InventoryItem(entry.Link.TargetId, entry.Link.ParentId, entry.Link.Name, entry.Link.Description, null, null, null),
                    InventorySource.Personal,
                    isLink: true,
                    entry.Link.Id,
                    entry.Folder,
                    entry.Link.IsFolderLink,
                    entry.Link.ParentId)).ConfigureAwait(true);
        }

        /// <summary>
        /// Finds folders with nothing in them, or with nothing but empty folders. The grid is asked about each before it is listed,
        /// since another viewer may have put something in.
        /// </summary>
        public async Task FindEmptyFoldersAsync()
        {
            var words = new InventorySearch(SearchText, 0, null);
            var empty = new List<InventoryTreeNodeViewModel>();
            var missing = 0;
            foreach (var root in Roots.Where(static root => root.Source == InventorySource.Personal))
            {
                CollectEmptyFolders(root, CountContents, empty, ref missing);
            }

            empty.RemoveAll(folder => words.HasWords(folder.Name, string.Empty) == false);
            await RunDeepSearchAsync(
                DeepSearchKind.Folders,
                empty,
                missing,
                async (client, folder, token) =>
                {
                    var inside = await CountEmptyFoldersAsync(client, folder, token).ConfigureAwait(true);
                    return inside switch
                    {
                        null => null,
                        0 => "Empty.",
                        1 => "Has nothing but an empty folder in it.",
                        _ => $"Has nothing but {inside:N0} empty folders in it.",
                    };
                },
                static folder => folder).ConfigureAwait(true);
        }

        /// <summary>The items and links right in the folder, or null when it has not been read.</summary>
        private int? CountContents(InventoryTreeNodeViewModel folder)
        {
            return folder.IsLoaded
                ? folder.AllItems.Count + folder.AllLinks.Count
                : _owner.InventoryCache.FindFolderItems(folder.Id, folder.Source, static _ => true)?.Count + _owner.InventoryCache.FindFolderLinks(folder.Id, folder.Source)?.Count;
        }

        /// <summary>Adds the topmost empty folders at or below this one that may go to Trash.</summary>
        /// <returns>Whether this whole branch is empty and may go.</returns>
        internal static bool CollectEmptyFolders(InventoryTreeNodeViewModel folder, Func<InventoryTreeNodeViewModel, int?> countContents, List<InventoryTreeNodeViewModel> empty, ref int missing)
        {
            // Folders such as #RLV and #AO belong to scripts and viewers, which look for a folder by its name, empty or not
            if (folder.IsTrash || (folder.ParentFolder?.IsRoot == true && folder.Name.StartsWith('#')))
            {
                return false;
            }

            var before = empty.Count;
            var isEmpty = true;
            foreach (var child in folder.Subfolders)
            {
                isEmpty &= CollectEmptyFolders(child, countContents, empty, ref missing);
            }

            var contents = countContents(folder);
            if (contents is null)
            {
                missing++;
            }

            if (isEmpty == false || contents != 0 || IsTrashTarget(folder) == false)
            {
                return false;
            }

            empty.RemoveRange(before, empty.Count - before);
            empty.Add(folder);
            return true;
        }

        /// <summary>The number of folders inside, or null when the grid has something in one of them.</summary>
        private async Task<int?> CountEmptyFoldersAsync(SecondLifeClient client, InventoryTreeNodeViewModel folder, CancellationToken token)
        {
            var count = 0;
            var pending = new Queue<Guid>([folder.Id]);
            var seen = new HashSet<Guid> { folder.Id };
            while (pending.TryDequeue(out var id))
            {
                var contents = await client.Inventory.FetchFolderAsync(id, InventorySource.Personal, token).ConfigureAwait(true);
                _owner.InventoryCache.Store(contents, InventorySource.Personal);
                if (contents.Items.Count > 0 || contents.Links.Count > 0)
                {
                    return null;
                }

                foreach (var child in contents.Folders.Where(child => child.ParentId == id && seen.Add(child.Id)))
                {
                    count++;
                    pending.Enqueue(child.Id);
                }
            }

            return count;
        }

        /// <summary>The folder the original lies in (its own row for a folder), or null when it is not known here.</summary>
        private InventoryTreeNodeViewModel? OriginalFolderOf(InventoryLink link)
        {
            if (link.IsFolderLink)
            {
                return FindFolder(link.TargetId);
            }

            return _owner.InventoryCache.TryGetItem(link.TargetId, out var item) ? FindFolder(item.ParentId) : null;
        }

        private static async Task<string?> DescribeOriginalAsync(SecondLifeClient client, InventoryLink link, CancellationToken token)
        {
            try
            {
                if (link.IsFolderLink)
                {
                    await client.Inventory.FetchFolderAsync(link.TargetId, InventorySource.Personal, token).ConfigureAwait(true);
                }
                else
                {
                    await client.Inventory.FetchItemAsync(link.TargetId, token).ConfigureAwait(true);
                }

                return null;
            }
            catch (GridException exception) when (exception.HttpStatus is 404 or 410)
            {
                return NoOriginalNote;
            }
        }

        private void CollectLinks(InventoryTreeNodeViewModel folder, List<(InventoryLink Link, InventoryTreeNodeViewModel Folder)> links, ref int missing)
        {
            if (folder.IsTrash && SearchesTrash == false)
            {
                return;
            }

            IReadOnlyList<InventoryLink>? known = folder.IsLoaded ? folder.AllLinks : _owner.InventoryCache.FindFolderLinks(folder.Id, folder.Source);
            if (known is null)
            {
                missing++;
            }
            else
            {
                links.AddRange(known.Select(link => (link, folder)));
            }

            foreach (var child in folder.Subfolders)
            {
                CollectLinks(child, links, ref missing);
            }
        }
    }
}
