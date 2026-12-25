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
    private DispatcherTimer? _lagHistoryTimer;

    internal LagHistoryWindow? OpenLagHistoryWindow => OwnedWindows.OfType<LagHistoryWindow>().FirstOrDefault();

    private void StartLagHistory()
    {
        _lagHistoryTimer = new DispatcherTimer(LagHistory.Interval, DispatcherPriority.Background, (_, _) =>
            _viewModel?.TakeLagSample(IsActive && Viewport is { IsEffectivelyVisible: true } viewport ? viewport.RenderedFrameCount : null));
        _lagHistoryTimer.Start();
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
