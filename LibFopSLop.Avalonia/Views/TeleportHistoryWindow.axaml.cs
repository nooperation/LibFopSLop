using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record TeleportHistoryRow(TeleportHistoryEntry Entry, string Title, string Detail)
    {
        public string AccessibleName => $"{Title}, {Detail}";
    }

    /// <summary>
    /// Teleport history (the Places panel's Teleport History tab, <c>llpanelteleporthistory.cpp</c>): visited places
    /// newest first with Teleport, Show on map, Copy SLurl, Remove and Clear. The list rebuilds at most once a second
    /// and only when the store's revision or the filter changed.
    /// </summary>
    public partial class TeleportHistoryWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
        private long _shownRevision = -1;
        private string _shownFilter = string.Empty;

        public TeleportHistoryWindow()
        {
            InitializeComponent();
        }

        public TeleportHistoryWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            _timer.Tick += (_, _) => Refresh();
            owner.PropertyChanged += OnOwnerPropertyChanged;
            FilterBox.TextChanged += (_, _) => Refresh();
            EntryList.SelectionChanged += (_, _) => UpdateButtons();
            Closed += (_, _) =>
            {
                _timer.Stop();
                owner.PropertyChanged -= OnOwnerPropertyChanged;
            };
            Refresh();
            _timer.Start();
        }

        private void Refresh()
        {
            if (_owner is null)
            {
                return;
            }

            var store = _owner.TeleportHistory;
            var filter = FilterBox.Text?.Trim() ?? string.Empty;
            if (store.Revision == _shownRevision && filter == _shownFilter)
            {
                return;
            }

            _shownRevision = store.Revision;
            _shownFilter = filter;
            var selected = (EntryList.SelectedItem as TeleportHistoryRow)?.Entry;
            var rows = new List<TeleportHistoryRow>(store.Count);
            foreach (var entry in store.Snapshot())
            {
                if (filter.Length > 0 && entry.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) == false)
                {
                    continue;
                }

                var local = entry.LocalPosition;
                var detail = string.Create(CultureInfo.CurrentCulture,
                    $"{entry.Date.ToLocalTime():g}  ({local.X:0}, {local.Y:0}, {local.Z:0})");
                rows.Add(new TeleportHistoryRow(entry, entry.Title, detail));
            }

            EntryList.ItemsSource = rows;
            EntryList.SelectedItem = rows.FirstOrDefault(row => row.Entry == selected);
            StatusText.Text = store.Count == 0
                ? "No places yet. Places you log in to or teleport to are listed here."
                : $"{rows.Count} of {Counted.Of(store.Count, "place")}.";
            UpdateButtons();
        }

        private void OnOwnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainViewModel.RlvAllowsTeleportToLocation) or nameof(MainViewModel.RegionName))
            {
                UpdateButtons();
            }
        }

        private TeleportHistoryEntry? Selected => (EntryList.SelectedItem as TeleportHistoryRow)?.Entry;

        private void UpdateButtons()
        {
            var entry = Selected;
            // A place in this region is a local teleport, which @tploc does not cover
            TeleportButton.IsEnabled = entry is not null
                && (_owner?.RlvAllowsTeleportToLocation != false || string.Equals(entry.RegionName, _owner.RegionName, StringComparison.OrdinalIgnoreCase) == true);
            MapButton.IsEnabled = entry is not null;
            PlaceButton.IsEnabled = entry is { RegionName.Length: > 0 } && _owner?.IsConnected == true;
            CopyButton.IsEnabled = entry is { RegionName.Length: > 0 };
            RemoveButton.IsEnabled = entry is not null;
            ClearButton.IsEnabled = _owner?.TeleportHistory.Count > 0;
        }

        private void OnTeleportClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && Selected is { } entry)
            {
                _ = _owner.TeleportToHistoryEntryAsync(entry);
            }
        }

        private void OnEntryDoubleTapped(object? sender, TappedEventArgs e)
        {
            OnTeleportClick(sender, e);
        }

        /// <summary>menu_teleport_history_item.xml, on the chosen row.</summary>
        private void OnEntryContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (ResidentMenu.RowOf<TeleportHistoryRow>(EntryList, e) is not { } row)
            {
                return;
            }

            EntryList.SelectedItem = row;
            var menu = new ContextMenu();
            foreach (var button in new[] { TeleportButton, PlaceButton, MapButton, CopyButton, RemoveButton })
            {
                var item = ResidentMenu.CreateMenuItem($"{button.Content}", () => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                item.IsEnabled = button.IsEnabled;
                menu.Items.Add(item);
            }

            menu.Open(EntryList);
            e.Handled = true;
        }

        private void OnPlaceClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is { } owner && Selected is { RegionName.Length: > 0 } entry)
            {
                _ = RemotePlaceWindow.ShowLocationAsync(owner, this, entry.RegionName, entry.LocalPosition);
            }
        }

        private void OnMapClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && Selected is { } entry)
            {
                _owner.ShowTeleportHistoryEntryOnMap(entry);
            }
        }

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is not { } entry || MainViewModel.TeleportHistorySlurl(entry) is not { Length: > 0 } slurl)
            {
                return;
            }

            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(slurl);
                StatusText.Text = $"Copied {slurl}";
            }
        }

        private void OnRemoveClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && Selected is { } entry)
            {
                var index = EntryList.SelectedIndex;
                _owner.RemoveTeleportHistoryEntry(entry);
                Refresh();
                EntryList.ChooseNear(index);
            }
        }

        private async void OnClearClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null)
            {
                return;
            }

            var confirm = new ConfirmWindow("Clear teleport history", "Remove every place from your teleport history?", "Clear", "Cancel");
            if (await confirm.ShowDialog<bool>(this))
            {
                _owner.ClearTeleportHistory();
                Refresh();
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
