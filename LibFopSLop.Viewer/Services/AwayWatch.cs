using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Services;

/// <summary>
/// Away from keyboard (llappviewer.cpp's idle check, LLAgent::setAFK): after the chosen time without any input, whether or
/// not the viewer is in front, and back with the next touch. The app calls <see cref="Check"/> every few seconds.
/// </summary>
/// <param name="run">Starts something and tells the user when it fails.</param>
internal sealed class AwayWatch(Func<MainViewModel?> viewModel, Action<Func<Task>> run)
{
    private long _wentAway;
    private long? _awaySince;

    public void Start() => IdleClock.Touched += OnTouched;

    public void Stop() => IdleClock.Touched -= OnTouched;

    /// <param name="maySignOut">False while something goes on that wants the avatar to stay, such as a film.</param>
    public void Check(bool maySignOut = true)
    {
        if (viewModel() is { IsConnected: true, IsAway: false } present && IdleClock.ShouldGoAway(IdleClock.Idle, present.AwayTimeout))
        {
            GoAway();
        }

        SignOutWhenAwayForLong(maySignOut);
    }

    public void GoAway()
    {
        _wentAway = Environment.TickCount64;
        _ = viewModel()?.SetAwayAsync(true);
    }

    /// <summary>Diagnostics: as if the avatar had been away for so long.</summary>
    public void Pretend(TimeSpan time) => _awaySince = Environment.TickCount64 - (long)time.TotalMilliseconds;

    private void SignOutWhenAwayForLong(bool maySignOut)
    {
        if (viewModel() is not { IsConnected: true, IsAway: true } absent || maySignOut == false)
        {
            _awaySince = null;
            return;
        }

        _awaySince ??= Environment.TickCount64;
        var away = TimeSpan.FromMilliseconds(Environment.TickCount64 - _awaySince.Value);
        if (absent.SignOutAfterAway > TimeSpan.Zero && away >= absent.SignOutAfterAway)
        {
            _awaySince = null;
            run(() => absent.SignOutWhileAwayAsync(away));
        }
    }

    private void OnTouched()
    {
        if (viewModel() is { IsAway: true } absent && Environment.TickCount64 - _wentAway > IdleClock.MinimumAway.TotalMilliseconds)
        {
            _ = absent.SetAwayAsync(false);
        }
    }
}
