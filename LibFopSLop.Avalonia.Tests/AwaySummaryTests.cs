using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AwaySummaryTests
{
    private static readonly DateTimeOffset s_start = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NothingIsToldWhenNothingCameIn()
    {
        Assert.Null(new AwaySummary(s_start).Describe(s_start.AddHours(1), 0, 0, 0));
    }

    [Fact]
    public void MessagesToTheUserComeBeforeBusyGroups()
    {
        var person = Guid.NewGuid();
        var group = Guid.NewGuid();
        var summary = new AwaySummary(s_start);
        for (var line = 0; line < 12; line++)
        {
            summary.Note(ConversationKind.Group, group, "Group", isMention: line == 3);
        }

        summary.Note(ConversationKind.Nearby, Guid.Empty, "Nearby", isMention: false);
        summary.Note(ConversationKind.Conference, Guid.NewGuid(), "Party", isMention: false);
        summary.Note(ConversationKind.Direct, person, "Someone", isMention: false);

        Assert.Equal(
            $"While you were away for 25 minutes: 1 message from secondlife:///app/agent/{person}/about, "
            + $"12 lines in secondlife:///app/group/{group}/about (1 with your name), 1 line in Party, 2 group notices, 1 payment, 1 line of nearby chat.",
            summary.Describe(s_start.AddMinutes(25), 2, 0, 1));
    }

    [Fact]
    public void ManyChatsAreCountedTogether()
    {
        var summary = new AwaySummary(s_start);
        for (var person = 0; person < 8; person++)
        {
            summary.Note(ConversationKind.Direct, Guid.NewGuid(), "Someone", isMention: false);
        }

        Assert.EndsWith(", 3 other chats.", summary.Describe(s_start.AddMinutes(1), 0, 0, 0));
    }

    [Theory]
    [InlineData(0, "1 minute")]
    [InlineData(59, "59 minutes")]
    [InlineData(60, "1 hour")]
    [InlineData(121, "2 hours and 1 minute")]
    public void TheTimeIsReadable(int minutes, string text) => Assert.Equal(text, AwaySummary.DurationText(TimeSpan.FromMinutes(minutes)));
}
