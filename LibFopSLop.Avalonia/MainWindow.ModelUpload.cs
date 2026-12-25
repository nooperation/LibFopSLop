using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia;

/// <summary>File, Upload mesh model.</summary>
public partial class MainWindow
{
    private ModelUploadWindow? _modelUploadWindow;

    private void OnModelUploadClick(object? sender, RoutedEventArgs e)
    {
        ShowModelUploadWindow();
    }

    internal ModelUploadWindow? ShowModelUploadWindow()
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (_modelUploadWindow is not null)
        {
            _modelUploadWindow.Activate();
            return _modelUploadWindow;
        }

        var window = new ModelUploadWindow(_viewModel);
        _modelUploadWindow = window;
        window.Closed += (_, _) => _modelUploadWindow = null;
        window.Show(this);
        return window;
    }
}
