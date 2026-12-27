using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class UndeliveredChatTests
{
    private static readonly ViewerSettings s_settings = new() { ShowTimestamps = false };

    [Fact]
    public void TheNoteIsSpokenAndNotCopied()
    {
        var line = Say("hello").WithTranslation("hallo").AsUndelivered();

        Assert.True(line.IsUndelivered);
        Assert.Equal("Alex: hello (hallo)", line.DisplayText);
        Assert.Equal("Alex: hello (hallo)", line.CopyText);
        Assert.EndsWith(". " + ChatMessage.UndeliveredText, line.AccessibleText, StringComparison.Ordinal);
    }

    [Fact]
    public void OfEqualLinesTheOldestUnmarkedOneIsTheLostOne()
    {
        var conversation = new ConversationViewModel(ConversationKind.Direct, Guid.NewGuid(), "Alex");
        var first = Say("hello");
        var second = Say("hello");
        foreach (var line in new[] { first, Say("other"), second, Say("hello", isOwn: false) })
        {
            conversation.AddMessage(line, markUnread: false, isActive: true);
        }

        Assert.Same(first, conversation.FindUnconfirmed("hello"));
        conversation.ReplaceMessage(first, first.AsUndelivered());
        Assert.Same(second, conversation.FindUnconfirmed("hello"));
        conversation.RemoveMessage(second);
        Assert.Null(conversation.FindUnconfirmed("hello"));
        Assert.Equal(3, conversation.DisplayMessages.Count);
    }

    [Fact]
    public void AnOldEqualLineIsNotTheLostOne()
    {
        var conversation = new ConversationViewModel(ConversationKind.Direct, Guid.NewGuid(), "Alex");
        conversation.AddMessage(Say("hello", minutesAgo: 5), markUnread: false, isActive: true);
        Assert.Null(conversation.FindUnconfirmed("hello"));
    }

    private static ChatMessage Say(string text, bool isOwn = true, int minutesAgo = 0)
        => ChatMessage.Create(DateTimeOffset.Now.AddMinutes(-minutesAgo), Guid.NewGuid(), "Alex", text, ChatMessageKind.Direct, isOwn, s_settings);
}
