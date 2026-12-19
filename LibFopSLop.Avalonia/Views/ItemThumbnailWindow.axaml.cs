using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>LLFloaterChangeItemThumbnail for one personal item or folder (floater_change_item_thumbnail.xml).</summary>
    public partial class ItemThumbnailWindow : Window
    {
        private readonly MainViewModel? _owner;

        public ItemThumbnailWindow()
        {
            InitializeComponent();
        }

        public ItemThumbnailWindow(MainViewModel owner, ItemThumbnailViewModel viewModel)
            : this()
        {
            _owner = owner;
            ViewModel = viewModel;
            DataContext = viewModel;
        }

        public ItemThumbnailViewModel? ViewModel { get; }

        private async void OnUploadClick(object? sender, RoutedEventArgs e)
        {
            if (ViewModel is null)
            {
                return;
            }

            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose a thumbnail image",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Images") { Patterns = LocalImageDecoder.Extensions.Select(extension => "*" + extension).ToArray() },
                ],
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            {
                await ViewModel.UploadFileAsync(path);
            }
        }

        /// <summary>The open snapshot window (onUploadSnapshot), for diagnostics.</summary>
        public ThumbnailSnapshotWindow? SnapshotWindow { get; private set; }

        private void OnSnapshotClick(object? sender, RoutedEventArgs e) => OpenSnapshot();

        /// <summary>onUploadSnapshot: one dependent snapshot window per editor.</summary>
        public void OpenSnapshot()
        {
            if (ViewModel is null)
            {
                return;
            }

            if (SnapshotWindow is { } open)
            {
                open.Activate();
                return;
            }

            var window = new ThumbnailSnapshotWindow(
                () => (global::Avalonia.Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow is MainWindow main
                    ? main.Viewport
                    : null,
                ViewModel);
            window.Closed += (_, _) => SnapshotWindow = null;
            SnapshotWindow = window;
            window.Show(this);
        }

        private void OnUseTextureClick(object? sender, RoutedEventArgs e)
        {
            if (ViewModel is null || _owner is null)
            {
                return;
            }

            new InventoryItemPickerWindow(_owner, InventoryPickKind.Texture, assetId => _ = ViewModel.UseTextureAsync(assetId), ViewModel.Name).Show(this);
        }

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            if (ViewModel?.ThumbnailId is { } id && Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(id.ToString());
            }
        }

        private async void OnPasteClick(object? sender, RoutedEventArgs e)
        {
            if (ViewModel is not null && Clipboard is { } clipboard)
            {
                await ViewModel.PasteAsync(await clipboard.TryGetTextAsync());
            }
        }

        private async void OnRemoveClick(object? sender, RoutedEventArgs e)
        {
            if (ViewModel is null)
            {
                return;
            }

            // DeleteThumbnail confirmation.
            var confirm = new ConfirmWindow("Remove thumbnail", "Remove the thumbnail from this item?", "Remove");
            if (await confirm.ShowDialog<bool>(this))
            {
                await ViewModel.RemoveAsync();
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
