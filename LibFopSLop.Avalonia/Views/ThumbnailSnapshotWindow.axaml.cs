using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// LLFloaterSimpleSnapshot (floater_simple_snapshot.xml): a 256 x 256 render of the current view without UI or HUD
    /// (setAllowRenderUI(false), mKeepAspectRatio false), refreshed on demand and uploaded as the thumbnail on Save.
    /// </summary>
    public partial class ThumbnailSnapshotWindow : Window
    {
        /// <summary>THUMBNAIL_SNAPSHOT_DIM_MAX (llfloatersimplesnapshot.cpp:46).</summary>
        public const int SnapshotSide = ThumbnailImageEncoding.MaximumDimension;

        private readonly Func<WorldViewport?>? _viewport;
        private readonly ItemThumbnailViewModel? _thumbnail;
        private WorldViewportCapture? _capture;
        private bool _busy;
        private Task<bool>? _captureInFlight;

        public ThumbnailSnapshotWindow()
        {
            InitializeComponent();
        }

        public ThumbnailSnapshotWindow(Func<WorldViewport?> viewport, ItemThumbnailViewModel thumbnail)
            : this()
        {
            _viewport = viewport;
            _thumbnail = thumbnail;
            RefreshButton.Click += async (_, _) => await CaptureAsync();
            SaveButton.Click += async (_, _) => await SaveAsync();
            Opened += async (_, _) => await CaptureAsync();
            UpdateEnabled();
        }

        public bool HasCapture => _capture is not null;

        /// <summary>Renders a new 256 x 256 snapshot; a request while one renders joins it.</summary>
        public Task<bool> CaptureAsync()
        {
            if (_captureInFlight is { IsCompleted: false } running)
            {
                return running;
            }

            if (_busy)
            {
                return Task.FromResult(false);
            }

            _captureInFlight = CaptureCoreAsync();
            return _captureInFlight;
        }

        private async Task<bool> CaptureCoreAsync()
        {
            if (_viewport?.Invoke() is not { } viewport)
            {
                Status.Text = "The 3D view is not available.";
                return false;
            }

            _busy = true;
            UpdateEnabled();
            Status.Text = "Rendering…";
            try
            {
                var capture = await viewport.CaptureSnapshotAsync(new WorldSnapshotOptions(SnapshotSide, SnapshotSide), TimeSpan.FromSeconds(20));
                if (capture is null)
                {
                    Status.Text = "The 3D view did not render a snapshot. Make sure the world is showing.";
                    return false;
                }

                _capture = capture;
                var png = await Task.Run(() => SnapshotEncoder.Encode(capture, SnapshotFormat.Png));
                using (var stream = new MemoryStream(png))
                {
                    var previous = Preview.Source as IDisposable;
                    Preview.Source = new Bitmap(stream);
                    previous?.Dispose();
                }

                Status.Text = string.Empty;
                return true;
            }
            catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException)
            {
                Status.Text = exception.Message;
                return false;
            }
            finally
            {
                _busy = false;
                UpdateEnabled();
            }
        }

        public async Task<bool> SaveAsync()
        {
            if (_busy || _capture is not { } capture || _thumbnail is null)
            {
                return false;
            }

            _busy = true;
            UpdateEnabled();
            Status.Text = "Uploading…";
            try
            {
                var uploaded = await _thumbnail.UploadSnapshotAsync(capture.Width, capture.Height, capture.RgbaPixelsBottomUp);
                Status.Text = uploaded ? string.Empty : _thumbnail.Status;
                if (uploaded)
                {
                    Close();
                }

                return uploaded;
            }
            finally
            {
                _busy = false;
                UpdateEnabled();
            }
        }

        private void UpdateEnabled()
        {
            RefreshButton.IsEnabled = _busy == false;
            SaveButton.IsEnabled = _busy == false && _capture is not null;
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
    }
}
