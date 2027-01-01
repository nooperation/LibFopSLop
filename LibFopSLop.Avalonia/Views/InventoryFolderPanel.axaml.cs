using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The inventory window that owns the shared inventory model and its row menus.</summary>
    public interface IInventoryFolderHost
    {
        /// <summary>Opens a row: folders follow the single-folder double-click setting, items run their default action.</summary>
        void ActivateFolderRow(InventoryFolderViewModel view, InventoryTreeNodeViewModel row);

        /// <summary>Copy, cut, paste, rename and delete for what is chosen.</summary>
        bool HandleItemKey(KeyEventArgs e);

        /// <summary>Shows the row's context menu (the set menu when the row is part of a multi-selection).</summary>
        void OpenFolderRowMenu(InventoryTreeNodeViewModel row, Control target);
    }

    /// <summary>
    /// One single-folder inventory view with its back/forward/up bar: a list, a gallery of thumbnail tiles, or both
    /// (combination). The selection of whichever pane was used last feeds the shared <see cref="InventoryViewModel"/>
    /// selection, so every inventory command and menu acts on these rows; selecting in one pane clears the other.
    /// The gallery is a virtualized list of tile rows, so it keeps its own tile selection (click, Ctrl toggle, Shift range,
    /// arrows) instead of a ListBox's.
    /// </summary>
    public partial class InventoryFolderPanel : UserControl
    {
        /// <summary>A tile's outer width: 130 content + 2 x 4 padding (138 border) + 2 x 2 margin.</summary>
        private const double TileOuterWidth = 142;

        private readonly List<InventoryGalleryTileViewModel> _selectedTiles = [];
        private readonly Dictionary<Control, InventoryGalleryRow> _realizedRows = new(ReferenceEqualityComparer.Instance);
        private InventoryGalleryTileViewModel? _focusTile;
        private InventoryGalleryTileViewModel? _anchorTile;
        private bool _syncingSelection;
        private bool _galleryActive;
        private InventoryFolderViewModel? _view;
        /// <summary>A key is opening another folder from this pane, which takes away the row it was pressed on.</summary>
        private Control? _keyPane;
        private InventoryTreeNodeViewModel? _shownFolder;

        public InventoryFolderPanel()
        {
            InitializeComponent();
            // On the way down: the lists have arrow keys of their own. They would take Alt+Left, and scroll the row away that has the focus
            FolderRows.AddHandler(KeyDownEvent, OnRowsKeyDown, RoutingStrategies.Tunnel);
            GalleryRowList.AddHandler(KeyDownEvent, OnTilesKeyDown, RoutingStrategies.Tunnel);
            GalleryRowList.AddHandler(TextInputEvent, OnTilesTextInput);
            DataContextChanged += (_, _) => AttachView(DataContext as InventoryFolderViewModel);
        }

        public IInventoryFolderHost? Host { get; set; }

        public ListBox RowList => FolderRows;

        /// <summary>The selected gallery tiles in selection order (diagnostics).</summary>
        public IReadOnlyList<InventoryGalleryTileViewModel> SelectedTiles => _selectedTiles;

        /// <summary>The focused row of the pane that holds the selection.</summary>
        public InventoryTreeNodeViewModel? SelectedRow => _galleryActive
            ? _focusTile?.Node
            : FolderRows.SelectedItem as InventoryTreeNodeViewModel;

        /// <summary>Selects one row, in the gallery when it is a tile there, and in the shared inventory selection.</summary>
        public void SelectRow(InventoryTreeNodeViewModel row)
        {
            _view?.FlushRowChanges();
            if (_view?.TileFor(row) is { } tile && _view.RowIndexOf(tile) >= 0)
            {
                SelectTiles([tile], tile, tile);
                return;
            }

            ClearTileSelection();
            _galleryActive = false;
            FolderRows.SelectedItems?.Clear();
            FolderRows.SelectedItem = row;
            FolderRows.ScrollIntoView(row);
        }

        /// <summary>Makes this view the source of the shared selection again (a window regaining focus).</summary>
        public void PushSelection()
        {
            if (_view is not { } view)
            {
                return;
            }

            var rows = new List<InventoryTreeNodeViewModel>();
            if (_galleryActive)
            {
                foreach (var tile in _selectedTiles)
                {
                    rows.Add(tile.Node);
                }
            }
            else if (FolderRows.SelectedItems is { } selected)
            {
                foreach (var item in selected)
                {
                    if (item is InventoryTreeNodeViewModel { IsPlaceholder: false, IsLoadMore: false } row)
                    {
                        rows.Add(row);
                    }
                }
            }

            _syncingSelection = true;
            try
            {
                // With no row selected the shown folder is the target, like the view's background create menu.
                view.Inventory.SetSelection(SelectedRow ?? view.Folder, rows);
            }
            finally
            {
                _syncingSelection = false;
            }
        }

        private void AttachView(InventoryFolderViewModel? view)
        {
            if (ReferenceEquals(_view, view))
            {
                return;
            }

            if (_view is not null)
            {
                _view.RootChanged -= OnRootChanged;
                _view.PropertyChanged -= OnViewPropertyChanged;
                _view.GalleryRows.CollectionChanged -= OnGalleryRowsChanged;
            }

            ClearTileSelection();
            _view = view;
            _shownFolder = view?.Folder;
            if (_view is not null)
            {
                _view.RootChanged += OnRootChanged;
                _view.PropertyChanged += OnViewPropertyChanged;
                _view.GalleryRows.CollectionChanged += OnGalleryRowsChanged;
                UpdateColumns();
            }

            UpdatePaneRows();
        }

        private void OnViewPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(InventoryFolderViewModel.ShowsList) or nameof(InventoryFolderViewModel.ShowsGallery))
            {
                UpdatePaneRows();
            }
        }

        /// <summary>A hidden pane gives its rows to the other; both visible share the height (the splitter adjusts it).</summary>
        private void UpdatePaneRows()
        {
            var list = _view?.ShowsList ?? true;
            var gallery = _view?.ShowsGallery ?? false;
            var rows = PaneGrid.RowDefinitions;
            rows[0].Height = list ? new GridLength(gallery ? 2 : 1, GridUnitType.Star) : new GridLength(0);
            rows[2].Height = gallery ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
        }

        private void OnRootChanged(object? sender, EventArgs e)
        {
            // The view model makes the new folder the selection; do not push the cleared list over it.
            _syncingSelection = true;
            try
            {
                FolderRows.SelectedItems?.Clear();
                ClearTileSelection();
                _galleryActive = false;
            }
            finally
            {
                _syncingSelection = false;
            }

            if (FolderRows.ItemCount > 0)
            {
                FolderRows.ScrollIntoView(0);
            }

            if (GalleryRowList.ItemCount > 0)
            {
                GalleryRowList.ScrollIntoView(0);
            }

            var left = _shownFolder;
            _shownFolder = _view?.Folder;
            if (_keyPane is { } pane)
            {
                _keyPane = null;
                Dispatcher.UIThread.Post(() => FocusPane(pane, left), DispatcherPriority.Loaded);
            }
        }

        /// <summary>For the keyboard, when this view takes the place of the tree: on the chosen row, else at the beginning.</summary>
        internal void FocusRows() => FocusPane(
            _view?.ShowsList == false ? GalleryRowList : FolderRows,
            FolderRows.SelectedItem as InventoryTreeNodeViewModel);

        /// <summary>After a key opened another folder: on the folder it came from when that is in it, else at the beginning.</summary>
        private void FocusPane(Control pane, InventoryTreeNodeViewModel? left)
        {
            if (pane == GalleryRowList)
            {
                GalleryRowList.Focus(NavigationMethod.Directional);
                if (left is not null && _view?.TileFor(left) is { } tile && _view.RowIndexOf(tile) >= 0)
                {
                    SelectTiles([tile], tile, tile);
                }

                return;
            }

            var index = left is null ? -1 : FolderRows.Items.IndexOf(left);
            if (index >= 0)
            {
                FolderRows.SelectedIndex = index;
            }

            FolderRows.ScrollIntoView(Math.Max(0, index));
            (FolderRows.ContainerFromIndex(Math.Max(0, index)) ?? FolderRows).Focus(NavigationMethod.Directional);
        }

        private void OnRowsSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_syncingSelection == false && e.AddedItems.Count > 0)
            {
                // Selecting in the list clears the gallery's selection (one pane drives the shared selection).
                _galleryActive = false;
                ClearTileSelection();
            }

            if (_syncingSelection == false && _galleryActive == false)
            {
                PushSelection();
            }
        }

        // ---- Gallery ---------------------------------------------------------------------------------------------

        private void OnGallerySizeChanged(object? sender, SizeChangedEventArgs e) => UpdateColumns();

        /// <summary>Tiles per row from the gallery's width, less the vertical scroll bar and the panel padding.</summary>
        private void UpdateColumns()
        {
            var width = GalleryRowList.Bounds.Width - 20;
            if (_view is not null && width > 0)
            {
                _view.SetGalleryColumns((int)(width / TileOuterWidth));
            }
        }

        /// <summary>Rows were re-cut (filter, columns, folder change): keep only selected tiles that are still shown.</summary>
        private void OnGalleryRowsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Reset || _view is null || _selectedTiles.Count == 0)
            {
                return;
            }

            var shown = new HashSet<InventoryGalleryTileViewModel>(_view.VisibleTiles, ReferenceEqualityComparer.Instance);
            var removed = _selectedTiles.RemoveAll(tile =>
            {
                if (shown.Contains(tile))
                {
                    return false;
                }

                tile.IsSelected = false;
                return true;
            });
            if (_focusTile is not null && shown.Contains(_focusTile) == false)
            {
                _focusTile = _selectedTiles.Count > 0 ? _selectedTiles[^1] : null;
            }

            if (_anchorTile is not null && shown.Contains(_anchorTile) == false)
            {
                _anchorTile = _focusTile;
            }

            if (removed > 0 && _galleryActive)
            {
                PushSelection();
            }
        }

        /// <summary>
        /// Only the rows on screen are realized, so a realized row is a visible one: its tiles decode their thumbnails, and
        /// a row that scrolls away (or is recycled for another) lets them go. The UI texture cache keeps recent bitmaps, so
        /// scrolling back is a cache hit.
        /// </summary>
        private void OnGalleryRowPrepared(object? sender, ContainerPreparedEventArgs e)
        {
            // The container's DataContext may already be gone when it is cleared, so remember what it was prepared with.
            ReleaseRealizedRow(e.Container);
            if (e.Container.DataContext is InventoryGalleryRow row)
            {
                _realizedRows[e.Container] = row;
                foreach (var tile in row.Tiles)
                {
                    tile.AddScreenReference();
                }
            }
        }

        private void OnGalleryRowClearing(object? sender, ContainerClearingEventArgs e) => ReleaseRealizedRow(e.Container);

        private void ReleaseRealizedRow(Control container)
        {
            if (_realizedRows.Remove(container, out var row))
            {
                foreach (var tile in row.Tiles)
                {
                    tile.RemoveScreenReference();
                }
            }
        }

        private static InventoryGalleryTileViewModel? TileOf(object? source) =>
            (source as Control)?.DataContext as InventoryGalleryTileViewModel;

        private void OnTilePointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (TileOf(sender) is not { } tile)
            {
                return;
            }

            var point = e.GetCurrentPoint(sender as Control);
            var right = point.Properties.IsRightButtonPressed;
            if (point.Properties.IsLeftButtonPressed == false && right == false)
            {
                return;
            }

            GalleryRowList.Focus();
            var modifiers = e.KeyModifiers;
            if (right)
            {
                // A right-click on an unselected tile selects it alone; on a selected one it keeps the set for the menu.
                if (tile.IsSelected == false)
                {
                    SelectTiles([tile], tile, tile);
                }

                return;
            }

            if (modifiers.HasFlag(KeyModifiers.Shift) && _anchorTile is not null)
            {
                SelectRange(_anchorTile, tile, keepExisting: modifiers.HasFlag(KeyModifiers.Control));
            }
            else if (modifiers.HasFlag(KeyModifiers.Control))
            {
                var tiles = new List<InventoryGalleryTileViewModel>(_selectedTiles);
                if (tile.IsSelected)
                {
                    tiles.Remove(tile);
                }
                else
                {
                    tiles.Add(tile);
                }

                SelectTiles(tiles, tile, tile);
            }
            else
            {
                SelectTiles([tile], tile, tile);
            }
        }

        private void OnTileDoubleTapped(object? sender, TappedEventArgs e)
        {
            if (_view is { } view && TileOf(sender) is { } tile)
            {
                e.Handled = true;
                Host?.ActivateFolderRow(view, tile.Node);
            }
        }

        private void OnTileContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (TileOf(sender) is not { } tile)
            {
                return;
            }

            if (tile.IsSelected == false)
            {
                SelectTiles([tile], tile, tile);
            }

            e.Handled = true;
            Host?.OpenFolderRowMenu(tile.Node, sender as Control ?? GalleryRowList);
        }

        private void OnTilesKeyDown(object? sender, KeyEventArgs e)
        {
            if (_view is not { } view)
            {
                return;
            }

            if (HandleNavigationKey(view, GalleryRowList, e) || Host?.HandleItemKey(e) == true)
            {
                return;
            }

            var tiles = view.VisibleTiles;
            if (tiles.Count == 0)
            {
                return;
            }

            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && _focusTile is { } open)
            {
                _keyPane = LeadsToFolder(open.Node) ? GalleryRowList : null;
                Host?.ActivateFolderRow(view, open.Node);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.A && e.KeyModifiers == KeyModifiers.Control)
            {
                SelectTiles([.. tiles], _focusTile ?? tiles[0], _anchorTile ?? tiles[0]);
                e.Handled = true;
                return;
            }

            var current = _focusTile is null ? -1 : IndexOf(tiles, _focusTile);
            var columns = view.GalleryColumns;
            var next = e.Key switch
            {
                Key.Left => current - 1,
                Key.Right => current + 1,
                Key.Up => current - columns,
                Key.Down => current < 0 ? 0 : current + columns,
                Key.Home => 0,
                Key.End => tiles.Count - 1,
                Key.PageUp => current - columns * 3,
                Key.PageDown => current + columns * 3,
                _ => int.MinValue,
            };
            if (next == int.MinValue || e.KeyModifiers.HasFlag(KeyModifiers.Alt))
            {
                return;
            }

            e.Handled = true;
            var target = tiles[Math.Clamp(next, 0, tiles.Count - 1)];
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                SelectRange(_anchorTile ?? target, target, keepExisting: false);
            }
            else
            {
                SelectTiles([target], target, target);
            }
        }

        /// <summary>Typing the first letters goes to a tile, as <see cref="TypeToFind"/> does in lists.</summary>
        private void OnTilesTextInput(object? sender, TextInputEventArgs e)
        {
            if (_view is { } view && e.Handled == false)
            {
                var tiles = view.VisibleTiles;
                var current = _focusTile is null ? -1 : IndexOf(tiles, _focusTile);
                var found = TypeToFind.In(GalleryRowList).Find(e.Text ?? string.Empty, [.. tiles.Select(static tile => TypeAhead.TextOf(tile.Node))], current, DateTime.UtcNow);
                if (found >= 0)
                {
                    e.Handled = true;
                    SelectTiles([tiles[found]], tiles[found], tiles[found]);
                }
            }
        }

        private static int IndexOf(IReadOnlyList<InventoryGalleryTileViewModel> tiles, InventoryGalleryTileViewModel tile)
        {
            for (var index = 0; index < tiles.Count; index++)
            {
                if (ReferenceEquals(tiles[index], tile))
                {
                    return index;
                }
            }

            return -1;
        }

        /// <summary>Shift selection: every shown tile between the anchor and <paramref name="focus"/>, the anchor kept.</summary>
        private void SelectRange(InventoryGalleryTileViewModel anchor, InventoryGalleryTileViewModel focus, bool keepExisting)
        {
            if (_view is null)
            {
                return;
            }

            var tiles = _view.VisibleTiles;
            var from = IndexOf(tiles, anchor);
            var to = IndexOf(tiles, focus);
            if (from < 0 || to < 0)
            {
                SelectTiles([focus], focus, focus);
                return;
            }

            var range = keepExisting ? new List<InventoryGalleryTileViewModel>(_selectedTiles) : [];
            for (var index = Math.Min(from, to); index <= Math.Max(from, to); index++)
            {
                if (range.Contains(tiles[index]) == false)
                {
                    range.Add(tiles[index]);
                }
            }

            SelectTiles(range, focus, anchor);
        }

        /// <summary>Makes <paramref name="tiles"/> the gallery selection, scrolls the focus into view and pushes it.</summary>
        private void SelectTiles(List<InventoryGalleryTileViewModel> tiles, InventoryGalleryTileViewModel focus, InventoryGalleryTileViewModel anchor)
        {
            foreach (var tile in _selectedTiles)
            {
                tile.IsSelected = false;
            }

            _selectedTiles.Clear();
            foreach (var tile in tiles)
            {
                tile.IsSelected = true;
                _selectedTiles.Add(tile);
            }

            _focusTile = tiles.Count > 0 ? focus : null;
            _anchorTile = tiles.Count > 0 ? anchor : null;
            _galleryActive = true;
            if (FolderRows.SelectedItems is { Count: > 0 } listSelection)
            {
                _syncingSelection = true;
                try
                {
                    listSelection.Clear();
                }
                finally
                {
                    _syncingSelection = false;
                }
            }

            if (_view is not null && _focusTile is not null && _view.RowIndexOf(_focusTile) is var rowIndex and >= 0)
            {
                var hasKeys = GalleryRowList.IsKeyboardFocusWithin;
                GalleryRowList.ScrollIntoView(rowIndex);
                if (hasKeys)
                {
                    // Once the rows it scrolled to are there
                    var tile = _focusTile;
                    Dispatcher.UIThread.Post(() => FocusTile(tile), DispatcherPriority.Loaded);
                }
            }

            PushSelection();
        }

        /// <summary>While the keys are in the gallery they are on a tile, or a screen reader would not say which one was reached.</summary>
        private void FocusTile(InventoryGalleryTileViewModel tile)
        {
            if (ReferenceEquals(_focusTile, tile))
            {
                var frame = GalleryRowList.GetVisualDescendants().OfType<SpokenFrame>().FirstOrDefault(frame => ReferenceEquals(frame.DataContext, tile));
                (frame as Control ?? GalleryRowList).Focus(NavigationMethod.Directional);
            }
        }

        private void ClearTileSelection()
        {
            foreach (var tile in _selectedTiles)
            {
                tile.IsSelected = false;
            }

            _selectedTiles.Clear();
            _focusTile = null;
            _anchorTile = null;
        }

        // ---- Shared keys -----------------------------------------------------------------------------------------

        private InventoryTreeNodeViewModel? RowFromEvent(RoutedEventArgs e)
        {
            return (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as InventoryTreeNodeViewModel
                ?? FolderRows.SelectedItem as InventoryTreeNodeViewModel;
        }

        private void OnRowsDoubleTapped(object? sender, TappedEventArgs e)
        {
            if (_view is { } view && RowFromEvent(e) is { } row)
            {
                e.Handled = true;
                Host?.ActivateFolderRow(view, row);
            }
        }

        private void OnRowsContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (RowFromEvent(e) is not { } row)
            {
                return;
            }

            if (FolderRows.SelectedItems?.Contains(row) != true)
            {
                SelectRow(row);
            }

            e.Handled = true;
            Host?.OpenFolderRowMenu(row, FolderRows);
        }

        private void OnRowsKeyDown(object? sender, KeyEventArgs e)
        {
            if (_view is not { } view)
            {
                return;
            }

            if (HandleNavigationKey(view, FolderRows, e) || Host?.HandleItemKey(e) == true || e.KeyModifiers != KeyModifiers.None)
            {
                return;
            }

            if (e.Key == Key.Enter && FolderRows.SelectedItem is InventoryTreeNodeViewModel row)
            {
                _keyPane = LeadsToFolder(row) ? FolderRows : null;
                Host?.ActivateFolderRow(view, row);
                e.Handled = true;
            }
        }

        private static bool LeadsToFolder(InventoryTreeNodeViewModel row) => row.Kind == InventoryNodeKind.Folder || row.IsFolderLink;

        /// <summary>Alt+Left/Right go back and forward, Backspace goes up (both panes).</summary>
        private bool HandleNavigationKey(InventoryFolderViewModel view, Control pane, KeyEventArgs e)
        {
            if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Left or Key.Right)
            {
                _keyPane = pane;
                _ = e.Key == Key.Left ? view.GoBack() : view.GoForward();
                e.Handled = true;
                return true;
            }

            if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Back)
            {
                _keyPane = pane;
                view.GoUp();
                e.Handled = true;
                return true;
            }

            return false;
        }
    }
}
