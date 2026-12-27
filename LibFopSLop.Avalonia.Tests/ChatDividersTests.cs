using System.Globalization;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ChatDividersTests
{
    private static readonly DateTimeOffset s_now = At(24, 12);

    private static DateTimeOffset At(int day, int hour) => new(new DateTime(2026, 12, day, hour, 0, 0, DateTimeKind.Local));

    [Fact]
    public void ADayIsNamedOnlyWhereItChanges()
    {
        Assert.Null(ChatDividers.Day(null, At(24, 1), s_now, CultureInfo.InvariantCulture));
        Assert.Null(ChatDividers.Day(At(23, 1), At(23, 23), s_now, CultureInfo.InvariantCulture));
        Assert.Equal("Wednesday, 23 December 2026", ChatDividers.Day(null, At(23, 23), s_now, CultureInfo.InvariantCulture));
        Assert.Equal("Thursday, 24 December 2026", ChatDividers.Day(At(23, 23), At(24, 0), s_now, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void TheFirstMissedMessageKeepsTheMarkUntilYouSpeak()
    {
        var chat = new ConversationViewModel(ConversationKind.Direct, Guid.NewGuid(), "Alex") { IsSelected = true };
        Add(chat, "seen", missed: false);
        Assert.Null(chat.FirstUnseen);
        var first = Add(chat, "one", missed: true);
        Add(chat, "two", missed: true);
        Assert.Same(first, chat.FirstUnseen);

        chat.MarkSeen();
        Add(chat, "three", missed: false);
        Assert.Same(first, chat.FirstUnseen);
        var later = Add(chat, "four", missed: true);
        Assert.Same(later, chat.FirstUnseen);

        Add(chat, "mine", missed: false, own: true);
        Assert.Null(chat.FirstUnseen);
    }

    [Fact]
    public void MissedMessagesOfTheOpenChatAreCountedUntilYouAreBack()
    {
        var chat = new ConversationViewModel(ConversationKind.Direct, Guid.NewGuid(), "Alex") { IsSelected = true };
        chat.AddMessage(Message("one", false), markUnread: false, isActive: true, isMissed: true);
        chat.AddMessage(Message("two", false), markUnread: false, isActive: true, isMissed: true);
        Assert.Equal((0, 2), (chat.UnreadCount, chat.MissedCount));
        chat.MarkSeen();
        Assert.Equal(0, chat.MissedCount);

        // Another chat is open: this one has its own number already
        chat.IsSelected = false;
        chat.AddMessage(Message("three", false), markUnread: true, isActive: false, isMissed: true);
        Assert.Equal((1, 0), (chat.UnreadCount, chat.MissedCount));
    }

    [Fact]
    public void OpeningAnotherChatClearsTheMarkAndATranslationKeepsIt()
    {
        var chat = new ConversationViewModel(ConversationKind.Direct, Guid.NewGuid(), "Alex");
        var first = Add(chat, "hola", missed: true);
        var other = Message("hola (hello)", false);
        Assert.True(chat.ReplaceMessage(first, other));
        Assert.Same(other, chat.FirstUnseen);

        chat.MarkActive();
        Assert.Same(other, chat.FirstUnseen);
        chat.IsSelected = false;
        Assert.Null(chat.FirstUnseen);
    }

    private static ChatMessage Message(string text, bool own)
        => ChatMessage.Create(s_now, Guid.NewGuid(), "Alex", text, ChatMessageKind.Direct, own, new ViewerSettings());

    private static ChatMessage Add(ConversationViewModel chat, string text, bool missed, bool own = false)
    {
        var message = Message(text, own);
        chat.AddMessage(message, markUnread: missed, isActive: missed == false, isMissed: missed);
        return message;
    }
}
