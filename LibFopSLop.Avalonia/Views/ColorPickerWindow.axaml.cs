using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LibFopSLop.Avalonia.ViewModels;
using Vector3 = System.Numerics.Vector3;

namespace LibFopSLop.Avalonia.Views;

/// <summary>
/// LLFloaterColorPicker as a dialog: returns true on OK. The hue/saturation image is built once and shared; the luminance
/// strip is a three-stop gradient (black, the colour at luminance 0.5, white), which is exactly hslToRgb at fixed H and S
/// because both of its terms are linear in luminance on each half.
/// </summary>
public partial class ColorPickerWindow : Window
{
    private const int AreaSize = 256;
    private static WriteableBitmap? s_hueSaturationImage;
    private readonly ColorPickerViewModel _viewModel;
    private readonly LinearGradientBrush _stripBrush = new()
    {
        StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
    };

    public ColorPickerWindow()
        : this(new ColorPickerViewModel(1, 1, 1))
    {
    }

    public ColorPickerWindow(ColorPickerViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        HueSaturationImage.Source = s_hueSaturationImage ??= BuildHueSaturationImage();
        _stripBrush.GradientStops.Add(new GradientStop(Colors.Black, 0));
        _stripBrush.GradientStops.Add(new GradientStop(Colors.Gray, 0.5));
        _stripBrush.GradientStops.Add(new GradientStop(Colors.White, 1));
        LuminanceStrip.Background = _stripBrush;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Closed += (_, _) => viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        UpdateMarkers();
    }

    public ColorPickerViewModel ViewModel => _viewModel;

    /// <summary>True once OK closed the picker; closing any other way cancels.</summary>
    public bool Accepted { get; private set; }

    /// <summary>Closes like OK (true) or Cancel (false).</summary>
    public void Close(bool accept)
    {
        Accepted = accept;
        Close();
    }

