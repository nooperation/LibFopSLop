using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The result of an asynchronous picture load; a null image reports an error.</summary>
    public sealed record ImageViewerLoadResult(
        Bitmap? Image,
        Guid AssetId,
        string? Metadata = null,
        string? Error = null);

    public partial class ImageViewerWindow : Window
    {
        private Action? _viewProfile;
        private Guid _assetId;
        private Guid _itemId;

        public ImageViewerWindow()
        {
            InitializeComponent();
        }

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
            AssetText.Text = "Asset: loading…";
        }

        /// <summary>Loads the picture while the window is already showing its loading state.</summary>
        public async Task LoadAsync(Func<Task<ImageViewerLoadResult>> loader)
        {
            try
            {
                var result = await loader();
                if (result.Image is null)
                {
                    ShowLoadError(result.Error ?? "The picture could not be loaded.");
                    return;
                }

                if (string.IsNullOrWhiteSpace(result.Metadata) == false)
                {
                    MetadataText.Text = result.Metadata;
                }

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
            CopyAssetButton.IsVisible = assetId != Guid.Empty;
            ImageView.Source = image;
            ImageView.IsVisible = true;
            LoadingPanel.IsVisible = false;
            AutomationProperties.SetName(ImageView, DescriptionText.Text ?? Title ?? "Picture");
            DimensionsText.Text = $"Dimensions: {image.PixelSize.Width} × {image.PixelSize.Height} pixels.";
            AssetText.Text = assetId == Guid.Empty
                ? "Asset: not reported."
                : $"Asset: {assetId}";
        }

        private void ShowLoadError(string message)
        {
            LoadingProgress.IsVisible = false;
            LoadingText.Text = $"Could not load the picture. {message}";
            AutomationProperties.SetName(LoadingPanel, "Picture loading failed");
        }

        private async void OnCopyItemIdClick(object? sender, RoutedEventArgs e)
        {
            if (_itemId == Guid.Empty)
            {
                return;
            }

            await CopyAsync(_itemId.ToString("D"));
        }

        private async void OnCopyAssetIdClick(object? sender, RoutedEventArgs e)
        {
            if (_assetId == Guid.Empty)
            {
                return;
            }

            await CopyAsync(_assetId.ToString("D"));
        }

        private async Task CopyAsync(string text)
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                return;
            }

            try
            {
                await clipboard.SetTextAsync(text);
            }
            catch (Exception)
            {
                // The picture remains usable when the clipboard is unavailable.
            }
        }

        private void OnProfileClick(object? sender, RoutedEventArgs e)
        {
            _viewProfile?.Invoke();
            Close();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
