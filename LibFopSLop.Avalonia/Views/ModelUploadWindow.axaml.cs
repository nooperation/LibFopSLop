using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views;

public partial class ModelUploadWindow : Window
{
    private IReadOnlyList<ModelPreviewRenderer.Triangle> _triangles = [];
    private Point _dragged;
    private float _yaw = 0.6f;
    private float _pitch = 0.35f;

    public ModelUploadWindow()
    {
        InitializeComponent();
    }

    public ModelUploadWindow(MainViewModel owner)
        : this()
    {
        ViewModel = new ModelUploadViewModel(owner) { BrowseRequested = BrowseAsync };
        ViewModel.PreviewChanged += (_, _) => ShowModel();
        DataContext = ViewModel;
        PreviewArea.SizeChanged += (_, _) => Redraw();
        Opened += async (_, _) => await ViewModel.CheckRightsAsync();
        Closed += (_, _) => ViewModel.Close();
    }

    internal ModelUploadViewModel? ViewModel { get; }

    private async Task<string?> BrowseAsync(string title)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("3D models") { Patterns = ["*.glb", "*.gltf", "*.dae", "*.obj"] }],
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    private void ShowModel()
    {
        _triangles = ViewModel?.Built is { } built ? ModelPreviewRenderer.Triangles(built, ViewModel.ViewIndex, ViewModel.PreviewTextures) : [];
        Redraw();
    }

    private void Redraw()
    {
        // At the window's own units rather than screen pixels: enough to judge a shape by, and quick to turn.
        var width = (int)PreviewArea.Bounds.Width;
        var height = (int)PreviewArea.Bounds.Height;
        if (width < 8 || height < 8)
        {
            return;
        }

        var pixels = ModelPreviewRenderer.Draw(_triangles, ViewModel?.Built?.Size ?? System.Numerics.Vector3.One, _yaw, _pitch, width, height);
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var target = bitmap.Lock())
        {
            for (var row = 0; row < height; row++)
            {
                Marshal.Copy(pixels, row * width * 4, target.Address + (row * target.RowBytes), width * 4);
            }
        }

        var old = PreviewImage.Source as WriteableBitmap;
        PreviewImage.Source = bitmap;
        old?.Dispose();
    }

    private void OnPreviewPressed(object? sender, PointerPressedEventArgs e)
    {
        _dragged = e.GetPosition(PreviewArea);
    }

    private void OnPreviewMoved(object? sender, PointerEventArgs e)
    {
        if (e.GetCurrentPoint(PreviewArea).Properties.IsLeftButtonPressed == false)
        {
            return;
        }

        var position = e.GetPosition(PreviewArea);
        _yaw += (float)(position.X - _dragged.X) * 0.01f;
        _pitch = Math.Clamp(_pitch + ((float)(position.Y - _dragged.Y) * 0.01f), -MathF.PI / 2, MathF.PI / 2);
        _dragged = position;
        Redraw();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
