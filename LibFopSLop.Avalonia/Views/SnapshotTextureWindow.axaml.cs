using Avalonia.Controls;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Saves a snapshot as a texture (llpanelsnapshotinventory.cpp). Closes with what to say about it, or null.</summary>
    public partial class SnapshotTextureWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly WorldViewportCapture? _capture;
        private readonly SnapshotPlace? _place;
        private bool _busy;

        public SnapshotTextureWindow()
        {
            InitializeComponent();
        }

        public SnapshotTextureWindow(MainViewModel owner, WorldViewportCapture capture, SnapshotPlace place)
            : this()
        {
            _owner = owner;
            _capture = capture;
            _place = place;
            NameBox.Text = SnapshotSharing.TextureName(place);
            SizeChoice.ItemsSource = SnapshotSharing.TextureSizes.Select((size, index) =>
            {
                var (width, height) = SnapshotSharing.TextureSize(index, capture.Width, capture.Height);
                return $"{size.Label}, {width} × {height}";
            }).ToArray();
            SizeChoice.SelectedIndex = 0;
            SizeChoice.SelectionChanged += (_, _) => ShowCost();
            SaveButton.Click += async (_, _) => await SaveAsync();
            CancelButton.Click += (_, _) => Close(null);
            Closing += (_, e) => e.Cancel = _busy;
            ShowCost();
        }

        private (int Width, int Height) TextureSize => SnapshotSharing.TextureSize(SizeChoice.SelectedIndex, _capture!.Width, _capture.Height);

        private void ShowCost()
        {
            var (width, height) = TextureSize;
            var cost = _owner!.SnapshotTextureCost(width, height);
            SaveButton.Content = cost is null ? "Save" : $"Save for L${cost:N0}";
            SaveButton.IsEnabled = _busy == false && cost is not null;
            CancelButton.IsEnabled = _busy == false;
            if (cost is null)
            {
                Status.Text = "The grid has not said yet what an upload costs.";
            }
        }

        private async Task SaveAsync()
        {
            if (_busy)
            {
                return;
            }

            _busy = true;
            ShowCost();
            Status.Text = "Uploading…";
            var (width, height) = TextureSize;
            var error = await _owner!.SaveSnapshotToInventoryAsync(_capture!, _place!, NameBox.Text ?? string.Empty, width, height, CutBox.IsChecked == true);
            _busy = false;
            if (error is null)
            {
                Close("Saved to your inventory, in the folder for snapshots.");
                return;
            }

            ShowCost();
            Status.Text = error;
        }
    }
}
