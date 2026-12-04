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
        private IReadOnlyList<MapDot> _remoteMapDots = Array.Empty<MapDot>();
        private DateTimeOffset _remoteMapDotsFetchedAt;
        private ulong _remoteMapDotsRegionHandle;
        private bool _remoteMapDotsLoading;

        public MapTileService MapTiles { get; } = new();

        /// <summary>World-map layer markers and settings shared with the Nearby mini map.</summary>
        public MapOverlayState MapOverlays { get; } = new();

        public RelayCommand CenterLocalMapCommand { get; private set; } = null!;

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
                }
            }
        }

        public string LocalMapCenterHelp =>
            $"Pans the local map back to your avatar. Local map centre {LocalMapRegionX:0.0}, {LocalMapRegionY:0.0}.";

        private void InitializeLocalMap()
        {
            CenterLocalMapCommand = new RelayCommand(CenterLocalMap);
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

                var regionGridX = (region.Handle >> 32) / 256.0;
                var regionGridY = (region.Handle & 0xFFFF_FFFF) / 256.0;
                var selfX = regionGridX + location.Position.X / 256.0;
                var selfY = regionGridY + location.Position.Y / 256.0;
                var dots = new List<MapDot>
                {
                    new(selfX, selfY, "You", IsSelf: true),
                };

                foreach (var avatar in NearbyAvatars)
                {
                    if (avatar.Position is not { } position)
                    {
                        continue;
                    }

                    dots.Add(new MapDot(
                        regionGridX + position.X / 256.0,
                        regionGridY + position.Y / 256.0,
                        avatar.DisplayName,
                        IsFriend: avatar.IsFriend));
                }

                if (_remoteMapDotsRegionHandle != region.Handle)
                {
                    _remoteMapDotsRegionHandle = region.Handle;
                    _remoteMapDots = Array.Empty<MapDot>();
                    _remoteMapDotsFetchedAt = default;
                }

                foreach (var remote in _remoteMapDots)
                {
                    if (dots.Any(dot => Math.Abs(dot.RegionX - remote.RegionX) < 0.02
                        && Math.Abs(dot.RegionY - remote.RegionY) < 0.02) == false)
                    {
                        dots.Add(remote);
                    }
                }

                MapDots = dots;
                _ = RefreshRemoteMapDotsAsync(client, region.Handle);
                SelfMapRegionX = selfX;
                SelfMapRegionY = selfY;
                if (_localMapFollowsSelf == true)
                {
                    LocalMapRegionX = selfX;
                    LocalMapRegionY = selfY;
                }

                MapLabels = [new MapLabel(Math.Floor(regionGridX), Math.Floor(regionGridY), region.Name)];
                _ = MapOverlays.EnsureLoadedAsync(client, _sessionLifetime.Token);
            }
            catch (InvalidOperationException)
            {
                ClearMapProjection();
            }
        }

        /// <summary>
        /// Adds the region's anonymous resident dots to the mini map, matching the world map's
        /// zoomed-in people layer. Nearby avatars already carry names, so those positions win.
        /// </summary>
        private async Task RefreshRemoteMapDotsAsync(SecondLifeClient client, ulong regionHandle)
        {
            if (_remoteMapDotsLoading
                || DateTimeOffset.UtcNow - _remoteMapDotsFetchedAt < TimeSpan.FromSeconds(60))
            {
                return;
            }

            _remoteMapDotsLoading = true;
            try
            {
                var gridX = (int)((regionHandle >> 32) / 256);
                var gridY = (int)((regionHandle & 0xFFFF_FFFF) / 256);
                var handles = new List<ulong>(9);
                for (var offsetY = -1; offsetY <= 1; offsetY++)
                {
                    for (var offsetX = -1; offsetX <= 1; offsetX++)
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
                var existing = MapDots;
                var dots = new List<MapDot>();
                foreach (var item in items)
                {
                    var x = item.X / 256.0;
                    var y = item.Y / 256.0;
                    var dotGridX = (int)Math.Floor(x);
                    var dotGridY = (int)Math.Floor(y);
                    if (Math.Abs(dotGridX - gridX) > 1 || Math.Abs(dotGridY - gridY) > 1)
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
                _remoteMapDotsFetchedAt = DateTimeOffset.UtcNow;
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
        }

        private void ClearMapProjection()
        {
            MapDots = Array.Empty<MapDot>();
            MapLabels = Array.Empty<MapLabel>();
            _remoteMapDots = Array.Empty<MapDot>();
            _remoteMapDotsFetchedAt = default;
            _remoteMapDotsRegionHandle = 0;
            SelfMapRegionX = 0;
            SelfMapRegionY = 0;
            _localMapFollowsSelf = true;
            LocalMapRegionX = 0;
            LocalMapRegionY = 0;
        }
    }
}
