using System.Collections.ObjectModel;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// The Search tab: finds items in the whole inventory, loaded or not, and lists the newest ones the way the official
    /// Recent tab does (LLPanelMainInventory, llpanelmaininventory.cpp:188-199).
    /// </summary>
    public sealed partial class InventoryViewModel
    {
        private const int MaximumSearchRows = 500;
        private const int FoldersReadAtOnce = 4;

        private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private string _searchText = string.Empty;
        private bool _searchesTrash;
        private bool _searchesFavorites;
        private int _searchKindIndex;
        private int _searchAgeIndex;
        private int _searchOrderIndex;
        private string _searchStatus = "Type a name, or choose how new the items should be.";
        private InventoryTreeNodeViewModel? _selectedSearchRow;
        private readonly HashSet<Guid> _unreadableFolders = [];
        private bool _readsForSearch;
        private bool _showsSearch;

        public IReadOnlyList<string> SearchKinds => [TypeFilters[0], .. TypeFilters.Skip(2)];

        public IReadOnlyList<string> SearchAges { get; } =
        [
            "Any age",
            "Since I signed in",
            "Last day",
            "Last week",
            "Last month",
            "Since I last signed out",
        ];

        public IReadOnlyList<string> SearchOrders { get; } = ["Newest first", "By name"];

        public ObservableCollection<InventoryTreeNodeViewModel> SearchRows { get; } = [];

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value ?? string.Empty))
                {
                    _searchTimer.Stop();
                    _searchTimer.Start();
                }
            }
        }

        public int SearchKindIndex
        {
            get => _searchKindIndex;
            set => SetSearchChoice(ref _searchKindIndex, value, SearchKinds.Count, nameof(SearchKindIndex));
        }

        public int SearchAgeIndex
        {
            get => _searchAgeIndex;
            set => SetSearchChoice(ref _searchAgeIndex, value, SearchAges.Count, nameof(SearchAgeIndex));
        }

        public int SearchOrderIndex
        {
            get => _searchOrderIndex;
            set => SetSearchChoice(ref _searchOrderIndex, value, SearchOrders.Count, nameof(SearchOrderIndex));
        }

        /// <summary>Deleted items are left out unless asked for, or they fill the newest rows.</summary>
        public bool SearchesTrash
        {
            get => _searchesTrash;
            set
            {
                if (SetProperty(ref _searchesTrash, value))
                {
                    RunSearch();
                }
            }
        }

        /// <summary>Only what has a star, folders such as outfits too.</summary>
        public bool SearchesFavorites
        {
            get => _searchesFavorites;
            set
            {
                if (SetProperty(ref _searchesFavorites, value))
                {
                    RunSearch();
                }
            }
        }

        public string SearchStatus
        {
            get => _searchStatus;
            private set => SetProperty(ref _searchStatus, value);
        }

        public InventoryTreeNodeViewModel? SelectedSearchRow
        {
            get => _selectedSearchRow;
            set => SetProperty(ref _selectedSearchRow, value);
        }

        /// <summary>Looks through every folder: the rows of a loaded one, the local copy of any other.</summary>
        public void RunSearch() => RunSearch(keepSameRows: false);

        /// <summary>Lets the rows of a search follow the inventory; what a search inside items found stays as it is.</summary>
        private void RefreshSearch()
        {
            RefreshCopies();
            if (_showsSearch == false || IsDeepSearching)
            {
                return;
            }

            var selected = SelectedSearchRow;
            RunSearch(keepSameRows: true);
            if (selected is not null && ReferenceEquals(selected, SelectedSearchRow) == false)
            {
                SelectedSearchRow = SearchRows.FirstOrDefault(row => row.IsFolder == selected.IsFolder && row.Id == selected.Id && row.TargetId == selected.TargetId);
            }
        }

        private void RunSearch(bool keepSameRows)
        {
            var search = CurrentSearch();
            _showsSearch = search.IsEmpty == false;
            if (search.IsEmpty)
            {
                ClearSearchRows();
                SearchStatus = "Type a name, or choose how new the items should be.";
                return;
            }

            var found = new List<(InventoryItem Item, InventoryTreeNodeViewModel Folder)>();
            var missing = 0;
            var outdated = new List<InventoryTreeNodeViewModel>();
            foreach (var root in Roots)
            {
                SearchFolder(root, search.Matches, found, ref missing, outdated);
            }

            var folders = new List<InventoryTreeNodeViewModel>();
            if ((SearchesFavorites || string.IsNullOrWhiteSpace(SearchText) == false) && SearchKindIndex == 0 && SearchAgeIndex == 0 && search is { Field: InventorySearchField.NameAndDescription, Rights: InventorySearchRights.Any, Origin: InventorySearchOrigin.Anyone })
            {
                foreach (var root in Roots)
                {
                    foreach (var child in root.Subfolders)
                    {
                        FindFolders(child, search, folders);
                    }
                }

                folders.Sort(static (left, right) => string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase));
            }

            found.Sort(SearchOrderIndex == 0
                ? static (left, right) => (right.Item.CreatedAt ?? 0).CompareTo(left.Item.CreatedAt ?? 0)
                : static (left, right) => string.Compare(left.Item.Name, right.Item.Name, StringComparison.CurrentCultureIgnoreCase));
            if (keepSameRows == false || ShowsSame(folders, found) == false)
            {
                ClearSearchRows();
                foreach (var folder in folders.Take(MaximumSearchRows))
                {
                    SearchRows.Add(folder);
                }

                foreach (var (item, folder) in found.Take(MaximumSearchRows))
                {
                    var row = InventoryTreeNodeViewModel.ItemNode(this, item, folder.Source, isLink: false, Guid.Empty, folder);
                    ApplyWornMark(row);
                    SearchRows.Add(row);
                }
            }

            foreach (var row in SearchRows.Where(static row => row.IsFolder == false))
            {
                row.SearchNote = _owner.ItemNote(row.Id) is { } note ? $"My note: {note.ReplaceLineEndings(" ")}" : string.Empty;
            }

            var count = found.Count > MaximumSearchRows ? $"{MaximumSearchRows} of {found.Count:N0} items" : found.Count == 1 ? "1 item" : $"{found.Count:N0} items";
            if (folders.Count > 0)
            {
                var folderCount = folders.Count == 1 ? "1 folder" : $"{folders.Count:N0} folders";
                count = found.Count == 0 ? folderCount : $"{folderCount} and {count}";
            }

            SearchStatus = missing == 0 ? $"{count}." : $"{count}. {(missing == 1 ? "1 folder has" : $"{missing:N0} folders have")} not been read yet.";
            if (outdated.Count > 0)
            {
                _ = ReadForSearchAsync(outdated);
            }

            if (search.Field == InventorySearchField.Maker)
            {
                _ = AskForMakersAsync();
            }
        }

        /// <summary>Building the rows anew would throw the reader back to the top of the list.</summary>
        private bool ShowsSame(List<InventoryTreeNodeViewModel> folders, List<(InventoryItem Item, InventoryTreeNodeViewModel Folder)> found)
        {
            return SearchRows.Where(static row => row.IsFolder).SequenceEqual(folders.Take(MaximumSearchRows))
                && SearchRows.Where(static row => row.IsFolder == false).Select(static row => (row.Item, row.ParentFolder))
                    .SequenceEqual(found.Take(MaximumSearchRows).Select(static entry => ((InventoryItem?)entry.Item, (InventoryTreeNodeViewModel?)entry.Folder)));
        }

        /// <summary>
        /// Reads the folders that arrived or changed since they were last read, which the window does not do for folders it has not
        /// opened, and searches again. While the whole inventory is being read after signing in, that is left to do it.
        /// </summary>
        private async Task ReadForSearchAsync(IReadOnlyList<InventoryTreeNodeViewModel> folders)
        {
            if (_readsForSearch || _owner.InventoryCache.IsSyncing || _owner.State != SessionState.Connected || _owner.Client is not { } client)
            {
                return;
            }

            _readsForSearch = true;
            var read = 0;
            try
            {
                foreach (var batch in folders.Chunk(FoldersReadAtOnce))
                {
                    var answers = await Task.WhenAll(batch.Select(folder => ReadFolderForSearchAsync(client, folder))).ConfigureAwait(true);
                    read += answers.Count(static answer => answer);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                _readsForSearch = false;
            }

            DiagnosticsHub.Record("inventory-search", "Folders read for a search.", new { folders = folders.Count, read });
            if (read > 0 && IsDeepSearching == false)
            {
                // What was read may hold folders nobody knew of; those are the outdated ones of this next search
                RefreshSearch();
            }
        }

        private async Task<bool> ReadFolderForSearchAsync(SecondLifeClient client, InventoryTreeNodeViewModel folder)
        {
            try
            {
                var contents = await client.Inventory.FetchFolderAsync(folder.Id, folder.Source, _owner.SessionToken).ConfigureAwait(true);
                AddFetchedChildren(folder, contents.Folders);
                _owner.InventoryCache.Store(contents, folder.Source);
                return true;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Not asked for again by every key that is typed
                _unreadableFolders.Add(folder.Id);
                DiagnosticsHub.Record("inventory-search", "Could not read a folder.", new { folder = folder.Name, error = ErrorText.Describe(exception) });
                return false;
            }
        }

        /// <summary>Goes back to the folder tree, where a found item is shown.</summary>
        public void LeaveSingleFolderMode() => IsSingleFolderMode = false;

        /// <summary>Selects a found item in the tree, so everything the tree can do works on it.</summary>
        public async Task<bool> SelectSearchRowAsync(InventoryTreeNodeViewModel row)
        {
            if (await RevealTargetAsync(row.Source, row.IsFolder ? row.Id : row.TargetId, row.IsFolder).ConfigureAwait(true))
            {
                return true;
            }

            Status = $"{row.Name} is no longer in the inventory.";
            _owner.Announcer.Announce(Status, AnnouncementPriority.Assertive);
            return false;
        }

        private void FindFolders(InventoryTreeNodeViewModel folder, InventorySearch search, List<InventoryTreeNodeViewModel> found)
        {
            if (folder.IsTrash && SearchesTrash == false)
            {
                return;
            }

            // What is in Trash has no star (IsFavorite)
            if ((SearchesFavorites == false || folder.IsFavorite) && search.HasWords(folder.Name, string.Empty))
            {
                found.Add(folder);
            }

            foreach (var child in folder.Subfolders)
            {
                FindFolders(child, search, found);
            }
        }

        private void SearchFolder(
            InventoryTreeNodeViewModel folder,
            Func<InventoryItem, bool> wanted,
            List<(InventoryItem Item, InventoryTreeNodeViewModel Folder)> found,
            ref int missing,
            List<InventoryTreeNodeViewModel> outdated)
        {
            if (folder.IsTrash && SearchesTrash == false)
            {
                return;
            }

            IReadOnlyList<InventoryItem>? items = folder.IsLoaded ? folder.AllItems : _owner.InventoryCache.FindFolderItems(folder.Id, folder.Source, wanted);
            if (folder.IsLoaded == false && _unreadableFolders.Contains(folder.Id) == false && _owner.InventoryCache.IsOutdated(folder.Id, folder.Source))
            {
                outdated.Add(folder);
            }

            if (items is null)
            {
                missing++;
            }
            else
            {
                foreach (var item in items)
                {
                    if (folder.IsLoaded == false || wanted(item))
                    {
                        found.Add((item, folder));
                    }
                }
            }

            foreach (var child in folder.Subfolders)
            {
                SearchFolder(child, wanted, found, ref missing, outdated);
            }
        }

        private long? SearchStart()
        {
            var now = DateTimeOffset.UtcNow;
            return SearchAgeIndex switch
            {
                1 => _owner.SignedInAt.ToUnixTimeSeconds(),
                2 => now.AddDays(-1).ToUnixTimeSeconds(),
                3 => now.AddDays(-7).ToUnixTimeSeconds(),
                4 => now.AddMonths(-1).ToUnixTimeSeconds(),
                5 => (_owner.LastSignedOutAt ?? _owner.SignedInAt).ToUnixTimeSeconds(),
                _ => null,
            };
        }

        private void SetSearchChoice(ref int field, int value, int count, string name)
        {
            if (value >= 0 && value < count && SetProperty(ref field, value, name))
            {
                RunSearch();
            }
        }
    }
}
