using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Ways to a place on the world map: every region a name begins (LLFloaterWorldMap::updateSims, llfloaterworldmap.cpp:1708),
    /// the address of the chosen point (onCopySLURL, :1481), Show selection (onShowTargetBtn, :1463) and the places of the
    /// teleport history.
    /// </summary>
    public sealed partial class MapViewModel
    {
        private const double RegionWidth = 256;
        private const int RegionMiddle = 128;
        private IReadOnlyList<MapMarker> _visited = [];
        private long _visitedRevision = -1;
        private MapRegionRow? _selectedFound;
        private bool _isFillingFound;
        private (int X, int Y) _ownRegion;

        /// <summary>The regions of the last search when it was not one alone.</summary>
        public ObservableCollection<MapRegionRow> FoundRegions { get; } = [];

        public bool HasFoundRegions => FoundRegions.Count > 0;

        public MapRegionRow? SelectedFound
        {
            get => _selectedFound;
            set
            {
                if (SetProperty(ref _selectedFound, value) && value is not null && _isFillingFound == false)
                {
                    GoTo(value, RegionMiddle, RegionMiddle);
                }
            }
        }

        public RelayCommand ClearFoundCommand => field ??= new RelayCommand(() => ShowFound([]));

        public RelayCommand ShowSelectionCommand => field ??= new RelayCommand(CenterOnSelection, () => HasSelection);

        /// <summary>The user's home; the command of the world menu.</summary>
        public AsyncRelayCommand HomeCommand => _owner.HomeCommand;

        /// <summary>Whether a point of the map is chosen.</summary>
        public bool HasSelection => _targetRegionX > 0 || _targetRegionY > 0;

        /// <summary>The grid coordinates under the names of the regions.</summary>
        public bool ShowCoordinates
        {
            get => _owner.Settings.MapShowCoordinates;
            set
            {
                if (_owner.Settings.MapShowCoordinates != value)
                {
                    _owner.Settings.MapShowCoordinates = value;
                    _owner.Settings.Save();
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>The places of the teleport history as marks.</summary>
        public bool ShowVisited
        {
            get => _owner.Settings.MapShowVisited;
            set
            {
                if (_owner.Settings.MapShowVisited != value)
                {
                    _owner.Settings.MapShowVisited = value;
                    _owner.Settings.Save();
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(MapMarkers));
                }
            }
        }

        public IReadOnlyList<MapMarker> MapMarkers
        {
            get
            {
                var markers = _owner.MapOverlays.Markers;
                if (_owner.RlvHidesLocation || (ShowVisited == false && _noteMarks.Count == 0))
                {
                    return markers;
                }

                return [.. markers, .. ShowVisited ? Visited() : [], .. _noteMarks.Keys];
            }
        }

        /// <summary>The visit a mark stands for.</summary>
        internal TeleportHistoryEntry? VisitAt(MapMarker marker)
        {
            return marker.Kind == MapMarkerKind.Visited
                ? _owner.TeleportHistory.Snapshot().FirstOrDefault(entry => MarkerOf(entry) == marker)
                : null;
        }

        /// <summary>The chosen point; its region is asked for when the map has not named it yet. Null when there is none.</summary>
        internal async Task<LandmarkTarget?> SelectedPlaceAsync()
        {
            if (HasSelection == false || _owner.Client is not { } client || ReadTarget() is not { } position)
            {
                return null;
            }

            var handle = RegionsClient.HandleFromGlobal(_targetRegionX * RegionWidth, _targetRegionY * RegionWidth);
            var region = Regions.Concat(FoundRegions).Select(static row => row.Region).FirstOrDefault(known => known.RegionHandle == handle && known.Name.Length > 0)
                ?? await client.Map.GetRegionByHandleAsync(handle, _owner.SessionToken).ConfigureAwait(true);
            return region is { Exists: true }
                ? new LandmarkTarget(region.Name, region.Name, handle, _targetRegionX, _targetRegionY, position.X, position.Y, position.Z) { IsRegionKnown = true }
                : null;
        }

        /// <summary>The address of the chosen point for giving on, or null with the reason in the status.</summary>
        internal async Task<string?> SelectedAddressAsync()
        {
            if (_owner.RlvHidesLocation)
            {
                Status = "A restriction hides where places are.";
                return null;
            }

            try
            {
                if (await SelectedPlaceAsync().ConfigureAwait(true) is { } place)
                {
                    return InventoryViewModel.LandmarkSlurl(place);
                }

                Status = HasSelection ? "There is no region at this point." : "Choose a point on the map first.";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ReportError(exception);
            }

            return null;
        }

        /// <summary>"512 m north-east of you", or nothing while the avatar's place is unknown or hidden.</summary>
        internal string DistanceText(double regionX, double regionY)
        {
            return _owner.RlvHidesLocation || (_owner.SelfMapRegionX <= 0 && _owner.SelfMapRegionY <= 0)
                ? string.Empty
                : MapDirection.Describe((regionX - _owner.SelfMapRegionX) * RegionWidth, (regionY - _owner.SelfMapRegionY) * RegionWidth);
        }

        /// <summary>The words for the pointer: a mark, a person, or the region and the point in it.</summary>
        internal string? DescribePoint(double regionX, double regionY, MapDot? dot, MapMarker? marker)
        {
            if (dot is { IsSelf: true })
            {
                return "You";
            }

            if (dot is { Name.Length: > 0 })
            {
                return dot.Name;
            }

            if (_owner.RlvHidesLocation)
            {
                return null;
            }

            if (marker is not null)
            {
                if (NoteAt(marker) is { } note)
                {
                    return NoteHover(note);
                }

                return VisitAt(marker) is { } visit ? $"{visit.Title}\nLast there {visit.Date.ToLocalTime():g}" : marker.Name;
            }

            var gridX = Math.Floor(regionX);
            var gridY = Math.Floor(regionY);
            var row = Regions.FirstOrDefault(candidate => candidate.Region.X == gridX && candidate.Region.Y == gridY);
            return row is null
                ? null
                : string.Create(CultureInfo.InvariantCulture, $"{row.Name} ({(regionX - gridX) * RegionWidth:0}, {(regionY - gridY) * RegionWidth:0})\n{DistanceText(regionX, regionY)}");
        }

        private async Task FindRegionAsync()
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            var typed = SearchText.Trim();
            Vector3? point = null;
            if (typed.Contains("://", StringComparison.Ordinal) && SlUrl.Parse(typed) is { Type: SlUrlType.Location } link)
            {
                typed = link.Region;
                point = link.Position;
            }
            else if (typed.Contains('/') && SlLocationParser.TryParse(typed, out var destination))
            {
                typed = destination.RegionName;
                point = destination.Position;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = $"Looking up {typed}…";
            try
            {
                var regions = await client.Map.FindRegionsAsync(typed, _owner.SessionToken).ConfigureAwait(true);
                _regionCache.Store(regions);
                var rows = regions.Select(region => new MapRegionRow(region, _owner)).ToArray();
                var exact = rows.FirstOrDefault(row => string.Equals(row.Region.Name, typed, StringComparison.OrdinalIgnoreCase));
                ShowFound(rows.Length > 1 ? rows : []);
                if ((exact ?? rows.FirstOrDefault()) is not { } first)
                {
                    _isStatusAboutPlace = true;
                    Status = typed.Length < MapClient.ShortestRegionSearch
                        ? $"No region is called \"{typed}\". From {MapClient.ShortestRegionSearch} letters on, the beginning of a name is enough."
                        : $"No region has a name that begins with \"{typed}\".";
                }
                else
                {
                    if (point is { } wanted)
                    {
                        TargetZ = wanted.Z.ToString("0", CultureInfo.InvariantCulture);
                    }

                    GoTo(first, point?.X ?? RegionMiddle, point?.Y ?? RegionMiddle);
                    if (rows.Length > 1)
                    {
                        _isFillingFound = true;
                        SelectedFound = first;
                        _isFillingFound = false;
                        Status = $"{rows.Length} regions begin with \"{typed}\". {Status}";
                    }
                }

                DiagnosticsHub.Record("map-search", "Regions looked up.", new { typed, found = rows.Length, exact = exact?.Region.Name });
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

        private void ShowFound(IReadOnlyList<MapRegionRow> rows)
        {
            SelectedFound = null;
            FoundRegions.Clear();
            foreach (var row in rows)
            {
                FoundRegions.Add(row);
            }

            OnPropertyChanged(nameof(HasFoundRegions));
        }

        private void GoTo(MapRegionRow row, float x, float y)
        {
            if (Regions.Any(known => known.Region.RegionHandle == row.Region.RegionHandle) == false)
            {
                Regions.Insert(0, row);
            }

            RefreshMapLabelsForZoom();
            SelectMapPoint(row.Region.X + (x / RegionWidth), row.Region.Y + (y / RegionWidth));
            CenterOnSelection();
        }

        private void CenterOnSelection()
        {
            if (HasSelection && ReadTarget() is { } position)
            {
                CenterRegionX = _targetRegionX + (position.X / RegionWidth);
                CenterRegionY = _targetRegionY + (position.Y / RegionWidth);
            }
        }

        private Vector3? ReadTarget()
        {
            return float.TryParse(TargetX, NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                && float.TryParse(TargetY, NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                && float.TryParse(TargetZ, NumberStyles.Float, CultureInfo.InvariantCulture, out var z)
                && x is >= 0 and < 256 && y is >= 0 and < 256 && z >= 0
                    ? new Vector3(x, y, z)
                    : null;
        }

        private IReadOnlyList<MapMarker> Visited()
        {
            var history = _owner.TeleportHistory;
            if (_visitedRevision != history.Revision)
            {
                _visitedRevision = history.Revision;
                _visited = [.. history.Snapshot().Select(MarkerOf)];
            }

            return _visited;
        }

        private static MapMarker MarkerOf(TeleportHistoryEntry entry)
        {
            return new MapMarker(entry.GlobalX / RegionWidth, entry.GlobalY / RegionWidth, entry.Title, MapMarkerKind.Visited);
        }

        private string DescribeSelection()
        {
            var row = Regions.FirstOrDefault(candidate => candidate.Region.X == _targetRegionX && candidate.Region.Y == _targetRegionY);
            var text = row is null ? $"Selected map point {_targetRegionX}, {_targetRegionY}." : $"Selected {row.Name} at {TargetX}, {TargetY}.";
            return ReadTarget() is { } point && DistanceText(_targetRegionX + (point.X / RegionWidth), _targetRegionY + (point.Y / RegionWidth)) is { Length: > 0 } distance
                ? $"{text} {char.ToUpper(distance[0], CultureInfo.CurrentCulture)}{distance[1..]}."
                : text;
        }

        /// <summary>In another region the distance that was told is no longer right.</summary>
        private void NoticeOwnRegion()
        {
            var region = ((int)_owner.SelfMapRegionX, (int)_owner.SelfMapRegionY);
            if (region != _ownRegion)
            {
                var isFirst = _ownRegion == default;
                _ownRegion = region;
                if (isFirst == false && _isStatusAboutPlace && HasSelection)
                {
                    Status = DescribeSelection();
                }
            }
        }

        private void NoticeVisits()
        {
            if (ShowVisited && _visitedRevision != _owner.TeleportHistory.Revision)
            {
                OnPropertyChanged(nameof(MapMarkers));
            }
        }
    }
}
