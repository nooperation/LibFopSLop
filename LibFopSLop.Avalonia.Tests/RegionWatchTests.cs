using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Client.Animations;

namespace LibFopSLop.Avalonia.Tests;

public sealed class RegionWatchTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private static MapRegion Region(byte access) => new(1000, 1000, "Dore", access, 0, 20, 0, Guid.Empty);

    [Fact]
    public void ReportsOnlyChangesAfterTheFirstAnswer()
    {
        var watch = new RegionWatch();
        Assert.True(watch.Add(" dore ", s_now));
        Assert.False(watch.Add("DORE", s_now));
        Assert.False(watch.Report("dore", Region(RegionWatch.AccessDown), s_now));
        Assert.False(watch.Report("dore", Region(RegionWatch.AccessDown), s_now.AddMinutes(1)));
        Assert.Equal(("Dore", RegionState.Offline, s_now), (watch.Regions[0].Name, watch.Regions[0].State, watch.Regions[0].Since));
        Assert.True(watch.Report("Dore", Region(13), s_now.AddMinutes(2)));
        Assert.Equal(s_now.AddMinutes(2), watch.Regions[0].Since);
        Assert.False(watch.Report("Ahern", Region(13), s_now));
    }

    [Fact]
    public void SigningInAgainReportsNothing()
    {
        var watch = new RegionWatch();
        watch.Add("Dore", s_now);
        watch.Report("Dore", Region(13), s_now);
        watch.Forget(s_now);
        Assert.False(watch.Report("Dore", Region(RegionWatch.AccessDown), s_now));
        Assert.True(watch.Remove("dore"));
        Assert.Empty(watch.Regions);
    }

    [Fact]
    public void KnowsTheBuiltInAnimations()
    {
        Assert.Equal(139, BuiltInAnimations.Count);
        Assert.Equal("stand", BuiltInAnimations.NameOf(AnimationsClient.StandAnimationId));
        Assert.Equal("away", BuiltInAnimations.NameOf(AnimationsClient.AwayAnimationId));
        Assert.Null(BuiltInAnimations.NameOf(Guid.NewGuid()));
    }
}
