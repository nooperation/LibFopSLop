using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia;

/// <summary>
/// Away from keyboard (llappviewer.cpp's idle check, LLAgent::setAFK): after the chosen time without any input in any
/// window, whether or not the viewer is in front, and back with the next key, click or mouse movement.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly TimeSpan s_sleepPatience = TimeSpan.FromSeconds(1.5);

    private DispatcherTimer? _awayWatch;
    private long _wentAway;
    private long? _awaySince;
    private readonly ComputerAwake _computerAwake = new();

    private SleepWatch? _sleepWatch;

    internal bool KeepsComputerAwake => _computerAwake.IsKept;

    private void StartAwayWatch()
    {
        _awayWatch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        _awayWatch.Tick += (_, _) => CheckAway();
        _awayWatch.Start();
        IdleClock.Touched += OnTouched;
        _sleepWatch = new SleepWatch(this, OnComputerSleeps, OnComputerWakes, OnClockSet);
        _sleepWatch.Start();
        Closed += (_, _) =>
        {
            _awayWatch.Stop();
            IdleClock.Touched -= OnTouched;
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
        if (_viewModel is { IsConnected: true, IsAway: false } viewModel && IdleClock.ShouldGoAway(IdleClock.Idle, viewModel.AwayTimeout))
        {
            GoAway();
        }

        SignOutWhenAwayForLong();

        // A film is waited for, however long it takes
        if (_computerAwake.Keep(Film is not null || _viewModel is { IsConnected: true, Settings.KeepComputerAwake: true }) == false)
        {
            DiagnosticsHub.Record("away", "Windows refused to stay awake.");
        }
    }

    /// <summary>Diagnostics: as if the avatar had been away for so long.</summary>
    internal void PretendAwayFor(TimeSpan time)
    {
        _awaySince = Environment.TickCount64 - (long)time.TotalMilliseconds;
        CheckAway();
    }

    private void SignOutWhenAwayForLong()
    {
        // Nobody films an empty chair for hours without meaning to
        if (_viewModel is not { IsConnected: true, IsAway: true } viewModel || Film is not null)
        {
            _awaySince = null;
            return;
        }

        _awaySince ??= Environment.TickCount64;
        var away = TimeSpan.FromMilliseconds(Environment.TickCount64 - _awaySince.Value);
        if (viewModel.SignOutAfterAway > TimeSpan.Zero && away >= viewModel.SignOutAfterAway)
        {
            _awaySince = null;
            RunInBackground(() => viewModel.SignOutWhileAwayAsync(away));
        }
    }

    private void GoAway()
    {
        _wentAway = Environment.TickCount64;
        _ = _viewModel?.SetAwayAsync(true);
    }

    private void OnTouched()
    {
        if (_viewModel is { IsAway: true } viewModel && Environment.TickCount64 - _wentAway > IdleClock.MinimumAway.TotalMilliseconds)
        {
            _ = viewModel.SetAwayAsync(false);
        }
    }

    private void OnAwayMenuClick(object? sender, RoutedEventArgs e) => GoAway();
}
