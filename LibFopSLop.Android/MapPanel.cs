using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>What can be done with a place or an address, the same wherever one is met.</summary>
/// <param name="OpenPage">Opens a web page in the browser; where its address gives a reason for distrust it asks first.</param>
internal sealed record PlacePages(Action<LinkedPlace> Go, Action<LinkedPlace> ShowOnMap, Action<LinkedPlace> CopyLink, Action<Uri> OpenPage)
{
    public CardChoice[] LookAt(LinkedPlace place) =>
    [
        new CardChoice("Show on the map", () => ShowOnMap(place)) { Icon = PhoneIcons.Map },
        new CardChoice("Copy a link", () => CopyLink(place)) { Icon = PhoneIcons.Copy },
    ];
}

/// <summary>What the map is opened for.</summary>
/// <param name="Before">Told while it is looked for.</param>
/// <param name="FindAsync">Null when it is not known; why is told by then.</param>
/// <param name="Found">Told when it is shown.</param>
internal sealed record MapGoal(string Before, Func<Task<LandmarkTarget?>> FindAsync, Func<LandmarkTarget, string> Found)
{
    public static MapGoal Of(MainViewModel viewModel, LinkedPlace place) =>
        new(place.Text, () => viewModel.ResolveChatLinkLocationAsync(place.Region, place.Position, place.Text), _ => place.Text);

    public static MapGoal OfFriend(MainViewModel viewModel, Guid id, string name) =>
        new($"Looking for {name}…", async () => await viewModel.LocateFriendAsync(id, name).ConfigureAwait(true) is { } found ? found with { MarkerLabel = name } : null, target => target.IsRegionKnown ? $"{name} is in {viewModel.RlvLocationText(target.RegionName)}" : $"{name} is here");
}

/// <summary>The world map: move and zoom it with the fingers, tap a place, go there.</summary>
internal sealed class MapPanel : Decorator, IReleasable
{
    private const double MostFoundHeight = 220;

    private readonly MapViewModel _map;
    private string _statusOfGoal = string.Empty;
    private string _told = string.Empty;
    private readonly Action _showStatus;

