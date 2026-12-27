using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia;

/// <summary>Whether a window of the viewer is in front, for the lower frame rate while another program is.</summary>
public partial class MainWindow
{
    private DispatcherTimer? _foregroundTimer;

    /// <summary>
    /// Off under diagnostics, whose viewers are never in front: measurements would show the lower rate. The action
    /// <c>quickActions</c> turns it on with <c>watchForeground</c>.
    /// </summary>
    internal bool WatchesForeground { get; set; } = DiagnosticsHub.IsEnabled == false;

    // Looked at each second and not when a window is left: going from one window of the viewer to another leaves the first
    private void StartForegroundWatch()
    {
        _foregroundTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => CheckForeground());
        _foregroundTimer.Start();
        Closed += (_, _) => _foregroundTimer.Stop();
    }

    private void CheckForeground()
    {
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        viewModel.SetMinimized(_film is null && WindowState == global::Avalonia.Controls.WindowState.Minimized);
        UpdateWorldView();
        var isInFront = ForegroundWindow.Is(this);
        if (viewModel.IsWindowActive != isInFront)
        {
            // Windows says nothing when it opens the viewer behind another program
            viewModel.SetWindowActive(isInFront);
        }

        CloseReadMessagePopups(isInFront);

        if (WatchesForeground == false)
        {
            return;
        }

        var windows = (global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows;
        // A film keeps its own rate, also when the user works on something else meanwhile
        viewModel.SetInBackground(_film is null && (ForegroundWindow.IsOfThisProgram() ?? windows?.Any(static window => window.IsActive)) == false);
    }
}
