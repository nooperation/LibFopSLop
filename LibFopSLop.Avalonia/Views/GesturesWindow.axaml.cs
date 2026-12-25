using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The user's gestures: play, activate, edit, make, rename and delete them (LLFloaterGesture).</summary>
    public partial class GesturesWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly ObservableCollection<GestureRow> _rows = [];
        private readonly Dictionary<Guid, GestureRow> _known = [];
        private IReadOnlyList<InventoryItem> _items = [];
        private volatile bool _itemsStale = true;
        private bool _busy;

        public GesturesWindow()
        {
            InitializeComponent();
        }

        public GesturesWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            GestureList.ItemsSource = _rows;
            GestureList.SelectionChanged += (_, _) => UpdateButtons();
            FilterBox.TextChanged += (_, _) => Fill();
            ActiveOnlyBox.IsCheckedChanged += (_, _) => Fill();
            owner.InventoryCache.FolderUpdated += OnFolderUpdated;
            owner.InventoryCache.SyncCompleted += OnSyncCompleted;
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => Fill());
            Closed += (_, _) =>
            {
                timer.Stop();
                owner.InventoryCache.FolderUpdated -= OnFolderUpdated;
                owner.InventoryCache.SyncCompleted -= OnSyncCompleted;
            };
            Opened += async (_, _) => await RunAsync(async () =>
            {
                await owner.LoadGestureFoldersAsync();
                return string.Empty;
            });
            Fill();
            timer.Start();
        }

        private IReadOnlyList<GestureRow> Selected => GestureList.SelectedItems?.OfType<GestureRow>().ToArray() ?? [];

        private void OnFolderUpdated(object? sender, Guid e) => _itemsStale = true;

        private void OnSyncCompleted(object? sender, EventArgs e) => _itemsStale = true;

        private void Fill()
        {
            if (_owner is not { } owner)
            {
                return;
            }

            if (_itemsStale)
            {
                _itemsStale = false;
                _items = owner.ListGestureItems();
            }

            var filter = FilterBox.Text?.Trim() ?? string.Empty;
            var wanted = new List<GestureRow>();
            foreach (var (id, item) in ActiveAndOwned(owner))
            {
                if (_known.TryGetValue(id, out var row) == false)
                {
                    row = new GestureRow(id);
                    _known.Add(id, row);
                }

                owner.UpdateGestureRow(row, item);
                if (Matches(row, filter, ActiveOnlyBox.IsChecked == true))
                {
                    wanted.Add(row);
                }
            }

            if (_rows.SequenceEqual(wanted) == false)
            {
                var selected = Selected;
                _rows.Clear();
                foreach (var row in wanted)
                {
                    _rows.Add(row);
                }

                foreach (var row in selected.Where(_rows.Contains))
                {
                    GestureList.SelectedItems?.Add(row);
                }
            }

            UpdateButtons();
        }

        internal static bool Matches(GestureRow row, string filter, bool activeOnly)
        {
            if (activeOnly && row.IsActive == false)
            {
                return false;
            }

            return filter.Length == 0
                || row.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                || row.Trigger.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
        }

        /// <summary>Active gestures the cache does not know yet come first, then the user's gestures by name.</summary>
        private IEnumerable<(Guid Id, InventoryItem? Item)> ActiveAndOwned(MainViewModel owner)
        {
            var owned = _items.Select(static item => item.Id).ToHashSet();
            foreach (var active in owner.Client?.Gestures.Active ?? [])
            {
                if (owned.Contains(active.ItemId) == false)
                {
                    yield return (active.ItemId, null);
                }
            }

            foreach (var item in _items)
            {
                yield return (item.Id, item);
            }
        }

        private void UpdateButtons()
        {
            var selected = Selected;
            var one = selected.Count == 1 && _busy == false;
            PlayButton.IsEnabled = one;
            PlayButton.Content = one && selected[0].IsPlaying ? "Stop" : "Play";
            ActivateButton.IsEnabled = selected.Count > 0 && _busy == false;
            ActivateButton.Content = selected.Count > 0 && selected.All(static row => row.IsActive) ? "Deactivate" : "Activate";
            EditButton.IsEnabled = one;
            RenameButton.IsEnabled = one;
            DeleteButton.IsEnabled = selected.Count > 0 && _busy == false;
            CopyButton.IsEnabled = one;
        }

        private async Task RunAsync(Func<Task<string>> action, string? working = null)
        {
            if (_busy)
            {
                return;
            }

            _busy = true;
            StatusText.Text = working ?? string.Empty;
            UpdateButtons();
            try
            {
                StatusText.Text = await action();
            }
            catch (Exception exception)
            {
                StatusText.Text = ErrorText.Describe(exception);
            }
            finally
            {
                _busy = false;
                _itemsStale = true;
                Fill();
            }
        }

        private async Task PlayAsync()
        {
            if (_owner is { } owner && Selected is [var row])
            {
                await RunAsync(() => owner.PlayOrStopGestureAsync(row.ItemId, row.Name), row.IsActive ? null : $"Activating {row.Name}…");
            }
        }

        private async void OnPlayClick(object? sender, RoutedEventArgs e) => await PlayAsync();

        private async void OnListDoubleTapped(object? sender, TappedEventArgs e) => await PlayAsync();

        private async void OnListKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                await PlayAsync();
            }
        }

        private async void OnActivateClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is { } owner && Selected is { Count: > 0 } rows)
            {
                await RunAsync(() => owner.ToggleGesturesAsync(rows.Select(static row => row.ItemId).ToArray()), "Changing…");
            }
        }

        private void OnEditClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is [var row])
            {
                Edit(row.ItemId, row.Name);
            }
        }

        private void Edit(Guid itemId, string name)
        {
            if (_owner is { } owner)
            {
                OpenItemWindows.Show(this, itemId, () => new GestureWindow(owner, itemId, name, InventorySource.Personal));
            }
        }

        private async void OnNewClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not { } owner
                || (await new TextPromptWindow("New gesture", "Name", "New Gesture").ShowDialog<string?>(this))?.Trim() is not { Length: > 0 } name)
            {
                return;
            }

            await RunAsync(async () =>
            {
                if (await owner.CreateGestureAsync(name) is not { } item)
                {
                    return "Your inventory has no Gestures folder yet.";
                }

                Edit(item.Id, item.Name);
                return $"Created {item.Name}.";
            });
        }

        private async void OnRenameClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not { } owner
                || Selected is not [var row]
                || (await new TextPromptWindow("Rename gesture", "New name", row.Name).ShowDialog<string?>(this))?.Trim() is not { Length: > 0 } name
                || name == row.Name)
            {
                return;
            }

            await RunAsync(async () =>
            {
                await owner.RenameGestureAsync(row.ItemId, name);
                return $"Renamed to {name}.";
            });
        }

        private async void OnDeleteClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not { ConfirmAsync: { } confirm } owner || Selected is not { Count: > 0 } rows)
            {
                return;
            }

            if (await confirm(
                rows.Count == 1 ? $"Move {rows[0].Name} to Trash?" : $"Move {rows.Count} gestures to Trash?",
                "They become inactive and stay in Trash until you empty it."))
            {
                await RunAsync(() => owner.TrashGesturesAsync(rows.Select(static row => row.ItemId).ToArray()));
            }
        }

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is [var row] && Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(row.ItemId.ToString());
                StatusText.Text = "Item UUID copied.";
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
