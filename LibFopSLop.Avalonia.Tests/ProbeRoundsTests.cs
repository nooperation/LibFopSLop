using LibFopSLop.Avalonia.Controls;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ProbeRoundsTests
{
    [Fact]
    public void ARoundFollowsThePauseAfterLoading()
    {
        var rounds = new ProbeRounds();
        rounds.Restart(100_000);
        for (var step = 0; step < 10; step++)
        {
            Assert.Equal(0, rounds.Update(100_000 + step * 500, step, 0, busy: false));
        }

        Assert.Equal(0, rounds.Update(106_000, 9, 0, busy: false));
        Assert.Equal(1, rounds.Update(106_600, 9, 0, busy: false));
        Assert.Equal(1, rounds.Update(900_000, 9, 0, busy: false));
    }

    [Fact]
    public void ChangesWithoutAPauseGiveOneRoundAMinute()
    {
        var rounds = new ProbeRounds();
        rounds.Restart(100_000);
        for (var now = 100_000L; now < 280_000; now += 100)
        {
            rounds.Update(now, now, 0, busy: false);
        }

        Assert.Equal(3, rounds.Round);
    }

    [Fact]
    public void ARoundIsNotCutShortByTheNext()
    {
        var rounds = new ProbeRounds();
        rounds.Restart(100_000);
        rounds.Update(100_000, 1, 5, busy: false);
        Assert.Equal(1, rounds.Update(103_000, 1, 5, busy: false));
        rounds.Update(104_000, 1, 6, busy: true);
        Assert.Equal(1, rounds.Update(120_000, 1, 6, busy: true));
        Assert.Equal(2, rounds.Update(121_000, 1, 6, busy: false));
    }
}
