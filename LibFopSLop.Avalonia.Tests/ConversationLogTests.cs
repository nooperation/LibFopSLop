using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ConversationLogTests
{
    private static readonly Guid Participant = new("7e4ec5be-783f-49f5-711d-16c58c64c145");
    private static readonly Guid Session = new("4ec62a74-c246-0d25-2af6-846beac2aa55");

    [Fact]
    public void LinesUseTheOfficialFormatAndEscapeNonAdHocNames()
    {
        var direct = new ConversationLogEntry(1343221177, ConversationLogType.Direct, false, "John Doe", Participant, Session, "john.doe");
        Assert.Equal(
            "[1343221177] 0 0 0 John%20Doe| 7e4ec5be-783f-49f5-711d-16c58c64c145 4ec62a74-c246-0d25-2af6-846beac2aa55 john.doe|",
            ConversationLog.FormatLine(direct));

        // Ad-hoc names and history names are written raw (llconversationlog.cpp:584-585).
        var adHoc = direct with { Type = ConversationLogType.AdHoc, Name = "Ad-hoc Conference", HistoryFileName = "Ad-hoc Conference hash1", HasOfflineMessages = true };
        Assert.Equal(
            "[1343221177] 2 0 1 Ad-hoc Conference| 7e4ec5be-783f-49f5-711d-16c58c64c145 4ec62a74-c246-0d25-2af6-846beac2aa55 Ad-hoc Conference hash1|",
            ConversationLog.FormatLine(adHoc));
    }

    [Fact]
    public void LinesRoundTripIncludingAnOfficialFileRow()
    {
        var entry = new ConversationLogEntry(1700000000, ConversationLogType.Group, true, "Bad Coders | Ünïcode", Participant, Session, "Bad Coders (group)");
        Assert.True(ConversationLog.TryParseLine(ConversationLog.FormatLine(entry) + "\r\n", out var parsed));
        Assert.Equal(entry, parsed);

        Assert.True(ConversationLog.TryParseLine(
            "[1343222639] 2 0 0 Ad-hoc Conference| 7e4ec5be-783f-49f5-711d-16c58c64c145 4ec62a74-c246-0d25-2af6-846beac2aa55 Ad-hoc Conference hash597394a0|",
            out var official));
        Assert.Equal("Ad-hoc Conference", official.Name);
        Assert.Equal("Ad-hoc Conference hash597394a0", official.HistoryFileName);
        Assert.False(ConversationLog.TryParseLine("garbage", out _));
    }

    [Fact]
    public void LoadPurgesOnlyStaleNonDirectRows()
    {
        const long now = 1_800_000_000;
        var stale = now - (32L * 86400);
        var log = new ConversationLog();
        var purged = log.Load(
        [
            ConversationLog.FormatLine(new(stale, ConversationLogType.Direct, false, "Old Friend", Participant, Guid.NewGuid(), "old")),
            ConversationLog.FormatLine(new(stale, ConversationLogType.Group, false, "Old Group", Participant, Guid.NewGuid(), "group")),
            ConversationLog.FormatLine(new(now - 86400, ConversationLogType.AdHoc, false, "Recent", Participant, Guid.NewGuid(), "recent")),
        ], now);

        Assert.True(purged);
        Assert.Equal(["Recent", "Old Friend"], log.Snapshot().Select(entry => entry.Name));
    }

    [Fact]
    public void TouchCreatesThenAdvancesOneRowPerSession()
    {
        var log = new ConversationLog();
        Assert.True(log.Touch(ConversationLogType.Direct, Session, Participant, "John", "John", 100));
        Assert.False(log.Touch(ConversationLogType.Direct, Session, Participant, "John", "John", 100));
        Assert.True(log.Touch(ConversationLogType.Direct, Session, Participant, "John Doe", "John", 160, hasOfflineMessages: true));
        var row = Assert.Single(log.Snapshot());
        Assert.Equal(160, row.Time);
        Assert.Equal("John Doe", row.Name);
        Assert.True(row.HasOfflineMessages);
        Assert.True(log.ClearOfflineMessages(Session));
        Assert.False(log.Snapshot()[0].HasOfflineMessages);
        Assert.True(log.Remove(Session));
        Assert.Equal(0, log.Count);
    }

    [Fact]
    public void DirectSessionIdIsTheXorOfBothAgents()
    {
        var agent = new Guid("00000000-0000-0000-0000-0000000000ff");
        var other = new Guid("00000000-0000-0000-0000-00000000000f");
        Assert.Equal(new Guid("00000000-0000-0000-0000-0000000000f0"), ConversationLog.DirectSessionId(agent, other));
        Assert.Equal(ConversationLog.DirectSessionId(agent, other), ConversationLog.DirectSessionId(other, agent));
        Assert.Equal(agent, ConversationLog.DirectSessionId(agent, agent));
    }

    [Theory]
    [InlineData("Luskwood", "Luskwood", true)]
    [InlineData("Fans - Luskwood", "Luskwood", false)]
    [InlineData("a_b", "a/b", true)]
    public void ALogBelongsToItsWholeTitle(string fileTitle, string title, bool expected)
    {
        Assert.Equal(expected, ChatLogService.IsSameTitle(fileTitle, title));
    }
}
