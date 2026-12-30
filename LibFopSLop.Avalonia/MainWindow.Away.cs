using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia;

/// <summary>Looks whether anybody is there (<see cref="AwayWatch"/>), and what the computer does meanwhile.</summary>
public sealed partial class MainWindow
{
    private static readonly TimeSpan s_sleepPatience = TimeSpan.FromSeconds(1.5);

    private DispatcherTimer? _awayTimer;
    private AwayWatch? _awayWatch;
    private readonly ComputerAwake _computerAwake = new();

    private SleepWatch? _sleepWatch;

    internal bool KeepsComputerAwake => _computerAwake.IsKept;

    private void StartAwayWatch()
    {
        _awayWatch = new AwayWatch(() => _viewModel, RunInBackground);
        _awayWatch.Start();
        _awayTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        _awayTimer.Tick += (_, _) => CheckAway();
        _awayTimer.Start();
        _sleepWatch = new SleepWatch(this, OnComputerSleeps, OnComputerWakes, OnClockSet);
        _sleepWatch.Start();
        Closed += (_, _) =>
        {
            _awayTimer.Stop();
            _awayWatch.Stop();
            _computerAwake.Keep(false);
            _sleepWatch.Dispose();
        };
    }

    /// <summary>Holds the computer up until the region knows, but not for longer than Windows allows.</summary>
    internal void OnComputerSleeps()
    {
        if (_viewModel?.LeaveForSleep() is not { IsCompleted: false } leaving)
        {
            return;
        }

        var started = Environment.TickCount64;
        // Whatever goes wrong with it is told where the signing out ends
        var isDone = Task.WaitAny([leaving], s_sleepPatience) == 0;
        DiagnosticsHub.Record("sleep", "The computer may sleep.", new { isDone, milliseconds = Environment.TickCount64 - started });
    }

    internal void OnComputerWakes()
    {
        if (_viewModel is { } viewModel)
        {
            RunInBackground(viewModel.WakeAsync);
        }
    }

    /// <summary>.NET keeps the time zone it found first.</summary>
    internal void OnClockSet()
    {
        TimeZoneInfo.ClearCachedData();
        _viewModel?.OnClockSet();
    }

    internal void CheckAway()
    {
        // Nobody films an empty chair for hours without meaning to
        _awayWatch?.Check(maySignOut: Film is null);

        // A film is waited for, however long it takes
        if (_computerAwake.Keep(Film is not null || _viewModel is { IsConnected: true, Settings.KeepComputerAwake: true }) == false)
        {
            DiagnosticsHub.Record("away", "Windows refused to stay awake.");
        }
    }

    /// <summary>Diagnostics: as if the avatar had been away for so long.</summary>
    internal void PretendAwayFor(TimeSpan time)
    {
        _awayWatch?.Pretend(time);
        CheckAway();
    }

    private void OnAwayMenuClick(object? sender, RoutedEventArgs e) => _awayWatch?.GoAway();
}
