using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Inventory drag-and-drop (IN4): rows, or the whole multi-selection, dragged onto a folder move there (Library rows
    /// copy), following LLFolderView::startDrag (llfolderview.cpp:628) and the accept rule in InventoryViewModel.DropEffect.
    /// The same drag dropped on the world view goes through InventoryWorldDrop (IN5).
    /// </summary>
    public partial class InventoryWindow
    {
        private const double DragThreshold = 4;
        private static readonly DataFormat<string> InventoryDragFormat = DataFormat.CreateInProcessFormat<string>("libfopslop-inventory-rows");

        private PointerPressedEventArgs? _dragPress;
        private Point _dragOrigin;
        private IReadOnlyList<InventoryTreeNodeViewModel>? _dragRows;
        private InventoryTreeNodeViewModel? _pendingSingleSelect;
        private TreeViewItem? _dropHighlight;
        private bool _dragging;

        /// <summary>The window the rows now being dragged come from; it may be another one than they are dropped on.</summary>
        private static InventoryWindow? s_dragSource;

        private void WireDragDrop()
        {
            InventoryTree.AddHandler(PointerPressedEvent, OnTreeDragPointerPressed, RoutingStrategies.Tunnel);
            InventoryTree.AddHandler(PointerMovedEvent, OnTreeDragPointerMoved, RoutingStrategies.Tunnel);
            InventoryTree.AddHandler(PointerReleasedEvent, OnTreeDragPointerReleased, RoutingStrategies.Tunnel);
            DragDrop.SetAllowDrop(InventoryTree, true);
            InventoryTree.AddHandler(DragDrop.DragOverEvent, OnTreeDragOver);
            InventoryTree.AddHandler(DragDrop.DragLeaveEvent, (_, _) => SetDropHighlight(null));
            InventoryTree.AddHandler(DragDrop.DropEvent, OnTreeDrop);
        }

        private static InventoryTreeNodeViewModel? RowAt(object? source, out TreeViewItem? item)
        {
            item = (source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true);
            return item?.DataContext as InventoryTreeNodeViewModel;
        }

        private void OnTreeDragPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            _dragPress = null;
            _pendingSingleSelect = null;
            if (_viewModel is null || e.GetCurrentPoint(InventoryTree).Properties.IsLeftButtonPressed == false
                || RowAt(e.Source, out _) is not { IsPlaceholder: false, IsLoadMore: false } row
                || (e.Source as Visual)?.FindAncestorOfType<ToggleButton>(includeSelf: true) is not null)
            {
                return;
            }

            _dragPress = e;
            _dragOrigin = e.GetPosition(InventoryTree);
            var set = _viewModel.SelectedSet;
            if (e.KeyModifiers == KeyModifiers.None && set.Count > 1 && set.Contains(row))
            {
                // A plain press inside a multi-selection keeps it so it can be dragged; a release without a drag narrows
                // the selection to the row (LLFolderView::handleMouseUp).
                _dragRows = set;
                _pendingSingleSelect = row;
                e.Handled = true;
                return;
            }

            _dragRows = null;
        }

        private async void OnTreeDragPointerMoved(object? sender, PointerEventArgs e)
        {
            if (_dragging || _dragPress is not { } press || _viewModel is null
                || e.GetCurrentPoint(InventoryTree).Properties.IsLeftButtonPressed == false)
            {
                return;
            }

            var delta = e.GetPosition(InventoryTree) - _dragOrigin;
            if (Math.Abs(delta.X) < DragThreshold && Math.Abs(delta.Y) < DragThreshold)
            {
                return;
            }

            // Without a kept multi-selection, the press already selected the row (and any Ctrl/Shift additions).
            var rows = _dragRows ?? _viewModel.SelectionTargets();
            if (rows.Count == 0)
            {
                _dragPress = null;
                return;
            }

            _dragRows = rows;
            _pendingSingleSelect = null;
            _dragging = true;
            try
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.Create(InventoryDragFormat, string.Join(",", rows.Select(row => row.Id))));
                // IN5: the world view reads the dragged rows from the view model while the drag is over it.
                _viewModel.ActiveDragRows = rows;
                s_dragSource = this;
                await DragDrop.DoDragDropAsync(press, transfer, DragDropEffects.Move | DragDropEffects.Copy);
            }
            finally
            {
                _viewModel.ActiveDragRows = null;
                s_dragSource = null;
                _dragging = false;
                _dragPress = null;
                _dragRows = null;
                SetDropHighlight(null);
            }
        }

        private void OnTreeDragPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (_dragging == false && _pendingSingleSelect is { } row && _viewModel is not null)
            {
                _viewModel.SelectedNodes.Clear();
                _viewModel.SelectedNode = row;
                _viewModel.SelectedNodes.Add(row);
            }

            _pendingSingleSelect = null;
            _dragPress = null;
        }

        private void OnTreeDragOver(object? sender, DragEventArgs e)
        {
            var destination = InventoryViewModel.DropFolderFor(RowAt(e.Source, out var item));
            if (ObjectContentsWindow.ActiveDrag is { } contents)
            {
                var takes = InventoryViewModel.TakesFromObject(contents.AssetTypes, destination);
                e.DragEffects = takes ? DragDropEffects.Copy : DragDropEffects.None;
                SetDropHighlight(takes == false ? null : destination == item?.DataContext ? item : item?.FindAncestorOfType<TreeViewItem>());
                e.Handled = true;
                return;
            }

            var effect = s_dragSource is { _dragRows: { } rows } source && e.DataTransfer.Contains(InventoryDragFormat)
                ? InventoryViewModel.DropEffect(rows, source.OwnRow(destination))
                : null;
            e.DragEffects = effect switch
            {
                null => DragDropEffects.None,
                true => DragDropEffects.Copy,
                false => DragDropEffects.Move,
            };
            SetDropHighlight(effect is null ? null : destination == item?.DataContext ? item : item?.FindAncestorOfType<TreeViewItem>());
            e.Handled = true;
        }

        private async void OnTreeDrop(object? sender, DragEventArgs e)
        {
            SetDropHighlight(null);
            var destination = InventoryViewModel.DropFolderFor(RowAt(e.Source, out _));
            if (ObjectContentsWindow.ActiveDrag is { } contents)
            {
                e.Handled = true;
                if (destination is { } folder && InventoryViewModel.TakesFromObject(contents.AssetTypes, folder))
                {
                    await contents.Contents.TakeAsync(contents.Items, intoNewFolder: false, folder.Id);
                }

                return;
            }

            if (_viewModel is null || s_dragSource is not { _dragRows: { } rows, _viewModel: { } from } source || source.OwnRow(destination) is not { } target
                || InventoryViewModel.DropEffect(rows, target) is null)
            {
                e.DragEffects = DragDropEffects.None;
                return;
            }

            e.Handled = true;
            await DropFromAsync(from, rows, target);
        }

        /// <summary>
        /// The window the rows belong to moves them, among its own rows; this one follows, as it does for any change made
        /// elsewhere.
        /// </summary>
        internal async Task DropFromAsync(InventoryViewModel from, IReadOnlyList<InventoryTreeNodeViewModel> rows, InventoryTreeNodeViewModel target)
        {
            var isOwn = ReferenceEquals(from, _viewModel);
            await from.DropAsync(rows, target, goThere: isOwn);
            if (isOwn == false)
            {
                _viewModel?.ShowDropResult(from);
            }
        }

        /// <summary>This window's row for a folder that another window may show.</summary>
        private InventoryTreeNodeViewModel? OwnRow(InventoryTreeNodeViewModel? folder)
        {
            return folder is null ? null : _viewModel?.FindFolderById(folder.Id);
        }

        private void SetDropHighlight(TreeViewItem? item)
        {
            if (ReferenceEquals(item, _dropHighlight))
            {
                return;
            }

            _dropHighlight?.Classes.Remove("dropTarget");
            _dropHighlight = item;
            _dropHighlight?.Classes.Add("dropTarget");
        }
    }
}
