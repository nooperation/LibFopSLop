using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AutomaticTests
{
    private static readonly TimeOnly s_evening = new(22, 0);
    private static readonly TimeOnly s_morning = new(7, 0);

    [Theory]
    [InlineData(21, 59, false)]
    [InlineData(22, 0, true)]
    [InlineData(3, 0, true)]
    [InlineData(6, 59, true)]
    [InlineData(7, 0, false)]
    public void QuietHoursGoOverMidnight(int hour, int minute, bool expected)
    {
        Assert.Equal(expected, QuietHours.IsWithin(new TimeOnly(hour, minute), s_evening, s_morning));
        Assert.False(QuietHours.IsWithin(new TimeOnly(hour, minute), s_evening, s_evening));
    }

    [Fact]
    public void DoNotDisturbFollowsTheClockOnlyWhereItBeginsAndEnds()
    {
        var hours = new QuietHours();
        bool? Next(int hour, bool isOn, bool isEnabled = true) => hours.Next(isEnabled, new TimeOnly(hour, 0), s_evening, s_morning, isOn);

        Assert.Null(Next(21, isOn: false));
        Assert.True(Next(22, isOn: false));
        Assert.Null(Next(23, isOn: true));
        Assert.False(Next(8, isOn: true));

        // Turned off by hand in the night: it stays off, and the morning changes nothing
        Assert.True(Next(22, isOn: false));
        Assert.Null(Next(23, isOn: false));
        Assert.Null(Next(8, isOn: false));

        // On by hand before: it stays on in the morning
        Assert.Null(Next(22, isOn: true));
        Assert.Null(Next(8, isOn: true));

        // The preference is turned off in the night
        Assert.True(Next(22, isOn: false));
        Assert.False(Next(23, isOn: true, isEnabled: false));

        // Signing in again in the night turns it on again
        Assert.True(Next(23, isOn: false));
        hours.Reset();
        Assert.True(Next(23, isOn: false));
    }

    [Fact]
    public void AJumpOfTheScriptsIsReportedOnce()
    {
        var watch = new ScriptCountWatch();
        Assert.Null(watch.Note(1000, 1000, 3000, 100));
        Assert.Null(watch.Note(1000, 1000, 3099, 100));
        Assert.Equal((3000, 3100), watch.Note(1000, 1000, 3100, 100));
        Assert.Null(watch.Note(1000, 1000, 3100, 100));
        Assert.Equal((3100, 2500), watch.Note(1000, 1000, 2500, 100));

        // Another region starts anew, and so does turning it on
        Assert.Null(watch.Note(1001, 1000, 9000, 100));
        Assert.Null(watch.Note(1001, 1000, 500, 0));
        Assert.Null(watch.Note(1001, 1000, 550, 100));
    }
}
