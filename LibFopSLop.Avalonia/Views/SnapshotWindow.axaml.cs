using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// File > Snapshot (llfloatersnapshot.cpp): renders the 3D view at a chosen size into an offscreen target
    /// (<see cref="WorldViewport.CaptureSnapshotAsync"/>) and saves PNG, JPEG or BMP to disk. Interface overlays and
    /// HUD attachments are left out by default, like RenderUIInSnapshot and RenderHUDInSnapshot. A picture is taken when
    /// the window opens, when what it shows is changed and with Refresh; Save keeps the one that is shown. Encoding runs
    /// off the UI thread. The picture can also become a texture
    /// (<see cref="SnapshotTextureWindow"/>) or an email (<see cref="SnapshotEmailWindow"/>).
    /// </summary>
    public partial class SnapshotWindow : Window
    {
        private const int PanoramaScale = -1;
        private const int TimerSeconds = 10;

        private static readonly (string Label, int Width, int Height, int Scale)[] s_sizes =
        [
            ("Current window", 0, 0, 1),
            ("Twice the window", 0, 0, 2),
            ("1280 × 720", 1280, 720, 0),
            ("1920 × 1080", 1920, 1080, 0),
            ("2560 × 1440", 2560, 1440, 0),
            ("3840 × 2160", 3840, 2160, 0),
            ("7680 × 4320", 7680, 4320, 0),
            ("360°, 4096 × 2048", 4096, 2048, PanoramaScale),
            ("360°, 8192 × 4096", 8192, 4096, PanoramaScale),
            ("Custom", -1, -1, 0),
        ];

        private readonly Func<WorldViewport?>? _viewport;
        private readonly ViewerSettings? _settings;
        private readonly MainViewModel? _owner;
        private WorldViewportCapture? _capture;
        private SnapshotPlace? _place;
        // Set while _capture is a 360° picture
        private double? _compassDegrees;
        private bool _busy;
        // The choices changed while a picture was being taken
        private bool _isStale;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
        private int _secondsLeft;

        public SnapshotWindow()
        {
            InitializeComponent();
        }

        public SnapshotWindow(Func<WorldViewport?> viewport, MainViewModel owner)
            : this()
        {
            var settings = owner.Settings;
            _owner = owner;
            _viewport = viewport;
            _settings = settings;
            SizeChoice.ItemsSource = s_sizes.Select(size => size.Label).ToArray();
            SizeChoice.SelectedIndex = Math.Clamp(settings.SnapshotSize, 0, s_sizes.Length - 1);
            CustomWidth.Value = settings.SnapshotWidth;
            CustomHeight.Value = settings.SnapshotHeight;
            FormatChoice.ItemsSource = new[] { "PNG", "JPEG", "BMP" };
            FormatChoice.SelectedIndex = settings.SnapshotFormat;
            JpegQuality.Value = settings.SnapshotQuality;
            IncludeInterface.IsChecked = settings.SnapshotInterface;
            IncludeHud.IsChecked = settings.SnapshotHud;
            HideAvatars.IsChecked = settings.SnapshotHideAvatars;
            SizeChoice.SelectionChanged += (_, _) =>
            {
                if (IsPanorama)
                {
                    // The only one of the three that can say it is a 360° picture
                    FormatChoice.SelectedIndex = (int)SnapshotFormat.Jpeg;
                }

                UpdateEnabled();
                _ = RecaptureAsync();
            };
            CustomWidth.ValueChanged += (_, _) => _ = RecaptureAsync();
            CustomHeight.ValueChanged += (_, _) => _ = RecaptureAsync();
            IncludeInterface.IsCheckedChanged += (_, _) => _ = RecaptureAsync();
            IncludeHud.IsCheckedChanged += (_, _) => _ = RecaptureAsync();
            HideAvatars.IsCheckedChanged += (_, _) => _ = RecaptureAsync();
            FormatChoice.SelectionChanged += (_, _) => UpdateEnabled();
            _timer.Tick += async (_, _) => await CountDownAsync();
            TimerButton.Click += (_, _) => SetTimer(_timer.IsEnabled ? 0 : TimerSeconds);
            Closed += (_, _) =>
            {
                _timer.Stop();
                Keep();
            };
            FolderButton.Click += async (_, _) => await ChooseFolderAsync();
            ShowFolderButton.Click += async (_, _) => await ShowFolderAsync();
            ShowFolderName();
            RefreshButton.Click += async (_, _) => await RecaptureAsync();
            CopyButton.Click += async (_, _) => await CopyAsync();
            SaveButton.Click += async (_, _) => await SaveAsync();
            InventoryButton.Click += async (_, _) => await ShareAsync((capture, place) => new SnapshotTextureWindow(owner, capture, place));
            EmailButton.Click += async (_, _) => await ShareAsync((capture, place) => new SnapshotEmailWindow(owner, capture, place, (int)JpegQuality.Value));
            Opened += async (_, _) => await RecaptureAsync();
            UpdateEnabled();
        }

        /// <summary>The size of a plain picture for the last choices; a 360° picture becomes one of the window.</summary>
        internal static (int Width, int Height) FlatSize(ViewerSettings settings, WorldViewport viewport)
        {
            var size = s_sizes[Math.Clamp(settings.SnapshotSize, 0, s_sizes.Length - 1)];
            return SizeOf(size.Scale == PanoramaScale ? s_sizes[0] : size, settings.SnapshotWidth, settings.SnapshotHeight, viewport);
        }

        private static (int Width, int Height) SizeOf((string Label, int Width, int Height, int Scale) size, int customWidth, int customHeight, WorldViewport viewport)
        {
            if (size.Scale > 0)
            {
                var scaling = TopLevel.GetTopLevel(viewport)?.RenderScaling ?? 1;
                return ((int)Math.Round(viewport.Bounds.Width * scaling * size.Scale), (int)Math.Round(viewport.Bounds.Height * scaling * size.Scale));
            }

            return size.Width < 0 ? (customWidth, customHeight) : (size.Width, size.Height);
        }

        private void Keep()
        {
            if (_settings is not { } settings)
            {
                return;
            }

            settings.SnapshotSize = SizeChoice.SelectedIndex;
            settings.SnapshotWidth = (int)(CustomWidth.Value ?? 1920);
            settings.SnapshotHeight = (int)(CustomHeight.Value ?? 1080);
            settings.SnapshotFormat = FormatChoice.SelectedIndex;
            settings.SnapshotQuality = (int)JpegQuality.Value;
            settings.SnapshotInterface = IncludeInterface.IsChecked == true;
            settings.SnapshotHud = IncludeHud.IsChecked == true;
            settings.SnapshotHideAvatars = HideAvatars.IsChecked == true;
            settings.Save();
        }

        private void ShowFolderName()
        {
            FolderText.Text = _settings is null ? string.Empty : "To disk: " + SnapshotFiles.Folder(_settings);
            ToolTip.SetTip(FolderText, "Where File > Snapshot to disk (Ctrl+`) saves");
        }

        private async Task ChooseFolderAsync()
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder for snapshots" });
            if (_settings is not null && folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            {
                _settings.SnapshotFolder = path;
                Keep();
                ShowFolderName();
            }
        }

        private async Task ShowFolderAsync()
        {
            try
            {
                await Launcher.LaunchDirectoryInfoAsync(Directory.CreateDirectory(SnapshotFiles.Folder(_settings!)));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Status.Text = exception.Message;
            }
        }

        /// <summary>Starts the self-timer, or stops it with 0.</summary>
        private void SetTimer(int seconds)
        {
            _secondsLeft = seconds;
            _timer.IsEnabled = seconds > 0;
            TimerButton.Content = seconds > 0 ? $"Stop ({seconds})" : $"In {TimerSeconds} seconds";
            Status.Text = seconds > 0 ? $"The picture is taken in {seconds} seconds." : string.Empty;
        }

        private async Task CountDownAsync()
        {
            _secondsLeft--;
            if (_secondsLeft > 0)
            {
                // Only on the button: a screen reader would read a status every second
                TimerButton.Content = $"Stop ({_secondsLeft})";
                return;
            }

            SetTimer(0);
            await RecaptureAsync();
        }

        private bool IsPanorama => s_sizes[Math.Clamp(SizeChoice.SelectedIndex, 0, s_sizes.Length - 1)].Scale == PanoramaScale;

        private void UpdateEnabled()
        {
            IncludeInterface.IsEnabled = IsPanorama == false;
            IncludeHud.IsEnabled = IsPanorama == false;
            var custom = SizeChoice.SelectedIndex == s_sizes.Length - 1;
            CustomWidth.IsEnabled = custom;
            CustomHeight.IsEnabled = custom;
            JpegQuality.IsEnabled = FormatChoice.SelectedIndex == (int)SnapshotFormat.Jpeg;
            RefreshButton.IsEnabled = _busy == false;
            CopyButton.IsEnabled = _busy == false && _capture is not null;
            SaveButton.IsEnabled = _busy == false;
            InventoryButton.IsEnabled = _busy == false && _capture is not null;
            EmailButton.IsEnabled = _busy == false && _capture is not null;
        }

        private (int Width, int Height) RequestedSize(WorldViewport viewport)
        {
            var size = s_sizes[Math.Clamp(SizeChoice.SelectedIndex, 0, s_sizes.Length - 1)];
            return SizeOf(size, (int)(CustomWidth.Value ?? 1920), (int)(CustomHeight.Value ?? 1080), viewport);
        }

        /// <summary>Takes the picture again with the present choices, after the one being taken.</summary>
        private async Task RecaptureAsync()
        {
            _isStale = true;
            if (_busy)
            {
                return;
            }

            while (_isStale && IsVisible)
            {
                await CaptureAsync();
            }
        }

        private async Task<WorldViewportCapture?> CaptureAsync()
        {
            _isStale = false;
            if (_busy)
            {
                return null;
            }

            if (_viewport?.Invoke() is not { } viewport)
            {
                Status.Text = "The 3D view is not open.";
                return null;
            }

            if (viewport.IsEffectivelyVisible == false)
            {
                Status.Text = "The 3D view is not showing. Open the World tab, then press Refresh preview.";
                return null;
            }

            var size = RequestedSize(viewport);
            // A 360° picture is put together outside the GPU
            var isPanorama = IsPanorama;
            var limit = isPanorama ? size.Width : viewport.MaximumSnapshotSize;
            var width = Math.Clamp(size.Width, 16, limit);
            var height = Math.Clamp(size.Height, 16, limit);
            _busy = true;
            UpdateEnabled();
            Status.Text = $"Rendering {width} × {height}…";
            try
            {
                var started = Stopwatch.GetTimestamp();
                var panorama = isPanorama ? await viewport.CapturePanoramaAsync(width, TimeSpan.FromSeconds(60), HideAvatars.IsChecked == true) : null;
                var capture = isPanorama
                    ? panorama?.Image
                    : await viewport.CaptureSnapshotAsync(
                        new WorldSnapshotOptions(width, height, IncludeInterface.IsChecked == true, IncludeHud.IsChecked == true, HideAvatars.IsChecked == true),
                        TimeSpan.FromSeconds(20));
                if (capture is null)
                {
                    Status.Text = "The 3D view did not render a snapshot. Make sure the world is showing.";
                    return null;
                }

                _capture = capture;
                _place = _owner?.DescribeSnapshotPlace();
                _compassDegrees = panorama?.CompassDegrees;
                var preview = await Task.Run(() => SnapshotEncoder.Encode(capture, SnapshotFormat.Jpeg));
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

        /// <summary>Opens a window that sends the shown picture somewhere and says here what came of it.</summary>
        private async Task ShareAsync(Func<WorldViewportCapture, SnapshotPlace, Window> create)
        {
            if (_capture is not { } capture || _place is not { } place)
            {
                return;
            }

            if (_owner is not { IsConnected: true })
            {
                Status.Text = "Sign in to Second Life first.";
                return;
            }

            if (await create(capture, place).ShowDialog<string?>(this) is { } done)
            {
                Status.Text = done;
            }
        }

        private async Task CopyAsync()
        {
            if (_capture is not { } capture || Clipboard is not { } clipboard)
            {
                return;
            }

            try
            {
                using var bitmap = await Task.Run(() => new Bitmap(new MemoryStream(SnapshotEncoder.Encode(capture, SnapshotFormat.Bmp))));
                await clipboard.SetBitmapAsync(bitmap);
                // Hands the pixels to the system now, so the picture outlives this window
                await clipboard.FlushAsync();
                Status.Text = $"Copied {capture.Width} × {capture.Height}.";
                DiagnosticsHub.Record("snapshot", "Snapshot copied.", new { capture.Width, capture.Height });
            }
            catch (Exception exception) when (exception is InvalidOperationException or TimeoutException or System.Runtime.InteropServices.COMException)
            {
                // Another program holds the clipboard
                Status.Text = "Could not copy the snapshot: " + exception.Message;
            }
        }

        private async Task SaveAsync()
        {
            var capture = _capture ?? await CaptureAsync();
            if (capture is null)
            {
                return;
            }

            var format = (SnapshotFormat)Math.Clamp(FormatChoice.SelectedIndex, 0, 2);
            var extension = SnapshotEncoder.Extension(format);
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save snapshot",
                SuggestedFileName = SnapshotFiles.Name(TrueTime.Now.LocalDateTime) + extension,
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
                if (_compassDegrees is { } compass && format == SnapshotFormat.Jpeg)
                {
                    bytes = PanoramaComposer.AddMetadata(bytes, capture.Width, capture.Height, compass);
                }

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
