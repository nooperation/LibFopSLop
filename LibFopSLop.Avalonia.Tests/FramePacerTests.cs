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
}
