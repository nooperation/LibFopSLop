using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MapRegionCacheTests
{
    [Fact]
    public void VisibleRegionsAreCachedUntilTheirLifetimeEnds()
    {
        var time = new StubTimeProvider(DateTimeOffset.Parse("2026-12-03T12:00:00Z"));
        var cache = new MapRegionCache(time, TimeSpan.FromMinutes(10));
        cache.Store([
            Region(1000, 1000, "First"),
            Region(1001, 1000, "Second"),
            Region(1200, 1200, "Outside"),
        ]);

        Assert.Equal(["First", "Second"], cache.GetVisible(1000, 1000, 1001, 1000).Select(region => region.Name).Order().ToArray());

        time.Now = time.Now.AddMinutes(11);
        Assert.Empty(cache.GetVisible(1000, 1000, 1001, 1000));
    }

    [Fact]
    public void ClearDropsEverything()
    {
        var cache = new MapRegionCache();
        cache.Store([Region(1, 2, "Region")]);
        cache.Clear();

        Assert.Empty(cache.GetVisible(0, 0, 10, 10));
    }

    private static MapRegion Region(ushort x, ushort y, string name)
    {
        return new MapRegion(x, y, name, 13, 0, 0, 0, Guid.NewGuid());
    }

    private sealed class StubTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }
}
