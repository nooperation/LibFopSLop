using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Items dragged from an object's contents into an inventory folder (LLTaskInvFVBridge::startDrag, llpanelobjectinventory.cpp).</summary>
    public partial class ObjectContentsWindow
    {
        private const double DragThreshold = 4;
        private static readonly DataFormat<string> ContentsDragFormat = DataFormat.CreateInProcessFormat<string>("libfopslop-object-contents");

        private PointerPressedEventArgs? _dragPress;
        private Point _dragOrigin;
        private ObjectContentsItemViewModel? _pendingSingleSelect;

        /// <summary>What is being dragged out of an object now, and out of which one.</summary>
        internal static ContentsDrag? ActiveDrag { get; private set; }

        internal sealed record ContentsDrag(ObjectContentsViewModel Contents, ObjectContentsItemViewModel[] Items)
        {
            public int?[] AssetTypes => [.. Items.Select(static item => item.AssetType)];
        }

        private void WireDrag()
        {
            ContentsList.AddHandler(PointerPressedEvent, OnDragPointerPressed, RoutingStrategies.Tunnel);
            ContentsList.AddHandler(PointerMovedEvent, OnDragPointerMoved, RoutingStrategies.Tunnel);
            ContentsList.AddHandler(PointerReleasedEvent, OnDragPointerReleased, RoutingStrategies.Tunnel);
        }

        private void OnDragPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            _dragPress = null;
            _pendingSingleSelect = null;
            if (e.GetCurrentPoint(ContentsList).Properties.IsLeftButtonPressed == false
                || (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not ObjectContentsItemViewModel item)
            {
                return;
            }

            _dragPress = e;
            _dragOrigin = e.GetPosition(ContentsList);
            if (e.KeyModifiers == KeyModifiers.None && e.ClickCount == 1 && Selected is { Length: > 1 } set && set.Contains(item))
            {
                // Kept, so that all of them can be dragged; letting go without a drag narrows the selection
                _pendingSingleSelect = item;
                e.Handled = true;
            }
        }

        private async void OnDragPointerMoved(object? sender, PointerEventArgs e)
        {
            if (ActiveDrag is not null || _dragPress is not { } press || _viewModel is not { IsBusy: false } view
                || e.GetCurrentPoint(ContentsList).Properties.IsLeftButtonPressed == false)
            {
                return;
            }

            var delta = e.GetPosition(ContentsList) - _dragOrigin;
            var items = Selected;
            if (items.Length == 0 || (Math.Abs(delta.X) < DragThreshold && Math.Abs(delta.Y) < DragThreshold))
            {
                return;
            }

            _pendingSingleSelect = null;
            _dragPress = null;
            ActiveDrag = new ContentsDrag(view, items);
            try
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.Create(ContentsDragFormat, string.Join(",", items.Select(static item => item.ItemId))));
                await DragDrop.DoDragDropAsync(press, transfer, DragDropEffects.Copy);
            }
            finally
            {
                ActiveDrag = null;
            }
        }

        private void OnDragPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (_pendingSingleSelect is { } item)
            {
                ContentsList.SelectedItems?.Clear();
                ContentsList.SelectedItem = item;
            }

            _pendingSingleSelect = null;
            _dragPress = null;
        }

        /// <summary>Diagnostics: selects the named items and drags them while <paramref name="drag"/> runs.</summary>
        internal void DragForDiagnostics(IReadOnlyCollection<string> names, Action drag)
        {
            var view = _viewModel ?? throw new InvalidOperationException("The contents are not loaded.");
            ContentsList.SelectedItems?.Clear();
            foreach (var item in view.Items.Where(item => names.Contains(item.Name)))
            {
                ContentsList.SelectedItems?.Add(item);
            }

            ActiveDrag = new ContentsDrag(view, Selected);
            try
            {
                drag();
            }
            finally
            {
                ActiveDrag = null;
            }
        }
    }
}
