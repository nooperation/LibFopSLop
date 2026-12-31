using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class FramePacerTests
{
    private const double Refresh = 1 / 60.0;

    [Theory]
    [InlineData(5, 5)]
    [InlineData(20, 20)]
    [InlineData(30, 30)]
    [InlineData(45, 45)]
    [InlineData(60, 60)]
    public void TheAverageKeepsToTheCapOnADisplayWithSixtyRefreshes(int cap, double expected)
    {
        var pacer = new FramePacer();
        var frames = 0;
        for (var refresh = 0; refresh < 600; refresh++)
        {
            if (pacer.Begin(refresh * Refresh, 1.0 / cap) == 0)
            {
                frames++;
            }
        }

        Assert.InRange(frames / 10.0, expected - 0.5, expected + 0.5);
    }

    [Theory]
    [InlineData(120, 30, 4)]
    [InlineData(90, 30, 3)]
    [InlineData(120, 60, 2)]
    [InlineData(60, 60, 1)]
    public void FramesStayEvenWhenTheRefreshesComeALittleUnevenly(int refreshes, int cap, int expected)
    {
        var pacer = new FramePacer();
        double[] jitter = [0, 0.0012, -0.0009, 0.0004, -0.0013, 0.0007, 0.0001];
        var last = -1;
        for (var refresh = 0; refresh < 1000; refresh++)
        {
            if (pacer.Begin(10 + ((double)refresh / refreshes) + jitter[refresh % jitter.Length], 1.0 / cap) == 0)
            {
                Assert.True(last < 0 || refresh - last == expected, $"{refresh - last} refreshes at {refresh}");
                last = refresh;
            }
        }
    }

    [Fact]
    public void ALateFrameIsMadeUpForButAPauseIsNot()
    {
        var pacer = new FramePacer();
        Assert.Equal(0, pacer.Begin(10, 0.1));
        Assert.Equal(0.1 - 0.05, pacer.Begin(10.05, 0.1), 6);
        Assert.Equal(0, pacer.Begin(10.13, 0.1));
        Assert.Equal(0.07, pacer.UntilNext(10.13), 6);

        // After five seconds without a frame there is one, not fifty
        Assert.Equal(0, pacer.Begin(15, 0.1));
        Assert.Equal(0.1, pacer.UntilNext(15), 6);
        Assert.NotEqual(0, pacer.Begin(15.01, 0.1));
    }

    [Fact]
    public void AHigherCapCountsAtOnce()
    {
        var pacer = new FramePacer();
        Assert.Equal(0, pacer.Begin(1, 0.2));
        pacer.Reset();
        Assert.Equal(0, pacer.Begin(1.02, 1 / 60.0));
    }

    [Theory]
    [InlineData(30, 60)]
    [InlineData(60, 60)]
    [InlineData(40, 120)]
    [InlineData(120, 120)]
    [InlineData(45, 0)] // Not evenly on either
    [InlineData(144, 0)]
    [InlineData(0, 0)] // As fast as it goes
    public void TheDisplayRefreshesNoMoreOftenThanTheFramesNeed(int framesPerSecond, int expected) =>
        Assert.Equal(expected, FramePacer.LowestRefreshRate(framesPerSecond, [120.00001f, 59.94f]), 0.1);

    [Fact]
    public void ADisplayWithNinetyRefreshesShowsFortyFiveFramesEvenly() =>
        Assert.Equal(90, FramePacer.LowestRefreshRate(45, [60, 90, 120]));
}
