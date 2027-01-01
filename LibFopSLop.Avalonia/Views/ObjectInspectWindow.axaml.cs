using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Object details (LLFloaterInspect): one row per prim of the selected linksets with link number, owner, creator and
    /// creation date, plus owner/creator profile buttons. Parts can be opened in the editor and renamed, several at once.
    /// Data loads once per open or Refresh; nothing polls.
    /// </summary>
    public partial class ObjectInspectWindow : Window
    {
        private readonly MainViewModel? _owner;
        private IReadOnlyList<Guid> _rootIds = [];
        private int _loadGeneration;

        public ObjectInspectWindow()
        {
            InitializeComponent();
        }

        public ObjectInspectWindow(MainViewModel owner, IReadOnlyList<Guid> rootIds)
            : this()
        {
            _owner = owner;
            RowList.SelectionChanged += (_, _) => UpdateButtons();
            Retarget(rootIds);
        }

        /// <summary>Asked to select these parts in the world and open the editor for them.</summary>
        public event EventHandler<IReadOnlyList<ObjectInspectRow>>? EditPartsRequested;

        public void Retarget(IReadOnlyList<Guid> rootIds)
        {
            _rootIds = rootIds.ToArray();
            _ = LoadAsync();
        }

        private async Task LoadAsync()
        {
            if (_owner is null)
            {
                return;
            }

            var generation = ++_loadGeneration;
            var selected = SelectedRows().Select(static row => row.ObjectId).ToHashSet();
            StatusText.Show("Reading object properties…");
            RowList.ItemsSource = null;
            UpdateButtons();
            var rows = await _owner.LoadObjectInspectRowsAsync(_rootIds);
            if (generation != _loadGeneration)
            {
                return;
            }

            RowList.ItemsSource = rows;
            StatusText.Show(rows.Count == 1
                ? "1 prim."
                : $"{rows.Count} prims in {_rootIds.Count} selected object{(_rootIds.Count == 1 ? string.Empty : "s")}.");
            for (var index = 0; index < rows.Count; index++)
            {
                if (selected.Contains(rows[index].ObjectId))
                {
                    RowList.Selection.Select(index);
                }
            }

            if (RowList.SelectedIndex < 0 && rows.Count > 0)
            {
                RowList.SelectedIndex = 0;
            }

            UpdateButtons();
        }

        private void UpdateButtons()
        {
            var rows = SelectedRows();
            var row = rows.Length == 1 ? rows[0] : null;
            EditButton.IsEnabled = rows.Length > 0;
            EditButton.Content = rows.Length > 1 ? "Edit parts" : "Edit part";
            RenameButton.IsEnabled = rows.Length > 0;
            CopyButton.IsEnabled = RowList.ItemCount > 0;
            OwnerButton.IsEnabled = row is { OwnerId: var owner } && owner != Guid.Empty;
            CreatorButton.IsEnabled = row is { CreatorId: var creator } && creator != Guid.Empty;
        }

        /// <summary>In the order of the list, whatever order they were clicked in.</summary>
        private ObjectInspectRow[] SelectedRows()
        {
            return RowList.Selection.SelectedIndexes.Order()
                .Select(index => RowList.Items[index]).OfType<ObjectInspectRow>().ToArray();
        }

        private void OnEditClick(object? sender, RoutedEventArgs e)
        {
            if (SelectedRows() is { Length: > 0 } rows)
            {
                EditPartsRequested?.Invoke(this, rows);
            }
        }

        private async void OnRenameClick(object? sender, RoutedEventArgs e)
        {
            var rows = SelectedRows();
            if (_owner is not { } owner || rows.Length == 0)
            {
                return;
            }

            var label = rows.Length == 1 ? "Name" : $"Name for {rows.Length} parts. # counts them: \"Leaf #\" gives Leaf 1, Leaf 2…";
            if (await new TextPromptWindow("Rename", label, rows[0].Name).ShowDialog<string?>(this) is not { } pattern)
            {
                return;
            }

            RenameButton.IsEnabled = false;
            var result = await owner.RenamePartsAsync(
                rows.Select(static row => row.ObjectId).ToArray(), pattern, new Progress<int>(done => StatusText.Text = $"Renaming part {done + 1} of {rows.Length}…"));
            await LoadAsync();
            StatusText.Show(result);
        }

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            if (Clipboard is not { } clipboard)
            {
                return;
            }

            var lines = RowList.Items.OfType<ObjectInspectRow>().Select(static row => $"{row.LinkNumber}\t{row.Name}").ToArray();
            await clipboard.SetTextAsync(string.Join(Environment.NewLine, lines));
            StatusText.Show($"Copied {lines.Length} line{(lines.Length == 1 ? string.Empty : "s")}.");
        }

        private void OnOwnerClick(object? sender, RoutedEventArgs e)
        {
            if (RowList.SelectedItem is ObjectInspectRow row && row.OwnerId != Guid.Empty)
            {
                _owner?.RequestResidentProfile(row.OwnerId, row.OwnerName);
            }
        }

        private void OnCreatorClick(object? sender, RoutedEventArgs e)
        {
            if (RowList.SelectedItem is ObjectInspectRow row && row.CreatorId != Guid.Empty)
            {
                _owner?.RequestResidentProfile(row.CreatorId, row.CreatorName);
            }
        }

        private void OnRefreshClick(object? sender, RoutedEventArgs e)
        {
            _ = LoadAsync();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
