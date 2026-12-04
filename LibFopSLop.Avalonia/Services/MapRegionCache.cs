using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Keeps recently loaded region names and map metadata so panning and zooming do not blank the
    /// labels while the same area is fetched again. Entries expire so renamed or moved regions are
    /// refreshed during a long session.
    /// </summary>
    public sealed class MapRegionCache
    {
        private static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(10);
        private readonly Lock _gate = new();
        private readonly Dictionary<(ushort X, ushort Y), Entry> _entries = [];
        private readonly TimeProvider _time;
        private readonly TimeSpan _lifetime;

        public MapRegionCache(TimeProvider? time = null, TimeSpan? lifetime = null)
        {
            _time = time ?? TimeProvider.System;
            _lifetime = lifetime ?? DefaultLifetime;
        }

        public IReadOnlyList<MapRegion> GetVisible(int minX, int minY, int maxX, int maxY)
        {
            var now = _time.GetUtcNow();
            lock (_gate)
            {
                RemoveExpired(now);
                return _entries.Values
                    .Where(entry => entry.Region.X >= minX && entry.Region.X <= maxX
                        && entry.Region.Y >= minY && entry.Region.Y <= maxY)
                    .Select(entry => entry.Region)
                    .ToArray();
            }
        }

        public void Store(IEnumerable<MapRegion> regions)
        {
            ArgumentNullException.ThrowIfNull(regions);
            var expires = _time.GetUtcNow() + _lifetime;
            lock (_gate)
            {
                foreach (var region in regions)
                {
                    if (region.Exists == false)
                    {
                        continue;
                    }

                    _entries[(region.X, region.Y)] = new Entry(region, expires);
                }
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _entries.Clear();
            }
        }

        private void RemoveExpired(DateTimeOffset now)
        {
            foreach (var key in _entries.Where(pair => pair.Value.ExpiresAt <= now).Select(pair => pair.Key).ToArray())
            {
                _entries.Remove(key);
            }
        }

        private sealed record Entry(MapRegion Region, DateTimeOffset ExpiresAt);
    }
}
