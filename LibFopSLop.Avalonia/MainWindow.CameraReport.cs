using Avalonia.Controls;
using Avalonia.Threading;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia;

/// <summary>Has the size and view angle of the world view told to the simulator (<see cref="CameraReporter"/>).</summary>
public sealed partial class MainWindow
{
    private readonly CameraReporter _cameraReporter = new();

    private void StartCameraReports()
    {
        var timer = new DispatcherTimer(CameraReporter.Interval, DispatcherPriority.Background, (_, _) =>
        {
            if (WindowState != WindowState.Minimized && WorldViewport.IsEffectivelyVisible)
            {
                _ = _cameraReporter.ReportAsync(_viewModel, WorldViewport.Bounds.Size * RenderScaling);
            }
        });
        timer.Start();
        Closed += (_, _) => timer.Stop();
    }
}
