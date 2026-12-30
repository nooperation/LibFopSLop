using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private IReadOnlyList<MapDot> _mapDots = Array.Empty<MapDot>();
        private IReadOnlyList<MapLabel> _mapLabels = Array.Empty<MapLabel>();
        private double _selfMapRegionX;
        private double _selfMapRegionY;
        private double _localMapRegionX;
        private double _localMapRegionY;
        private bool _localMapFollowsSelf = true;
        private int _localMapZoomIndex = 3;
        private static readonly double[] s_localMapZoomLevels = [0.125, 0.25, 0.5, 1, 2, 4, 8];
        private IReadOnlyList<MapDot> _remoteMapDots = Array.Empty<MapDot>();
        private DateTimeOffset _remoteMapDotsFetchedAt;
        private double _remoteMapDotsCenterX;
        private double _remoteMapDotsCenterY;
        private ulong _remoteMapDotsRegionHandle;
        private bool _remoteMapDotsLoading;

        public MapTileService MapTiles { get; } = new();

        /// <summary>World-map layer markers and settings shared with the Nearby mini map.</summary>
        public MapOverlayState MapOverlays { get; } = new();

        public RelayCommand CenterLocalMapCommand { get; private set; } = null!;
        public RelayCommand ZoomLocalMapInCommand { get; private set; } = null!;
        public RelayCommand ZoomLocalMapOutCommand { get; private set; } = null!;

        /// <summary>Extra scale over native map tiles so the local map can show street-level separation.</summary>
        public double LocalMapMagnification => s_localMapZoomLevels[_localMapZoomIndex];

        public string LocalMapZoomText => MapTileMath.FormatMagnification(LocalMapMagnification);

        public IReadOnlyList<MapDot> MapDots
        {
            get => _mapDots;
            private set => SetProperty(ref _mapDots, value);
        }

        public IReadOnlyList<MapLabel> MapLabels
        {
            get => RlvHidesLocation ? [] : _mapLabels;
            private set => SetProperty(ref _mapLabels, value);
        }

        public double SelfMapRegionX
        {
            get => _selfMapRegionX;
            private set => SetProperty(ref _selfMapRegionX, value);
        }

        public double SelfMapRegionY
        {
            get => _selfMapRegionY;
            private set => SetProperty(ref _selfMapRegionY, value);
        }

        public double LocalMapRegionX
        {
            get => _localMapRegionX;
            set
            {
                if (SetProperty(ref _localMapRegionX, value))
                {
                    OnPropertyChanged(nameof(LocalMapCenterHelp));
                    RequestRemoteMapDotsForLocalMap();
                }
            }
        }

        public double LocalMapRegionY
        {
            get => _localMapRegionY;
            set
            {
                if (SetProperty(ref _localMapRegionY, value))
                {
                    OnPropertyChanged(nameof(LocalMapCenterHelp));
                    RequestRemoteMapDotsForLocalMap();
                }
            }
        }

        public string LocalMapCenterHelp =>
            $"Pans the local map back to your avatar. Local map centre {LocalMapRegionX:0.0}, {LocalMapRegionY:0.0}. "
            + $"Local map zoom {LocalMapZoomText}. "
            + $"Remote dots cover grid {(int)Math.Floor(_remoteMapDotsCenterX)}, {(int)Math.Floor(_remoteMapDotsCenterY)} ({_remoteMapDots.Count} dots).";

        private void InitializeLocalMap()
        {
            CenterLocalMapCommand = new RelayCommand(CenterLocalMap);
            ZoomLocalMapInCommand = new RelayCommand(ZoomLocalMapIn, () => _localMapZoomIndex < s_localMapZoomLevels.Length - 1);
            ZoomLocalMapOutCommand = new RelayCommand(ZoomLocalMapOut, () => _localMapZoomIndex > 0);
        }

        public void ZoomLocalMap(bool zoomIn)
        {
            SetLocalMapZoom(_localMapZoomIndex + (zoomIn == true ? 1 : -1));
        }

        private void ZoomLocalMapIn()
        {
            SetLocalMapZoom(_localMapZoomIndex + 1);
        }

        private void ZoomLocalMapOut()
        {
            SetLocalMapZoom(_localMapZoomIndex - 1);
        }

        private void SetLocalMapZoom(int index)
        {
            var next = Math.Clamp(index, 0, s_localMapZoomLevels.Length - 1);
            if (next == _localMapZoomIndex)
            {
                return;
            }

            _localMapZoomIndex = next;
            OnPropertyChanged(nameof(LocalMapMagnification));
            OnPropertyChanged(nameof(LocalMapZoomText));
            OnPropertyChanged(nameof(LocalMapCenterHelp));
            ZoomLocalMapInCommand.RaiseCanExecuteChanged();
            ZoomLocalMapOutCommand.RaiseCanExecuteChanged();
            Announcer.Announce($"Nearby map zoom {LocalMapZoomText}.", AnnouncementPriority.Polite);
        }

        private void RequestRemoteMapDotsForLocalMap()
        {
            if (State != SessionState.Connected || _session.Client is not { } client
                || (LocalMapRegionX <= 0 && LocalMapRegionY <= 0))
            {
                return;
            }

            _ = RefreshRemoteMapDotsAsync(client, LocalMapRegionX, LocalMapRegionY);
        }

        private void CenterLocalMap()
        {
            _localMapFollowsSelf = true;
            LocalMapRegionX = SelfMapRegionX;
            LocalMapRegionY = SelfMapRegionY;
        }

        /// <summary>Stops the local map from recentring on the avatar after the user pans it.</summary>
        public void StopLocalMapFollowingSelf()
        {
            _localMapFollowsSelf = false;
        }

        private void UpdateMapProjection()
        {
            if (State != SessionState.Connected || _session.Client is not { } client)
            {
                ClearMapProjection();
                return;
            }

            try
            {
                var region = client.Regions.Current;
                var location = client.Avatar.Location;
                if (region is null || location is null)
                {
                    ClearMapProjection();
                    return;
                }

                var (regionGridX, regionGridY) = RegionDistance.GridFromHandle(region.Handle);
                var selfX = regionGridX + location.Position.X / 256.0;
                var selfY = regionGridY + location.Position.Y / 256.0;
                var connectedGrids = ConnectedRegionGrids;
                var dots = new List<MapDot>
                {
                    new(selfX, selfY, "You", IsSelf: true),
                };

                foreach (var avatar in NearbyAvatars)
                {
                    // The user is among those nearby too, and has the dot above
                    if (avatar.Position is not { } position || avatar.AgentId == SelfId)
                    {
                        continue;
                    }

                    var handle = avatar.RegionHandle == 0 ? region.Handle : avatar.RegionHandle;
                    var (avatarGridX, avatarGridY) = RegionDistance.GridFromHandle(handle);
                    dots.Add(new MapDot(
                        avatarGridX + position.X / 256.0,
                        avatarGridY + position.Y / 256.0,
                        avatar.DisplayName,
                        IsFriend: avatar.IsFriend,
                        Id: avatar.AgentId,
                        Rgb: ColorFor(avatar.AgentId)));
                }

                if (_remoteMapDotsRegionHandle != region.Handle)
                {
                    _remoteMapDotsRegionHandle = region.Handle;
                    _remoteMapDots = Array.Empty<MapDot>();
                    _remoteMapDotsFetchedAt = default;
                    _remoteMapDotsCenterX = 0;
                    _remoteMapDotsCenterY = 0;
                }

                foreach (var remote in _remoteMapDots)
                {
                    var remoteGrid = ((int)Math.Floor(remote.RegionX), (int)Math.Floor(remote.RegionY));
                    if (connectedGrids.Contains(remoteGrid) == true)
                    {
                        continue;
                    }

                    if (dots.Any(dot => Math.Abs(dot.RegionX - remote.RegionX) < 0.02
                        && Math.Abs(dot.RegionY - remote.RegionY) < 0.02) == false)
                    {
                        dots.Add(remote);
                    }
                }

                // The radar tick rebuilds this every two seconds; publish only a real change so the
                // map windows do not redraw and re-announce an identical dot set.
                if (MapDots.SequenceEqual(dots) == false)
                {
                    MapDots = dots;
                }

                SelfMapRegionX = selfX;
                SelfMapRegionY = selfY;
                if (_localMapFollowsSelf == true)
                {
                    LocalMapRegionX = selfX;
                    LocalMapRegionY = selfY;
                }

                _ = RefreshRemoteMapDotsAsync(client, LocalMapRegionX, LocalMapRegionY);

                var regionLabel = new MapLabel(regionGridX, regionGridY, region.Name);
                if (_mapLabels.Count != 1 || _mapLabels[0] != regionLabel)
                {
                    MapLabels = [regionLabel];
                }
                _ = MapOverlays.EnsureLoadedAsync(client, _sessionLifetime.Token);
            }
            catch (InvalidOperationException)
            {
                ClearMapProjection();
            }
        }

        /// <summary>
        /// Adds anonymous resident dots around the panned mini-map centre. Nearby avatars already
        /// carry names, so those positions win. Panning requests the 3x3 region block around the
        /// new centre instead of leaving the original region's dots in place.
        /// </summary>
        private async Task RefreshRemoteMapDotsAsync(SecondLifeClient client, double centerX, double centerY)
        {
            var now = TrueTime.UtcNow;
            var sameCenter = Math.Abs(centerX - _remoteMapDotsCenterX) < 0.75
                && Math.Abs(centerY - _remoteMapDotsCenterY) < 0.75;
            if (_remoteMapDotsLoading
                || (sameCenter && now - _remoteMapDotsFetchedAt < TimeSpan.FromSeconds(60)))
            {
                return;
            }

            _remoteMapDotsLoading = true;
            try
            {
                var gridX = (int)Math.Floor(centerX);
                var gridY = (int)Math.Floor(centerY);
                // The zoomed-out mini map shows more than a 3x3 block, so fetch a wider band of
                // anonymous estimates there; named connected-region dots always come from live rows.
                var radius = LocalMapMagnification < 1 ? 2 : 1;
                var handles = new List<ulong>((radius * 2 + 1) * (radius * 2 + 1));
                for (var offsetY = -radius; offsetY <= radius; offsetY++)
                {
                    for (var offsetX = -radius; offsetX <= radius; offsetX++)
                    {
                        var x = gridX + offsetX;
                        var y = gridY + offsetY;
                        if (x < 0 || y < 0 || x > ushort.MaxValue || y > ushort.MaxValue)
                        {
                            continue;
                        }

                        handles.Add(((ulong)(uint)x * 256 << 32) | ((ulong)(uint)y * 256));
                    }
                }

                var items = await client.Map
                    .GetAgentLocationsAsync(handles, TimeSpan.FromSeconds(3), _sessionLifetime.Token)
                    .ConfigureAwait(true);
                var connectedGrids = ConnectedRegionGrids;
                var existing = MapDots
                    .Where(dot => dot.IsSelf == true || string.IsNullOrEmpty(dot.Name) == false)
                    .ToArray();
                var dots = new List<MapDot>();
                foreach (var item in items)
                {
                    var x = item.X / 256.0;
                    var y = item.Y / 256.0;
                    var dotGridX = (int)Math.Floor(x);
                    var dotGridY = (int)Math.Floor(y);
                    if (Math.Abs(dotGridX - gridX) > radius || Math.Abs(dotGridY - gridY) > radius)
                    {
                        continue;
                    }

                    // Connected regions already stream live, named avatars. Keep their anonymous
                    // map-service estimates out of the local map entirely.
                    if (connectedGrids.Contains((dotGridX, dotGridY)) == true)
                    {
                        continue;
                    }

                    if (existing.Any(dot => Math.Abs(dot.RegionX - x) < 0.02
                        && Math.Abs(dot.RegionY - y) < 0.02))
                    {
                        continue;
                    }

                    dots.Add(new MapDot(x, y, string.Empty));
                    if (dots.Count >= 500)
                    {
                        break;
                    }
                }

                _remoteMapDots = dots;
                _remoteMapDotsFetchedAt = TrueTime.UtcNow;
                _remoteMapDotsCenterX = centerX;
                _remoteMapDotsCenterY = centerY;
                OnPropertyChanged(nameof(LocalMapCenterHelp));
                UpdateMapProjection();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                // Anonymous resident dots are an optional overlay on the local map.
            }
            finally
            {
                _remoteMapDotsLoading = false;
            }

            if (Math.Abs(LocalMapRegionX - centerX) > 0.75 || Math.Abs(LocalMapRegionY - centerY) > 0.75)
            {
                _ = RefreshRemoteMapDotsAsync(client, LocalMapRegionX, LocalMapRegionY);
            }
        }

        private void ClearMapProjection()
        {
            ClearLocalMapLayers();
            MapDots = Array.Empty<MapDot>();
            MapLabels = Array.Empty<MapLabel>();
            _remoteMapDots = Array.Empty<MapDot>();
            _remoteMapDotsFetchedAt = default;
            _remoteMapDotsCenterX = 0;
            _remoteMapDotsCenterY = 0;
            _remoteMapDotsRegionHandle = 0;
            SelfMapRegionX = 0;
            SelfMapRegionY = 0;
            _localMapFollowsSelf = true;
            LocalMapRegionX = 0;
            LocalMapRegionY = 0;
        }
    }
}
