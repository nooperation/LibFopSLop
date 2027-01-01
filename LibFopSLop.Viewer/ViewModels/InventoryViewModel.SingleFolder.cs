using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A request to show a folder in a single-folder window (LLPanelMainInventory::newFolderWindow).</summary>
    public sealed record InventoryFolderWindowRequest(InventoryTreeNodeViewModel Folder, Guid SelectId);

    /// <summary>
    /// IS2: single-folder inventory view (LLPanelMainInventory list mode) and single-folder windows, with the three
    /// Inventory settings that choose between them (floater_inventory_settings.xml).
    /// </summary>
    public sealed partial class InventoryViewModel
    {
        private InventoryFolderViewModel? _folderView;
        private bool _isSingleFolderMode;

        /// <summary>The main window's single-folder view, created the first time it is shown.</summary>
        public InventoryFolderViewModel? FolderView => _folderView;

        /// <summary>LLPanelMainInventory::isSingleFolderMode for the main inventory window.</summary>
        public bool IsSingleFolderMode
        {
            get => _isSingleFolderMode;
            private set
            {
                if (SetProperty(ref _isSingleFolderMode, value))
                {
                    OnPropertyChanged(nameof(IsMultiFolderMode));
                    OnPropertyChanged(nameof(ViewModeButtonText));
                }
            }
        }

        public bool IsMultiFolderMode => _isSingleFolderMode == false;

        public string ViewModeButtonText => _isSingleFolderMode ? "Multi-folder view" : "Single-folder view";

        /// <summary>Raised to open (or focus) a single-folder window on a folder.</summary>
        public event EventHandler<InventoryFolderWindowRequest>? FolderWindowRequested;

        public InventoryTreeNodeViewModel? FindFolderById(Guid folderId) => FindFolder(folderId);

        /// <summary>
        /// LLPanelMainInventory::onViewModeClick (llpanelmaininventory.cpp:1671-1725). Entering single-folder view roots
        /// it at the one selected folder, or at the selected item's folder with the item kept selected; leaving it
        /// selects the single-folder root in the tree.
        /// </summary>
        public InventoryTreeNodeViewModel? ToggleViewMode()
        {
            if (_isSingleFolderMode)
            {
                var current = _folderView?.Folder;
                IsSingleFolderMode = false;
                if (current is not null)
                {
                    ExpandAncestors(current);
                    SelectedNode = current;
                }

                return null;
            }

            InventoryTreeNodeViewModel? root = null;
            InventoryTreeNodeViewModel? select = null;
            if (SelectionTargets() is [var only])
            {
                if (only.IsFolder && only.IsFolderLink == false)
                {
                    root = only;
                }
                else if (only.ParentFolder is { } parent)
                {
                    root = parent;
                    select = only;
                }
            }

            root ??= _folderView?.Folder ?? Roots.FirstOrDefault(node => node.Source == InventorySource.Personal) ?? Roots.FirstOrDefault();
            if (root is null)
            {
                return null;
            }

            EnterSingleFolder(root, clearHistory: true);
            if (select is not null)
            {
                SelectedNode = select;
            }

            return select;
        }

        /// <summary>setSingleFolderViewRoot after switching the main window to single-folder view.</summary>
        public void EnterSingleFolder(InventoryTreeNodeViewModel folder, bool clearHistory)
        {
            if (_folderView is null)
            {
                _folderView = new InventoryFolderViewModel(this, folder);
                OnPropertyChanged(nameof(FolderView));
            }
            else
            {
                _folderView.Navigate(folder, clearHistory);
            }

            IsSingleFolderMode = true;
            OnFolderViewNavigated(_folderView);
        }

        /// <summary>
        /// A double-click on a folder row (LLFolderViewFolder::handleDoubleClick, llfolderviewitem.cpp:2387-2443).
        /// In single-folder view it navigates, or opens a new window with SingleModeDoubleClickOpenWindow. In the
        /// tree, MultiModeDoubleClickFolder 1 opens a new window and 2 switches to single-folder view; 0 returns false
        /// so the tree expands or collapses the folder itself.
        /// </summary>
        public bool HandleFolderDoubleClick(InventoryTreeNodeViewModel folder, InventoryFolderViewModel? view)
        {
            if (folder.IsFolder == false || folder.IsFolderLink)
            {
                return false;
            }

            if (view is not null)
            {
                if (_owner.Settings.InventorySingleModeDoubleClickOpenWindow)
                {
                    RequestFolderWindow(folder, Guid.Empty);
                }
                else
                {
                    view.Navigate(folder);
                }

                return true;
            }

            switch (_owner.Settings.InventoryMultiModeDoubleClickFolder)
            {
                case 1:
                    RequestFolderWindow(folder, Guid.Empty);
                    return true;
                case 2:
                    // navigateToFolder(false, true) -> setSFViewAndOpenFolder: keeps the history (llinventorypanel.cpp:2085-2101).
                    EnterSingleFolder(folder, clearHistory: false);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Opens a single-folder window on a top-level personal system folder (COF, My Outfits).</summary>
        public bool OpenSystemFolderWindow(int preferredType)
        {
            var root = Roots.FirstOrDefault(candidate => candidate.Source == InventorySource.Personal);
            var folder = root?.Subfolders.FirstOrDefault(candidate => candidate.PreferredType == preferredType);
            if (folder is null)
            {
                return false;
            }

            RequestFolderWindow(folder, Guid.Empty);
            return true;
        }

        /// <summary>LLInventoryPanel::openSingleViewInventory.</summary>
        public void RequestFolderWindow(InventoryTreeNodeViewModel folder, Guid selectId)
        {
            FolderWindowRequested?.Invoke(this, new InventoryFolderWindowRequest(folder, selectId));
        }

        /// <summary>
        /// Loads <paramref name="folder"/> and returns the row for <paramref name="itemId"/> (an item's own id or a
        /// subfolder id), adding item pages until it appears.
        /// </summary>
        public async Task<InventoryTreeNodeViewModel?> FindRowAsync(InventoryTreeNodeViewModel folder, Guid itemId)
        {
            if (itemId == Guid.Empty)
            {
                return null;
            }

            if (folder.IsLoaded == false)
            {
                await LoadFolderAsync(folder).ConfigureAwait(true);
            }

            var row = FindRow(folder, itemId);
            for (var page = 0; row is null && folder.HasMoreItems && page < 100; page++)
            {
                folder.AppendItemPage(ItemPageSize);
                row = FindRow(folder, itemId);
            }

            return row;
        }

        private static InventoryTreeNodeViewModel? FindRow(InventoryTreeNodeViewModel folder, Guid id)
        {
            foreach (var child in folder.Children)
            {
                if ((child.IsFolder && child.Id == id) || (child.IsItem && (child.TargetId == id || child.Id == id)))
                {
                    return child;
                }
            }

            return null;
        }

        /// <summary>
        /// show_item_original (llinventoryfunctions.cpp:954-1013): with FindOriginalOpenWindow a new single-folder
        /// window opens on the original's folder with it selected; otherwise the main window leaves single-folder
        /// view and selects it in the tree.
        /// </summary>
        private async Task<bool> ShowOriginalAsync(InventorySource source, Guid targetId, bool isFolder)
        {
            if (_owner.Settings.InventoryFindOriginalOpenWindow)
            {
                var folder = isFolder ? FindFolderNode(targetId, source) : await FindParentFolderAsync(source, targetId).ConfigureAwait(true);
                if (folder is null)
                {
                    return false;
                }

                // A folder opens rooted at itself (llviewermessage.cpp:1380-1392); an item opens on its parent.
                RequestFolderWindow(folder, isFolder ? Guid.Empty : targetId);
                return true;
            }

            if (_isSingleFolderMode)
            {
                IsSingleFolderMode = false;
            }

            return await RevealTargetAsync(source, targetId, isFolder).ConfigureAwait(true);
        }

        private async Task<InventoryTreeNodeViewModel?> FindParentFolderAsync(InventorySource source, Guid itemId)
        {
            Guid parentId;
            if (_owner.InventoryCache.TryGetItem(source, itemId, out var cached))
            {
                parentId = cached.ParentId;
            }
            else if (_owner.Client is { } client)
            {
                var details = await client.Inventory.FetchItemDetailsAsync(itemId, source, _owner.SessionToken).ConfigureAwait(true);
                parentId = details.Item.ParentId;
            }
            else
            {
                return null;
            }

            return FindFolderNode(parentId, source);
        }

        public void ReportFailure(Exception exception) => ReportError(exception);

        /// <summary>
        /// Sets the shared selection from a single-folder list: <paramref name="focused"/> plus <paramref name="rows"/>.
        /// The tree's two-way bindings shape the order: writing SelectedNode makes the tree select only that row (and
        /// resets SelectedNodes to it), and clearing SelectedNodes clears the tree's SelectedItem, which writes null
        /// back. So the focused row goes first and the rest of the set is trimmed and topped up around it.
        /// </summary>
        public void SetSelection(InventoryTreeNodeViewModel? focused, IReadOnlyCollection<InventoryTreeNodeViewModel> rows)
        {
            SelectedNode = focused;
            for (var index = SelectedNodes.Count - 1; index >= 0; index--)
            {
                if (SelectedNodes[index] is InventoryTreeNodeViewModel node && (ReferenceEquals(node, focused) || rows.Contains(node)))
                {
                    continue;
                }

                SelectedNodes.RemoveAt(index);
            }

            foreach (var row in rows)
            {
                if (SelectedNodes.Contains(row) == false)
                {
                    SelectedNodes.Add(row);
                }
            }
        }

        /// <summary>
        /// A single-folder view changed its root: nothing in the new folder is selected, so the folder itself becomes the
        /// command target, as the view's background create menu is (LLInventorySingleFolderPanel::doCreate,
        /// llinventorypanel.cpp:2815).
        /// </summary>
        internal void OnFolderViewNavigated(InventoryFolderViewModel view)
        {
            if (view.Folder is not { } folder)
            {
                return;
            }

            SetSelection(folder, []);
            if (folder.IsLoaded)
            {
                Status = DescribeFolderContents(folder);
            }
            else
            {
                TellLoading(folder);
            }
        }

        private void DisposeFolderView()
        {
            _folderView?.Dispose();
            _folderView = null;
        }
    }
}
