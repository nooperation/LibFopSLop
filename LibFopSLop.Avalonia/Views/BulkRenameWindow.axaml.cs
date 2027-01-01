using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>New names for several inventory rows, shown before anything is changed.</summary>
    public partial class BulkRenameWindow : Window
    {
        private readonly InventoryViewModel? _inventory;
        private readonly CancellationTokenSource _closed = new();
        private readonly List<InventoryTreeNodeViewModel> _nodes = [];
        private readonly int _leftOut;
        private List<BulkRenameRow> _rows = [];
        private bool _isRenaming;

        public BulkRenameWindow()
        {
            InitializeComponent();
        }

        public BulkRenameWindow(InventoryViewModel inventory, IReadOnlyList<InventoryTreeNodeViewModel> rows)
            : this()
        {
            _inventory = inventory;
            _nodes.AddRange(rows.Where(BulkRename.CanRename));
            _leftOut = rows.Count - _nodes.Count;
            foreach (var box in new[] { NewNameBox, FindBox, ReplaceBox, BeforeBox, AfterBox })
            {
                box.TextChanged += (_, _) => ShowPreview();
            }

            NumberBox.ValueChanged += (_, _) => ShowPreview();
            Opened += (_, _) => NewNameBox.Focus();
            Closed += (_, _) => _closed.Cancel();
            ShowPreview();
        }

        private void ShowPreview()
        {
            if (_isRenaming)
            {
                return;
            }

            var rule = new BulkRename(
                NewNameBox.Text ?? string.Empty,
                FindBox.Text ?? string.Empty,
                ReplaceBox.Text ?? string.Empty,
                BeforeBox.Text ?? string.Empty,
                AfterBox.Text ?? string.Empty,
                (int)(NumberBox.Value ?? 1));
            _rows = _nodes.Select((node, index) =>
            {
                var name = rule.Apply(node.Name, index);
                return new BulkRenameRow(node, node.Name, name, name == node.Name ? null : InventoryNames.Problem(name));
            }).ToList();
            PreviewList.ItemsSource = _rows;
            var changed = _rows.Count(static row => row.IsChanged);
            var bad = _rows.Count(static row => row.HasProblem);
            RenameButton.IsEnabled = changed > 0 && bad == 0;
            StatusText.Show((bad > 0 ? $"{(bad == 1 ? "1 new name" : $"{bad:N0} new names")} cannot be used. {_rows.First(static row => row.HasProblem).Problem}" : changed == 0 ? "Nothing changes yet." : $"{changed:N0} of {_rows.Count:N0} get another name.")
                + (_leftOut > 0 ? $" {_leftOut:N0} left out: links, calling cards, system folders and what you may not change keep their names." : string.Empty));
        }

        private async void OnRenameClick(object? sender, RoutedEventArgs e)
        {
            var rows = _rows.Where(static row => row.IsChanged).ToList();
            if (_isRenaming || _inventory is null || rows.Count == 0 || rows.Any(static row => row.HasProblem))
            {
                return;
            }

            _isRenaming = true;
            RenameButton.IsEnabled = false;
            CloseButton.Content = "Stop";
            var (renamed, error) = await _inventory.RenameSeveralAsync(rows, new Progress<int>(done =>
            {
                if (_isRenaming)
                {
                    StatusText.Show($"Renaming, {done:N0} of {rows.Count:N0}…");
                }
            }), _closed.Token);
            _isRenaming = false;
            if (error is null)
            {
                Close();
                return;
            }

            CloseButton.Content = "Close";
            ShowPreview();
            StatusText.Show($"Renamed {renamed:N0} of {rows.Count:N0}. {error}");
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
