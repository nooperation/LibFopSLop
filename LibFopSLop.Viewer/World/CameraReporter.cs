using Avalonia;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.World;

/// <summary>
/// Tells the simulator the view angle and the size of the world view, which scripts read with llGetCameraFOV and
/// llGetCameraAspect (LLViewerCamera::setView, LLViewerWindow::sendShapeToSim). The official viewer sends every step of a
/// zoom; here a change waits for the next look, every <see cref="Interval"/>.
/// </summary>
internal sealed class CameraReporter
{
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);

    private CameraReport? _last;
    private object? _lastClient;
    private bool _isSending;

    /// <param name="size">The world view in pixels.</param>
    public async Task ReportAsync(MainViewModel? viewModel, Size size)
    {
        if (_isSending || viewModel is not { IsConnected: true, Client: { } client })
        {
            return;
        }

        var report = CameraReport.Create(viewModel.RenderCamera.CaptureFieldOfView(), size);
        var last = ReferenceEquals(_lastClient, client) ? _last : null;
        if (report is null || report == last)
        {
            return;
        }

        _isSending = true;
        try
        {
            if (report.Height != last?.Height || report.Width != last.Width)
            {
                await client.Agent.SetViewportSizeAsync(report.Height, report.Width, viewModel.SessionToken);
            }

            await client.Agent.SetFieldOfViewAsync(report.FieldOfView, viewModel.SessionToken);
            _last = report;
            _lastClient = client;
            DiagnosticsHub.Record("camera-report", "View angle and size sent.", report);
        }
        catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException)
        {
            // Signed out or between regions; the next look tries again
        }
        finally
        {
            _isSending = false;
        }
    }
}
