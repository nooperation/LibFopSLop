using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Uploader information recovered from a picture asset's JPEG2000 comment.</summary>
    public sealed record ImageViewerUploader(Guid AgentId, string? Name, DateTimeOffset? UploadedAt);

    /// <summary>
    /// The result of an asynchronous picture load. A null image shows the error, or says that there is no picture when
    /// <paramref name="HasPicture"/> is false; the metadata shows either way.
    /// </summary>
    public sealed record ImageViewerLoadResult(
        Bitmap? Image,
        Guid AssetId,
        string? Metadata = null,
        string? Error = null,
        ImageViewerUploader? Uploader = null,
        bool MetadataLinks = false,
        bool HasPicture = true,
        string? Heading = null);

    public partial class ImageViewerWindow : Window
    {
        private Action? _viewProfile;
        private Guid _assetId;
        private Guid _itemId;
        private Guid _uploaderId;
        private string _uploaderName = string.Empty;

        public ImageViewerWindow()
        {
            InitializeComponent();
            SetUpZoom();
        }

        /// <summary>Opens a resident profile from the uploader link.</summary>
        public Action<Guid, string>? OpenResidentProfile { get; set; }

        /// <summary>Builds the standard resident context menu for the uploader link.</summary>
        public Func<Guid, string, ContextMenu>? BuildResidentMenu { get; set; }

        public ImageViewerWindow(
            string title,
            string description,
            Bitmap image,
            Guid assetId,
            string metadata,
            string? profileName = null,
            Action? viewProfile = null,
            Guid? itemId = null)
            : this()
        {
            Initialize(title, description, metadata, profileName, viewProfile, itemId);
            ApplyImage(image, assetId);
        }

        /// <summary>
        /// Creates a viewer that displays a loading indicator until <see cref="LoadAsync"/> finishes.
        /// </summary>
        public ImageViewerWindow(
            string title,
            string description,
            string metadata,
            string? profileName = null,
            Action? viewProfile = null,
            Guid? itemId = null)
            : this()
        {
            Initialize(title, description, metadata, profileName, viewProfile, itemId);
            DimensionsText.Text = "Dimensions: loading…";
        }

        /// <summary>Loads the picture while the window is already showing its loading state.</summary>
        public async Task LoadAsync(Func<Task<ImageViewerLoadResult>> loader)
        {
            try
            {
                var result = await loader();
                if (string.IsNullOrWhiteSpace(result.Heading) == false)
                {
                    Title = result.Heading;
                    HeadingText.Text = result.Heading;
                }

                if (string.IsNullOrWhiteSpace(result.Metadata) == false && result.MetadataLinks == true)
                {
                    // Place descriptions: untrusted links like the official expandable text (llexpandabletextbox.cpp:246).
                    LinkText.SetText(MetadataText, result.Metadata);
                }
                else if (string.IsNullOrWhiteSpace(result.Metadata) == false)
                {
                    MetadataText.Text = result.Metadata;
                }

                if (result.HasPicture == false)
                {
                    ShowNoPicture();
                    return;
                }

                if (result.Image is null)
                {
                    ShowLoadError(result.Error ?? "The picture could not be loaded.");
                    return;
                }

                SetUploader(result.Uploader);
                ApplyImage(result.Image, result.AssetId);
            }
            catch (Exception exception)
            {
                ShowLoadError(ErrorText.Describe(exception));
            }
        }

        private void Initialize(
            string title,
            string description,
            string metadata,
            string? profileName,
            Action? viewProfile,
            Guid? itemId)
        {
            Title = title;
            HeadingText.Text = title;
            DescriptionText.Text = description;
            MetadataText.Text = metadata;
            _viewProfile = viewProfile;
            _itemId = itemId ?? Guid.Empty;
            CopyItemButton.IsVisible = _itemId != Guid.Empty;
            if (!string.IsNullOrWhiteSpace(profileName) && viewProfile is not null)
            {
                ProfileButton.Content = $"View profile of {profileName}";
                AutomationProperties.SetName(ProfileButton, $"View profile of {profileName}");
                ProfileButton.IsVisible = true;
            }
        }

        private void ApplyImage(Bitmap image, Guid assetId)
        {
            _assetId = assetId;
            PictureScroll.IsVisible = true;
            LoadingPanel.IsVisible = false;
            ShowPicture(image);
            AutomationProperties.SetName(ImageView, string.IsNullOrWhiteSpace(DescriptionText.Text) ? Title ?? "Picture" : DescriptionText.Text);
            DimensionsText.Text = $"Dimensions: {image.PixelSize.Width} × {image.PixelSize.Height} pixels.";
        }

        private void ShowNoPicture()
        {
            LoadingProgress.IsVisible = false;
            DimensionsText.IsVisible = false;
            LoadingText.Text = "No picture.";
            AutomationProperties.SetName(LoadingPanel, "No picture");
        }

        private void ShowLoadError(string message)
        {
            LoadingProgress.IsVisible = false;
            DimensionsText.IsVisible = false;
            LoadingText.Text = $"Could not load the picture. {message}";
            AutomationProperties.SetName(LoadingPanel, "Picture loading failed");
        }

        /// <summary>Shows uploader and upload-date information recovered from the asset comment.</summary>
        public void SetUploader(ImageViewerUploader? uploader)
        {
            _uploaderId = uploader?.AgentId ?? Guid.Empty;
            _uploaderName = uploader?.Name ?? string.Empty;
            var hasUploader = _uploaderId != Guid.Empty;
            var uploadedAt = uploader?.UploadedAt;
            var hasDate = uploadedAt is not null;
            if (hasUploader == false && hasDate == false)
            {
                UploaderPanel.IsVisible = false;
                return;
            }

            UploaderPrefix.Text = hasUploader ? "Uploaded by " : "Uploaded";
            UploaderLink.Content = hasUploader
                ? string.IsNullOrWhiteSpace(_uploaderName) ? "Unknown resident" : _uploaderName
                : string.Empty;
            UploaderLink.IsVisible = hasUploader;
            AutomationProperties.SetName(
                UploaderLink,
                hasUploader ? $"Uploaded by {UploaderLink.Content}. Open profile." : string.Empty);
            UploadDateText.Text = hasDate
                ? $" on {uploadedAt!.Value.ToLocalTime():g}"
                : string.Empty;
            UploaderPanel.IsVisible = true;
            AutomationProperties.SetName(
                UploaderPanel,
                $"{UploaderPrefix.Text}{UploaderLink.Content}{UploadDateText.Text}");
        }

        private void OnUploaderClick(object? sender, RoutedEventArgs e)
        {
            if (_uploaderId != Guid.Empty)
            {
                OpenResidentProfile?.Invoke(
                    _uploaderId,
                    string.IsNullOrWhiteSpace(_uploaderName) ? "Unknown resident" : _uploaderName);
                e.Handled = true;
            }
        }

        private void OnUploaderContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_uploaderId == Guid.Empty || BuildResidentMenu is null)
            {
                return;
            }

            var name = string.IsNullOrWhiteSpace(_uploaderName) ? "Unknown resident" : _uploaderName;
            var menu = BuildResidentMenu(_uploaderId, name);
            menu.Open(UploaderLink);
            e.Handled = true;
        }

        private async void OnCopyItemIdClick(object? sender, RoutedEventArgs e)
        {
            if (_itemId == Guid.Empty)
            {
                return;
            }

            await CopyAsync(_itemId.ToString("D"), "Item UUID copied to the clipboard.");
        }

        /// <summary>Lets the id of the picture be copied: only for somebody who has it with full permissions, or knows it already.</summary>
        public void OfferAssetId() => CopyAssetButton.IsVisible = _assetId != Guid.Empty;

        private async void OnCopyAssetIdClick(object? sender, RoutedEventArgs e)
        {
            if (_assetId == Guid.Empty)
            {
                return;
            }

            await CopyAsync(_assetId.ToString("D"), "Asset UUID copied to the clipboard.");
        }

        private async Task CopyAsync(string text, string done)
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                return;
            }

            try
            {
                await clipboard.SetTextAsync(text);
                SaveStatus.Show(done);
            }
            catch (Exception exception)
            {
                SaveStatus.Show($"It could not be copied. {ErrorText.Describe(exception)}");
            }
        }

        private void OnProfileClick(object? sender, RoutedEventArgs e)
        {
            _viewProfile?.Invoke();
            Close();
        }

        /// <summary>Adds a button before the standard ones, for example a place profile's Teleport and Show on Map.</summary>
        public void AddAction(string label, Func<Task> action)
        {
            var button = new Button { Content = label, MinWidth = 100 };
            AutomationProperties.SetName(button, label);
            button.Click += async (_, _) =>
            {
                try
                {
                    await action();
                }
                catch (Exception exception)
                {
                    DiagnosticsHub.Record("image-viewer", "Action failed.", new { label, error = ErrorText.Describe(exception) });
                }
            };
            ActionRow.Children.Insert(0, button);
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
