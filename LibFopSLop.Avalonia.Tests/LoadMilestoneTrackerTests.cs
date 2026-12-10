using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class LoadMilestoneTrackerTests
{
    [Fact]
    public void RecordsTheFirstCrossingAfterAStableWindow()
    {
        var tracker = new LoadMilestoneTracker();
        tracker.Observe(10, 100);
        tracker.Observe(50, 200);
        tracker.Observe(100, 300);
        tracker.Observe(100, 1500);
        Assert.Equal(-1, tracker.NinetyPercentMs);

        tracker.Observe(100, 2400);

        // The 90% target is 90; the count first reached it at 300 ms.
        Assert.Equal(300, tracker.NinetyPercentMs);
    }

    [Fact]
    public void LateGrowthInvalidatesAndRedetects()
    {
        var tracker = new LoadMilestoneTracker();
        tracker.Observe(100, 300);
        tracker.Observe(100, 2400);
        Assert.Equal(300, tracker.NinetyPercentMs);

        tracker.Observe(200, 3000);
        Assert.Equal(-1, tracker.NinetyPercentMs);

        tracker.Observe(200, 5500);
        // The new target is 180; only the 200-object sample at 3000 ms qualifies.
        Assert.Equal(3000, tracker.NinetyPercentMs);
    }

    [Fact]
    public void EmptyScenesDoNotRecordAndResetClears()
    {
        var tracker = new LoadMilestoneTracker();
        tracker.Observe(0, 100);
        tracker.Observe(0, 2400);
        Assert.Equal(-1, tracker.NinetyPercentMs);

        tracker.Observe(10, 2500);
        tracker.Observe(10, 4600);
        Assert.Equal(2500, tracker.NinetyPercentMs);

        tracker.Reset();
        Assert.Equal(-1, tracker.NinetyPercentMs);
    }
}
