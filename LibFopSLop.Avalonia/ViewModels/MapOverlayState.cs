using LibFopSLop.Avalonia.Models;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Session-wide map layer cache shared by the world map and the Nearby mini map. Layer
    /// settings live here too, so turning infohubs, land, or events on in one map leaves the other
    /// map showing the same overlay.
    /// </summary>
    public sealed class MapOverlayState : ObservableObject
    {
        private static readonly TimeSpan LayerLifetime = TimeSpan.FromMinutes(10);
        private static readonly uint[] LayerTypes =
        [
            MapItemType.LandForSale,
            MapItemType.PgEvent,
            MapItemType.MatureEvent,
            MapItemType.Telehub,
            MapItemType.LandForSaleAdult,
            MapItemType.AdultEvent,
        ];

        // The live telehub layer is allowed to omit the four Ahern welcome-area infohubs. They are
        // part of the standard first-generation infohub cluster and are kept visible as a fallback.
        // The four regions share one corner; each icon sits just inside that corner: Ahern's
        // south-west (bottom-left), Morris's north-west (top-left), Dore's south-east (bottom-right)
        // and Bonifacio's north-east (top-right).
        private static readonly (double X, double Y, string Name)[] s_knownInfohubs =
        [
            (997.08, 1002.08, "Ahern"),
            (997.08, 1001.92, "Morris"),
            (996.92, 1002.08, "Dore"),
            (996.92, 1001.92, "Bonifacio"),
        ];

        private static readonly TimeSpan FailedLayerRetry = TimeSpan.FromSeconds(30);
        private readonly Dictionary<uint, IReadOnlyList<MapItem>> _items = [];
        private readonly Dictionary<uint, DateTimeOffset> _layerLoadedAt = [];
        private readonly Dictionary<uint, DateTimeOffset> _layerAttemptedAt = [];
        private IReadOnlyList<MapMarker> _markers = Array.Empty<MapMarker>();
        private bool _loading;
        private bool _showInfohubs = true;
        private bool _showLandForSale = true;
        private bool _showGeneralEvents = true;
        private bool _showModerateEvents = true;
        private bool _showAdultEvents;

        public IReadOnlyList<MapMarker> Markers
        {
            get => _markers;
            private set => SetProperty(ref _markers, value);
        }

        public bool ShowInfohubs
        {
            get => _showInfohubs;
            set
            {
                if (SetProperty(ref _showInfohubs, value))
                {
                    Rebuild();
                }
            }
        }

        public bool ShowLandForSale
        {
            get => _showLandForSale;
            set
            {
                if (SetProperty(ref _showLandForSale, value))
                {
                    Rebuild();
                }
            }
        }

        public bool ShowGeneralEvents
        {
            get => _showGeneralEvents;
            set
            {
                if (SetProperty(ref _showGeneralEvents, value))
                {
                    Rebuild();
                }
            }
        }

        public bool ShowModerateEvents
        {
            get => _showModerateEvents;
            set
            {
                if (SetProperty(ref _showModerateEvents, value))
                {
                    Rebuild();
                }
            }
        }

        public bool ShowAdultEvents
        {
            get => _showAdultEvents;
            set
            {
                if (SetProperty(ref _showAdultEvents, value))
                {
                    Rebuild();
                }
            }
        }

        /// <summary>Clears the layer cache so the next refresh asks the map service again.</summary>
        public void Invalidate()
        {
            _items.Clear();
            _layerLoadedAt.Clear();
            _layerAttemptedAt.Clear();
            Rebuild();
        }

        public async Task EnsureLoadedAsync(SecondLifeClient? client, CancellationToken token)
        {
            if (client is null || _loading == true)
            {
                return;
            }

            var now = DateTimeOffset.UtcNow;
            var pending = LayerTypes
                .Where(type =>
                {
                    if (_layerLoadedAt.TryGetValue(type, out var loadedAt) == true
                        && now - loadedAt < LayerLifetime)
                    {
                        return false;
                    }

                    return _layerAttemptedAt.TryGetValue(type, out var attemptedAt) == false
                        || now - attemptedAt >= FailedLayerRetry;
                })
                .ToArray();
            if (pending.Length == 0)
            {
                return;
            }

            _loading = true;
            try
            {
                using var overall = CancellationTokenSource.CreateLinkedTokenSource(token);
                overall.CancelAfter(TimeSpan.FromSeconds(90));
                // The simulator's map-item queue answers one layer at a time. Requesting all six
                // at once makes land and event replies arrive after their per-layer deadlines.
                foreach (var type in pending)
                {
                    _layerAttemptedAt[type] = DateTimeOffset.UtcNow;
                    using var layerTimeout = CancellationTokenSource.CreateLinkedTokenSource(overall.Token);
                    layerTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                    var result = await FetchAsync(client, type, layerTimeout.Token).ConfigureAwait(true);
                    if (result.Items is null)
                    {
                        continue;
                    }

                    _items[result.Type] = result.Items;
                    _layerLoadedAt[result.Type] = DateTimeOffset.UtcNow;
                    Rebuild();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                // Layer overlays are optional; the base map and teleport remain usable.
            }
            finally
            {
                _loading = false;
            }
        }

        private static async Task<LayerResult> FetchAsync(SecondLifeClient client, uint type, CancellationToken token)
        {
            try
            {
                var items = await client.Map.GetItemsAsync(0, type, token).ConfigureAwait(true);
                return new LayerResult(type, items);
            }
            catch (Exception)
            {
                return new LayerResult(type, null);
            }
        }

        private void Rebuild()
        {
            var markers = new List<MapMarker>();
            if (ShowInfohubs == true)
            {
                var serverInfohubs = _items.TryGetValue(MapItemType.Telehub, out var telehubs) == true
                    ? telehubs
                        .Where(item => item.Extra2 != 0)
                        .Select(item => ToMarker(item, MapMarkerKind.Infohub))
                        .ToArray()
                    : [];

                // The four Ahern welcome areas share one corner. The grid's generic telehub rows
                // are centred in the region, so keep the four icons at their actual shared corner
                // and drop any grid-reported duplicate near those spots.
                foreach (var serverInfohub in serverInfohubs)
                {
                    if (s_knownInfohubs.Any(known => Math.Abs(serverInfohub.RegionX - known.X) < 0.75
                        && Math.Abs(serverInfohub.RegionY - known.Y) < 0.75) == false)
                    {
                        markers.Add(serverInfohub);
                    }
                }

                foreach (var (x, y, name) in s_knownInfohubs)
                {
                    markers.Add(new MapMarker(x, y, $"Infohub — {name}", MapMarkerKind.Infohub));
                }
            }

            if (ShowLandForSale == true)
            {
                if (_items.TryGetValue(MapItemType.LandForSale, out var land) == true)
                {
                    markers.AddRange(land.Select(item => ToMarker(item, MapMarkerKind.LandForSale)));
                }

                if (_items.TryGetValue(MapItemType.LandForSaleAdult, out var adultLand) == true)
                {
                    markers.AddRange(adultLand.Select(item => ToMarker(item, MapMarkerKind.LandForSale)));
                }
            }

            if (ShowGeneralEvents == true
                && _items.TryGetValue(MapItemType.PgEvent, out var generalEvents) == true)
            {
                markers.AddRange(generalEvents.Select(item => ToMarker(item, MapMarkerKind.GeneralEvent)));
            }

            if (ShowModerateEvents == true
                && _items.TryGetValue(MapItemType.MatureEvent, out var moderateEvents) == true)
            {
                markers.AddRange(moderateEvents.Select(item => ToMarker(item, MapMarkerKind.ModerateEvent)));
            }

            if (ShowAdultEvents == true
                && _items.TryGetValue(MapItemType.AdultEvent, out var adultEvents) == true)
            {
                markers.AddRange(adultEvents.Select(item => ToMarker(item, MapMarkerKind.AdultEvent)));
            }

            Markers = markers;
        }

        private static MapMarker ToMarker(MapItem item, MapMarkerKind kind)
        {
            var area = kind == MapMarkerKind.LandForSale && item.Extra > 0 ? item.Extra : 0;
            return new MapMarker(item.X / 256.0, item.Y / 256.0, item.Name, kind, area);
        }

        private sealed record LayerResult(uint Type, IReadOnlyList<MapItem>? Items);
    }
}
