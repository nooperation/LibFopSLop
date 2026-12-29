using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Keeps an open inventory window in step with changes made outside of it.</summary>
    public sealed partial class InventoryViewModel
    {
        private readonly HashSet<Guid> _foldersToFollow = [];
        private bool _isFollowing;
        private bool _followAgain;

        private async void OnInventoryFoldersChanged(IReadOnlyCollection<Guid> folderIds)
        {
            // An empty set counts too: the list of folders is different then
            _foldersToFollow.UnionWith(folderIds);
            _followAgain = true;
            if (_isFollowing)
            {
                return; // One after the other: of two reads at once the older answer can come last, and bring back what is gone
            }

            _isFollowing = true;
            while (_followAgain)
            {
                _followAgain = false;
                var next = _foldersToFollow.ToArray();
                _foldersToFollow.Clear();
                try
                {
                    await FollowChangesAsync(next).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception exception)
                {
                    // The rows stay as they were; opening the folder again reads it.
                    DiagnosticsHub.Record("inventory-follow", "Could not read a changed folder.", new { error = ErrorText.Describe(exception) });
                }
            }

            _isFollowing = false;
            RefreshSearch();
        }

        private async Task FollowChangesAsync(IReadOnlyCollection<Guid> folderIds)
        {
            if (_owner.Client is not { } client
                || Roots.FirstOrDefault(static root => root.Source == InventorySource.Personal) is not { } root
                || client.Inventory.GetSkeleton() is not { } skeleton)
            {
                return;
            }

            var listChanges = SyncFolderRows(root, skeleton);
            var read = 0;
            foreach (var folderId in folderIds)
            {
                if (FindFolder(folderId) is not { Source: InventorySource.Personal } node)
                {
                    continue;
                }

                if (node.IsLoading)
                {
                    await node.LoadTask.ConfigureAwait(true);
                }

                var version = client.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.Id == folderId)?.Version;
                if (version is { } current && node.Version == current && _owner.InventoryCache.HasVersion(folderId, current))
                {
                    continue; // A window's own change; it read the folder again itself.
                }

                node.Version = version;
                if (node.IsLoaded == false)
                {
                    continue;
                }

                var contents = await client.Inventory.FetchFolderAsync(node.Id, node.Source, _owner.SessionToken).ConfigureAwait(true);
                var links = await ResolveMissingLinkItemsAsync(contents.Links, node.Source, _owner.SessionToken).ConfigureAwait(true);
                node.Version = contents.Folder.Version;
                AddFetchedChildren(node, contents.Folders);

                // Storing the folder updates its rows (DrainCacheFolderUpdates).
                _owner.InventoryCache.Store(contents with { Links = links }, node.Source);
                read++;
            }

            if (listChanges > 0)
            {
                ApplyFilter();
            }

            if (listChanges > 0 || read > 0)
            {
                DiagnosticsHub.Record("inventory-follow", "The inventory window took over outside changes.", new { changed = folderIds.Count, read, listChanges });
            }
        }

        /// <summary>Adds, moves, renames and removes folder rows until they match the folder list. Returns how many differed.</summary>
        private int SyncFolderRows(InventoryTreeNodeViewModel root, InventorySkeleton skeleton)
        {
            var wanted = skeleton.Folders.Where(folder => folder.Id != root.Id).ToDictionary(static folder => folder.Id);
            var changes = 0;
            foreach (var node in FolderRowsBelow(root))
            {
                if (node.ParentFolder is not { } parent || parent.Subfolders.Contains(node) == false)
                {
                    continue; // It went with a folder above it.
                }

                if (wanted.TryGetValue(node.Id, out var folder) == false)
                {
                    RemoveFolderNode(node);
                    changes++;
                    continue;
                }

                if (folder.ParentId != parent.Id && FindFolder(folder.ParentId) is { } destination && IsAtOrBelow(destination, node) == false)
                {
                    MoveFolderNode(node, destination);
                    changes++;
                    continue;
                }

                var name = string.IsNullOrWhiteSpace(folder.Name) ? "(unnamed folder)" : folder.Name;
                if (node.Name != name)
                {
                    node.ApplyRename(name);
                    parent.ResortSubfolders();
                    changes++;
                }

                node.SetThumbnail(folder.ThumbnailId);
                if (node.IsFavorite != folder.Favorite && node.IsInTrash == false)
                {
                    node.SetFavorite(folder.Favorite);
                    parent.RefreshFavoriteState();
                }
            }

            var children = wanted.Values.ToLookup(static folder => folder.ParentId);
            var waiting = new Queue<InventoryTreeNodeViewModel>([root]);
            while (waiting.TryDequeue(out var node))
            {
                foreach (var folder in children[node.Id])
                {
                    if (FindFolder(folder.Id) is null)
                    {
                        AddFetchedChildren(node, [folder]);
                        changes++;
                    }
                }

                foreach (var child in node.Subfolders)
                {
                    waiting.Enqueue(child);
                }
            }

            return changes;
        }

        private static List<InventoryTreeNodeViewModel> FolderRowsBelow(InventoryTreeNodeViewModel root)
        {
            var rows = new List<InventoryTreeNodeViewModel>(root.Subfolders);
            for (var index = 0; index < rows.Count; index++)
            {
                rows.AddRange(rows[index].Subfolders);
            }

            return rows;
        }

        private static bool IsAtOrBelow(InventoryTreeNodeViewModel node, InventoryTreeNodeViewModel ancestor)
        {
            for (var current = node; current is not null; current = current.ParentFolder)
            {
                if (ReferenceEquals(current, ancestor))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