    /// <summary>
    /// Shows a picker beside <paramref name="parent"/> that hands every change to <paramref name="set"/>: the picked colour
    /// after OK, and the one before after any other way of closing.
    /// </summary>
    public static ColorPickerWindow Open(Window parent, MainViewModel owner, Vector3 before, Action<Vector3> set)
    {
        var picker = new ColorPickerViewModel(before.X, before.Y, before.Z, owner.CustomColorPalette, owner.ColorPickerApplyImmediately);
        picker.ColorChanged += (red, green, blue) => set(new Vector3(red, green, blue));
        picker.CustomPaletteChanged += palette => owner.CustomColorPalette = palette;
        picker.PipetteRequested += () => owner.BeginPipette(material => picker.ApplyPipette(material?.Color));
        picker.PipetteCancelled += owner.CancelPipette;
        var window = new ColorPickerWindow(picker);
        window.Closed += (_, _) =>
        {
            if (picker.IsPipetteActive)
            {
                owner.CancelPipette();
            }

            owner.ColorPickerApplyImmediately = picker.ApplyImmediately;
            set(window.Accepted ? new Vector3(picker.Red, picker.Green, picker.Blue) : before);
        };
        window.Show(parent);
        return window;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ColorPickerViewModel.CurrentColor))
        {
            UpdateMarkers();
        }
    }

    private void UpdateMarkers()
    {
        // The official cross is 16 px centred on (H, S); the marker triangle points at L on the strip's right.
        var x = _viewModel.Hue * AreaSize;
        var y = (1 - _viewModel.Saturation) * AreaSize;
        CrossHorizontal.StartPoint = new Point(x - 8, y);
        CrossHorizontal.EndPoint = new Point(x + 8, y);
        CrossVertical.StartPoint = new Point(x, y - 8);
        CrossVertical.EndPoint = new Point(x, y + 8);
        Canvas.SetTop(LuminanceMarker, 1 + ((1 - _viewModel.Luminance) * AreaSize));
        ColorPickerViewModel.HslToRgb(_viewModel.Hue, _viewModel.Saturation, 0.5f, out var red, out var green, out var blue);
        _stripBrush.GradientStops[1].Color = Color.FromRgb(ToByte(red), ToByte(green), ToByte(blue));
    }

    private void OnAreaPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Pointer.Capture(HueSaturationArea);
        PickArea(e.GetPosition(HueSaturationArea));
        e.Handled = true;
    }

    private void OnAreaPointerMoved(object? sender, PointerEventArgs e)
    {
        if (ReferenceEquals(e.Pointer.Captured, HueSaturationArea))
        {
            PickArea(e.GetPosition(HueSaturationArea));
        }
    }

    private void OnStripPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Pointer.Capture(LuminanceStrip);
        PickStrip(e.GetPosition(LuminanceStrip));
        e.Handled = true;
    }

    private void OnStripPointerMoved(object? sender, PointerEventArgs e)
    {
        if (ReferenceEquals(e.Pointer.Captured, LuminanceStrip))
        {
            PickStrip(e.GetPosition(LuminanceStrip));
        }
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        e.Pointer.Capture(null);
    }

    /// <summary>updateRgbHslFromPoint: x is hue, y saturation (bottom 0), luminance unchanged.</summary>
    private void PickArea(Point point)
    {
        _viewModel.SetHsl((float)Math.Clamp(point.X / AreaSize, 0, 1), (float)Math.Clamp(1 - (point.Y / AreaSize), 0, 1), _viewModel.Luminance);
    }

    private void PickStrip(Point point)
    {
        _viewModel.SetHsl(_viewModel.Hue, _viewModel.Saturation, (float)Math.Clamp(1 - (point.Y / AreaSize), 0, 1));
    }

    private void OnPaletteClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ColorPaletteEntry entry })
        {
            _viewModel.SelectPalette(entry.Index);
        }
    }

    /// <summary>The right button, or the menu key on a swatch.</summary>
    private void OnPaletteContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is Control { DataContext: ColorPaletteEntry entry })
        {
            _viewModel.StorePalette(entry.Index);
            e.Handled = true;
        }
    }

    /// <summary>onCopyColor: the chosen format goes to the clipboard and the combo returns to its prompt.</summary>
    private async void OnCopyFormatChanged(object? sender, SelectionChangedEventArgs e)
    {
        var format = CopyFormatBox.SelectedIndex;
        if (format <= 0)
        {
            return;
        }

        CopyFormatBox.SelectedIndex = 0;
        if (Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(_viewModel.FormatColor(format));
        }
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        // Enter in the box of the hex number comes here with the box still focused, and it gives its text when it loses that
        OkButton.Focus();
        Close(accept: true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(accept: false);

    /// <summary>createUI: hslToRgb(x / 255, y / 255, 0.5) with saturation rising upwards.</summary>
    private static WriteableBitmap BuildHueSaturationImage()
    {
        var bitmap = new WriteableBitmap(new PixelSize(AreaSize, AreaSize), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        var row = new byte[AreaSize * 4];
        using var buffer = bitmap.Lock();
        for (var y = 0; y < AreaSize; y++)
        {
            var saturation = 1f - (y / (float)(AreaSize - 1));
            for (var x = 0; x < AreaSize; x++)
            {
                ColorPickerViewModel.HslToRgb(x / (float)(AreaSize - 1), saturation, 0.5f, out var red, out var green, out var blue);
                row[(x * 4) + 0] = ToByte(blue);
                row[(x * 4) + 1] = ToByte(green);
                row[(x * 4) + 2] = ToByte(red);
                row[(x * 4) + 3] = 255;
            }

            Marshal.Copy(row, 0, buffer.Address + (y * buffer.RowBytes), row.Length);
        }

        return bitmap;
    }

    private static byte ToByte(float value) => (byte)MathF.Round(Math.Clamp(value, 0, 1) * 255);
}
