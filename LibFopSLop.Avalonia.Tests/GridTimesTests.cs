using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class GridTimesTests
{
    // Friday, 26 December 2025, 15:00 in California (UTC-8)
    private static readonly DateTimeOffset Written = new(2025, 12, 26, 23, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("Party at 8pm SLT!", "8pm SLT", "2025-12-26T20:00")]
    [InlineData("8:30 PM PST", "8:30 PM PST", "2025-12-26T20:30")]
    [InlineData("starts 20:00 slt", "20:00 slt", "2025-12-26T20:00")]
    [InlineData("8 p.m. SLT", "8 p.m. SLT", "2025-12-26T20:00")]
    [InlineData("12am SLT", "12am SLT", "2025-12-27T00:00")]
    // Just begun is today, long over is tomorrow
    [InlineData("we began at 2pm SLT", "2pm SLT", "2025-12-26T14:00")]
    [InlineData("10am SLT", "10am SLT", "2025-12-27T10:00")]
    // A day in the line, or else anywhere in the text
    [InlineData("Saturday 10am SLT", "10am SLT", "2025-12-27T10:00")]
    [InlineData("Every Friday at 9 pm SLT", "9 pm SLT", "2025-12-26T21:00")]
    [InlineData("Fridays 9am SLT", "9am SLT", "2026-01-02T09:00")]
    [InlineData("tomorrow, noon SLT", "noon SLT", "2025-12-27T12:00")]
    [InlineData("Saturday midnight SLT", "midnight SLT", "2025-12-28T00:00")]
    [InlineData("Sunday dance\n4pm SLT", "4pm SLT", "2025-12-28T16:00")]
    [InlineData("Jan 3rd 7pm SLT", "7pm SLT", "2026-01-03T19:00")]
    [InlineData("on the 31st of December, 11pm SLT", "11pm SLT", "2025-12-31T23:00")]
    [InlineData("28 Dec 7pm SLT", "7pm SLT", "2025-12-28T19:00")]
    public void ATimeIsFoundWithItsDay(string text, string found, string gridTime)
    {
        var time = Assert.Single(GridTimes.FindAll(text, Written));
        Assert.Equal(found, time.Label);
        Assert.Equal(found, text.Substring(time.Start, time.Length));
        Assert.Equal(DateTime.Parse(gridTime, System.Globalization.CultureInfo.InvariantCulture), GridClock.At(time.From).DateTime);
        Assert.Null(time.Until);
        Assert.True(time.IsDayKnown);
    }

    [Theory]
    [InlineData("8-10pm SLT", 20, 22)]
    [InlineData("11 to 1pm SLT", 11, 13)]
    [InlineData("10pm - 2am SLT", 22, 26)]
    [InlineData("10pm-2 SLT", 22, 26)]
    [InlineData("20:00-22:30 SLT", 20, 22.5)]
    [InlineData("10pm till midnight SLT", 22, 24)]
    [InlineData("Saturday 10pm to midnight SLT", 22, 24)]
    public void ARangeHasAnEnd(string text, double from, double until)
    {
        var time = Assert.Single(GridTimes.FindAll(text, Written));
        var start = GridClock.At(time.From).DateTime;
        Assert.Equal(from, start.TimeOfDay.TotalHours);
        Assert.Equal(until - from, (time.Until!.Value - time.From).TotalHours);
    }

    [Theory]
    [InlineData("8 SLT")]
    [InlineData("rated 8 to 9 SLT")]
    [InlineData("25:00 SLT")]
    [InlineData("13pm SLT")]
    [InlineData("8pm")]
    [InlineData("L$8pm SLT")]
    [InlineData("8pm SLTX")]
    [InlineData("about SLT")]
    public void WhatIsNoTimeStaysText(string text)
    {
        Assert.Empty(GridTimes.FindAll(text, Written));
    }

    [Theory]
    [InlineData("Saturday or Sunday 8pm SLT")]
    [InlineData("27/12 8pm SLT")]
    public void AnUnclearDayIsNotGuessed(string text)
    {
        Assert.False(Assert.Single(GridTimes.FindAll(text, Written)).IsDayKnown);
    }

    [Fact]
    public void ATextOfUnknownAgeOnlyKnowsADate()
    {
        Assert.False(Assert.Single(GridTimes.FindAll("Saturday 8pm SLT", written: null)).IsDayKnown);
        Assert.False(Assert.Single(GridTimes.FindAll("8pm SLT", written: null)).IsDayKnown);
        Assert.True(Assert.Single(GridTimes.FindAll("28 Dec 8pm SLT", written: null)).IsDayKnown);
    }

    [Fact]
    public void TimesStandAmongTheLinksButNotInsideOne()
    {
        const string text = "http://example.com/8pm 8pm SLT at http://example.org/ then 9pm SLT";
        var matches = GridTimes.AddTo(SlUrlMatcher.FindAll(text), text, Written);
        Assert.Equal(["Http", "NoLink", "Http", "NoLink"], matches.Select(static match => match.Kind.ToString()));
        Assert.All(matches, static match => Assert.True(match.IsLink));

        const string label = "[http://example.com/ 8pm SLT]";
        Assert.Equal(SlUrlKind.HttpLabel, Assert.Single(GridTimes.AddTo(SlUrlMatcher.FindAll(label), label, Written)).Kind);
    }

    [Fact]
    public void TheWordsFollowTheClock()
    {
        var time = Assert.Single(GridTimes.FindAll("8-10pm SLT", Written));
        Assert.EndsWith(" your time, in 5 hours", time.Describe(Written, use24Hours: true));
        Assert.Contains(" your time, began 1 hour ago", time.Describe(time.From.AddHours(1), use24Hours: true));
        Assert.EndsWith(" your time, 4 hours ago", time.Describe(time.From.AddHours(4), use24Hours: false));
        Assert.Contains($"{time.From.ToLocalTime():HH:mm} to {time.Until!.Value.ToLocalTime():HH:mm}", time.OwnTime(use24Hours: true));
        Assert.DoesNotContain("in ", Assert.Single(GridTimes.FindAll("8pm SLT", null)).Describe(Written, use24Hours: true));
    }

    [Fact]
    public void ALongLineOfNumbersIsQuick()
    {
        var text = string.Concat(Enumerable.Repeat("12:30 pm - 11 am to ", 400));
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        Assert.Empty(GridTimes.FindAll(text, Written));
        Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(1));
    }
}
