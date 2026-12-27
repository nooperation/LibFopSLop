using LibFopSLop.Protocol;

namespace LibFopSLop.Tests;

public sealed class SteadyClockTests
{
    private static readonly DateTimeOffset s_right = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    private TimeSpan _counter;
    private TimeSpan _wrong;

    private SteadyClock Create(bool countsSleep = true) => new(() => s_right + _counter + _wrong, () => _counter, countsSleep);

    private DateTimeOffset Right => s_right + _counter;

    [Fact]
    public void AClockSetWrongWhileTheViewerRunsIsNotFollowed()
    {
        var clock = Create();
        clock.Learn(TimeSpan.Zero);
        _counter = TimeSpan.FromMinutes(10);
        _wrong = TimeSpan.FromHours(-8);
        Assert.Equal(Right, clock.UtcNow);
        _counter += TimeSpan.FromHours(3);
        Assert.Equal(Right, clock.UtcNow);

        _wrong = TimeSpan.Zero;
        Assert.Equal(Right, clock.UtcNow);
    }

    [Fact]
    public void AWrongClockIsCorrectedAndTheTimeGoesOnEvenlyWhenItIsSetRight()
    {
        _wrong = TimeSpan.FromHours(5);
        var clock = Create();
        Assert.Equal(Right + _wrong, clock.UtcNow);

        clock.Learn(-_wrong);
        Assert.Equal(Right, clock.UtcNow);
        _counter = TimeSpan.FromMinutes(7);
        _wrong = TimeSpan.Zero;
        Assert.Equal(Right, clock.UtcNow);
    }

    [Fact]
    public void SmallCorrectionsAreFollowedHoweverManyThereAre()
    {
        var clock = Create();
        clock.Learn(TimeSpan.Zero);
        for (var day = 0; day < 100; day++)
        {
            _counter += TimeSpan.FromDays(1);
            _wrong += TimeSpan.FromSeconds(4);
            Assert.Equal(Right + _wrong, clock.UtcNow);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithoutWordFromTheGridOrACounterThatSleepsTheComputerIsBelieved(bool isUnknown)
    {
        var clock = Create(countsSleep: isUnknown);
        if (isUnknown == false)
        {
            clock.Learn(TimeSpan.Zero);
        }

        _wrong = TimeSpan.FromHours(6);
        Assert.Equal(Right + _wrong, clock.UtcNow);
    }
}
