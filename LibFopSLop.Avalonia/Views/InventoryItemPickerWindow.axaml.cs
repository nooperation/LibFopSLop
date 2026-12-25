using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// A compact inventory browser used by the PBR editor's texture and material pickers, among others. It starts in
    /// the system folder of the wanted kind, lets the user navigate folders, and returns the chosen
    /// items or their asset UUID. The official material editor opens the full inventory floater; this keeps
    /// the picker scoped and automatable.
    /// </summary>
    public partial class InventoryItemPickerWindow : Window
    {
        private sealed record PickerRow(string Label, Guid? FolderId, InventoryItem? Item)
        {
            public override string ToString() => Label;
        }

        private readonly MainViewModel? _owner;
        private readonly InventoryPickKind _kind;
        private readonly Action<IReadOnlyList<InventoryItem>>? _onPicked;
        private readonly string? _titleHint;
        private readonly Func<InventoryItem, bool>? _accepts;
        private readonly List<(Guid Id, string Name)> _path = [];
        private const int ShortestSearch = 2;
        private const int MostFound = 200;
        private IReadOnlyList<PickerRow> _folderRows = [];
        private string _folderStatus = string.Empty;
        private bool _busy;

        public InventoryItemPickerWindow()
        {
            InitializeComponent();
        }

        public InventoryItemPickerWindow(
            MainViewModel owner,
            InventoryPickKind kind,
            Action<Guid> onPicked,
            string? titleHint = null)
            : this(owner, kind, items => onPicked(items[0].AssetId!.Value), titleHint, allowsSeveral: false)
        {
        }

        public InventoryItemPickerWindow(
            MainViewModel owner,
            InventoryPickKind kind,
            Action<IReadOnlyList<InventoryItem>> onPicked,
            string? titleHint,
            bool allowsSeveral,
            Func<InventoryItem, bool>? accepts = null)
            : this()
        {
            _owner = owner;
            _kind = kind;
            _onPicked = onPicked;
            _titleHint = titleHint;
            _accepts = accepts;
            ItemList.SelectionMode = allowsSeveral ? SelectionMode.Multiple : SelectionMode.Single;
            var label = InventoryPickerRules.Label(kind);
            Title = $"Pick {label}";
            HeadingText.Text = string.IsNullOrWhiteSpace(titleHint)
                ? $"Pick an inventory {label}"
                : $"Pick an inventory {label} — {titleHint}";
            Opened += async (_, _) => await OpenInitialFolderAsync();
        }

        private async Task OpenInitialFolderAsync()
        {
            if (_owner?.Client is not { } client)
            {
                StatusText.Text = "Not connected.";
                return;
            }

            var skeleton = client.Inventory.GetSkeleton();
            if (skeleton is null)
            {
                StatusText.Text = "Inventory has not loaded yet.";
                return;
            }

            var systemFolder = skeleton.Folders.FirstOrDefault(folder =>
                folder.PreferredType == InventoryPickerRules.FolderType(_kind));
            var folderId = systemFolder?.Id ?? skeleton.RootId;
            var name = systemFolder?.Name ?? "Inventory";
            _path.Clear();
            _path.Add((folderId, name));
            await LoadFolderAsync(folderId, name);
        }

        private async Task LoadFolderAsync(Guid folderId, string name)
        {
            if (_owner?.Client is not { } client || _busy)
            {
                return;
            }

            _busy = true;
            StatusText.Text = $"Loading {name}…";
            try
            {
                var contents = await client.Inventory.FetchFolderAsync(folderId);
                var folders = contents.Folders
                    .Where(folder => folder.Id != folderId)
                    .OrderBy(folder => folder.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(folder => new PickerRow($"[Folder] {folder.Name}", folder.Id, null))
                    .ToList();
                var items = contents.Items
                    .Concat(contents.Links.Where(static link => link.IsFolderLink == false).Select(static link => link.Item).OfType<InventoryItem>())
                    .Where(item => InventoryPickerRules.IsPickable(_kind, item) && _accepts?.Invoke(item) != false)
                    .DistinctBy(static item => item.Id)
                    .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(item => new PickerRow(Describe(item), null, item))
                    .ToList();
                var rows = new List<PickerRow>(folders.Count + items.Count);
                rows.AddRange(folders);
                rows.AddRange(items);
                var label = InventoryPickerRules.Label(_kind);
                _folderRows = rows;
                _folderStatus = $"{folders.Count} folder(s), {items.Count} {(_kind == InventoryPickKind.Any ? string.Empty : label + " ")}item(s).";
                if (IsSearching == false)
                {
                    Show(rows, _folderStatus);
                }

                PathText.Text = string.Join(" / ", _path.Select(part => part.Name));
                DiagnosticsHub.Record("inventory-picker", "Picker folder loaded.", new
                {
                    kind = _kind.ToString(),
                    folderId,
                    folders = folders.Count,
                    items = items.Count,
                });
            }
            catch (Exception exception) when (exception is GridException or InvalidOperationException
                or ObjectException or HttpRequestException)
            {
                ItemList.ItemsSource = Array.Empty<PickerRow>();
                StatusText.Text = exception.Message;
                DiagnosticsHub.Record("inventory-picker", "Picker folder load failed.", new
                {
                    kind = _kind.ToString(),
                    folderId,
                    error = exception.Message,
                });
            }
            finally
            {
                _busy = false;
            }
        }

        private bool IsSearching => (SearchBox.Text ?? string.Empty).Trim().Length >= ShortestSearch;

        private string Describe(InventoryItem item) => _kind switch
        {
            InventoryPickKind.Any => $"{item.Name} — {InventoryText.AssetKind(item.AssetType, item.InventoryType)}",
            InventoryPickKind.Animation or InventoryPickKind.Notecard or InventoryPickKind.Sound => item.Name,
            _ => $"{item.Name} — {item.AssetId:D}",
        };

        private void Show(IReadOnlyList<PickerRow> rows, string status)
        {
            ItemList.ItemsSource = rows;
            StatusText.Text = status;
            if (rows.Count > 0)
            {
                ItemList.SelectedIndex = 0;
            }
        }

        private void OnSearchChanged(object? sender, TextChangedEventArgs e)
        {
            FolderBar.IsEnabled = IsSearching == false;
            if (_owner is not { Client: { } client } owner)
            {
                return;
            }

            if (IsSearching == false)
            {
                Show(_folderRows, _folderStatus);
                return;
            }

            var typed = SearchBox.Text!.Trim();
            var folders = client.Inventory.GetSkeleton()?.Folders.ToDictionary(static folder => folder.Id) ?? [];
            var trash = InventoryPickerRules.FoldersInTrash(folders.Values);
            var found = owner.InventoryCache.FindItems(InventorySource.Personal, item => trash.Contains(item.ParentId) == false
                    && item.Name.Contains(typed, StringComparison.CurrentCultureIgnoreCase)
                    && InventoryPickerRules.IsPickable(_kind, item) && _accepts?.Invoke(item) != false)
                .OrderBy(static item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            var rows = found.Take(MostFound)
                .Select(item => new PickerRow(folders.TryGetValue(item.ParentId, out var folder) ? $"{Describe(item)} (in {folder.Name})" : Describe(item), null, item))
                .ToArray();
            Show(rows, found.Length > MostFound ? $"The first {MostFound} of {found.Length} found. Type more to narrow it down."
                : found.Length == 0 ? "Nothing found that fits here." : $"{found.Length} found.");
        }

        private async void OnRefreshClick(object? sender, RoutedEventArgs e)
        {
            if (_path.Count > 0)
            {
                await LoadFolderAsync(_path[^1].Id, _path[^1].Name);
            }
        }

        private async void OnUpClick(object? sender, RoutedEventArgs e)
        {
            if (_owner?.Client is not { } client || _path.Count == 0)
            {
                return;
            }

            var parentId = _path.Count > 1 ? _path[^2].Id : Guid.Empty;
            if (parentId == Guid.Empty)
            {
                var skeleton = client.Inventory.GetSkeleton();
                var current = skeleton?.Folders.FirstOrDefault(folder => folder.Id == _path[^1].Id);
                parentId = current?.ParentId ?? Guid.Empty;
            }

            if (parentId == Guid.Empty)
            {
                StatusText.Text = "Already at the top of inventory.";
                return;
            }

            var parentName = client.Inventory.GetSkeleton()?.Folders
                .FirstOrDefault(folder => folder.Id == parentId)?.Name ?? "Inventory";
            if (_path.Count > 1)
            {
                _path.RemoveAt(_path.Count - 1);
            }
            else
            {
                _path.Clear();
                _path.Add((parentId, parentName));
            }

            await LoadFolderAsync(parentId, parentName);
        }

        private async void OnItemDoubleTapped(object? sender, TappedEventArgs e)
        {
            await ActivateSelectedAsync();
        }

        private async void OnUseSelectedClick(object? sender, RoutedEventArgs e)
        {
            await ActivateSelectedAsync();
        }

        private async Task ActivateSelectedAsync()
        {
            if (ItemList.SelectedItem is not PickerRow row)
            {
                StatusText.Text = "Select an item or folder.";
                return;
            }

            if (row.FolderId is { } folderId)
            {
                _path.Add((folderId, row.Label.Replace("[Folder] ", string.Empty, StringComparison.Ordinal)));
                await LoadFolderAsync(folderId, _path[^1].Name);
                return;
            }

            var items = ItemList.SelectedItems?.OfType<PickerRow>().Select(static selected => selected.Item).OfType<InventoryItem>().ToArray() ?? [];
            if (items.Length > 0)
            {
                DiagnosticsHub.Record("inventory-picker", "Inventory item picked.", new
                {
                    kind = _kind.ToString(),
                    assetId = items[0].AssetId,
                    count = items.Length,
                    label = row.Label,
                });
                _onPicked?.Invoke(items);
                Close();
            }
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
