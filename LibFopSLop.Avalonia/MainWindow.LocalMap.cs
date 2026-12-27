using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia;

/// <summary>The Nearby map: what the camera sees, the layers that change, its menu and its hover text (LLNetMap).</summary>
public partial class MainWindow
{
    private static readonly TimeSpan s_mapCameraInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan s_mapLayerInterval = TimeSpan.FromSeconds(2);
    // Less than this does not move a pixel of the cone
    private const double SmallestMapTurn = 0.01;
    private const double SmallestMapStep = 0.5 / 256;
    // A whisper, normal chat and a shout
    private static readonly double[] s_chatRanges = [10 / 256.0, 20 / 256.0, 100 / 256.0];
    private DispatcherTimer? _localMapTimer;
    private DateTime _localMapLayersAt;

    private void StartLocalMap()
    {
        LocalMapView.ContextRequested += OnLocalMapMenu;
        LocalMapView.HoverTextRequested = DescribeLocalMapPoint;
        _localMapTimer ??= new DispatcherTimer(s_mapCameraInterval, DispatcherPriority.Background, (_, _) => UpdateLocalMap());
        _localMapTimer.Start();
        Closed += (_, _) => _localMapTimer.Stop();
    }

    private void UpdateLocalMap()
    {
        if (_viewModel is not { } viewModel || LocalMapView.IsEffectivelyVisible == false || WindowState == WindowState.Minimized)
        {
            return;
        }

        UpdateLocalMapCone(viewModel);
        var rings = viewModel is { LocalMapShowsRanges: true, SelfMapRegionX: > 0 } ? new MapRings(viewModel.SelfMapRegionX, viewModel.SelfMapRegionY, s_chatRanges) : null;
        if (LocalMapView.Rings != rings)
        {
            LocalMapView.Rings = rings;
        }

        if (TrueTime.UtcNow.UtcDateTime - _localMapLayersAt >= s_mapLayerInterval)
        {
            _localMapLayersAt = TrueTime.UtcNow.UtcDateTime;
            _ = viewModel.RefreshLocalMapLayersAsync();
        }
    }

    private void UpdateLocalMapCone(MainViewModel viewModel)
    {
        if (viewModel.IsConnected == false || Viewport?.Camera is not { } camera || viewModel.SelfMapRegionX <= 0)
        {
            LocalMapView.ViewCone = null;
            LocalMapView.Rotation = 0;
            return;
        }

        var pose = camera.CapturePose();
        var direction = pose.Focus - pose.Eye;
        var before = LocalMapView.ViewCone;
        // Straight down has no direction on a map
        var heading = Math.Abs(direction.X) + Math.Abs(direction.Y) < 0.001f
            ? before?.Heading ?? Math.PI / 2
            : Math.Atan2(direction.Y, direction.X);
        var height = Viewport.EffectiveFieldOfViewDegrees * Math.PI / 180;
        var aspect = Viewport.Bounds.Height > 0 ? Viewport.Bounds.Width / Viewport.Bounds.Height : 1;
        var cone = new MapViewCone(
            Math.Floor(viewModel.SelfMapRegionX) + (pose.Eye.X / 256.0),
            Math.Floor(viewModel.SelfMapRegionY) + (pose.Eye.Y / 256.0),
            heading,
            Math.Min(height * aspect, Math.PI),
            viewModel.EffectiveWorldDrawDistance / 256.0);
        if (before is not { } old
            || Math.Abs(old.Heading - cone.Heading) > SmallestMapTurn
            || Math.Abs(old.Angle - cone.Angle) > SmallestMapTurn
            || Math.Abs(old.RegionX - cone.RegionX) + Math.Abs(old.RegionY - cone.RegionY) > SmallestMapStep
            || old.Regions != cone.Regions)
        {
            LocalMapView.ViewCone = cone;
        }

        LocalMapView.Rotation = viewModel.LocalMapCameraAtTop ? (LocalMapView.ViewCone?.Heading ?? heading) - (Math.PI / 2) : 0;
    }

    private string? DescribeLocalMapPoint(double regionX, double regionY, MapDot? dot)
    {
        if (dot is { IsSelf: true })
        {
            return "You";
        }

        if (dot is { Name.Length: > 0 })
        {
            return dot.Name;
        }

        var region = _viewModel?.MapLabels.FirstOrDefault(label => label.RegionX == Math.Floor(regionX) && label.RegionY == Math.Floor(regionY));
        return region is null
            ? null
            : FormattableString.Invariant($"{region.Name} ({(regionX - Math.Floor(regionX)) * 256:0}, {(regionY - Math.Floor(regionY)) * 256:0})");
    }

