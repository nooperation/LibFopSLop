using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ProfileWindow : Window
    {
        private readonly ProfileViewModel? _viewModel;
        private readonly MainViewModel? _owner;

        public ProfileWindow()
        {
            InitializeComponent();
        }

        public ProfileWindow(MainViewModel owner, Guid agentId, string name)
            : this()
        {
            _owner = owner;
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

        private void OnAvatarImageClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { AvatarImage: { } image } viewModel)
            {
                OpenViewer(
                    "Profile picture",
                    viewModel.AvatarImageAlt,
                    image,
                    viewModel.AvatarImageAssetId,
                    $"Profile picture for {viewModel.DisplayName}. Uploader and upload date are not reported by the profile service.");
            }
        }

        private void OnFirstLifeImageClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { FirstLifeImage: { } image } viewModel)
            {
                OpenViewer(
                    "First Life picture",
                    viewModel.FirstLifeImageAlt,
                    image,
                    viewModel.FirstLifeImageAssetId,
                    $"First Life picture for {viewModel.DisplayName}. Uploader and upload date are not reported by the profile service.");
            }
        }

        private void OnGroupImageClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { SelectedGroupImage: { } image } viewModel)
            {
                OpenViewer(
                    $"Group picture — {viewModel.SelectedGroupName}",
                    viewModel.SelectedGroupImageAlt,
                    image,
                    viewModel.SelectedGroupImageAssetId,
                    $"Group picture for {viewModel.SelectedGroupName}, shown on the profile of {viewModel.DisplayName}. Uploader and upload date are not reported.",
                    offerProfile: false);
            }
        }

        private void OnPickImageClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { PickSnapshot: { } image } viewModel)
            {
                OpenViewer(
                    $"Pick picture — {viewModel.SelectedPickName}",
                    viewModel.PickSnapshotAlt,
                    image,
                    viewModel.PickSnapshotAssetId,
                    $"Pick picture for {viewModel.SelectedPickName}, shown on the profile of {viewModel.DisplayName}. Uploader and upload date are not reported.");
            }
        }

        private void OpenViewer(
            string title,
            string description,
            Bitmap image,
            Guid assetId,
            string metadata,
            bool offerProfile = true)
        {
            if (_owner is null || _viewModel is null)
            {
                return;
            }

            var agentId = _viewModel.AgentId;
            var name = _viewModel.DisplayName;
            new ImageViewerWindow(
                title,
                description,
                image,
                assetId,
                metadata,
                offerProfile ? name : null,
                offerProfile ? () => _owner.RequestResidentProfile(agentId, name) : null).Show(this);
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
