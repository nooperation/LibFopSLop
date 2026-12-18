using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class TeleportHistoryStoreTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void LinesUseTheOfficialNotationKeysAndRoundTrip()
    {
        var entry = new TeleportHistoryEntry("Pavilion, Ahern", 256000 + 128.5, 256256 + 64.25, 30.75, Start) { RegionName = "Ahern" };
        var line = TeleportHistoryStore.FormatLine(entry);
        Assert.Contains("'title':'Pavilion, Ahern'", line, StringComparison.Ordinal);
        Assert.Contains("'global_pos':[r", line, StringComparison.Ordinal);
        Assert.Contains("'date':d\"2026-12-18T09:00:00", line, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', line);

        Assert.True(TeleportHistoryStore.TryParseLine(line, out var parsed));
        Assert.Equal(entry, parsed);
    }

    [Fact]
    public void OfficialLinesWithoutTheRegionKeyLoad()
    {
        const string line = "{'date':d\"2026-12-18T09:00:00.00Z\",'global_pos':[r256128.5,r256064.25,r30],'title':'Ahern'}";
        Assert.True(TeleportHistoryStore.TryParseLine(line, out var parsed));
        Assert.Equal("Ahern", parsed.Title);
        Assert.Equal(string.Empty, parsed.RegionName);
        Assert.Equal(((ulong)256000 << 32) | 256000UL, parsed.RegionHandle);
        Assert.Equal(128.5f, parsed.LocalPosition.X);
        Assert.Equal(64.25f, parsed.LocalPosition.Y);
    }

    [Fact]
    public void ARepeatVisitWithinFiveMetresReplacesTheRowButKeepsItsPosition()
    {
        var store = new TeleportHistoryStore();
        store.Add(new TeleportHistoryEntry("Ahern", 1000, 1000, 30, Start));
        store.Add(new TeleportHistoryEntry("Dore", 2000, 1000, 30, Start.AddMinutes(1)));
        store.Add(new TeleportHistoryEntry("Ahern", 1003, 1000, 31, Start.AddMinutes(2)));

        var rows = store.Snapshot();
        Assert.Equal(2, rows.Count);
        Assert.Equal("Ahern", rows[0].Title);
        Assert.Equal(1000, rows[0].GlobalX);
        Assert.Equal(30, rows[0].GlobalZ);
        Assert.Equal(Start.AddMinutes(2), rows[0].Date);

        store.Add(new TeleportHistoryEntry("Ahern", 1010, 1000, 30, Start.AddMinutes(3)));
        Assert.Equal(3, store.Count);
    }

    [Fact]
    public void LoadSortsByDateAndStopsAtAMalformedLine()
    {
        var store = new TeleportHistoryStore();
        store.Load(
        [
            TeleportHistoryStore.FormatLine(new TeleportHistoryEntry("B", 1, 1, 1, Start.AddMinutes(5))),
            TeleportHistoryStore.FormatLine(new TeleportHistoryEntry("A", 1, 1, 1, Start)),
            "not llsd",
            TeleportHistoryStore.FormatLine(new TeleportHistoryEntry("C", 1, 1, 1, Start.AddMinutes(9))),
        ]);

        Assert.Equal(new[] { "B", "A" }, store.Snapshot().Select(row => row.Title));
        Assert.Equal(2, store.Serialize().Count);
    }
}
