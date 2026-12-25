using Avalonia.Controls;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia;

public partial class MainWindow
{
    private const string MainPlacement = nameof(MainWindow);

    private void RestoreMainWindowPlacement(ViewerSettings settings)
    {
        // Without a remembered place the window is centred, a little smaller than the screen at most
        var screen = Screens.Primary;
        var scale = screen?.Scaling ?? 1;
        var availableWidth = screen is null ? settings.WindowWidth : Math.Max(760, screen.WorkingArea.Width / scale - 48);
        var availableHeight = screen is null ? settings.WindowHeight : Math.Max(480, screen.WorkingArea.Height / scale - 48);
        Width = Math.Clamp(settings.WindowWidth, 760, availableWidth);
        Height = Math.Clamp(settings.WindowHeight, 480, availableHeight);
        TrackNormalPlacement();
        if (settings.WindowPlacements.TryGetValue(MainPlacement, out var saved) == false)
        {
            return;
        }

        var (width, height, place) = saved.Fit(WindowPlacementKeeper.ScreensOf(this));
        if (place is { } position)
        {
            Width = Math.Max(MinWidth, width);
            Height = Math.Max(MinHeight, height);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = position;
        }

        if (saved.IsMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private WindowPlacement? _normalPlacement;

    /// <summary>A maximised or minimised window no longer knows its own size, so it is noted while it is neither.</summary>
    private void TrackNormalPlacement()
    {
        PositionChanged += (_, _) => NoteNormalPlacement();
        SizeChanged += (_, _) => NoteNormalPlacement();
    }

    private void NoteNormalPlacement()
    {
        // The state can change just after the place and size have, so look again when things have settled
        global::Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                if (WindowState == WindowState.Normal && IsVisible)
                {
                    _normalPlacement = new WindowPlacement(Position.X, Position.Y, Math.Round(Bounds.Width), Math.Round(Bounds.Height));
                }
            },
            global::Avalonia.Threading.DispatcherPriority.Background);
    }

    private void RememberMainWindowPlacement(ViewerSettings settings)
    {
        if (_normalPlacement is not { } placement)
        {
            return;
        }

        var state = WindowState == WindowState.Minimized ? _stateBeforeTray : WindowState;
        settings.WindowPlacements[MainPlacement] = placement with { IsMaximized = state == WindowState.Maximized };
        settings.WindowWidth = Math.Max(760, placement.Width);
        settings.WindowHeight = Math.Max(480, placement.Height);
    }
}
