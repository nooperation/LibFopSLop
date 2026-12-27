using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class TimerReminderTests
{
    private static readonly DateTimeOffset s_now = new(new DateTime(2026, 12, 25, 20, 0, 0, DateTimeKind.Local));

    [Theory]
    [InlineData("10 tea", 600, "tea")]
    [InlineData("45s", 45, "")]
    [InlineData("1h30 the  show", 5400, "the  show")]
    [InlineData("1h30m", 5400, "")]
    [InlineData("2H", 7200, "")]
    [InlineData("5m30s x", 330, "x")]
    [InlineData("21:30 show", 5400, "show")]
    [InlineData("9:05", 47100, "")]
    public void ReadsTimes(string argument, int seconds, string text)
    {
        var timer = TimerReminder.Parse(argument, s_now);
        Assert.Equal(new TimerReminder(s_now.AddSeconds(seconds), text), timer);
    }

    [Theory]
    [InlineData("")]
    [InlineData("tea 10")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("h")]
    [InlineData("25:00")]
    [InlineData("200h")]
    [InlineData("99999999999999999999")]
    public void RefusesTheRest(string argument)
    {
        Assert.Null(TimerReminder.Parse(argument, s_now));
    }

    [Theory]
    [InlineData(1, "1 second")]
    [InlineData(59, "59 seconds")]
    [InlineData(3600, "1 hour")]
    [InlineData(5460, "1 hour 31 minutes")]
    [InlineData(7199, "2 hours")]
    public void SaysHowLong(int seconds, string text)
    {
        Assert.Equal(text, TimerReminder.LengthText(TimeSpan.FromSeconds(seconds)));
    }
}
