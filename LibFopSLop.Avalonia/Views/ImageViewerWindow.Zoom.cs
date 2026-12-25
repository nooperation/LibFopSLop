using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Looking closely at the picture: zoom, proportions (LLPreviewTexture's aspect ratio list), what is behind the
    /// transparent parts, and saving it when its permissions allow that (LLPreviewTexture::canSaveAs).
    /// </summary>
    public partial class ImageViewerWindow
    {
        // From here on somebody wants to see the pixels
        private const double SharpPixelsFrom = 2;

        private static readonly IBrush s_checks = CreateChecks();

        private Bitmap? _picture;
        private Bitmap? _opaquePicture;
        private double? _zoom;
        private string _saveName = string.Empty;
        private Point? _dragFrom;
        private Vector _dragOffset;

        /// <summary>The zoom that is drawn: the chosen one, or what fits.</summary>
        internal double ShownZoom => _zoom ?? FittingZoom();

        internal Size ShownSize => new(PictureFrame.Width, PictureFrame.Height);

        /// <summary>Offers to save the picture to a file and to copy it, for a texture its viewer has every permission of.</summary>
        public void OfferSaving(string name)
        {
            _saveName = name;
            SaveButton.IsVisible = CopyPictureButton.IsVisible = _picture is not null;
        }

        private void ShowPicture(Bitmap picture)
        {
            _picture = picture;
            _opaquePicture?.Dispose();
            _opaquePicture = null;
            ZoomRow.IsVisible = true;
            ApplyBehind();
            LayOutPicture();
        }

        private void SetUpZoom()
        {
            ProportionsBox.ItemsSource = PictureZoom.Proportions;
            ProportionsBox.SelectedIndex = 0;
            BehindBox.SelectedIndex = 0;
            ProportionsBox.SelectionChanged += (_, _) => LayOutPicture();
            BehindBox.SelectionChanged += (_, _) => ApplyBehind();
            PictureScroll.SizeChanged += (_, _) => LayOutPicture();
            PictureScroll.AddHandler(PointerWheelChangedEvent, OnPictureWheel, RoutingStrategies.Tunnel);
            PictureFrame.PointerPressed += OnPicturePressed;
            PictureFrame.PointerMoved += OnPictureMoved;
            PictureFrame.PointerReleased += (_, _) => _dragFrom = null;
            PictureFrame.PointerCaptureLost += (_, _) => _dragFrom = null;
            Closed += (_, _) => _opaquePicture?.Dispose();
        }

        // One pixel of the picture is one of the screen at 100%, whatever Windows' own scale is
        private Size NaturalSize()
        {
            if (_picture is null)
            {
                return default;
            }

            var (width, height) = PictureZoom.NaturalSize(_picture.PixelSize.Width, _picture.PixelSize.Height, PictureZoom.RatioOf(ProportionsBox.SelectedIndex));
            return new Size(width / RenderScaling, height / RenderScaling);
        }

        private double FittingZoom()
        {
            var size = NaturalSize();
            return PictureZoom.Fit(PictureScroll.Bounds.Width, PictureScroll.Bounds.Height, size.Width, size.Height);
        }

        private void LayOutPicture()
        {
            if (_picture is null)
            {
                return;
            }

            var size = NaturalSize();
            var zoom = ShownZoom;
            PictureFrame.Width = Math.Max(1, size.Width * zoom);
            PictureFrame.Height = Math.Max(1, size.Height * zoom);
            RenderOptions.SetBitmapInterpolationMode(ImageView, _zoom >= SharpPixelsFrom ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality);
            var percent = $"{zoom * 100:0}%";
            ZoomText.Text = _zoom is null ? $"{percent} (all of it)" : percent;
            AutomationProperties.SetName(ZoomText, $"Zoom {ZoomText.Text}");
        }

        private void ZoomTo(double? zoom, Point? around = null)
        {
            var before = ShownSize;
            var offset = PictureScroll.Offset;
            var point = around ?? new Point(PictureScroll.Bounds.Width / 2, PictureScroll.Bounds.Height / 2);
            _zoom = zoom is { } wanted ? Math.Clamp(wanted, PictureZoom.Smallest, PictureZoom.Largest) : null;
            LayOutPicture();
            // The new size has to be known before the scroll position can be beyond the old one
            PictureScroll.UpdateLayout();
            var view = PictureScroll.Bounds.Size;
            PictureScroll.Offset = new Vector(
                PictureZoom.OffsetAfter(offset.X, point.X, view.Width, before.Width, PictureFrame.Width),
                PictureZoom.OffsetAfter(offset.Y, point.Y, view.Height, before.Height, PictureFrame.Height));
        }

        private void ApplyBehind()
        {
            if (_picture is null)
            {
                return;
            }

            var isOpaque = BehindBox.SelectedIndex == 4;
            if (isOpaque)
            {
                _opaquePicture ??= WithoutTransparency(_picture);
            }

            ImageView.Source = isOpaque ? _opaquePicture : _picture;
            PictureFrame.Background = BehindBox.SelectedIndex switch
            {
                1 => s_checks,
                2 => Brushes.White,
                3 => Brushes.Black,
                // Something to take hold of for dragging
                _ => Brushes.Transparent,
            };
        }

        private void OnPictureWheel(object? sender, PointerWheelEventArgs e)
        {
            if (_picture is null || e.Delta.Y == 0 || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                return;
            }

            ZoomTo(PictureZoom.Step(ShownZoom, e.Delta.Y > 0), e.GetPosition(PictureScroll));
            e.Handled = true;
        }

        private void OnPicturePressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed == false)
            {
                return;
            }

            if (e.ClickCount == 2)
            {
                ZoomTo(_zoom is null ? 1 : null, e.GetPosition(PictureScroll));
                e.Handled = true;
                return;
            }

            _dragFrom = e.GetPosition(PictureScroll);
            _dragOffset = PictureScroll.Offset;
        }

        private void OnPictureMoved(object? sender, PointerEventArgs e)
        {
            if (_dragFrom is { } from)
            {
                PictureScroll.Offset = _dragOffset - (e.GetPosition(PictureScroll) - from);
            }
        }

        /// <inheritdoc />
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || _picture is null || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Control or KeyModifiers.Shift))
            {
                return;
            }

            e.Handled = true;
            switch (e.Key)
            {
                case Key.Add or Key.OemPlus:
                    ZoomTo(PictureZoom.Step(ShownZoom, isLarger: true));
                    break;
                case Key.Subtract or Key.OemMinus:
                    ZoomTo(PictureZoom.Step(ShownZoom, isLarger: false));
                    break;
                case Key.D0 or Key.NumPad0:
                    ZoomTo(null);
                    break;
                case Key.D1 or Key.NumPad1:
                    ZoomTo(1);
                    break;
                default:
                    e.Handled = false;
                    break;
            }
        }

        private void OnZoomClick(object? sender, RoutedEventArgs e)
        {
            switch ((sender as Button)?.Tag)
            {
                case "in":
                    ZoomTo(PictureZoom.Step(ShownZoom, isLarger: true));
                    break;
                case "out":
                    ZoomTo(PictureZoom.Step(ShownZoom, isLarger: false));
                    break;
                case "full":
                    ZoomTo(1);
                    break;
                default:
                    ZoomTo(null);
                    break;
            }
        }

        private async void OnSaveClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save picture",
                    SuggestedFileName = ViewModels.InventoryViewModel.TextureSaveNames([_saveName])[0],
                    DefaultExtension = "png",
                    FileTypeChoices = [new FilePickerFileType("PNG image") { Patterns = ["*.png"] }],
                });
                if (file is not null)
                {
                    await using var stream = await file.OpenWriteAsync();
                    SavePicture(stream);
                    SaveStatus.Text = $"Saved as {file.Name}.";
                }
            }
            catch (Exception exception)
            {
                SaveStatus.Text = $"The picture was not saved. {ErrorText.Describe(exception)}";
            }
        }

        /// <summary>The picture as it was uploaded, not as it is shown.</summary>
        internal void SavePicture(Stream stream)
        {
            if (stream.CanSeek)
            {
                stream.SetLength(0);
            }

            _picture?.Save(stream, PngBitmapEncoderOptions.Default);
        }

        private async void OnCopyPictureClick(object? sender, RoutedEventArgs e)
        {
            if (_picture is not { } picture || Clipboard is not { } clipboard)
            {
                return;
            }

            try
            {
                await global::Avalonia.Input.Platform.ClipboardExtensions.SetBitmapAsync(clipboard, picture);
                SaveStatus.Text = "Copied.";
            }
            catch (Exception exception)
            {
                SaveStatus.Text = $"The picture was not copied. {ErrorText.Describe(exception)}";
            }
        }

        /// <summary>The colours under the transparent parts too; many textures keep their glow or their shine in the transparency.</summary>
        internal static Bitmap WithoutTransparency(Bitmap picture)
        {
            var size = picture.PixelSize;
            var row = size.Width * 4;
            var pixels = new byte[row * size.Height];
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                picture.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), pixels.Length, row);
                for (var index = 3; index < pixels.Length; index += 4)
                {
                    pixels[index] = byte.MaxValue;
                }

                return new Bitmap(picture.Format ?? PixelFormat.Rgba8888, AlphaFormat.Opaque, handle.AddrOfPinnedObject(), size, new Vector(96, 96), row);
            }
            finally
            {
                handle.Free();
            }
        }

        private static IBrush CreateChecks()
        {
            const double cell = 8;
            var light = new GeometryDrawing { Brush = Brushes.White, Geometry = new RectangleGeometry(new Rect(0, 0, cell * 2, cell * 2)) };
            var dark = new GeometryDrawing
            {
                Brush = new SolidColorBrush(Color.Parse("#C4C4C4")),
                Geometry = new GeometryGroup
                {
                    Children = [new RectangleGeometry(new Rect(0, 0, cell, cell)), new RectangleGeometry(new Rect(cell, cell, cell, cell))],
                },
            };
            return new DrawingBrush(new DrawingGroup { Children = [light, dark] })
            {
                TileMode = TileMode.Tile,
                DestinationRect = new RelativeRect(0, 0, cell * 2, cell * 2, RelativeUnit.Absolute),
            };
        }
    }
}
