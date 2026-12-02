using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ProfileWindow : Window
    {
        private readonly ProfileViewModel? _viewModel;

        public ProfileWindow()
        {
            InitializeComponent();
        }

        public ProfileWindow(MainViewModel owner, Guid agentId, string name)
            : this()
        {
            _viewModel = new ProfileViewModel(owner, agentId, name)
            {
                PickProfileImageBytesAsync = PickImageBytesAsync,
                EditPickDialog = async (pickName, pickDescription) =>
                    await new PickEditorWindow(pickName ?? string.Empty, pickDescription ?? string.Empty)
                        .ShowDialog<PickEditResult?>(this),
            };
            DataContext = _viewModel;
            Opened += (_, _) =>
            {
                if (_viewModel.LoadCommand.CanExecute(null))
                {
                    _viewModel.LoadCommand.Execute(null);
                }
            };
            Closed += (_, _) => _viewModel.Detach();
        }

        private async Task<byte[]?> PickImageBytesAsync(ProfileImageKind kind)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = kind == ProfileImageKind.SecondLife
                    ? "Choose a profile picture"
                    : "Choose a first life picture",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    FilePickerFileTypes.ImageAll,
                    new FilePickerFileType("JPEG 2000") { Patterns = ["*.jp2", "*.j2k", "*.jpf", "*.jpx"] },
                ],
            });
            if (files.Count == 0)
            {
                return null;
            }

            await using var stream = await files[0].OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            return memory.ToArray();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
