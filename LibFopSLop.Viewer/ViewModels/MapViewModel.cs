using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using System.ComponentModel;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed class MapRegionRow : ObservableObject
    {
        private readonly MainViewModel? _owner;
        private int _people;

        public MapRegionRow(MapRegion region, MainViewModel? owner = null)
        {
            Region = region;
            _owner = owner;
        }

        public MapRegion Region { get; }

        /// <summary>The region's name; <c>@showloc</c> hides it for the region the avatar is in and its neighbours.</summary>
        public string Name => string.IsNullOrWhiteSpace(Region.Name) ? "(unnamed region)"
            : _owner?.RlvFilterText(Region.Name, filterNames: false) ?? Region.Name;


        public string Coordinates => $"{Region.X}, {Region.Y}";
        public string Maturity => Region.Access switch
        {
            13 => "PG",
            21 => "Mature",
            42 => "Adult",
            _ => "Unknown maturity",
        };

        /// <summary>
        /// How many people the grid's map shows there, or 0 when it told nothing. The count in the region block is always 0
        /// by now, and an empty region answers as little as a busy one, so nothing is said then (llworldmapview.cpp:1136-1152).
        /// </summary>
        public int People
        {
            get => _people;
            set
            {
                if (SetProperty(ref _people, value))
                {
                    OnPropertyChanged(nameof(Agents));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string Agents => People switch
        {
            0 => string.Empty,
            1 => "1 person",
            _ => $"{People:N0} people",
        };

        public string AccessibleName => $"{Name}, grid {Coordinates}, {Maturity}{(People == 0 ? string.Empty : $", {Agents}")}";
    }

    /// <summary>Region map browsing and teleporting.</summary>
    public sealed partial class MapViewModel : ObservableObject
    {
        private const int MaximumVisibleRegions = 1024;
        private const int MaximumDotRequestRegions = 256;
        private const int AgentDotBatchSize = 64;
        private const int DetailZoomLevel = 3;
        private const int MapGridMaximum = 2047;
        private static readonly TimeSpan AgentDotLifetime = TimeSpan.FromSeconds(60);

        private readonly MainViewModel _owner;
        private readonly MapRegionCache _regionCache = new();
        private readonly Dictionary<ulong, CachedAgentDots> _agentDotCache = [];
        private MapRegionRow? _selectedRegion;
        private double _viewportWidth = 800;
        private double _viewportHeight = 470;
        private string _searchText = string.Empty;
        private string _status = "Loading map…";
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private string _targetX = "128";
        private string _targetY = "128";
        private string _targetZ = "25";
        private IReadOnlyList<MapLabel> _mapLabels = Array.Empty<MapLabel>();
        private IReadOnlyList<MapDot> _mapDots;
        private IReadOnlyList<MapDot> _agentLocationDots = Array.Empty<MapDot>();
        private int _agentLocationLoadVersion;
        private double _centerRegionX;
        private double _centerRegionY;
        private int _zoomLevel = 2;
        private int _targetRegionX;
        private int _targetRegionY;
        private LandmarkTarget? _landmarkTarget;
        // What was said about the chosen place outlasts the regions loaded around it
        private bool _isStatusAboutPlace;

        /// <summary>Whether <see cref="Status"/> tells about a chosen place, not about loading.</summary>
        public bool IsStatusAboutPlace => _isStatusAboutPlace;

        private CancellationTokenSource? _regionReloadCancellation;
        private bool _loadingRegions;
        private bool _regionReloadPending;
        private bool _suppressRegionReload;
        private bool _agentDotLimitHit;
        private bool _showEstimatedResidentDots = true;
        private int _detailZoomIndex;
        private static readonly double[] s_detailZoomLevels = [1, 2, 4, 8];
        private CancellationTokenSource? _agentLocationCancellation;
        private double _targetMarkerX = double.NaN;
        private double _targetMarkerY = double.NaN;

        public MapViewModel(MainViewModel owner)
        {
            _owner = owner;
            _mapDots = owner.MapDots;
            RefreshCommand = new AsyncRelayCommand(LoadAroundCurrentRegionAsync, () => !IsBusy, ReportError);
            FindCommand = new AsyncRelayCommand(FindRegionAsync, () => !IsBusy && SearchText.Trim().Length > 0, ReportError);
            TeleportCommand = new AsyncRelayCommand(TeleportAsync, () => IsBusy == false && _owner.RlvAllowsTeleportToLocation, ReportError);
            StopTrackingCommand = new RelayCommand(StopTracking, () => _owner.IsTracking);
            // A lower tile level shows fewer regions at a larger scale, so zooming in decreases it.
            // At the most detailed tile level, further zoom steps magnify the drawing itself.
            ZoomInCommand = new RelayCommand(ZoomIn, () => ZoomLevel > MapTileMath.MinimumZoom || _detailZoomIndex < s_detailZoomLevels.Length - 1);
            ZoomOutCommand = new RelayCommand(ZoomOut, () => _detailZoomIndex > 0 || ZoomLevel < MapTileMath.MaximumZoom);
            CenterOnMeCommand = new RelayCommand(CenterOnSelf, () => _owner.SelfMapRegionX > 0 || _owner.SelfMapRegionY > 0);
            PanLeftCommand = new RelayCommand(() => CenterRegionX = MapTileMath.ClampRegionCoordinate(CenterRegionX - PanStep));
            PanRightCommand = new RelayCommand(() => CenterRegionX = MapTileMath.ClampRegionCoordinate(CenterRegionX + PanStep));
            PanUpCommand = new RelayCommand(() => CenterRegionY = MapTileMath.ClampRegionCoordinate(CenterRegionY + PanStep));
            PanDownCommand = new RelayCommand(() => CenterRegionY = MapTileMath.ClampRegionCoordinate(CenterRegionY - PanStep));
            _owner.PropertyChanged += OnOwnerPropertyChanged;
            _owner.MapOverlays.PropertyChanged += OnOverlaysPropertyChanged;
            _owner.NotesChanged += OnNotesChanged;
            _ = PlaceNotesAsync();
        }

        private void OnOverlaysPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MapOverlayState.Markers))
            {
                OnPropertyChanged(nameof(MapMarkers));
                OnPropertyChanged(nameof(MapMarkerSummary));
                OnPropertyChanged(nameof(MapDetailsText));
            }
        }

        private double PanStep => Math.Max(1, MapTileMath.TileRegions(ZoomLevel));

        public MapTileService MapTiles => _owner.MapTiles;

        public IReadOnlyList<MapDot> MapDots
        {
            get => _mapDots;
            private set => SetProperty(ref _mapDots, value);
        }

        public IReadOnlyList<MapLabel> MapLabels
        {
            get => _owner.RlvHidesLocation ? [] : _mapLabels;
            private set
            {
                if (SetProperty(ref _mapLabels, value))
                {
                    OnPropertyChanged(nameof(MapLabelSummary));
                    OnPropertyChanged(nameof(MapDetailsText));
                }
            }
        }

        public double CenterRegionX
        {
            get => _centerRegionX;
            set
            {
                if (SetProperty(ref _centerRegionX, MapTileMath.ClampRegionCoordinate(value)))
                {
                    OnPropertyChanged(nameof(MapSummary));
                    OnPropertyChanged(nameof(MapDetailsText));
                    ScheduleRegionReload();
                }
            }
        }

        public double CenterRegionY
        {
            get => _centerRegionY;
            set
            {
                if (SetProperty(ref _centerRegionY, MapTileMath.ClampRegionCoordinate(value)))
                {
                    OnPropertyChanged(nameof(MapSummary));
                    OnPropertyChanged(nameof(MapDetailsText));
                    ScheduleRegionReload();
                }
            }
        }

        public int ZoomLevel
        {
            get => _zoomLevel;
            set
            {
                var next = MapTileMath.ClampZoom(value);
                if (SetProperty(ref _zoomLevel, next))
                {
                    if (_detailZoomIndex != 0)
                    {
                        _detailZoomIndex = 0;
                        OnPropertyChanged(nameof(MapMagnification));
                    }

                    OnPropertyChanged(nameof(ZoomText));
                    OnPropertyChanged(nameof(MapSummary));
                    OnPropertyChanged(nameof(MapDetailsText));
                    if (next > DetailZoomLevel)
                    {
                        _agentLocationCancellation?.Cancel();
                        _agentLocationDots = [];
                        _agentDotLimitHit = false;
                    }

                    RefreshMapLabelsForZoom();
                    RefreshMapDots();
                    ZoomInCommand.RaiseCanExecuteChanged();
                    ZoomOutCommand.RaiseCanExecuteChanged();
                    ScheduleRegionReload();
                }
            }
        }

        public double MapMagnification => s_detailZoomLevels[_detailZoomIndex];

        public string ZoomText => _detailZoomIndex == 0
            ? $"Zoom {ZoomLevel} of {MapTileMath.MaximumZoom}"
            : $"Zoom {ZoomLevel} of {MapTileMath.MaximumZoom}, detail {MapMagnification:0}×";

        private void ZoomIn()
        {
            if (ZoomLevel > MapTileMath.MinimumZoom)
            {
                ZoomLevel = MapTileMath.ClampZoom(ZoomLevel - 1);
                return;
            }

            SetDetailZoom(_detailZoomIndex + 1);
        }

        private void ZoomOut()
        {
            if (_detailZoomIndex > 0)
            {
                SetDetailZoom(_detailZoomIndex - 1);
                return;
            }

            ZoomLevel = MapTileMath.ClampZoom(ZoomLevel + 1);
        }

        private void SetDetailZoom(int index)
        {
            var next = Math.Clamp(index, 0, s_detailZoomLevels.Length - 1);
            if (next == _detailZoomIndex)
            {
                return;
            }

            _detailZoomIndex = next;
            OnPropertyChanged(nameof(MapMagnification));
            OnPropertyChanged(nameof(ZoomText));
            OnPropertyChanged(nameof(MapSummary));
            OnPropertyChanged(nameof(MapDetailsText));
            ZoomInCommand.RaiseCanExecuteChanged();
            ZoomOutCommand.RaiseCanExecuteChanged();
        }

        public string MapSummary
        {
            get
            {
                var estimates = ZoomLevel > DetailZoomLevel
                    ? "Resident estimate dots are shown at zoom 3 or closer."
                    : ShowEstimatedResidentDots == true
                        ? $"{VisibleEstimateDotCount} anonymous resident dots shown; connected nearby regions use live named dots instead."
                        : "Estimated resident dots are hidden; connected nearby regions still show live named dots.";
                return $"{SelectedSummary} {ZoomText}. {MapDots.Count} dots. {estimates} Drag to pan or use the arrow buttons; use the mouse wheel or plus and minus to zoom.";
            }
        }

        public string MapDotSummary
        {
            get
            {
                if (ZoomLevel > DetailZoomLevel)
                {
                    return "Resident dots are shown at zoom 3 or closer.";
                }

                if (ShowEstimatedResidentDots == false)
                {
                    return "Estimated resident dots are hidden.";
                }

                return _agentDotLimitHit
                    ? $"{VisibleEstimateDotCount} anonymous resident dots in the nearest {MaximumDotRequestRegions} visible regions. Zoom in for more."
                    : $"{VisibleEstimateDotCount} anonymous resident dots in the loaded regions. Connected nearby regions show live named dots instead.";
            }
        }

        public string MapLabelSummary => $"{MapLabels.Count} region names in the current map view.";
        public string ViewportText => $"Map surface {Math.Round(_viewportWidth)} by {Math.Round(_viewportHeight)} pixels.";

        /// <summary>
        /// Screen-reader detail for the compact map status line. The visible window no longer has
        /// a Map details expander, but the accessible help text still describes what was loaded.
        /// </summary>
        public string MapDetailsText => $"{Status} {MapSummary} {MapLabelSummary} {MapDotSummary} {ViewportText} {MapMarkerSummary}";

        /// <summary>Layer overlays are shared with the Nearby mini map through <see cref="MapOverlayState"/>.</summary>
        public MapOverlayState Overlays => _owner.MapOverlays;

        public string MapMarkerSummary
        {
            get
            {
                var markers = MapMarkers;
                var infohubs = markers.Count(marker => marker.Kind == MapMarkerKind.Infohub);
                var land = markers.Count(marker => marker.Kind == MapMarkerKind.LandForSale);
                var events = markers.Count(marker => marker.Kind is MapMarkerKind.GeneralEvent or MapMarkerKind.ModerateEvent or MapMarkerKind.AdultEvent);
                return $"{infohubs} infohub icons, {land} land-for-sale icons, {events} event icons shown.";
            }
        }

        /// <summary>Shows anonymous map-service estimate dots for regions that are not connected.</summary>
        public bool ShowEstimatedResidentDots
        {
            get => _showEstimatedResidentDots;
            set
            {
                if (SetProperty(ref _showEstimatedResidentDots, value))
                {
                    RefreshMapDots();
                    OnPropertyChanged(nameof(MapDetailsText));
                }
            }
        }

        private int VisibleEstimateDotCount => MapDots.Count(dot =>
            dot.IsSelf == false
            && dot.IsLandmark == false
            && string.IsNullOrEmpty(dot.Name) == true);

        public bool ShowInfohubs
        {
            get => Overlays.ShowInfohubs;
            set
            {
                if (Overlays.ShowInfohubs != value)
                {
                    Overlays.ShowInfohubs = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(MapMarkerSummary));
                }
            }
        }

        public bool ShowLandForSale
        {
            get => Overlays.ShowLandForSale;
            set
            {
                if (Overlays.ShowLandForSale != value)
                {
                    Overlays.ShowLandForSale = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(MapMarkerSummary));
                }
            }
        }

        public bool ShowGeneralEvents
        {
            get => Overlays.ShowGeneralEvents;
            set
            {
                if (Overlays.ShowGeneralEvents != value)
                {
                    Overlays.ShowGeneralEvents = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(MapMarkerSummary));
                }
            }
        }

        public bool ShowModerateEvents
        {
            get => Overlays.ShowModerateEvents;
            set
            {
                if (Overlays.ShowModerateEvents != value)
                {
                    Overlays.ShowModerateEvents = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(MapMarkerSummary));
                }
            }
        }

        public bool ShowAdultEvents
        {
            get => Overlays.ShowAdultEvents;
            set
            {
                if (Overlays.ShowAdultEvents != value)
                {
                    Overlays.ShowAdultEvents = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(MapMarkerSummary));
                }
            }
        }

        public double TargetMarkerX
        {
            get => _targetMarkerX;
            private set => SetProperty(ref _targetMarkerX, value);
        }

        public double TargetMarkerY
        {
            get => _targetMarkerY;
            private set => SetProperty(ref _targetMarkerY, value);
        }

        public RelayCommand ZoomInCommand { get; }
        public RelayCommand ZoomOutCommand { get; }
        public RelayCommand CenterOnMeCommand { get; }
        public RelayCommand PanLeftCommand { get; }
        public RelayCommand PanRightCommand { get; }
        public RelayCommand PanUpCommand { get; }
        public RelayCommand PanDownCommand { get; }

        public ObservableCollection<MapRegionRow> Regions { get; } = [];

        public MapRegionRow? SelectedRegion
        {
            get => _selectedRegion;
            set
            {
                if (SetProperty(ref _selectedRegion, value))
                {
                    if (value is not null)
                    {
                        _targetRegionX = value.Region.X;
                        _targetRegionY = value.Region.Y;
                    }

                    OnPropertyChanged(nameof(SelectedSummary));
                    OnPropertyChanged(nameof(MapSummary));
                    OnPropertyChanged(nameof(MapDetailsText));
                    TeleportCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string SelectedSummary => SelectedRegion is null
            ? "No region selected."
            : $"{SelectedRegion.AccessibleName}.";

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    FindCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string Status
        {
            get => _status;
            internal set
            {
                if (SetProperty(ref _status, value))
                {
                    OnPropertyChanged(nameof(MapDetailsText));
                }
            }
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            private set
            {
                if (SetProperty(ref _errorMessage, value))
                {
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        public bool HasError => ErrorMessage.Length > 0;

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    RefreshCommand.RaiseCanExecuteChanged();
                    FindCommand.RaiseCanExecuteChanged();
                    TeleportCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string TargetX
        {
            get => _targetX;
            set => SetProperty(ref _targetX, value);
        }

        public string TargetY
        {
            get => _targetY;
            set => SetProperty(ref _targetY, value);
        }

        public string TargetZ
        {
            get => _targetZ;
            set => SetProperty(ref _targetZ, value);
        }

        public AsyncRelayCommand RefreshCommand { get; }
        public AsyncRelayCommand FindCommand { get; }
        public AsyncRelayCommand TeleportCommand { get; }

        private void OnOwnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.MapDots))
            {
                RefreshMapDots();
                NoticeOwnRegion();
                OnPropertyChanged(nameof(MapSummary));
                OnPropertyChanged(nameof(MapDetailsText));
                CenterOnMeCommand.RaiseCanExecuteChanged();
            }
            else if (e.PropertyName == nameof(MainViewModel.RlvAllowsTeleportToLocation))
            {
                TeleportCommand.RaiseCanExecuteChanged();
            }
            else if (e.PropertyName == nameof(MainViewModel.RlvHidesLocation))
            {
                // The rows read their names again when the list hands them out anew
                var rows = Regions.ToArray();
                var selected = SelectedRegion;
                Regions.Clear();
                foreach (var row in rows)
                {
                    Regions.Add(row);
                }

                SelectedRegion = selected;
                RefreshMapLabelsForZoom();
                OnPropertyChanged(nameof(MapLabels));
                OnPropertyChanged(nameof(MapLabelSummary));
                OnPropertyChanged(nameof(SelectedSummary));
                OnPropertyChanged(nameof(MapSummary));
                OnPropertyChanged(nameof(MapDetailsText));
            }
            else if (e.PropertyName == nameof(MainViewModel.TrackedTarget))
            {
                OnPropertyChanged(nameof(IsTracking));
                OnPropertyChanged(nameof(TrackingText));
                StopTrackingCommand.RaiseCanExecuteChanged();
            }
        }

        /// <summary>True while the tracker beacon has a target (the Stop tracking button).</summary>
        public bool IsTracking => _owner.IsTracking;

        public string TrackingText => _owner.TrackedTarget is { } target ? $"Tracking {target.Name}" : string.Empty;

        public RelayCommand StopTrackingCommand { get; }

        private void RefreshMapDots()
        {
            var showResidentDots = ZoomLevel <= DetailZoomLevel;
            var connectedGrids = _owner.ConnectedRegionGrids;
            // The world map shows named live residents (self, friends, and everyone tracked in
            // connected regions) plus landmarks. Anonymous mini-map estimates are not reused here.
            var dots = _owner.MapDots
                .Where(dot => dot.IsSelf == true || dot.IsLandmark == true || string.IsNullOrEmpty(dot.Name) == false)
                .Where(dot => showResidentDots || dot.IsSelf == true || dot.IsFriend == true || dot.IsLandmark == true)
                .ToList();
            if (showResidentDots == true && ShowEstimatedResidentDots == true)
            {
                dots.AddRange(_agentLocationDots.Where(dot =>
                    connectedGrids.Contains(((int)Math.Floor(dot.RegionX), (int)Math.Floor(dot.RegionY))) == false));
            }

            // The place or person the map was opened for; the user has a dot already
            if (_landmarkTarget is { } target && (target.IsFriend == false || target.AvatarId != Guid.Empty))
            {
                dots.RemoveAll(dot => dot.Id != Guid.Empty && dot.Id == target.AvatarId);
                dots.Add(new MapDot(
                    target.MapRegionX,
                    target.MapRegionY,
                    target.MapMarkerLabel,
                    IsFriend: target.IsFriend,
                    IsLandmark: target.IsFriend == false,
                    Id: target.AvatarId));
            }

            MapDots = dots;
            NoticeVisits();

            OnPropertyChanged(nameof(MapSummary));
            OnPropertyChanged(nameof(MapDotSummary));
            OnPropertyChanged(nameof(MapDetailsText));
        }

        private void RefreshMapLabelsForZoom()
        {
            MapLabels = ZoomLevel <= DetailZoomLevel
                ? Regions.Select(row => new MapLabel(row.Region.X, row.Region.Y, row.Name)).ToArray()
                : [];
        }

        private Task EnsureMapLayersAsync(CancellationToken token)
        {
            return _owner.MapOverlays.EnsureLoadedAsync(_owner.Client, token);
        }

        /// <summary>Centres the map on a landmark and draws its marker. Loads the current map first when needed.</summary>
        public async Task FocusLandmarkAsync(LandmarkTarget target)
        {
            ArgumentNullException.ThrowIfNull(target);
            _landmarkTarget = target;
            if (Regions.Count == 0 && IsBusy == false)
            {
                await LoadAroundCurrentRegionAsync().ConfigureAwait(true);
            }

            var row = Regions.FirstOrDefault(candidate =>
                candidate.Region.X == target.GridX && candidate.Region.Y == target.GridY);
            if (row is null)
            {
                row = new MapRegionRow(new MapRegion(
                    (ushort)Math.Clamp(target.GridX, 0, ushort.MaxValue),
                    (ushort)Math.Clamp(target.GridY, 0, ushort.MaxValue),
                    target.RegionName,
                    0,
                    0,
                    0,
                    0,
                    Guid.Empty));
                Regions.Insert(0, row);
            }

            SelectedRegion = row;
            _targetRegionX = target.GridX;
            _targetRegionY = target.GridY;
            CenterRegionX = target.MapRegionX;
            CenterRegionY = target.MapRegionY;
            TargetX = target.LocalX.ToString("0", CultureInfo.InvariantCulture);
            TargetY = target.LocalY.ToString("0", CultureInfo.InvariantCulture);
            TargetZ = target.LocalZ.ToString("0", CultureInfo.InvariantCulture);
            RefreshMapDots();
            OnPropertyChanged(nameof(HasSelection));
            ShowSelectionCommand.RaiseCanExecuteChanged();
            TargetMarkerX = double.NaN;
            TargetMarkerY = double.NaN;
            if (ZoomLevel <= DetailZoomLevel
                && MapLabels.Any(label => label.RegionX == target.GridX && label.RegionY == target.GridY) == false)
            {
                MapLabels = _mapLabels.Append(new MapLabel(target.GridX, target.GridY, target.RegionName)).ToArray();
            }

            _isStatusAboutPlace = true;
            Status = $"{(target.IsFriend ? "Resident" : "Landmark")}: {target.CoordinatesText}.{(DistanceText(target.MapRegionX, target.MapRegionY) is { Length: > 0 } away ? $" {away}." : string.Empty)}";
            // LLFloaterWorldMap::trackLandmark / trackAvatarID: focusing a landmark or a friend tracks it (TB1).
            if (target.IsFriend == false)
            {
                _owner.TrackLandmark(target);
            }
            else if (target.AvatarId != Guid.Empty)
            {
                _owner.TrackAvatar(target.AvatarId, target.Name, target.GridX * 256.0 + target.LocalX, target.GridY * 256.0 + target.LocalY, target.LocalZ);
            }

            OnPropertyChanged(nameof(MapSummary));
                    OnPropertyChanged(nameof(MapDetailsText));
        }

        /// <summary>Updates the drawable viewport used to decide which regions should be loaded.</summary>
        public void SetViewportSize(double width, double height)
        {
            if (double.IsFinite(width) == false || double.IsFinite(height) == false || width < 1 || height < 1)
            {
                return;
            }

            if (Math.Abs(_viewportWidth - width) < 1 && Math.Abs(_viewportHeight - height) < 1)
            {
                return;
            }

            _viewportWidth = width;
            _viewportHeight = height;
            OnPropertyChanged(nameof(ViewportText));
            OnPropertyChanged(nameof(MapDetailsText));
            if (_owner.Client is not null)
            {
                ScheduleRegionReload();
            }
        }

        private void CenterOnSelf()
        {
            if (_owner.SelfMapRegionX <= 0 && _owner.SelfMapRegionY <= 0)
            {
                return;
            }

            CenterRegionX = _owner.SelfMapRegionX;
            CenterRegionY = _owner.SelfMapRegionY;
            Status = "Centred the map on your avatar.";
        }

        public void SelectMapPoint(double regionX, double regionY)
        {
            var gridX = (int)Math.Floor(regionX);
            var gridY = (int)Math.Floor(regionY);
            var row = Regions.FirstOrDefault(candidate => candidate.Region.X == gridX && candidate.Region.Y == gridY);
            if (row is not null)
            {
                SelectedRegion = row;
            }

            if (_landmarkTarget is not null)
            {
                _landmarkTarget = null;
                RefreshMapDots();
            }

            _targetRegionX = gridX;
            _targetRegionY = gridY;
            OnPropertyChanged(nameof(HasSelection));
            ShowSelectionCommand.RaiseCanExecuteChanged();
            TargetMarkerX = regionX;
            TargetMarkerY = regionY;
            TargetX = ((regionX - gridX) * 256).ToString("0", CultureInfo.InvariantCulture);
            TargetY = ((regionY - gridY) * 256).ToString("0", CultureInfo.InvariantCulture);
            _isStatusAboutPlace = true;
            Status = DescribeSelection();

            // LLWorldMapView::handleMouseUp tracks the clicked point (TB1); the height is the Z field, else the agent's.
            var z = float.TryParse(TargetZ, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedZ) && float.IsFinite(parsedZ)
                ? parsedZ
                : (float)(_owner.Client?.Avatar.Location?.GlobalZ ?? 0);
            var name = string.Create(CultureInfo.InvariantCulture, $"{row?.Name ?? $"{gridX}, {gridY}"} ({TargetX}, {TargetY}, {z:0})");
            _owner.TrackLocation(regionX * 256.0, regionY * 256.0, z, name);
        }

        /// <summary>The map's Stop tracking control (LLFloaterWorldMap::onClearBtn).</summary>
        public void StopTracking() => _owner.StopTracking("map");

        public async Task LoadAroundCurrentRegionAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                Status = "Sign in to Second Life first.";
                return;
            }

            _regionCache.Clear();
            _agentDotCache.Clear();
            _owner.MapOverlays.Invalidate();
            IsBusy = true;
            ErrorMessage = string.Empty;
            _isStatusAboutPlace = false;
            Status = "Loading nearby map regions…";
            try
            {
                var current = client.Regions.Current;
                if (current is null)
                {
                    Status = "The current region is not known yet.";
                    return;
                }

                var gridX = (int)((current.Handle >> 32) / 256);
                var gridY = (int)((current.Handle & 0xFFFF_FFFF) / 256);
                await LoadRegionsAroundAsync(gridX, gridY, current.Name, announce: true, recenter: true, _owner.SessionToken).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "The map could not be loaded.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Polite);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void ScheduleRegionReload()
        {
            if (_suppressRegionReload == true)
            {
                return;
            }

            if (_loadingRegions == true)
            {
                _regionReloadPending = true;
                return;
            }

            if (_owner.Client is null)
            {
                return;
            }

            _regionReloadCancellation?.Cancel();
            var source = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
            _regionReloadCancellation = source;
            _ = ReloadAfterMapMoveAsync(source);
        }

        private async Task ReloadAfterMapMoveAsync(CancellationTokenSource source)
        {
            try
            {
                await Task.Delay(450, source.Token).ConfigureAwait(true);
                var gridX = (int)Math.Floor(Math.Clamp(CenterRegionX, 0, ushort.MaxValue));
                var gridY = (int)Math.Floor(Math.Clamp(CenterRegionY, 0, ushort.MaxValue));
                await LoadRegionsAroundAsync(gridX, gridY, selectName: null, announce: false, recenter: false, source.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "The map could not be refreshed.";
            }
            finally
            {
                if (ReferenceEquals(_regionReloadCancellation, source))
                {
                    _regionReloadCancellation = null;
                }

                source.Dispose();
            }
        }

        /// <summary>
        /// Loads the regions that are actually inside the drawable viewport, its labels, and the
        /// anonymous agent dots for those regions. Region names stay visible from the cache while
        /// the viewport's current blocks are refreshed.
        /// </summary>
        private async Task LoadRegionsAroundAsync(
            int gridX,
            int gridY,
            string? selectName,
            bool announce,
            bool recenter,
            CancellationToken token)
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            _loadingRegions = true;
            _regionReloadPending = false;
            ErrorMessage = string.Empty;
            try
            {
                if (recenter == true)
                {
                    _suppressRegionReload = true;
                    try
                    {
                        CenterRegionX = gridX + 0.5;
                        CenterRegionY = gridY + 0.5;
                    }
                    finally
                    {
                        _suppressRegionReload = false;
                    }
                }

                var previousSelectionX = SelectedRegion?.Region.X;
                var previousSelectionY = SelectedRegion?.Region.Y;
                var bounds = GetVisibleRegionBounds();
                var cached = _regionCache.GetVisible(bounds.MinX, bounds.MinY, bounds.MaxX, bounds.MaxY);
                ApplyRegions(cached, gridX, gridY, selectName, previousSelectionX, previousSelectionY);
                RebuildAgentLocationDots(cached);

                var fetched = Array.Empty<MapRegion>();
                if (token.IsCancellationRequested == false)
                {
                    try
                    {
                        fetched = (await client.Map
                                .GetRegionsInAreaAsync(
                                    (ushort)bounds.MinX,
                                    (ushort)bounds.MinY,
                                    (ushort)bounds.MaxX,
                                    (ushort)bounds.MaxY,
                                    token)
                                .ConfigureAwait(true))
                            .Where(region => IsInside(region, bounds))
                            .ToArray();
                        _regionCache.Store(fetched);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException && token.IsCancellationRequested == false)
                    {
                        if (cached.Count == 0)
                        {
                            throw;
                        }

                        ErrorMessage = $"Some map regions could not be refreshed: {ErrorText.Describe(exception)}";
                    }
                }

                var merged = cached
                    .Concat(fetched)
                    .Where(region => IsInside(region, bounds))
                    .GroupBy(region => region.RegionHandle)
                    .Select(group => group.Last())
                    .ToArray();
                ApplyRegions(merged, gridX, gridY, selectName, previousSelectionX, previousSelectionY);
                RebuildAgentLocationDots(merged);
                _ = RefreshAgentLocationsAsync(merged, _owner.SessionToken);
                _ = EnsureMapLayersAsync(_owner.SessionToken);
                var loaded = bounds.Limited
                    ? $"Showing the central {bounds.MaxX - bounds.MinX + 1} by {bounds.MaxY - bounds.MinY + 1} regions. Zoom in to see the full area."
                    : $"{Regions.Count} regions loaded around grid {gridX}, {gridY}.";
                if (_isStatusAboutPlace == false)
                {
                    Status = loaded;
                }

                if (announce == true)
                {
                    _owner.Announcer.Announce($"{Regions.Count} map regions loaded.", AnnouncementPriority.Polite);
                }
            }
            finally
            {
                _loadingRegions = false;
                if (_regionReloadPending == true)
                {
                    ScheduleRegionReload();
                }
            }
        }

        private VisibleRegionBounds GetVisibleRegionBounds()
        {
            var scale = Math.Max(0.01, MapTileMath.PixelsPerRegion(ZoomLevel));
            var halfWidth = _viewportWidth / (2 * scale);
            var halfHeight = _viewportHeight / (2 * scale);
            var minX = (int)Math.Floor(CenterRegionX - halfWidth);
            var maxX = (int)Math.Ceiling(CenterRegionX + halfWidth) - 1;
            var minY = (int)Math.Floor(CenterRegionY - halfHeight);
            var maxY = (int)Math.Ceiling(CenterRegionY + halfHeight) - 1;
            minX = Math.Clamp(minX, 0, MapGridMaximum);
            maxX = Math.Clamp(maxX, 0, MapGridMaximum);
            minY = Math.Clamp(minY, 0, MapGridMaximum);
            maxY = Math.Clamp(maxY, 0, MapGridMaximum);
            var width = Math.Max(1, maxX - minX + 1);
            var height = Math.Max(1, maxY - minY + 1);
            var limited = false;
            if ((long)width * height > MaximumVisibleRegions)
            {
                limited = true;
                var ratio = Math.Sqrt(MaximumVisibleRegions / (double)((long)width * height));
                var limitedWidth = Math.Max(1, (int)Math.Floor(width * ratio));
                var limitedHeight = Math.Max(1, (int)Math.Floor(height * ratio));
                var centerX = (minX + maxX) / 2;
                var centerY = (minY + maxY) / 2;
                minX = Math.Clamp(centerX - limitedWidth / 2, 0, MapGridMaximum);
                maxX = Math.Clamp(minX + limitedWidth - 1, 0, MapGridMaximum);
                minY = Math.Clamp(centerY - limitedHeight / 2, 0, MapGridMaximum);
                maxY = Math.Clamp(minY + limitedHeight - 1, 0, MapGridMaximum);
            }

            return new VisibleRegionBounds(minX, minY, maxX, maxY, limited);
        }

        private static bool IsInside(MapRegion region, VisibleRegionBounds bounds)
        {
            return region.X >= bounds.MinX && region.X <= bounds.MaxX
                && region.Y >= bounds.MinY && region.Y <= bounds.MaxY;
        }

        private void ApplyRegions(
            IReadOnlyList<MapRegion> regions,
            int gridX,
            int gridY,
            string? selectName,
            int? previousSelectionX,
            int? previousSelectionY)
        {
            var ordered = regions
                .OrderBy(region => Math.Abs(region.X - gridX) + Math.Abs(region.Y - gridY))
                .ToArray();
            Regions.Clear();
            foreach (var region in ordered)
            {
                Regions.Add(new MapRegionRow(region, _owner));
            }

            RefreshMapLabelsForZoom();
            var selected = selectName is { Length: > 0 }
                ? Regions.FirstOrDefault(row => string.Equals(row.Region.Name, selectName, StringComparison.CurrentCultureIgnoreCase))
                    ?? Regions.FirstOrDefault(row => row.Region.X == gridX && row.Region.Y == gridY)
                : Regions.FirstOrDefault(row => row.Region.X == previousSelectionX && row.Region.Y == previousSelectionY);
            if (selected is null && selectName is { Length: > 0 })
            {
                var fallback = new MapRegion(
                    (ushort)Math.Clamp(gridX, 0, MapGridMaximum),
                    (ushort)Math.Clamp(gridY, 0, MapGridMaximum),
                    selectName,
                    0,
                    0,
                    0,
                    0,
                    Guid.Empty);
                selected = new MapRegionRow(fallback, _owner);
                Regions.Insert(0, selected);
                if (ZoomLevel <= DetailZoomLevel)
                {
                    MapLabels = _mapLabels.Append(new MapLabel(fallback.X, fallback.Y, fallback.Name)).ToArray();
                }
            }

            if (selected is not null)
            {
                SelectedRegion = selected;
            }
            else if (SelectedRegion is not null && Regions.Contains(SelectedRegion) == false)
            {
                SelectedRegion = null;
            }
        }

        /// <summary>
        /// Rebuilds the anonymous dot set from the per-region cache. A pan or zoom therefore keeps
        /// the dots that are already known until the missing regions answer.
        /// </summary>
        private void RebuildAgentLocationDots(IReadOnlyList<MapRegion> regions)
        {
            var now = TrueTime.UtcNow;
            var dots = new List<MapDot>();
            var here = _owner.Client?.Avatar.Location is { } at ? ((int)(at.GlobalX / 256), (int)(at.GlobalY / 256)) : (-1, -1);
            foreach (var row in Regions)
            {
                var handle = row.Region.RegionHandle;
                var people = _agentDotCache.TryGetValue(handle, out var counted) && counted.ExpiresAt > now ? counted.People : 0;
                row.People = people + ((row.Region.X, row.Region.Y) == here ? 1 : 0); // The grid leaves out the one who asks
            }

            OnPropertyChanged(nameof(SelectedSummary));
            foreach (var region in regions.Where(region => region.Exists))
            {
                if (_agentDotCache.TryGetValue(region.RegionHandle, out var cached) && cached.ExpiresAt > now)
                {
                    dots.AddRange(cached.Dots);
                }
            }

            _agentLocationDots = dots
                .GroupBy(dot => (Math.Round(dot.RegionX, 4), Math.Round(dot.RegionY, 4)))
                .Select(group => group.First())
                .ToArray();
            RefreshMapDots();
        }

        /// <summary>
        /// Requests anonymous resident dots only for visible regions that have no fresh cache entry.
        /// At far zoom levels the nearest regions are fetched in small batches; the rest are skipped
        /// and the summary explains the limit instead of flooding the grid with requests.
        /// </summary>
        private async Task RefreshAgentLocationsAsync(IReadOnlyList<MapRegion> regions, CancellationToken token)
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            if (ZoomLevel > DetailZoomLevel)
            {
                if (_agentLocationDots.Count > 0)
                {
                    _agentLocationDots = [];
                    _agentDotLimitHit = false;
                    RefreshMapDots();
                }

                return;
            }

            var allVisible = regions
                .Where(region => region.Exists)
                .OrderBy(region => Math.Abs(region.X - CenterRegionX) + Math.Abs(region.Y - CenterRegionY))
                .ToArray();
            var limitHit = allVisible.Length > MaximumDotRequestRegions;
            if (_agentDotLimitHit != limitHit)
            {
                _agentDotLimitHit = limitHit;
                OnPropertyChanged(nameof(MapDotSummary));
            }

            var visible = allVisible.Take(MaximumDotRequestRegions).ToArray();
            var now = TrueTime.UtcNow;
            var missing = visible
                .Where(region => _agentDotCache.TryGetValue(region.RegionHandle, out var cached) == false || cached.ExpiresAt <= now)
                .Select(region => region.RegionHandle)
                .Distinct()
                .ToArray();
            if (missing.Length == 0)
            {
                return;
            }

            var version = Interlocked.Increment(ref _agentLocationLoadVersion);
            _agentLocationCancellation?.Cancel();
            var source = CancellationTokenSource.CreateLinkedTokenSource(token);
            _agentLocationCancellation = source;
            try
            {
                foreach (var batch in missing.Chunk(AgentDotBatchSize))
                {
                    var items = await client.Map
                        .GetAgentLocationsAsync(batch, TimeSpan.FromSeconds(4), source.Token)
                        .ConfigureAwait(true);
                    if (token.IsCancellationRequested || version != Volatile.Read(ref _agentLocationLoadVersion))
                    {
                        return;
                    }

                    ApplyAgentLocations(visible, batch, items);
                    RebuildAgentLocationDots(regions);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                // Agent locations are an optional overlay; other map data still loads without them.
            }
            finally
            {
                if (ReferenceEquals(_agentLocationCancellation, source))
                {
                    _agentLocationCancellation = null;
                }

                source.Dispose();
            }
        }

        private void ApplyAgentLocations(
            IReadOnlyList<MapRegion> visible,
            IReadOnlyList<ulong> batch,
            IReadOnlyList<MapItem> items)
        {
            var nearby = _owner.MapDots;
            var dotsByRegion = new Dictionary<(uint X, uint Y), List<MapDot>>();
            var peopleByRegion = new Dictionary<(uint X, uint Y), int>();
            foreach (var item in items)
            {
                var x = item.X / 256.0;
                var y = item.Y / 256.0;
                var key = ((uint)Math.Floor(x), (uint)Math.Floor(y));
                peopleByRegion[key] = peopleByRegion.GetValueOrDefault(key) + Math.Max(item.Extra, 0);
                if (nearby.Any(dot =>
                    Math.Abs(dot.RegionX - x) < 0.02
                    && Math.Abs(dot.RegionY - y) < 0.02))
                {
                    continue;
                }

                if (dotsByRegion.TryGetValue(key, out var list) == false)
                {
                    list = [];
                    dotsByRegion[key] = list;
                }

                list.Add(new MapDot(x, y, string.Empty));
            }

            var expires = TrueTime.UtcNow + AgentDotLifetime;
            var requested = batch.ToHashSet();
            foreach (var region in visible)
            {
                if (requested.Contains(region.RegionHandle) == false)
                {
                    continue;
                }

                var key = ((uint)region.X, (uint)region.Y);
                _agentDotCache[region.RegionHandle] = new CachedAgentDots(
                    expires,
                    dotsByRegion.GetValueOrDefault(key) ?? [],
                    peopleByRegion.GetValueOrDefault(key));
            }
        }

        private async Task TeleportAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            if (!float.TryParse(TargetX, NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !float.TryParse(TargetY, NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                || !float.TryParse(TargetZ, NumberStyles.Float, CultureInfo.InvariantCulture, out var z)
                || x is < 0 or >= 256 || y is < 0 or >= 256 || z < 0)
            {
                ErrorMessage = "Enter numeric X and Y between 0 and 256, and a non-negative Z.";
                return;
            }

            var targetX = _targetRegionX;
            var targetY = _targetRegionY;
            if (targetX == 0 && targetY == 0 && SelectedRegion is { } selected)
            {
                targetX = selected.Region.X;
                targetY = selected.Region.Y;
            }

            var targetRow = Regions.FirstOrDefault(row => row.Region.X == targetX && row.Region.Y == targetY);
            var targetName = targetRow?.Name ?? $"{targetX}, {targetY}";
            IsBusy = true;
            ErrorMessage = string.Empty;
            _isStatusAboutPlace = false;
            Status = $"Teleporting to {targetName}…";
            try
            {
                var handle = RegionsClient.HandleFromGlobal(targetX * 256.0, targetY * 256.0);
                var entered = await client.Teleport
                    .ToRegionAsync(handle, new Vector3(x, y, z), Vector3.UnitX, _owner.SessionToken)
                    .ConfigureAwait(true);
                Status = $"Arrived in {_owner.RlvLocationText(entered.Name)}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Teleport failed.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private readonly record struct VisibleRegionBounds(int MinX, int MinY, int MaxX, int MaxY, bool Limited);

        private sealed record CachedAgentDots(DateTimeOffset ExpiresAt, IReadOnlyList<MapDot> Dots, int People);

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
        }

        public void Dispose()
        {
            _owner.PropertyChanged -= OnOwnerPropertyChanged;
            _owner.MapOverlays.PropertyChanged -= OnOverlaysPropertyChanged;
            _owner.NotesChanged -= OnNotesChanged;
            _regionReloadCancellation?.Cancel();
            _agentLocationCancellation?.Cancel();
        }
    }
}
