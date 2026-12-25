using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SentLinesTests
{
    [Fact]
    public void GoesBackAndForthAndKeepsWhatWasTyped()
    {
        var lines = new SentLines();
        Assert.Null(lines.Older("x"));
        Assert.Null(lines.Newer());
        lines.Add("one");
        lines.Add("two");
        lines.Add("two");
        Assert.Equal("two", lines.Older("half a line"));
        Assert.Equal("one", lines.Older("two"));
        Assert.Null(lines.Older("one"));
        Assert.Equal("two", lines.Newer());
        Assert.Equal("half a line", lines.Newer());
        Assert.Null(lines.Newer());
    }

    [Fact]
    public void SendingStartsAgainAtTheEnd()
    {
        var lines = new SentLines();
        lines.Add("one");
        lines.Add("two");
        lines.Older(string.Empty);
        lines.Older("two");
        lines.Add("one");
        Assert.Equal("one", lines.Older(string.Empty));
        Assert.Equal("two", lines.Older("one"));
    }

    [Fact]
    public void KeepsAHundred()
    {
        var lines = new SentLines();
        for (var index = 0; index < 150; index++)
        {
            lines.Add($"{index}");
        }

        var last = string.Empty;
        while (lines.Older(last) is { } older)
        {
            last = older;
        }

        Assert.Equal("50", last);
    }

    [Theory]
    [InlineData("2026-12-24T16:05:00Z", false, "8:05 AM PST")]
    [InlineData("2026-12-24T16:05:00Z", true, "08:05 PST")]
    [InlineData("2026-07-01T00:30:00Z", false, "5:30 PM PDT")]
    public void TellsSecondLifeTime(string time, bool use24Hours, string expected)
    {
        Assert.Equal(expected, GridClock.Describe(DateTimeOffset.Parse(time, System.Globalization.CultureInfo.InvariantCulture), use24Hours));
    }

    [Theory]
    [InlineData(-5, "0 min")]
    [InlineData(59, "59 min")]
    [InlineData(60, "1 h 0 min")]
    [InlineData(1565, "26 h 5 min")]
    public void TheTimeSignedInIsShort(int minutes, string expected)
    {
        Assert.Equal(expected, GridClock.Duration(TimeSpan.FromMinutes(minutes)));
    }
}
