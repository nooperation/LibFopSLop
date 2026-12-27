using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia;

/// <summary>
/// Keeps the 3D view alive behind the Chat tab. The tab control takes a hidden tab's content out of the window, and an
/// OpenGL view loses its context with that: a look at the chat cost every texture, mesh and shader again. So the view lies
/// in a panel of the tab control's template instead, hidden and not drawing, and is only taken out when it was out of
/// sight for a while.
/// </summary>
public partial class MainWindow
{
    internal static readonly TimeSpan DefaultWorldViewKept = TimeSpan.FromMinutes(5);

    private Control? _worldView;
    private Panel? _worldViewHost;
    private long _worldViewHiddenSince;
    private int _worldViewReleases;

    /// <summary>How long a view out of sight keeps its graphics memory. Diagnostics shorten it.</summary>
    internal TimeSpan WorldViewKept { get; set; } = DefaultWorldViewKept;

    internal object WorldViewDiagnostics => new
    {
        isInWindow = _worldView?.GetVisualParent() is not null,
        isVisible = _worldView?.IsVisible,
        isFocused = WorldViewport.IsFocused,
        hiddenSeconds = _worldViewHiddenSince == 0 ? 0 : Stopwatch.GetElapsedTime(_worldViewHiddenSince).TotalSeconds,
        keptSeconds = WorldViewKept.TotalSeconds,
        releases = _worldViewReleases,
    };

    /// <summary>What becomes of the view now.</summary>
    internal static WorldViewState StateOfWorldView(bool isTabSelected, bool isMinimized, bool isResting, bool isInWindow, TimeSpan hidden, TimeSpan kept)
    {
        // A minimised window goes on for a moment, like the loading: it may come back at once
        if (isTabSelected && (isMinimized == false || isResting == false))
        {
            return WorldViewState.Shown;
        }

        return isInWindow && hidden < kept ? WorldViewState.Hidden : WorldViewState.Released;
    }

    private void TakeWorldViewOutOfItsTab()
    {
        _worldView = WorldTab.Content as Control;
        WorldTab.Content = new Panel();
        CenterTabs.TemplateApplied += (_, e) =>
        {
            _worldViewHost?.Children.Clear();
            _worldViewHost = e.NameScope.Find<Panel>("PART_KeptView");
            UpdateWorldView();
        };
    }

    private void UpdateWorldView()
    {
        if (_worldView is not { } view || _worldViewHost is not { } host)
        {
            return;
        }

        var isInWindow = host.Children.Contains(view);
        var hidden = _worldViewHiddenSince == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(_worldViewHiddenSince);
        var state = StateOfWorldView(
            ReferenceEquals(CenterTabs.SelectedItem, WorldTab),
            _film is null && WindowState == WindowState.Minimized,
            _viewModel?.IsWorldResting == true,
            isInWindow,
            hidden,
            WorldViewKept);
        if (state == WorldViewState.Shown)
        {
            _worldViewHiddenSince = 0;
            view.IsVisible = true;
            WorldViewport.IsHeld = false;
            if (isInWindow == false)
            {
                host.Children.Add(view);
            }

            return;
        }

        if (_worldViewHiddenSince == 0)
        {
            _worldViewHiddenSince = Stopwatch.GetTimestamp();
        }

        if (state == WorldViewState.Released && isInWindow == false)
        {
            _viewModel?.FreeUnseenWorldMemory(WorldViewKept);
        }

        view.IsVisible = false;
        WorldViewport.IsHeld = true;
        if (state == WorldViewState.Released && isInWindow)
        {
            host.Children.Remove(view);
            _worldViewReleases++;
            DiagnosticsHub.Record("world-view", "The 3D view was out of sight for long: its graphics memory is free.", WorldViewDiagnostics);
        }
    }
}

internal enum WorldViewState
{
    Shown,
    Hidden,
    Released,
}
