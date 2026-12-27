using Avalonia.Controls;
using Avalonia.Input;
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
                EditPickDialog = (pickName, pickDescription, pictureId) =>
                    new PickEditorWindow(owner, pickName, pickDescription, pictureId).ShowDialog<PickEditResult?>(this),
            };
            _viewModel.Classifieds.AskAsync = request => new ClassifiedEditorWindow(owner, request).ShowDialog<ClassifiedEditResult?>(this);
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

        private async void OnOfferTeleportClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            var reason = await RequestPrompts.AskReasonAsync(
                this,
                "Offer teleport",
                $"Message to {_viewModel.DisplayName} (optional)",
                "Would you like to teleport to me?");
            if (reason is not null)
            {
                await _viewModel.OfferTeleportAsync(reason);
            }
        }

        private async void OnFriendActionClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            if (_viewModel.IsFriend == true)
            {
                await _viewModel.RemoveFriendAsync();
                return;
            }

            var reason = await RequestPrompts.AskReasonAsync(
                this,
                "Add friend",
                $"Message to {_viewModel.DisplayName} (optional)",
                "Would you like to be friends?");
            if (reason is not null)
            {
                await _viewModel.OfferFriendAsync(reason);
            }
        }

        private void OnPartnerClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { HasPartner: true } viewModel)
            {
                _owner?.RequestResidentProfile(viewModel.PartnerId, viewModel.PartnerName);
            }
        }

        private void OnPartnerContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_owner is null || _viewModel is not { HasPartner: true } viewModel)
            {
                return;
            }

            var menu = ResidentMenu.Build(_owner, this, viewModel.PartnerId, viewModel.PartnerName);
            menu.Open(PartnerLink);
            e.Handled = true;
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

        private void OnGroupContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_owner is { } owner && ResidentMenu.RowOf<ProfileGroupItemViewModel>(GroupList, e) is { } group)
            {
                GroupMenu.Build(owner, this, group.GroupId, group.Name).Open(GroupList);
                e.Handled = true;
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

        private void OnClassifiedImageClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel?.Classifieds is { Picture: { } image } classifieds)
            {
                OpenViewer(classifieds.PictureAlt, string.Empty, image, classifieds.PictureId, string.Empty);
            }
        }

        /// <summary>Brings the classified ads to the front, for a <c>classified/create</c> link.</summary>
        public void ShowClassifieds()
        {
            ClassifiedsTab.IsSelected = true;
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
