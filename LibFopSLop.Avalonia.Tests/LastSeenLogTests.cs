using System.Globalization;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class LastSeenLogTests
{
    private static readonly Guid s_friend = Guid.Parse("1e74751f-3c45-44a1-8726-cf424b3c0403");

    [Fact]
    public void WhatIsWrittenIsReadAgain()
    {
        var when = new DateTimeOffset(2026, 12, 25, 14, 5, 0, TimeSpan.Zero);
        var log = new LastSeenLog();
        log.Note(s_friend, when);
        log.Note(Guid.Empty, when);

        var read = new LastSeenLog();
        Assert.True(read.Read(log.Write()));

        Assert.Equal(1, read.Count);
        Assert.Equal(when, read.Find(s_friend));
        Assert.Null(read.Find(Guid.NewGuid()));
    }

    [Fact]
    public void TheLaterTimeStays()
    {
        var now = DateTimeOffset.UtcNow;
        var log = new LastSeenLog();
        log.Note(s_friend, now);
        log.Note(s_friend, now.AddDays(-1));
        Assert.Equal(now, log.Find(s_friend));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("{\"1e74751f-3c45-44a1-8726-cf424b3c0403\":\"yesterday\"}")]
    public void ADamagedFileIsNoError(string json)
    {
        var log = new LastSeenLog();
        Assert.False(log.Read(json));
        Assert.Equal(0, log.Count);
    }

    [Fact]
    public void EntriesThatMakeNoSenseAreLeftOut()
    {
        var log = new LastSeenLog();
        Assert.True(log.Read("{\"somebody\":5,\"1e74751f-3c45-44a1-8726-cf424b3c0403\":9223372036854775807}"));
        Assert.Equal(0, log.Count);
    }

    [Theory]
    [InlineData(25, 9, "today at 09:05")]
    [InlineData(24, 23, "yesterday at 23:05")]
    [InlineData(23, 23, "23 Dec 2026")]
    [InlineData(26, 1, "today at 01:05")]
    public void TheDayIsToldInWords(int day, int hour, string expected)
    {
        var culture = CultureInfo.GetCultureInfo("en-GB");
        Assert.Equal(expected, LastSeenLog.Describe(new DateTime(2026, 12, day, hour, 5, 0), new DateTime(2026, 12, 25, 10, 0, 0), culture));
    }
}
