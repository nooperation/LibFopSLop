using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The map's lists of friends and landmarks, and the menu of a point.</summary>
    public partial class MapWindow
    {
        private void StartPlaces()
        {
            WorldMap.HoverTextRequested = (regionX, regionY, dot) => _viewModel?.DescribePoint(regionX, regionY, dot, WorldMap.FindMarker(regionX, regionY));
            WorldMap.ContextRequested += (_, e) =>
            {
                if (_viewModel is not null && e.TryGetPosition(WorldMap, out var point))
                {
                    var (regionX, regionY) = WorldMap.PointToRegion(point);
                    BuildPointMenu(regionX, regionY).Open(WorldMap);
                    e.Handled = true;
                }
            };
        }

        /// <summary>Chooses the point, so that the marker shows what the menu is about.</summary>
        internal ContextMenu BuildPointMenu(double regionX, double regionY)
        {
            var menu = new ContextMenu();
            if (_viewModel is not { } viewModel || _owner is not { } owner)
            {
                return menu;
            }

            var marker = owner.RlvHidesLocation ? null : WorldMap.FindMarker(regionX, regionY);
            var visit = marker is null ? null : viewModel.VisitAt(marker);
            var note = marker is null ? null : viewModel.NoteAt(marker);
            viewModel.SelectMapPoint(regionX, regionY);
            Add(menu, "Teleport here", () => viewModel.TeleportCommand.Execute(null), viewModel.TeleportCommand.CanExecute(null));
            if (visit is not null)
            {
                Add(menu, $"Teleport to {visit.Title}", () => _ = owner.TeleportToHistoryEntryAsync(visit), viewModel.TeleportCommand.CanExecute(null));
            }

            if (note is { Place: { } place })
            {
                Add(menu, "Teleport to the place of the note", () => _ = owner.TeleportToRegionPointAsync(place.Region, place.X, place.Y, place.Z), viewModel.TeleportCommand.CanExecute(null));
                Add(menu, "Open the note", () => (Owner as MainWindow)?.ShowNotes(note.Id));
            }

            Add(menu, "Write a note about this place…", () => _ = WriteNoteAsync(), owner.RlvHidesLocation == false);
            Add(menu, "What is here…", () => _ = ShowSelectedPlaceAsync(), owner.RlvHidesLocation == false);
            Add(menu, "Copy the address", () => _ = CopyAddressAsync(), owner.RlvHidesLocation == false);
            Add(menu, "Tell me when this region goes down or comes back", () => _ = WatchSelectedRegionAsync(), owner.RlvHidesLocation == false);
            return menu;
        }

        private static void Add(ContextMenu menu, string text, Action action, bool isEnabled = true)
        {
            // A text block: in a plain header an underscore of a name would become an access key
            var item = new MenuItem { Header = new TextBlock { Text = text }, IsEnabled = isEnabled };
            AutomationProperties.SetName(item, text);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        private async Task WriteNoteAsync()
        {
            if (_viewModel is { } viewModel && await viewModel.AddNoteAtSelectionAsync() is { } note)
            {
                (Owner as MainWindow)?.ShowNotes(note.Id);
            }
        }

        private async Task ShowSelectedPlaceAsync()
        {
            if (_owner is { } owner && await _viewModel!.SelectedAddressAsync() is not null && await _viewModel.SelectedPlaceAsync() is { } place)
            {
                await RemotePlaceWindow.ShowLocationAsync(owner, this, place.RegionName, new System.Numerics.Vector3(place.LocalX, place.LocalY, place.LocalZ));
            }
        }

        private async Task WatchSelectedRegionAsync()
        {
            if (_owner is { } owner && await _viewModel!.SelectedAddressAsync() is not null && await _viewModel.SelectedPlaceAsync() is { } place)
            {
                _viewModel.Status = await owner.WatchRegionAsync(place.RegionName) ?? $"You will hear when {place.RegionName} goes down or comes back.";
            }
        }

        private async Task CopyAddressAsync()
        {
            if (_viewModel is { } viewModel && await viewModel.SelectedAddressAsync() is { } address && Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(address);
                viewModel.Status = $"Copied {address}";
                DiagnosticsHub.Record("map-address", "Address copied.", new { address });
            }
        }

        private async void OnCopyAddressClick(object? sender, RoutedEventArgs e) => await CopyAddressAsync();

        // The official list has the friends that are online and may be seen on the map (LLCollectMappableBuddies)
        private void OnFriendsClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not { } owner)
            {
                return;
            }

            var menu = new ContextMenu();
            foreach (var friend in owner.Friends.Where(friend => friend.Online && owner.FriendSharesMap(friend.AgentId)).OrderBy(static friend => friend.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                Add(menu, friend.Name, () => _ = owner.FindResidentOnMapAsync(friend.AgentId, friend.Name));
            }

            if (menu.Items.Count == 0)
            {
                Add(menu, "No friend who is online lets you see them on the map", static () => { }, isEnabled: false);
            }

            menu.Open(FriendsButton);
        }

        private void OnLandmarkClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is { } owner)
            {
                new InventoryItemPickerWindow(owner, InventoryPickKind.Landmark, items => _ = ShowLandmarkAsync(items[0]), "to show on the map", allowsSeveral: false).Show(this);
            }
        }

        private async Task ShowLandmarkAsync(LibFopSLop.Client.InventoryItem item)
        {
            if (_owner?.Client is not { } client || _viewModel is not { } viewModel)
            {
                return;
            }

            viewModel.Status = $"Looking up {item.Name}…";
            try
            {
                await viewModel.FocusLandmarkAsync(await LandmarkService.ResolveAsync(client, item.Id, LibFopSLop.Client.InventorySource.Personal, item.Name, _owner.SessionToken));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                viewModel.Status = $"{item.Name} could not be shown: {ErrorText.Describe(exception)}";
            }
        }
    }
}
