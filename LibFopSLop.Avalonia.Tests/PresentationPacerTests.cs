using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PresentationPacerTests
{
    private const long Millisecond = 1_000_000;
    private const long Period = 8_333_333;
    private const long Interval = 33_333_333;
    private const long Refresh = 5 * Millisecond;

    [Fact]
    public void UnevenFramesAreShownEvenly()
    {
        var pacer = new PresentationPacer();
        var shown = Show(pacer, Interval, 300, index => index % 3 * 6 * Millisecond);
        var steps = Steps(shown).Skip(5).ToArray();
        Assert.All(steps, step => Assert.Equal(4 * Period, step));
    }

    [Fact]
    public void EveryPictureIsForARefreshAndNeverBeforeItIsReady()
    {
        var pacer = new PresentationPacer();
        var random = new Random(3);
        for (var index = 0; index < 500; index++)
        {
            var earliest = (1000 * Millisecond) + (index * Interval) + random.NextInt64(30 * Millisecond);
            var shown = pacer.Next(earliest, Interval, Refresh, Period);
            Assert.Equal(0, (shown - Refresh) % Period);
            Assert.True(shown >= earliest - (Period / 2));
        }
    }

    [Fact]
    public void ALatePictureMovesThoseAfterItAndTheWaitShrinksAgain()
    {
        var pacer = new PresentationPacer();
        var shown = Show(pacer, Interval, 700, index => index == 50 ? 45 * Millisecond : 0);
        Assert.Equal(1, pacer.Late);
        Assert.True(Steps(shown)[49] > 4 * Period);

        // The next one as late as that is not seen any more
        Assert.True(pacer.Slack >= Interval / 2);

        // By single refreshes, and then no more
        Assert.All(Steps(shown).Skip(50), step => Assert.InRange(step, 3 * Period, 4 * Period));
        Assert.True(pacer.Slack <= 4 * Period);
        Assert.All(Steps(shown).Skip(500), step => Assert.Equal(4 * Period, step));
    }

    [Fact]
    public void ALimitTheScreenCannotShowEvenlyKeepsItsRate()
    {
        var pacer = new PresentationPacer();
        const long Interval45 = 1_000_000_000 / 45;
        var shown = Show(pacer, Interval45, 451, _ => 0);
        Assert.InRange((shown[^1] - shown[0]) / (double)(450 * Interval45), 0.99, 1.01);
    }

    private static List<long> Show(PresentationPacer pacer, long interval, int count, Func<int, long> delay)
    {
        var shown = new List<long>();
        for (var index = 0; index < count; index++)
        {
            shown.Add(pacer.Next((1000 * Millisecond) + (index * interval) + delay(index), interval, Refresh, Period));
        }

        return shown;
    }

    private static List<long> Steps(List<long> shown) => shown.Zip(shown.Skip(1), (first, second) => second - first).ToList();
}
