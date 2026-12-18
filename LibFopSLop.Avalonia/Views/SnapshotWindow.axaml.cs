using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// File > Snapshot (llfloatersnapshot.cpp): renders the 3D view at a chosen size into an offscreen target
    /// (<see cref="WorldViewport.CaptureSnapshotAsync"/>) and saves PNG, JPEG or BMP to disk. Interface overlays and
    /// HUD attachments are left out by default, like RenderUIInSnapshot and RenderHUDInSnapshot. Nothing renders
    /// until Refresh or Save is pressed; encoding runs off the UI thread. Saving to inventory or the profile feed
    /// (L$ upload, public post) is not offered.
    /// </summary>
    public partial class SnapshotWindow : Window
    {
        private static readonly (string Label, int Width, int Height, int Scale)[] s_sizes =
        [
            ("Current window", 0, 0, 1),
            ("Twice the window", 0, 0, 2),
            ("1280 × 720", 1280, 720, 0),
            ("1920 × 1080", 1920, 1080, 0),
            ("2560 × 1440", 2560, 1440, 0),
            ("3840 × 2160", 3840, 2160, 0),
            ("7680 × 4320", 7680, 4320, 0),
            ("Custom", -1, -1, 0),
        ];

        private readonly Func<WorldViewport?>? _viewport;
        private WorldViewportCapture? _capture;
        private bool _busy;

        public SnapshotWindow()
        {
            InitializeComponent();
        }

        public SnapshotWindow(Func<WorldViewport?> viewport)
            : this()
        {
            _viewport = viewport;
            SizeChoice.ItemsSource = s_sizes.Select(size => size.Label).ToArray();
            SizeChoice.SelectedIndex = 0;
            FormatChoice.ItemsSource = new[] { "PNG", "JPEG", "BMP" };
            FormatChoice.SelectedIndex = 0;
            SizeChoice.SelectionChanged += (_, _) => UpdateEnabled();
            FormatChoice.SelectionChanged += (_, _) => UpdateEnabled();
            RefreshButton.Click += async (_, _) => await CaptureAsync();
            SaveButton.Click += async (_, _) => await SaveAsync();
            Opened += async (_, _) => await CaptureAsync();
            UpdateEnabled();
        }

        private void UpdateEnabled()
        {
            var custom = SizeChoice.SelectedIndex == s_sizes.Length - 1;
            CustomWidth.IsEnabled = custom;
            CustomHeight.IsEnabled = custom;
            JpegQuality.IsEnabled = FormatChoice.SelectedIndex == (int)SnapshotFormat.Jpeg;
            RefreshButton.IsEnabled = _busy == false;
            SaveButton.IsEnabled = _busy == false;
        }

        private (int Width, int Height)? RequestedSize(WorldViewport viewport)
        {
            var size = s_sizes[Math.Clamp(SizeChoice.SelectedIndex, 0, s_sizes.Length - 1)];
            if (size.Scale > 0)
            {
                var scaling = TopLevel.GetTopLevel(viewport)?.RenderScaling ?? 1;
                return ((int)Math.Round(viewport.Bounds.Width * scaling * size.Scale), (int)Math.Round(viewport.Bounds.Height * scaling * size.Scale));
            }

            if (size.Width < 0)
            {
                return ((int)(CustomWidth.Value ?? 1920), (int)(CustomHeight.Value ?? 1080));
            }

            return (size.Width, size.Height);
        }

        private async Task<WorldViewportCapture?> CaptureAsync()
        {
            if (_busy || _viewport?.Invoke() is not { } viewport)
            {
                Status.Text = "The 3D view is not open.";
                return null;
            }

            if (RequestedSize(viewport) is not { } size)
            {
                return null;
            }

            var limit = viewport.MaximumSnapshotSize;
            var width = Math.Clamp(size.Width, 16, limit);
            var height = Math.Clamp(size.Height, 16, limit);
            _busy = true;
            UpdateEnabled();
            Status.Text = $"Rendering {width} × {height}…";
            try
            {
                var started = Stopwatch.GetTimestamp();
                var capture = await viewport.CaptureSnapshotAsync(
                    new WorldSnapshotOptions(width, height, IncludeInterface.IsChecked == true, IncludeHud.IsChecked == true),
                    TimeSpan.FromSeconds(20));
                if (capture is null)
                {
                    Status.Text = "The 3D view did not render a snapshot. Make sure the world is showing.";
                    return null;
                }

                _capture = capture;
                var preview = await Task.Run(() => SnapshotEncoder.Encode(capture, SnapshotFormat.Png));
                using (var stream = new MemoryStream(preview))
                {
                    var previous = Preview.Source as IDisposable;
                    Preview.Source = Bitmap.DecodeToWidth(stream, Math.Min(capture.Width, 640));
                    previous?.Dispose();
                }

                var clamped = width != size.Width || height != size.Height
                    ? $" (limited to {limit} pixels a side)"
                    : string.Empty;
                Status.Text = $"Snapshot {capture.Width} × {capture.Height}{clamped}, {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms.";
                DiagnosticsHub.Record("snapshot", "Snapshot rendered.", new { width = capture.Width, height = capture.Height, ui = IncludeInterface.IsChecked == true, hud = IncludeHud.IsChecked == true });
                return capture;
            }
            catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException)
            {
                Status.Text = exception.Message;
                return null;
            }
            finally
            {
                _busy = false;
                UpdateEnabled();
            }
        }

        private async Task SaveAsync()
        {
            var capture = await CaptureAsync() ?? _capture;
            if (capture is null)
            {
                return;
            }

            var format = (SnapshotFormat)Math.Clamp(FormatChoice.SelectedIndex, 0, 2);
            var extension = SnapshotEncoder.Extension(format);
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save snapshot",
                SuggestedFileName = $"Snapshot_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}{extension}",
                DefaultExtension = extension.TrimStart('.'),
                FileTypeChoices = [new FilePickerFileType(format.ToString().ToUpperInvariant() + " image") { Patterns = ["*" + extension] }],
            });
            if (file is null)
            {
                return;
            }

            var quality = (int)JpegQuality.Value;
            try
            {
                var bytes = await Task.Run(() => SnapshotEncoder.Encode(capture, format, quality));
                await using var stream = await file.OpenWriteAsync();
                stream.SetLength(0);
                await stream.WriteAsync(bytes);
                Status.Text = $"Saved {file.Name} ({bytes.Length / 1024} KB).";
                DiagnosticsHub.Record("snapshot", "Snapshot saved.", new { format = format.ToString(), bytes = bytes.Length, capture.Width, capture.Height });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Status.Text = "Could not save the snapshot: " + exception.Message;
            }
        }
    }
}