    /// <summary>The diagnostics <c>localMap</c>: what the Nearby map shows, and its menu for the avatar at <paramref name="person"/>.</summary>
    internal object DescribeLocalMap(string? person)
    {
        var dot = person is null ? null : LocalMapView.Dots?.FirstOrDefault(entry => entry.Name.Contains(person, StringComparison.OrdinalIgnoreCase));
        return new
        {
            visible = LocalMapView.IsEffectivelyVisible,
            cone = LocalMapView.ViewCone,
            rotationDegrees = Math.Round(LocalMapView.Rotation * 180 / Math.PI, 1),
            layers = LocalMapView.RegionLayers?.Select(layer => new { layer.GridX, layer.GridY, objects = layer.Objects is not null, borders = layer.Borders is not null }).ToArray(),
            dots = LocalMapView.Dots?.Count,
            rings = LocalMapView.Rings,
            marked = _viewModel?.CountMarkedOnLocalMap() is { } marked ? new { marked.Physical, marked.Scripted } : null,
            menu = _viewModel is null
                ? null
                : BuildLocalMapMenu(_viewModel, dot).Items.OfType<MenuItem>().Select(item => (item.Header as TextBlock)?.Text ?? $"{item.Header}{(item.IsChecked ? " (on)" : string.Empty)}").ToArray(),
        };
    }

    private void OnLocalMapMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        var dot = e.TryGetPosition(LocalMapView, out var point) ? LocalMapView.FindDot(point) : null;
        BuildLocalMapMenu(_viewModel, dot).Open(LocalMapView);
        e.Handled = true;
    }

    private ContextMenu BuildLocalMapMenu(MainViewModel viewModel, MapDot? dot)
    {
        var menu = new ContextMenu();
        if (dot is { Id: var id, Name: { Length: > 0 } name } && id != Guid.Empty)
        {
            Add($"Profile of {name}", () => viewModel.RequestResidentProfile(id, name));
            Add("Send message", () => viewModel.OpenDirectMessage(id, name));
            menu.Items.Add(new Separator());
        }

        AddChoice("North at top", MenuItemToggleType.Radio, viewModel.LocalMapCameraAtTop == false, () => viewModel.LocalMapCameraAtTop = false);
        AddChoice("Camera at top", MenuItemToggleType.Radio, viewModel.LocalMapCameraAtTop, () => viewModel.LocalMapCameraAtTop = true);
        menu.Items.Add(new Separator());
        AddChoice("Show objects", MenuItemToggleType.CheckBox, viewModel.LocalMapShowsObjects, () => viewModel.LocalMapShowsObjects = viewModel.LocalMapShowsObjects == false);
        if (viewModel.LocalMapShowsObjects)
        {
            AddChoice("Mark moving objects (red)", MenuItemToggleType.CheckBox, viewModel.LocalMapMarksPhysical, () => viewModel.LocalMapMarksPhysical = viewModel.LocalMapMarksPhysical == false);
            AddChoice("Mark scripted objects (orange)", MenuItemToggleType.CheckBox, viewModel.LocalMapMarksScripted, () => viewModel.LocalMapMarksScripted = viewModel.LocalMapMarksScripted == false);
        }

        AddChoice("Show parcel boundaries", MenuItemToggleType.CheckBox, viewModel.LocalMapShowsParcels, () => viewModel.LocalMapShowsParcels = viewModel.LocalMapShowsParcels == false);
        AddChoice("Show how far chat carries (10, 20 and 100 m)", MenuItemToggleType.CheckBox, viewModel.LocalMapShowsRanges, () => viewModel.LocalMapShowsRanges = viewModel.LocalMapShowsRanges == false);
        menu.Items.Add(new Separator());
        Add("Re-center map", () => viewModel.CenterLocalMapCommand.Execute(null));
        if (viewModel.IsTracking)
        {
            Add("Stop tracking", () => viewModel.StopTracking());
        }

        Add("About land", OpenAboutLand);
        Add("World map", () => viewModel.ShowMapCommand.Execute(null));
        return menu;

        void Add(string text, Action action)
        {
            // Names may hold an underscore, which would become an access key
            var item = new MenuItem { Header = new TextBlock { Text = text } };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        void AddChoice(string text, MenuItemToggleType type, bool isChecked, Action action)
        {
            var item = new MenuItem { Header = text, ToggleType = type, IsChecked = isChecked };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }
}
