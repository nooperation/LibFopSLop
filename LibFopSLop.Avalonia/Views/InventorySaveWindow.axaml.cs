using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class InventorySaveWindow : Window
    {
        private readonly InventorySaveViewModel? _viewModel;

        public InventorySaveWindow()
        {
            InitializeComponent();
        }

        /// <param name="folder">Saves there instead of asking, for the diagnostics.</param>
        public InventorySaveWindow(MainViewModel owner, InventoryTreeNodeViewModel root, string? folder = null)
            : this()
        {
            _viewModel = new InventorySaveViewModel(owner, root)
            {
                FolderRequested = async () => folder
                    ?? (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Where to save" }) is [var chosen] ? chosen.TryGetLocalPath() : null),
            };
            DataContext = _viewModel;
            Closed += (_, _) => _viewModel.Stop();
        }

        private async void OnOpenFolderClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel?.SavedTo is { } path && Directory.Exists(path))
            {
                await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path));
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
