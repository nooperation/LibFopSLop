using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class UploadWindow : Window
    {
        private readonly ClipboardPicture _pasted = new();

        public UploadWindow()
        {
            InitializeComponent();
        }

        public UploadWindow(MainViewModel owner)
            : this()
        {
            var viewModel = new UploadViewModel(owner)
            {
                BrowseRequested = async () =>
                {
                    var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                    {
                        Title = "Choose an asset file",
                        AllowMultiple = false,
                        FileTypeFilter =
                        [
                            new FilePickerFileType("Supported assets")
                            {
                                Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.tga", "*.jp2", "*.j2k", "*.j2c", "*.wav", "*.ogg", "*.anim"],
                            },
                            FilePickerFileTypes.All,
                        ],
                    });
                    return files.Count == 0 ? null : files[0].TryGetLocalPath();
                },
                PasteRequested = () => Clipboard is { } clipboard ? _pasted.TakeAsync(clipboard) : Task.FromResult<string?>(null),
            };
            DataContext = viewModel;
            Closed += (_, _) =>
            {
                viewModel.Dispose();
                _pasted.Dispose();
            };
            // Before the text boxes, which would find no text and do nothing
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control && e.Source is not TextBox { IsReadOnly: false })
                {
                    e.Handled = true;
                    viewModel.PasteCommand.Execute(null);
                }
            }, RoutingStrategies.Tunnel);
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
