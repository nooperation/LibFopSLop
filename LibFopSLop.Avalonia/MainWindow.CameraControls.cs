using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia;

/// <summary>The camera controls window.</summary>
public partial class MainWindow
{
    private CameraControlsWindow? _cameraControls;
    private WorldCameraInput _cameraControlsInput;

    private void OnCameraControlsClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_cameraControls is not null)
        {
            _cameraControls.Activate();
            return;
        }

        var window = new CameraControlsWindow(_viewModel);
        _cameraControls = window;
        window.InputChanged += (_, input) =>
        {
            _cameraControlsInput = input;
            ApplyWorldCameraInput();
        };
        window.Closed += (_, _) => _cameraControls = null;
        window.Show(this);
    }
}
