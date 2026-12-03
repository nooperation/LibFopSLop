using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ImageViewerWindow : Window
    {
        private readonly Action? _viewProfile;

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
            Action? viewProfile = null)
            : this()
        {
            Title = title;
            HeadingText.Text = title;
            DescriptionText.Text = description;
            ImageView.Source = image;
            AutomationProperties.SetName(ImageView, description);
            DimensionsText.Text = $"Dimensions: {image.PixelSize.Width} × {image.PixelSize.Height} pixels.";
            AssetText.Text = assetId == Guid.Empty
                ? "Asset: not reported."
                : $"Asset: {assetId}";
            MetadataText.Text = metadata;
            _viewProfile = viewProfile;
            if (!string.IsNullOrWhiteSpace(profileName) && viewProfile is not null)
            {
                ProfileButton.Content = $"View profile of {profileName}";
                AutomationProperties.SetName(ProfileButton, $"View profile of {profileName}");
                ProfileButton.IsVisible = true;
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
