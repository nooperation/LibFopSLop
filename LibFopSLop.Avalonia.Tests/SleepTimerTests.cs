using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SleepTimerTests
{
    private static readonly DateTimeOffset s_now = new(new DateTime(2026, 12, 26, 22, 0, 0, DateTimeKind.Local));

    [Theory]
    [InlineData("45", false, 45, false)]
    [InlineData("45", true, 45, true)]
    [InlineData("1h30 OUT", false, 90, true)]
    [InlineData("23:30 out", false, 90, true)]
    public void ReadsTimeAndSigningOut(string argument, bool usual, int minutes, bool signsOut)
    {
        Assert.Equal(new SleepTimer(s_now.AddMinutes(minutes), signsOut), SleepTimer.Parse(argument, usual, s_now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("out")]
    [InlineData("45 tea")]
    [InlineData("soon")]
    public void RefusesTheRest(string argument)
    {
        Assert.Null(SleepTimer.Parse(argument, false, s_now));
    }

    [Fact]
    public void TheMusicGetsQuieterInTheLastMinute()
    {
        var timer = new SleepTimer(s_now.AddMinutes(30), false);

        Assert.Equal(1f, timer.LoudnessAt(s_now));
        Assert.Equal(1f, timer.LoudnessAt(s_now.AddMinutes(29)));
        Assert.Equal(0.25f, timer.LoudnessAt(s_now.AddMinutes(29.75)), 0.001f);
        Assert.Equal(0f, timer.LoudnessAt(s_now.AddMinutes(31)));
    }
}
