using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class FloodGuardTests
{
    private static readonly DateTimeOffset s_start = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid s_owner = Guid.NewGuid();

    [Fact]
    public void ALongListIsNoFlood()
    {
        var guard = new FloodGuard();
        for (var line = 0; line < 30; line++)
        {
            Assert.Equal(FloodGuard.Verdict.Show, guard.Check(s_start, s_owner, "Vendor", FloodKind.ObjectChat));
        }
    }

    [Fact]
    public void AFloodIsAnnouncedOnceAndCounted()
    {
        var guard = new FloodGuard();
        var verdicts = Enumerable.Range(0, 200).Select(line => guard.Check(s_start.AddMilliseconds(line), s_owner, "Box", FloodKind.ObjectChat)).ToArray();
        Assert.Equal(30, verdicts.Count(verdict => verdict == FloodGuard.Verdict.Show));
        Assert.Equal(1, verdicts.Count(verdict => verdict == FloodGuard.Verdict.HideFirst));

        Assert.Empty(guard.TakeEnded(s_start.AddSeconds(3)));
        var ended = Assert.Single(guard.TakeEnded(s_start.AddSeconds(6)));
        Assert.Equal(170, ended.Hidden);
        Assert.Equal("Box", ended.Name);
        Assert.Equal(FloodGuard.Verdict.Show, guard.Check(s_start.AddSeconds(7), s_owner, "Box", FloodKind.ObjectChat));
        Assert.Empty(guard.TakeEnded(s_start.AddSeconds(8)));
    }

    [Fact]
    public void AFloodThatGoesOnStaysHidden()
    {
        var guard = new FloodGuard();
        var shown = 0;
        for (var tenth = 0; tenth < 600; tenth++)
        {
            var now = s_start.AddMilliseconds(tenth * 100);
            shown += guard.Check(now, s_owner, "Box", FloodKind.ObjectChat) == FloodGuard.Verdict.Show ? 1 : 0;
            Assert.Empty(guard.TakeEnded(now));
        }

        Assert.Equal(30, shown);
    }

    [Fact]
    public void SourcesAndKindsCountApart()
    {
        var guard = new FloodGuard();
        for (var request = 0; request < 5; request++)
        {
            Assert.Equal(FloodGuard.Verdict.Show, guard.Check(s_start, s_owner, "Box", FloodKind.Request));
        }

        Assert.Equal(FloodGuard.Verdict.HideFirst, guard.Check(s_start, s_owner, "Box", FloodKind.Request));
        Assert.Equal(FloodGuard.Verdict.Show, guard.Check(s_start, s_owner, "Box", FloodKind.Message));
        Assert.Equal(FloodGuard.Verdict.Show, guard.Check(s_start, Guid.NewGuid(), "Other", FloodKind.Request));
        Assert.Equal(FloodGuard.Verdict.Show, guard.Check(s_start, Guid.Empty, "Unknown", FloodKind.Request));
    }
}
