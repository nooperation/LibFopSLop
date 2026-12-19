using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Text;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// One single-folder inventory view (LLInventorySingleFolderPanel in list mode): the rows of one folder, with
    /// back/forward/up navigation (LLPanelMainInventory::onBackFolderClicked, onForwardFolderClicked,
    /// onUpFolderClicked, llpanelmaininventory.cpp:1727-1780). The rows are the shared tree's folder nodes, so loading,
    /// paging, filters, worn marks and favourites come from <see cref="InventoryViewModel"/> without a copy.
    /// </summary>
    public sealed class InventoryFolderViewModel : ObservableObject, IDisposable
    {
        private static readonly ObservableCollection<InventoryTreeNodeViewModel> EmptyRows = [];

        private readonly InventoryFolderNavigation _navigation = new();
        private readonly List<InventoryTreeNodeViewModel> _splitList = [];
        private readonly List<InventoryTreeNodeViewModel> _splitTiles = [];
        private readonly Dictionary<InventoryTreeNodeViewModel, InventoryGalleryTileViewModel> _tilesByRow = new(ReferenceEqualityComparer.Instance);
        private InventoryTreeNodeViewModel? _folder;
        private InventoryFolderViewMode _viewMode = InventoryFolderViewMode.Combination;

        public InventoryFolderViewModel(InventoryViewModel inventory, InventoryTreeNodeViewModel folder)
        {
            Inventory = inventory;
            BackCommand = new RelayCommand(() => GoBack(), () => _navigation.CanGoBack);
            ForwardCommand = new RelayCommand(() => GoForward(), () => _navigation.CanGoForward);
            UpCommand = new RelayCommand(() => GoUp(), () => _folder?.ParentFolder is not null);
            Inventory.Roots.CollectionChanged += OnRootsChanged;
            Inventory.ThumbnailsChanged += OnThumbnailsChanged;
            Inventory.PropertyChanged += OnInventoryPropertyChanged;
            Navigate(folder, clearHistory: true);
        }

        /// <summary>
        /// List, gallery or combination (setViewMode, llpanelmaininventory.cpp:2634-2700). The navigation history and
        /// the sort order belong to this view, so they carry across modes as the official copies them.
        /// </summary>
        public InventoryFolderViewMode ViewMode
        {
            get => _viewMode;
            set
            {
                if (SetProperty(ref _viewMode, value))
                {
                    OnPropertyChanged(nameof(ViewModeIndex));
                    Resplit();
                }
            }
        }

        /// <summary>The mode selector's index: List view, Gallery view, Combination view (menu_inventory_view_default.xml).</summary>
        public int ViewModeIndex
        {
            get => (int)_viewMode;
            set => ViewMode = (InventoryFolderViewMode)Math.Clamp(value, 0, 2);
        }

        public static IReadOnlyList<string> ViewModeNames { get; } = ["List view", "Gallery view", "Combination view"];

        /// <summary>The list's rows: all of them in list mode, the ones without a thumbnail in combination mode.</summary>
        public ObservableCollection<InventoryTreeNodeViewModel> ListRows { get; } = [];

        /// <summary>The gallery's tiles in gallery order.</summary>
        public ObservableCollection<InventoryGalleryTileViewModel> GalleryTiles { get; } = [];

        private readonly List<InventoryGalleryTileViewModel> _visibleTiles = [];
        private int _galleryColumns = 1;

        /// <summary>
        /// The visible tiles cut into rows of <see cref="GalleryColumns"/>. A virtualizing list of rows realizes only the
        /// rows on screen: a wrap panel would build every tile's controls (about 0.45 ms each live, 102 ms for 208 tiles).
        /// </summary>
        public ObservableCollection<InventoryGalleryRow> GalleryRows { get; } = [];

        /// <summary>The tiles left visible by the inventory filter, in gallery order (keyboard navigation walks these).</summary>
        public IReadOnlyList<InventoryGalleryTileViewModel> VisibleTiles => _visibleTiles;

        public int GalleryColumns => _galleryColumns;

        /// <summary>The view reports how many tiles fit across; a change re-cuts the rows.</summary>
        public void SetGalleryColumns(int columns)
        {
            columns = Math.Max(1, columns);
            if (columns != _galleryColumns)
            {
                _galleryColumns = columns;
                RebuildGalleryRows();
            }
        }

        /// <summary>The row index holding <paramref name="tile"/>, or -1 when it is hidden or not in the gallery.</summary>
        public int RowIndexOf(InventoryGalleryTileViewModel tile)
        {
            var index = _visibleTiles.IndexOf(tile);
            return index < 0 ? -1 : index / _galleryColumns;
        }

        private void RebuildGalleryRows()
        {
            _visibleTiles.Clear();
            foreach (var tile in GalleryTiles)
            {
                if (tile.Node.IsVisible)
                {
                    _visibleTiles.Add(tile);
                }
            }

            var rows = new List<InventoryGalleryRow>((_visibleTiles.Count + _galleryColumns - 1) / _galleryColumns);
            for (var start = 0; start < _visibleTiles.Count; start += _galleryColumns)
            {
                var count = Math.Min(_galleryColumns, _visibleTiles.Count - start);
                var tiles = new InventoryGalleryTileViewModel[count];
                _visibleTiles.CopyTo(start, tiles, 0, count);
                rows.Add(new InventoryGalleryRow(tiles));
            }

            // Rows are cheap records; only the realized ones own controls, so a full swap is fine.
            GalleryRows.Clear();
            foreach (var row in rows)
            {
                GalleryRows.Add(row);
            }
        }

        /// <summary>
        /// updateCombinationVisibility (llpanelmaininventory.cpp:2509-2530): combination shows the gallery only when it has
        /// visible tiles, and the list when it has visible rows or the gallery is empty.
        /// </summary>
        public bool ShowsList => _viewMode switch
        {
            InventoryFolderViewMode.List => true,
            InventoryFolderViewMode.Gallery => false,
            _ => ListRows.Any(row => row.IsVisible) || ShowsGallery == false,
        };

        public bool ShowsGallery => _viewMode switch
        {
            InventoryFolderViewMode.List => false,
            InventoryFolderViewMode.Gallery => true,
            _ => GalleryTiles.Any(tile => tile.Node.IsVisible),
        };

        /// <summary>Both panes at once (combination with rows on each side): the view adds a splitter between them.</summary>
        public bool ShowsBoth => ShowsList && ShowsGallery;

        /// <summary>The tile showing <paramref name="row"/>, if the row is in the gallery.</summary>
        public InventoryGalleryTileViewModel? TileFor(InventoryTreeNodeViewModel row) => _tilesByRow.GetValueOrDefault(row);

        public InventoryViewModel Inventory { get; }

        public InventoryTreeNodeViewModel? Folder => _folder;

        public Guid FolderId => _navigation.Current;

        /// <summary>The folder's rows: subfolders, items, the load-more row and the loading placeholder.</summary>
        public ObservableCollection<InventoryTreeNodeViewModel> Rows => _folder?.Children ?? EmptyRows;

        /// <summary>The window title (LLPanelMainInventory::updateTitle uses the root folder's name).</summary>
        public string Title => _folder?.Name ?? "Inventory";

        /// <summary>The folder's location from its inventory root, e.g. "My Inventory › Clothing › Shirts".</summary>
        public string PathText => _folder is null ? string.Empty : BuildPath(_folder);

        public bool CanGoBack => _navigation.CanGoBack;

        public bool CanGoForward => _navigation.CanGoForward;

        public bool CanGoUp => _folder?.ParentFolder is not null;

        public RelayCommand BackCommand { get; }

        public RelayCommand ForwardCommand { get; }

        public RelayCommand UpCommand { get; }

        public InventoryFolderNavigation Navigation => _navigation;

        /// <summary>Raised after the root changes, with the row to select (if any) for the view.</summary>
        public event EventHandler? RootChanged;

        /// <summary>changeFolderRoot, plus clearNavigationHistory for <paramref name="clearHistory"/>.</summary>
        public bool Navigate(InventoryTreeNodeViewModel folder, bool clearHistory = false)
        {
            if (folder.IsFolder == false || folder.IsFolderLink)
            {
                return false;
            }

            var changed = _navigation.ChangeRoot(folder.Id) || ReferenceEquals(_folder, folder) == false;
            if (clearHistory)
            {
                _navigation.ClearHistory();
            }

            SetFolder(folder);
            return changed;
        }

        public bool GoBack() => Step(_navigation.GoBack);

        public bool GoForward() => Step(_navigation.GoForward);

        /// <summary>onUpFolderClicked: the parent becomes the root through changeFolderRoot, so Back returns.</summary>
        public bool GoUp()
        {
            return _folder?.ParentFolder is { } parent && Navigate(parent);
        }

        public void Dispose()
        {
            Inventory.Roots.CollectionChanged -= OnRootsChanged;
            Inventory.ThumbnailsChanged -= OnThumbnailsChanged;
            Inventory.PropertyChanged -= OnInventoryPropertyChanged;
            if (_folder is not null)
            {
                _folder.Children.CollectionChanged -= OnRowsChanged;
            }

            foreach (var tile in _tilesByRow.Values)
            {
                tile.Release();
            }

            _tilesByRow.Clear();
        }

        /// <summary>Re-divides the folder's rows between the list and the gallery, keeping tiles (and their thumbnails).</summary>
        private void Resplit()
        {
            var rows = _folder?.Children ?? EmptyRows;
            InventoryGalleryLayout.Split(rows, _viewMode, _splitList, _splitTiles);
            ReplaceAll(ListRows, _splitList);

            var keep = new HashSet<InventoryTreeNodeViewModel>(_splitTiles, ReferenceEqualityComparer.Instance);
            foreach (var (row, tile) in _tilesByRow.ToArray())
            {
                if (keep.Contains(row) == false)
                {
                    tile.Release();
                    _tilesByRow.Remove(row);
                }
            }

            var tiles = new List<InventoryGalleryTileViewModel>(_splitTiles.Count);
            foreach (var row in _splitTiles)
            {
                if (_tilesByRow.TryGetValue(row, out var tile) == false)
                {
                    tile = new InventoryGalleryTileViewModel(row, Inventory.LoadThumbnailAsync);
                    _tilesByRow[row] = tile;
                }

                tile.RefreshThumbnail();
                tiles.Add(tile);
            }

            ReplaceAll(GalleryTiles, tiles);
            RebuildGalleryRows();
            RaisePaneVisibility();
        }

        private static void ReplaceAll<T>(ObservableCollection<T> target, IReadOnlyList<T> source)
        {
            // Unchanged contents (a refresh, a favourite toggle) keep the realized containers.
            if (target.Count == source.Count)
            {
                var same = true;
                for (var index = 0; index < source.Count && same; index++)
                {
                    same = ReferenceEquals(target[index], source[index]);
                }

                if (same)
                {
                    return;
                }
            }

            target.Clear();
            foreach (var item in source)
            {
                target.Add(item);
            }
        }

        private void RaisePaneVisibility()
        {
            OnPropertyChanged(nameof(ShowsList));
            OnPropertyChanged(nameof(ShowsGallery));
            OnPropertyChanged(nameof(ShowsBoth));
        }

        private bool _resplitPosted;

        /// <summary>
        /// RebuildChildren clears and re-adds every row one event at a time; one re-split after the batch instead of one per
        /// row keeps a 1000-item page linear.
        /// </summary>
        private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_resplitPosted)
            {
                return;
            }

            _resplitPosted = true;
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _resplitPosted = false;
                Resplit();
            });
        }

        /// <summary>Applies pending row changes now (diagnostics and selection right after a load).</summary>
        public void FlushRowChanges()
        {
            if (_resplitPosted)
            {
                _resplitPosted = false;
                Resplit();
            }
        }

        private void OnThumbnailsChanged(object? sender, EventArgs e) => Resplit();

        private void OnInventoryPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // A filter change hides rows in place; the panes follow what is left visible.
            if (e.PropertyName is nameof(InventoryViewModel.FilterStatus))
            {
                RebuildGalleryRows();
                RaisePaneVisibility();
            }
        }

        internal static string BuildPath(InventoryTreeNodeViewModel folder)
        {
            Span<InventoryTreeNodeViewModel?> chain = new InventoryTreeNodeViewModel?[32];
            var depth = 0;
            for (var node = folder; node is not null && depth < chain.Length; node = node.ParentFolder)
            {
                chain[depth++] = node;
            }

            var builder = new StringBuilder();
            for (var index = depth - 1; index >= 0; index--)
            {
                if (builder.Length > 0)
                {
                    builder.Append(" › ");
                }

                builder.Append(chain[index]!.Name);
            }

            return builder.ToString();
        }

        private bool Step(Func<bool> move)
        {
            // Skip history entries whose folder has gone (purged, or the tree was rebuilt without it).
            while (move())
            {
                if (Inventory.FindFolderById(_navigation.Current) is { } folder)
                {
                    SetFolder(folder);
                    return true;
                }

                _navigation.Forget(_navigation.Current);
            }

            RaiseNavigationState();
            return false;
        }

        private void SetFolder(InventoryTreeNodeViewModel folder)
        {
            if (_folder is not null && ReferenceEquals(_folder, folder) == false)
            {
                _folder.Children.CollectionChanged -= OnRowsChanged;
            }

            if (ReferenceEquals(_folder, folder) == false)
            {
                folder.Children.CollectionChanged += OnRowsChanged;
            }

            _folder = folder;
            Resplit();
            Inventory.EnsureFolderLoaded(folder);
            OnPropertyChanged(nameof(Folder));
            OnPropertyChanged(nameof(FolderId));
            OnPropertyChanged(nameof(Rows));
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(PathText));
            RaiseNavigationState();
            RootChanged?.Invoke(this, EventArgs.Empty);
            Inventory.OnFolderViewNavigated(this);
        }

        private void RaiseNavigationState()
        {
            OnPropertyChanged(nameof(CanGoBack));
            OnPropertyChanged(nameof(CanGoForward));
            OnPropertyChanged(nameof(CanGoUp));
            BackCommand.RaiseCanExecuteChanged();
            ForwardCommand.RaiseCanExecuteChanged();
            UpCommand.RaiseCanExecuteChanged();
        }

        private void OnRootsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            // A refresh rebuilds the tree: rebind to the new node for the same folder, or fall back to a root.
            if (Inventory.Roots.Count == 0)
            {
                return;
            }

            var folder = Inventory.FindFolderById(_navigation.Current) ?? Inventory.Roots[0];
            if (ReferenceEquals(folder, _folder) == false)
            {
                if (folder.Id != _navigation.Current)
                {
                    _navigation.ChangeRoot(folder.Id);
                }

                SetFolder(folder);
            }
        }
    }
}
