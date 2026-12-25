using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class VisitorLogTests
{
    private static readonly DateTimeOffset s_start = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid s_ann = new("00000000-0000-0000-0000-000000000001");
    private static readonly Guid s_bob = new("00000000-0000-0000-0000-000000000002");

    private static void Look(VisitorLog log, double seconds, ulong region, string name, params (Guid Id, double? Distance)[] people)
    {
        log.Look(s_start.AddSeconds(seconds), region, name, people.Select(person => new VisitorLog.Person(person.Id, person.Id == s_ann ? "Ann" : "Bob", person.Distance)));
    }

    [Fact]
    public void TimeAddsUpWhileSomebodyIsThere()
    {
        var log = new VisitorLog();
        Look(log, 0, 1, "Dore", (s_ann, 40));
        Look(log, 10, 1, "Dore", (s_ann, 8), (s_bob, null));
        Look(log, 20, 1, "Dore", (s_ann, 30), (s_bob, null));
        Look(log, 30, 1, "Dore", (s_bob, null));
        var visitors = log.List();
        Assert.Equal(["Bob", "Ann"], visitors.Select(static visitor => visitor.Name));
        Assert.True(visitors[0].IsHere);
        Assert.Null(visitors[0].Nearest);
        Assert.False(visitors[1].IsHere);
        Assert.Equal(TimeSpan.FromSeconds(20), visitors[1].Stayed);
        Assert.Equal(8, visitors[1].Nearest);
        Assert.Equal(1, visitors[1].Visits);
    }

    [Fact]
    public void OnlyALongerAbsenceIsAnotherVisit()
    {
        var log = new VisitorLog();
        Look(log, 0, 1, "Dore", (s_ann, 1));
        Look(log, 10, 1, "Dore");
        Look(log, 60, 1, "Dore", (s_ann, 1));
        Assert.Equal(1, log.List()[0].Visits);
        Look(log, 70, 1, "Dore");
        Look(log, 300, 1, "Dore", (s_ann, 1));
        Assert.Equal(2, log.List()[0].Visits);
        Assert.Equal(TimeSpan.Zero, log.List()[0].Stayed);
    }

    [Fact]
    public void TimeAwayFromARegionDoesNotCount()
    {
        var log = new VisitorLog();
        Look(log, 0, 1, "Dore", (s_ann, 1));
        // The name of the region before, for a moment
        Look(log, 5, 2, "Dore", (s_bob, 1));
        Look(log, 10, 2, "Ahern", (s_bob, 1));
        Look(log, 15, 1, "Dore", (s_ann, 1));
        // The computer slept
        Look(log, 4000, 1, "Dore", (s_ann, 1));
        var visitors = log.List();
        Assert.Equal(TimeSpan.Zero, visitors.Single(static visitor => visitor.Name == "Ann").Stayed);
        var bob = visitors.Single(static visitor => visitor.Name == "Bob");
        Assert.Equal("Ahern", bob.Region);
        Assert.False(bob.IsHere);
        Assert.False(bob.IsThisRegion);
    }

    [Fact]
    public void TheOldestGoWhenThereAreTooMany()
    {
        var log = new VisitorLog();
        for (var index = 0; index <= VisitorLog.Most; index++)
        {
            log.Look(s_start.AddSeconds(index), 1, "Dore", [new VisitorLog.Person(Guid.NewGuid(), index.ToString(), 1)]);
        }

        Assert.Equal(VisitorLog.Most - (VisitorLog.Most / 10) + 1, log.Count);
        Assert.DoesNotContain(log.List(), static visitor => visitor.Name == "0");
    }

    [Fact]
    public void TheTableIsSafeForSpreadsheets()
    {
        var visitor = new Visitor(s_ann, "=1+1 \"x\"", "Dore", s_start, s_start, TimeSpan.FromSeconds(90), 2, 7.6, false, true);
        var line = VisitorLog.ToCsv([visitor]).Split('\n')[1].Trim();
        Assert.StartsWith($"\"'=1+1 \"\"x\"\"\",{s_ann},\"Dore\",", line);
        Assert.EndsWith(",1.5,2,8", line);
        Assert.Contains("2 visits · nearest 8 m · Dore", VisitorLog.Describe(visitor, true, true));
        Assert.DoesNotContain("Dore", VisitorLog.Describe(visitor, true, false));
    }

    [Theory]
    [InlineData(ScreenPrivacyMode.Off, false, false)]
    [InlineData(ScreenPrivacyMode.OtherWindows, false, true)]
    [InlineData(ScreenPrivacyMode.AllWindows, true, true)]
    public void WhichWindowsStayOutOfPictures(ScreenPrivacyMode mode, bool main, bool other)
    {
        Assert.Equal(main, ScreenPrivacy.Hides(mode, isMainWindow: true));
        Assert.Equal(other, ScreenPrivacy.Hides(mode, isMainWindow: false));
    }
}
