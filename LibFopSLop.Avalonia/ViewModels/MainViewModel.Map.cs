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

        public MapTileService MapTiles { get; } = new();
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

                MapDots = dots;
                SelfMapRegionX = selfX;
                SelfMapRegionY = selfY;
                if (_localMapFollowsSelf == true)
                {
                    LocalMapRegionX = selfX;
                    LocalMapRegionY = selfY;
                }

                MapLabels = [new MapLabel(Math.Floor(regionGridX), Math.Floor(regionGridY), region.Name)];
            }
            catch (InvalidOperationException)
            {
                ClearMapProjection();
            }
        }

        private void ClearMapProjection()
        {
            MapDots = Array.Empty<MapDot>();
            MapLabels = Array.Empty<MapLabel>();
            SelfMapRegionX = 0;
            SelfMapRegionY = 0;
            _localMapFollowsSelf = true;
            LocalMapRegionX = 0;
            LocalMapRegionY = 0;
        }
    }
}