    /// <param name="left">A teleport was asked for.</param>
    /// <param name="goal">What to show instead of where the avatar is.</param>
    public MapPanel(MainViewModel viewModel, Action close, Action left, MapGoal? goal = null)
    {
        _map = new MapViewModel(viewModel);
        DataContext = _map;

        var search = PhoneStyle.SearchBox("Find a region");
        search.Bind(TextBox.TextProperty, new Binding(nameof(MapViewModel.SearchText)) { Mode = BindingMode.TwoWay });
        search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _map.FindCommand.CanExecute(null))
            {
                e.Handled = true;
                _map.FindCommand.Execute(null);
                // Takes the keyboard away from over the map
                TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
            }
        };

        var map = new MapTileView { AllowZoomGestures = false };
        AutomationProperties.SetName(map, "World map");
        map.Bind(MapTileView.TileServiceProperty, new Binding(nameof(MapViewModel.MapTiles)));
        map.Bind(MapTileView.CenterRegionXProperty, new Binding(nameof(MapViewModel.CenterRegionX)) { Mode = BindingMode.TwoWay });
        map.Bind(MapTileView.CenterRegionYProperty, new Binding(nameof(MapViewModel.CenterRegionY)) { Mode = BindingMode.TwoWay });
        map.Bind(MapTileView.ZoomProperty, new Binding(nameof(MapViewModel.ZoomLevel)));
        map.Bind(MapTileView.MagnificationProperty, new Binding(nameof(MapViewModel.MapMagnification)));
        map.Bind(MapTileView.DotsProperty, new Binding(nameof(MapViewModel.MapDots)));
        map.Bind(MapTileView.LabelsProperty, new Binding(nameof(MapViewModel.MapLabels)));
        map.Bind(MapTileView.MarkersProperty, new Binding(nameof(MapViewModel.MapMarkers)));
        map.Bind(MapTileView.TargetMarkerXProperty, new Binding(nameof(MapViewModel.TargetMarkerX)));
        map.Bind(MapTileView.TargetMarkerYProperty, new Binding(nameof(MapViewModel.TargetMarkerY)));
        map.RegionClicked += (_, place) => _map.SelectMapPoint(place.RegionX, place.RegionY);
        map.DetailZoomRequested += (_, isCloser) => Run(isCloser ? _map.ZoomInCommand : _map.ZoomOutCommand);
        map.SizeChanged += (_, e) => _map.SetViewportSize(e.NewSize.Width, e.NewSize.Height);

        var zoom = new StackPanel { Spacing = 8, Margin = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        zoom.Children.Add(MapButton(PhoneIcons.Plus, "Zoom in", _map.ZoomInCommand));
        zoom.Children.Add(MapButton(PhoneIcons.Minus, "Zoom out", _map.ZoomOutCommand));
        zoom.Children.Add(MapButton(PhoneIcons.Here, "Show where I am", _map.CenterOnMeCommand));
        var middle = new Panel { ClipToBounds = true };
        middle.Children.Add(map);
        middle.Children.Add(zoom);

        var status = PhoneStyle.Text(size: 14);
        // How many regions were loaded, and where on the grid, is nothing to tell
        void ShowStatus() => status.Text = _told.Length > 0 && (_statusOfGoal.Length == 0 || _map.Status == _statusOfGoal) ? _told : _map.IsStatusAboutPlace || _map.IsBusy ? _map.Status : "Tap a place on the map to go there.";
        _map.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MapViewModel.Status) or nameof(MapViewModel.IsBusy))
            {
                ShowStatus();
            }
        };
        _showStatus = ShowStatus;
        ShowStatus();
        var trouble = PhoneStyle.Text(brush: PhoneStyle.Trouble, size: 14);
        trouble.Bind(TextBlock.TextProperty, new Binding(nameof(MapViewModel.ErrorMessage)));
        trouble.Bind(IsVisibleProperty, new Binding(nameof(MapViewModel.HasError)));
        var go = PhoneStyle.Button("Teleport", () =>
        {
            Run(_map.TeleportCommand);
            left();
        }, isMain: true);
        // Without a place it would go to the corner of the grid
        go.Bind(IsEnabledProperty, new Binding(nameof(MapViewModel.HasSelection)));
        DockPanel.SetDock(go, Dock.Right);
        var told = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        told.Children.Add(status);
        told.Children.Add(trouble);
        var foot = new DockPanel { Margin = new Thickness(12, 8), HorizontalSpacing = 8 };
        foot.Children.Add(go);
        foot.Children.Add(told);
        DockPanel.SetDock(foot, Dock.Bottom);

        var found = FoundRegions();
        DockPanel.SetDock(found, Dock.Top);
        var content = new DockPanel();
        content.Children.Add(found);
        content.Children.Add(foot);
        content.Children.Add(middle);
        Child = PhoneStyle.PageOf(search, close, content);

        AttachedToVisualTree += (_, _) =>
        {
            if (goal is null)
            {
                Run(_map.RefreshCommand);
            }
            else
            {
                _ = ShowAsync(viewModel, goal);
            }
        };
        // Its arrow in the 3D world would stay, with nothing here to take it away
        DetachedFromVisualTree += (_, _) => _map.StopTracking();
    }

    public void Release() => _map.Dispose();

    private async Task ShowAsync(MainViewModel viewModel, MapGoal goal)
    {
        _told = goal.Before;
        _showStatus();
        var target = await goal.FindAsync().ConfigureAwait(true);
        if (TopLevel.GetTopLevel(this) is null)
        {
            // Left meanwhile
            if (target is not null)
            {
                viewModel.StopFollowing(target.AvatarId);
            }

            return;
        }

        if (target is null)
        {
            _told = string.Empty;
            _showStatus();
            Run(_map.RefreshCommand);
            return;
        }

        await _map.FocusLandmarkAsync(target).ConfigureAwait(true);
        if (TopLevel.GetTopLevel(this) is null)
        {
            _map.StopTracking();
            return;
        }

        // The viewer's own line is long, and full of grid coordinates
        _told = goal.Found(target);
        _statusOfGoal = _map.Status;
        _showStatus();
    }

    /// <summary>What the search found when it was more than one region.</summary>
    private Control FoundRegions()
    {
        var list = new StackPanel();
        var scroller = new PageScroller { Content = list, MaxHeight = MostFoundHeight };
        scroller.Bind(IsVisibleProperty, new Binding(nameof(MapViewModel.HasFoundRegions)));
        _map.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(MapViewModel.HasFoundRegions))
            {
                return;
            }

            list.Children.Clear();
            foreach (var row in _map.FoundRegions)
            {
                list.Children.Add(PhoneStyle.Row(PhoneIcons.Place, row.Name, row.Maturity, () =>
                {
                    _map.SelectedFound = row;
                    _map.ClearFoundCommand.Execute(null);
                }));
            }
        };
        return scroller;
    }

    private static Button MapButton(Geometry icon, string name, RelayCommand command) => PhoneStyle.RoundButton(icon, name, () => Run(command));

    private static void Run(System.Windows.Input.ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }
}
