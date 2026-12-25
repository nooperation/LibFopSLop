using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia;

/// <summary>
/// Tells the simulator the view angle and the size of the world view, which scripts read with llGetCameraFOV and
/// llGetCameraAspect (LLViewerCamera::setView, LLViewerWindow::sendShapeToSim). The official viewer sends every step of a
/// zoom; here a change waits for the next look.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly TimeSpan s_cameraReportInterval = TimeSpan.FromMilliseconds(250);
    private CameraReport? _cameraReport;
    private object? _cameraReportClient;
    private bool _isReportingCamera;

    private void StartCameraReports()
    {
        var timer = new DispatcherTimer(s_cameraReportInterval, DispatcherPriority.Background, (_, _) => _ = ReportCameraAsync());
        timer.Start();
        Closed += (_, _) => timer.Stop();
    }

    private async Task ReportCameraAsync()
    {
        if (_isReportingCamera || _viewModel is not { IsConnected: true, Client: { } client } viewModel)
        {
            return;
        }

        if (WindowState == WindowState.Minimized || WorldViewport.IsEffectivelyVisible == false)
        {
            return;
        }

        var report = CameraReport.Create(viewModel.RenderCamera.CaptureFieldOfView(), WorldViewport.Bounds.Size * RenderScaling);
        var last = ReferenceEquals(_cameraReportClient, client) ? _cameraReport : null;
        if (report is null || report == last)
        {
            return;
        }

        _isReportingCamera = true;
        try
        {
            if (report.Height != last?.Height || report.Width != last.Width)
            {
                await client.Agent.SetViewportSizeAsync(report.Height, report.Width, viewModel.SessionToken);
            }

            await client.Agent.SetFieldOfViewAsync(report.FieldOfView, viewModel.SessionToken);
            _cameraReport = report;
            _cameraReportClient = client;
            DiagnosticsHub.Record("camera-report", "View angle and size sent.", report);
        }
        catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException)
        {
            // Signed out or between regions; the next look tries again
        }
        finally
        {
            _isReportingCamera = false;
        }
    }
}
