using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class UploadWindow : Window
    {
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
                                Patterns = ["*.jp2", "*.j2k", "*.j2c", "*.ogg", "*.anim"],
                            },
                            FilePickerFileTypes.All,
                        ],
                    });
                    return files.Count == 0 ? null : files[0].TryGetLocalPath();
                },
            };
            DataContext = viewModel;
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
