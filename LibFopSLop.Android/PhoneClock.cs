using Avalonia.Controls;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Phone;

/// <summary>
/// What the app looks after every so often while it runs, as the main window does on a computer: whether the simulator is
/// still heard, whether anybody is there, and what the simulator knows of the camera.
/// </summary>
internal sealed class PhoneClock
{
    private static readonly TimeSpan s_checkInterval = TimeSpan.FromSeconds(2);

    private readonly MainViewModel _viewModel;
    private readonly Func<WorldView?> _world;
    private readonly AwayWatch _away;
    private readonly CameraReporter _camera = new();
    private readonly DispatcherTimer _checks;
    private readonly DispatcherTimer _reports;

    public PhoneClock(MainViewModel viewModel, Func<WorldView?> world)
    {
        _viewModel = viewModel;
        _world = world;
        _away = new AwayWatch(() => viewModel, static action => _ = action());
        _checks = new DispatcherTimer(s_checkInterval, DispatcherPriority.Background, (_, _) => Check());
        _reports = new DispatcherTimer(CameraReporter.Interval, DispatcherPriority.Background, (_, _) => ReportCamera());
    }

    /// <summary>Every two seconds.</summary>
    public event Action? Checked;

    public void Start()
    {
        IdleClock.Install();
        // The memory is tidied while nobody plays
        IdleClock.Touched += static () => MemoryBudget.Shared.NotifyUserActivity();
        _away.Start();
        _checks.Start();
        _reports.Start();
    }

    /// <summary>Behind other apps there is no camera to report.</summary>
    public void SetInFront(bool isInFront)
    {
        if (isInFront)
        {
            IdleClock.Touch();
        }

        _reports.IsEnabled = isInFront;
    }

    private void Check()
    {
        _viewModel.CheckConnectionSilence();
        _away.Check();
        Checked?.Invoke();
    }

    private void ReportCamera()
    {
        if (_world() is { IsEffectivelyVisible: true } world && TopLevel.GetTopLevel(world) is { } top)
        {
            _ = _camera.ReportAsync(_viewModel, world.Bounds.Size * top.RenderScaling);
        }
    }
}
