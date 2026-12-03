using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using System.ComponentModel;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed class MapRegionRow
    {
        public MapRegionRow(MapRegion region)
        {
            Region = region;
        }

        public MapRegion Region { get; }
        public string Name => string.IsNullOrWhiteSpace(Region.Name) ? "(unnamed region)" : Region.Name;
        public string Coordinates => $"{Region.X}, {Region.Y}";
        public string Maturity => Region.Access switch
        {
            13 => "PG",
            21 => "Mature",
            42 => "Adult",
            _ => "Unknown maturity",
        };

        public string Agents => Region.Agents == 0 ? "No agents" : $"{Region.Agents} agents";
        public string AccessibleName => $"{Name}, grid {Coordinates}, {Maturity}, {Agents}";
    }

    /// <summary>Region map browsing and teleporting.</summary>
    public sealed class MapViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private MapRegionRow? _selectedRegion;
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
        private CancellationTokenSource? _regionReloadCancellation;
        private bool _loadingRegions;
        private bool _regionReloadPending;
        private bool _suppressRegionReload;
        private CancellationTokenSource? _agentLocationCancellation;

        public MapViewModel(MainViewModel owner)
        {
            _owner = owner;
            _mapDots = owner.MapDots;
            RefreshCommand = new AsyncRelayCommand(LoadAroundCurrentRegionAsync, () => !IsBusy, ReportError);
            FindCommand = new AsyncRelayCommand(FindRegionAsync, () => !IsBusy && SearchText.Trim().Length > 0, ReportError);
            TeleportCommand = new AsyncRelayCommand(TeleportAsync, () => IsBusy == false, ReportError);
            // A lower tile level shows fewer regions at a larger scale, so zooming in decreases it.
            ZoomInCommand = new RelayCommand(() => ZoomLevel = MapTileMath.ClampZoom(ZoomLevel - 1), () => ZoomLevel > MapTileMath.MinimumZoom);
            ZoomOutCommand = new RelayCommand(() => ZoomLevel = MapTileMath.ClampZoom(ZoomLevel + 1), () => ZoomLevel < MapTileMath.MaximumZoom);
            CenterOnMeCommand = new RelayCommand(CenterOnSelf, () => _owner.SelfMapRegionX > 0 || _owner.SelfMapRegionY > 0);
            PanLeftCommand = new RelayCommand(() => CenterRegionX = MapTileMath.ClampRegionCoordinate(CenterRegionX - PanStep));
            PanRightCommand = new RelayCommand(() => CenterRegionX = MapTileMath.ClampRegionCoordinate(CenterRegionX + PanStep));
            PanUpCommand = new RelayCommand(() => CenterRegionY = MapTileMath.ClampRegionCoordinate(CenterRegionY + PanStep));
            PanDownCommand = new RelayCommand(() => CenterRegionY = MapTileMath.ClampRegionCoordinate(CenterRegionY - PanStep));
            _owner.PropertyChanged += OnOwnerPropertyChanged;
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
            get => _mapLabels;
            private set => SetProperty(ref _mapLabels, value);
        }

        public double CenterRegionX
        {
            get => _centerRegionX;
            set
            {
                if (SetProperty(ref _centerRegionX, MapTileMath.ClampRegionCoordinate(value)))
                {
                    OnPropertyChanged(nameof(MapSummary));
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
                    OnPropertyChanged(nameof(ZoomText));
                    OnPropertyChanged(nameof(MapSummary));
                    ZoomInCommand.RaiseCanExecuteChanged();
                    ZoomOutCommand.RaiseCanExecuteChanged();
                    ScheduleRegionReload();
                }
            }
        }

        public string ZoomText => $"Zoom {ZoomLevel} of {MapTileMath.MaximumZoom}";

        public string MapSummary => $"{SelectedSummary} {ZoomText}. {MapDots.Count} dots, including {_agentLocationDots.Count} anonymous resident dots. Drag to pan or use the arrow buttons; use the mouse wheel or plus and minus to zoom.";
        public string MapDotSummary => $"{_agentLocationDots.Count} anonymous resident dots in the loaded regions.";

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
                    TeleportCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string SelectedSummary => SelectedRegion is null
            ? "No region selected."
            : $"{SelectedRegion.Name}, grid {SelectedRegion.Coordinates}, {SelectedRegion.Maturity}, {SelectedRegion.Agents}.";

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
            private set => SetProperty(ref _status, value);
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
                OnPropertyChanged(nameof(MapSummary));
                CenterOnMeCommand.RaiseCanExecuteChanged();
            }
        }

        private void RefreshMapDots()
        {
            MapDots = _landmarkTarget is { } target
                ? [new MapDot(target.MapRegionX, target.MapRegionY, target.MapMarkerLabel, IsLandmark: true)]
                : [.. _owner.MapDots, .. _agentLocationDots];
            OnPropertyChanged(nameof(MapSummary));
            OnPropertyChanged(nameof(MapDotSummary));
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
            MapDots = [new MapDot(target.MapRegionX, target.MapRegionY, target.MapMarkerLabel, IsLandmark: true)];
            if (MapLabels.Any(label => label.RegionX == target.GridX && label.RegionY == target.GridY) == false)
            {
                MapLabels = MapLabels.Append(new MapLabel(target.GridX, target.GridY, target.RegionName)).ToArray();
            }

            Status = $"Landmark: {target.CoordinatesText}.";
            OnPropertyChanged(nameof(MapSummary));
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

            _targetRegionX = gridX;
            _targetRegionY = gridY;
            TargetX = ((regionX - gridX) * 256).ToString("0", CultureInfo.InvariantCulture);
            TargetY = ((regionY - gridY) * 256).ToString("0", CultureInfo.InvariantCulture);
            Status = row is null
                ? $"Selected map point {gridX}, {gridY}."
                : $"Selected {row.Name} at {TargetX}, {TargetY}.";
        }

        public async Task LoadAroundCurrentRegionAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                Status = "Sign in to Second Life first.";
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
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
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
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
        /// Loads the region block around the map centre, its labels, and the anonymous agent dots for
        /// every loaded region, so remote regions show residents without connecting to them.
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
            try
            {
                var minX = (ushort)Math.Max(0, gridX - 6);
                var minY = (ushort)Math.Max(0, gridY - 6);
                var maxX = (ushort)Math.Min(ushort.MaxValue, gridX + 6);
                var maxY = (ushort)Math.Min(ushort.MaxValue, gridY + 6);
                var regions = (await client.Map.GetRegionsAsync(minX, minY, maxX, maxY, token).ConfigureAwait(true)).ToList();
                if (selectName is { Length: > 0 } name
                    && regions.Any(region => region.X == gridX && region.Y == gridY
                        || string.Equals(region.Name, name, StringComparison.CurrentCultureIgnoreCase)) == false)
                {
                    try
                    {
                        regions.Add(await client.Map.GetRegionAsync(name, token).ConfigureAwait(true));
                    }
                    catch (Exception)
                    {
                        // The square query still gives a useful map even when the current region lookup fails.
                    }
                }

                var previousSelectionX = SelectedRegion?.Region.X;
                var previousSelectionY = SelectedRegion?.Region.Y;
                Regions.Clear();
                foreach (var region in regions.OrderBy(region => Math.Abs(region.X - gridX) + Math.Abs(region.Y - gridY)))
                {
                    Regions.Add(new MapRegionRow(region));
                }

                MapLabels = Regions
                    .Select(row => new MapLabel(row.Region.X, row.Region.Y, row.Name))
                    .ToArray();
                _suppressRegionReload = true;
                try
                {
                    if (recenter == true)
                    {
                        CenterRegionX = gridX + 0.5;
                        CenterRegionY = gridY + 0.5;
                    }
                }
                finally
                {
                    _suppressRegionReload = false;
                }
                var selected = selectName is { Length: > 0 }
                    ? Regions.FirstOrDefault(row => string.Equals(row.Name, selectName, StringComparison.CurrentCultureIgnoreCase))
                        ?? Regions.FirstOrDefault(row => row.Region.X == gridX && row.Region.Y == gridY)
                    : Regions.FirstOrDefault(row => row.Region.X == previousSelectionX && row.Region.Y == previousSelectionY);
                if (selected is not null)
                {
                    SelectedRegion = selected;
                }

                _agentLocationDots = Array.Empty<MapDot>();
                RefreshMapDots();
                var handles = Regions
                    .Select(row => row.Region)
                    .Where(region => region.Exists)
                    .Select(region => region.RegionHandle)
                    .Distinct()
                    .ToArray();
                _ = LoadAgentLocationsAsync(handles, _owner.SessionToken);
                Status = selectName is { Length: > 0 }
                    ? $"{Regions.Count} regions loaded around {selectName}."
                    : $"{Regions.Count} regions loaded around grid {gridX}, {gridY}.";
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

        /// <summary>
        /// Requests the anonymous agent-location layer for every loaded map region. The reply carries
        /// only global positions, so the dots are placed directly on the world map; nearby named dots
        /// are skipped to avoid drawing a resident twice.
        /// </summary>
        private async Task LoadAgentLocationsAsync(IReadOnlyList<ulong> regionHandles, CancellationToken token)
        {
            var client = _owner.Client;
            if (client is null || regionHandles.Count == 0)
            {
                return;
            }

            var version = Interlocked.Increment(ref _agentLocationLoadVersion);
            _agentLocationCancellation?.Cancel();
            var source = CancellationTokenSource.CreateLinkedTokenSource(token);
            _agentLocationCancellation = source;
            IReadOnlyList<MapItem> items;
            try
            {
                items = await client.Map
                    .GetAgentLocationsAsync(regionHandles, TimeSpan.FromSeconds(6), source.Token)
                    .ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                // Agent locations are an optional overlay; other map data still loads without them.
                return;
            }
            finally
            {
                if (ReferenceEquals(_agentLocationCancellation, source))
                {
                    _agentLocationCancellation = null;
                }

                source.Dispose();
            }

            if (token.IsCancellationRequested || version != Volatile.Read(ref _agentLocationLoadVersion))
            {
                return;
            }

            var nearby = _owner.MapDots;
            var dots = new List<MapDot>(items.Count);
            foreach (var item in items)
            {
                var x = item.X / 256.0;
                var y = item.Y / 256.0;
                if (nearby.Any(dot =>
                    Math.Abs(dot.RegionX - x) < 0.02
                    && Math.Abs(dot.RegionY - y) < 0.02))
                {
                    continue;
                }

                dots.Add(new MapDot(x, y, string.Empty));
            }

            _agentLocationDots = dots;
            RefreshMapDots();
        }

        private async Task FindRegionAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = $"Looking up {SearchText}…";
            try
            {
                var region = await client.Map.GetRegionAsync(SearchText.Trim(), _owner.SessionToken).ConfigureAwait(true);
                var existing = Regions.FirstOrDefault(row => row.Region.X == region.X && row.Region.Y == region.Y);
                if (existing is null)
                {
                    existing = new MapRegionRow(region);
                    Regions.Insert(0, existing);
                }

                MapLabels = Regions
                    .Select(row => new MapLabel(row.Region.X, row.Region.Y, row.Name))
                    .ToArray();
                CenterRegionX = region.X + 0.5;
                CenterRegionY = region.Y + 0.5;
                SelectedRegion = existing;
                Status = $"{region.Name} is at grid {region.X}, {region.Y}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "The region was not found.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsBusy = false;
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
            Status = $"Teleporting to {targetName}…";
            try
            {
                var handle = RegionsClient.HandleFromGlobal(targetX * 256.0, targetY * 256.0);
                var entered = await client.Teleport
                    .ToRegionAsync(handle, new Vector3(x, y, z), Vector3.UnitX, _owner.SessionToken)
                    .ConfigureAwait(true);
                Status = $"Arrived in {entered.Name}.";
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

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
        }
    }
}
