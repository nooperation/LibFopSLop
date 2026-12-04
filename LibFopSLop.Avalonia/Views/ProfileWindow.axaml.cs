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
                    string.Empty,
                    image,
                    viewModel.AvatarImageAssetId,
                    string.Empty);
            }
        }

        private void OnFirstLifeImageClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { FirstLifeImage: { } image } viewModel)
            {
                OpenViewer(
                    "First Life picture",
                    string.Empty,
                    image,
                    viewModel.FirstLifeImageAssetId,
                    string.Empty);
            }
        }

        private void OnGroupImageClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { SelectedGroupImage: { } image } viewModel)
            {
                OpenViewer(
                    $"Group picture — {viewModel.SelectedGroupName}",
                    string.Empty,
                    image,
                    viewModel.SelectedGroupImageAssetId,
                    string.Empty,
                    offerProfile: false);
            }
        }

        private void OnPickImageClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { PickSnapshot: { } image } viewModel)
            {
                OpenViewer(
                    $"Pick picture — {viewModel.SelectedPickName}",
                    string.Empty,
                    image,
                    viewModel.PickSnapshotAssetId,
                    string.Empty);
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
            var viewer = new ImageViewerWindow(
                title,
                description,
                image,
                assetId,
                metadata,
                offerProfile ? name : null,
                offerProfile ? () => _owner.RequestResidentProfile(agentId, name) : null)
            {
                OpenResidentProfile = _owner.RequestResidentProfile,
                BuildResidentMenu = (id, residentName) => ResidentMenu.Build(_owner, this, id, residentName),
            };
            viewer.Show(this);
            _ = ApplyUploaderAsync(viewer, assetId);
        }

        private async Task ApplyUploaderAsync(ImageViewerWindow viewer, Guid assetId)
        {
            if (assetId == Guid.Empty || _owner?.Client is not { } client)
            {
                return;
            }

            try
            {
                var comment = await _owner.Textures
                    .GetCommentAsync(client, assetId, _owner.SessionToken)
                    .ConfigureAwait(true);
                if (comment is null)
                {
                    return;
                }

                string? uploaderName = null;
                if (comment.UploaderId != Guid.Empty)
                {
                    var names = await _owner
                        .ResolveResidentNamesAsync([comment.UploaderId], _owner.SessionToken)
                        .ConfigureAwait(true);
                    uploaderName = names.GetValueOrDefault(comment.UploaderId);
                }

                viewer.SetUploader(new ImageViewerUploader(comment.UploaderId, uploaderName, comment.UploadedAt));
            }
            catch (Exception)
            {
                // The picture remains usable when the asset comment cannot be read.
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
