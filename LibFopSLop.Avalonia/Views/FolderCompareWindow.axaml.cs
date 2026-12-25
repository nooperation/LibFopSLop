using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record FolderCompareRow(FolderComparisonRow Found)
    {
        public Guid ItemId => Found.Item.Item.Id;

        public string Name => Found.Item.Item.Name;

        public string Type => InventoryText.AssetKind(Found.Item.Item.AssetType, Found.Item.Item.InventoryType);

        public string Place
        {
            get
            {
                var places = Found.Other is { } other && other.Path != Found.Item.Path
                    ? $"in {PathOr(Found.Item.Path)} and in {PathOr(other.Path)}"
                    : Found.Item.Path.Length > 0 ? $"in {Found.Item.Path}" : string.Empty;
                var doubt = Found.Kind == FolderDifference.Both && Found.IsCertain == false ? "looks the same, the content is not known" : string.Empty;
                return string.Join("; ", new[] { places, doubt }.Where(static part => part.Length > 0));
            }
        }

        public bool HasPlace => Place.Length > 0;

        public override string ToString() => $"{Name}, {Type}{(HasPlace ? $", {Place}" : string.Empty)}";

        private static string PathOr(string path) => path.Length == 0 ? "the folder itself" : path;
    }

    /// <summary>What only one of two inventory folders has, and what both have.</summary>
    public partial class FolderCompareWindow : Window
    {
        private readonly InventoryViewModel? _inventory;
        private readonly InventoryTreeNodeViewModel? _first;
        private readonly InventoryTreeNodeViewModel? _second;
        private readonly CancellationTokenSource _closed = new();
        private IReadOnlyList<FolderComparisonRow> _rows = [];
        private bool _isReading;

        public FolderCompareWindow()
        {
            InitializeComponent();
        }

        public FolderCompareWindow(InventoryViewModel inventory, InventoryTreeNodeViewModel first, InventoryTreeNodeViewModel second)
            : this()
        {
            _inventory = inventory;
            _first = first;
            _second = second;
            KindBox.SelectionChanged += (_, _) => ShowRows();
            ItemList.SelectionChanged += (_, _) => ShowButton.IsEnabled = ItemList.SelectedItem is not null;
            ItemList.DoubleTapped += (_, _) => ShowSelected();
            ItemList.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    ShowSelected();
                }
            };
            Opened += (_, _) => _ = CompareAsync();
            Closed += (_, _) => _closed.Cancel();
        }

        /// <summary>Asks for an item to be shown in the inventory window.</summary>
        public event Action<Guid>? ShowItemRequested;

        private async Task CompareAsync()
        {
            if (_isReading || _inventory is null || _first is null || _second is null)
            {
                return;
            }

            _isReading = true;
            StatusText.Text = "Reading the folders…";
            try
            {
                var (first, firstUnread) = await _inventory.ReadForComparisonAsync(_first, _closed.Token);
                var (second, secondUnread) = await _inventory.ReadForComparisonAsync(_second, _closed.Token);
                _rows = FolderComparison.Compare(first, second);
                FirstText.Text = $"First: {_first.PathText} ({Counted(first.Count)})";
                SecondText.Text = $"Second: {_second.PathText} ({Counted(second.Count)})";
                var chosen = KindBox.SelectedIndex;
                KindBox.ItemsSource = new[]
                {
                    $"Only in the first ({Count(FolderDifference.OnlyFirst)})",
                    $"Only in the second ({Count(FolderDifference.OnlySecond)})",
                    $"Same name, other content ({Count(FolderDifference.OtherContent)})",
                    $"In both ({Count(FolderDifference.Both)})",
                };
                // First what differs
                KindBox.SelectedIndex = chosen >= 0 ? chosen : _rows.Count > 0 ? (int)_rows[0].Kind : 0;
                ShowRows();
                var unread = firstUnread + secondUnread;
                StatusText.Text = unread > 0
                    ? $"{(unread == 1 ? "1 folder" : $"{unread:N0} folders")} could not be read, so the lists are not complete."
                    : _rows.All(static row => row.Kind == FolderDifference.Both) ? "Both have the same things." : "Folders inside count too. Links count as what they lead to.";
                DiagnosticsHub.Record("folder-compare", "Folders compared.", new
                {
                    first = first.Count,
                    second = second.Count,
                    onlyFirst = Count(FolderDifference.OnlyFirst),
                    onlySecond = Count(FolderDifference.OnlySecond),
                    otherContent = Count(FolderDifference.OtherContent),
                    both = Count(FolderDifference.Both),
                    unread,
                });
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                _isReading = false;
            }
        }

        private int Count(FolderDifference kind) => _rows.Count(row => row.Kind == kind);

        private static string Counted(int items) => items == 1 ? "1 item" : $"{items:N0} items";

        private void ShowRows()
        {
            var kind = (FolderDifference)Math.Max(0, KindBox.SelectedIndex);
            var rows = _rows.Where(row => row.Kind == kind).Select(static row => new FolderCompareRow(row)).ToArray();
            ItemList.ItemsSource = rows;
            CopyButton.IsEnabled = rows.Length > 0;
        }

        private void ShowSelected()
        {
            if (ItemList.SelectedItem is FolderCompareRow row)
            {
                ShowItemRequested?.Invoke(row.ItemId);
            }
        }

        private void OnShowClick(object? sender, RoutedEventArgs e) => ShowSelected();

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            if (Clipboard is { } clipboard && ItemList.ItemsSource is IEnumerable<FolderCompareRow> rows)
            {
                await clipboard.SetTextAsync(string.Join(Environment.NewLine, rows));
                StatusText.Text = "The list was copied to the clipboard.";
            }
        }

        private void OnAgainClick(object? sender, RoutedEventArgs e) => _ = CompareAsync();

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
