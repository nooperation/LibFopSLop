using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia;

/// <summary>
/// Takes the samples of the lag history, every five seconds while signed in. Like the lag meter it does not count the frames while
/// another window is in front, when the viewer draws fewer of them on purpose.
/// </summary>
public partial class MainWindow
{
    private static readonly TimeSpan s_silenceInterval = TimeSpan.FromSeconds(2);
    private DispatcherTimer? _lagHistoryTimer;
    private DispatcherTimer? _silenceTimer;

    internal LagHistoryWindow? OpenLagHistoryWindow => OwnedWindows.OfType<LagHistoryWindow>().FirstOrDefault();

    private void StartLagHistory()
    {
        _lagHistoryTimer = new DispatcherTimer(LagHistory.Interval, DispatcherPriority.Background, (_, _) =>
            _viewModel?.TakeLagSample(ForegroundWindow.Is(this) && Viewport is { IsEffectivelyVisible: true } viewport ? viewport.RenderedFrameCount : null));
        _lagHistoryTimer.Start();
        _silenceTimer = new DispatcherTimer(s_silenceInterval, DispatcherPriority.Background, (_, _) => _viewModel?.CheckConnectionSilence());
        _silenceTimer.Start();
    }

    private void OnLagHistoryMenuClick(object? sender, RoutedEventArgs e) => ShowLagHistory();

    internal void ShowLagHistory()
    {
        if (OpenLagHistoryWindow is { } open)
        {
            open.Activate();
        }
        else if (_viewModel is { } viewModel)
        {
            new LagHistoryWindow(viewModel).Show(this);
        }
    }
}
