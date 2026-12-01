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
        private string _localMapSummary = "Local map unavailable until you enter a region.";

        public MapTileService MapTiles { get; } = new();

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

        public string LocalMapSummary
        {
            get => _localMapSummary;
            private set => SetProperty(ref _localMapSummary, value);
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
                MapLabels = [new MapLabel(Math.Floor(regionGridX), Math.Floor(regionGridY), region.Name)];
                var people = NearbyAvatars
                    .Take(8)
                    .Select(avatar => $"{avatar.DisplayName}, {avatar.DistanceText}")
                    .ToArray();
                LocalMapSummary = people.Length == 0
                    ? $"{region.Name} local map. You are at {location.Position.X:0}, {location.Position.Y:0}. No other avatars are shown yet."
                    : $"{region.Name} local map. You are at {location.Position.X:0}, {location.Position.Y:0}. {NearbyAvatars.Count} other people: {string.Join("; ", people)}.";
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
            LocalMapSummary = "Local map unavailable until you enter a region.";
        }
    }
}
