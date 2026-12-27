using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class RepeatedChatTests
{
    private static readonly Guid s_object = Guid.NewGuid();

    private static ChatMessage Line(string text, ChatSenderKind sender = ChatSenderKind.Object, Guid? id = null, int hour = 12, ChatMessageKind kind = ChatMessageKind.Nearby)
    {
        return ChatMessage.Create(
            new DateTimeOffset(new DateTime(2026, 12, 25, 0, 0, 0, DateTimeKind.Local)).AddHours(hour),
            id ?? s_object, "Donkey", text, kind, false, new ViewerSettings(), senderKind: sender);
    }

    private static ConversationViewModel Chat() => new(ConversationKind.Nearby, Guid.Empty, "Nearby");

    private static void Say(ConversationViewModel chat, ChatMessage message, bool isMissed = false)
    {
        chat.AddMessage(message, markUnread: false, isActive: true, isMissed: isMissed, joinRepeats: true);
    }

    [Fact]
    public void AnObjectSayingTheSameAgainMakesOneLineWithACount()
    {
        var chat = Chat();
        Say(chat, Line("Touch me"));
        Say(chat, Line("Touch me"));
        Say(chat, Line("Touch me", hour: 13));

        var line = Assert.Single(chat.Messages);
        Assert.Same(line, Assert.Single(chat.DisplayMessages));
        Assert.Equal(3, line.Repeats);
        Assert.Equal("Touch me", line.Text);
        Assert.Equal(13, line.Timestamp.ToLocalTime().Hour);
        Assert.EndsWith("Touch me (×3)", line.DisplayText);
        Assert.EndsWith("Touch me (×3)", line.CopyText);
        Assert.EndsWith("Said 3 times.", line.AccessibleText);
    }

    [Fact]
    public void TheCountStaysBehindATranslation()
    {
        var line = Line("3").TryJoin(Line("3"))!;
        var translated = line.WithTranslation("drei").WithTranslation("tres");
        Assert.EndsWith(": 3 (tres)" + translated.RepeatsText, translated.DisplayText);
        Assert.EndsWith("said: 3. Translation: tres" + $" Said {translated.Repeats} times.", translated.AccessibleText);
    }

    [Fact]
    public void AnythingElseIsALineOfItsOwn()
    {
        var chat = Chat();
        Say(chat, Line("Touch me"));
        Say(chat, Line("Touch me!"));
        Say(chat, Line("Touch me"));
        Say(chat, Line("Touch me", id: Guid.NewGuid()));
        Say(chat, Line("Touch me", kind: ChatMessageKind.Shout));
        Say(chat, Line("Touch me", hour: 25, kind: ChatMessageKind.Shout));
        Say(chat, Line("lol", ChatSenderKind.Agent));
        Say(chat, Line("lol", ChatSenderKind.Agent));
        Assert.Equal(8, chat.Messages.Count);
    }

    [Fact]
    public void ACrowdOfObjectsOfOneOwnerIsCountedTogether()
    {
        const string Sentence = "Come all and see our wonderful new shop";
        var owner = Guid.NewGuid();
        var self = Guid.NewGuid();
        ChatMessage Say(string name, string text, Guid ownerId) => ChatMessage.Create(
            DateTimeOffset.UtcNow, Guid.NewGuid(), name, text, ChatMessageKind.Shout, false, new ViewerSettings(), senderKind: ChatSenderKind.Object, ownerId: ownerId);

        var joined = Say("Ruth", Sentence, owner).TryJoin(Say("Bob", Sentence, owner), self);
        Assert.Equal(2, joined?.Repeats);
        Assert.Equal(3, Say("Eve", Sentence, owner).TryJoin(joined!, self)?.Repeats);

        Assert.Null(Say("Ruth", Sentence, owner).TryJoin(Say("Bob", Sentence, Guid.NewGuid()), self));
        Assert.Null(Say("Ruth", Sentence, Guid.Empty).TryJoin(Say("Bob", Sentence, Guid.Empty), self));
        Assert.Null(Say("Door 1", Sentence, self).TryJoin(Say("Door 2", Sentence, self), self));
        Assert.Null(Say("Ruth", "Welcome", owner).TryJoin(Say("Bob", "Welcome", owner), self));
    }

    [Fact]
    public void LinesSaidInTurnAreCountedFromTheThirdTime()
    {
        var chat = Chat();
        var other = Guid.NewGuid();
        for (var round = 0; round < 10; round++)
        {
            Say(chat, Line("Going down"));
            Say(chat, Line("Time is near"));
            Say(chat, Line("Buy this", id: other));
        }

        Assert.Equal(["Going down", "Time is near", "Buy this", "Going down", "Time is near", "Buy this"], chat.Messages.Select(message => message.Text));
        Assert.Equal([1, 1, 1, 9, 9, 9], chat.Messages.Select(message => message.Repeats));
        Assert.Equal(chat.Messages, chat.DisplayMessages);

        // After what somebody says it begins again below it
        Say(chat, Line("what is that?", ChatSenderKind.Agent));
        Say(chat, Line("Going down"));
        Assert.Equal(8, chat.Messages.Count);
    }

    [Fact]
    public void LinesSaidInTurnWithLongPausesStay()
    {
        var chat = Chat();
        for (var hour = 0; hour < 8; hour++)
        {
            Say(chat, Line(hour % 2 == 0 ? "Ding" : "Dong", hour: hour));
        }

        Assert.Equal(8, chat.Messages.Count);
    }

    [Fact]
    public void LinesSaidInTurnAreNotCountedAboveTheMark()
    {
        var chat = Chat();
        for (var round = 0; round < 3; round++)
        {
            Say(chat, Line("Ding"));
            Say(chat, Line("Dong"));
        }

        var above = chat.Messages.ToArray();
        for (var round = 0; round < 3; round++)
        {
            Say(chat, Line("Ding"), isMissed: true);
            Say(chat, Line("Dong"), isMissed: true);
        }

        Assert.Equal(above, chat.Messages.Take(above.Length));
        Assert.Equal([1, 1, 2, 2], chat.Messages.Skip(above.Length).Select(message => message.Repeats));
        Assert.Same(chat.Messages[above.Length], chat.FirstUnseen);
    }

    [Fact]
    public void TheFirstMissedLineStaysBelowItsMark()
    {
        var chat = Chat();
        Say(chat, Line("Touch me"));
        Say(chat, Line("Touch me"), isMissed: true);
        Say(chat, Line("Touch me"), isMissed: true);
        Assert.Equal([1, 2], chat.Messages.Select(message => message.Repeats));
        Assert.Same(chat.Messages[1], chat.FirstUnseen);
    }

    [Theory]
    [InlineData(0, 1, 3, 1)]
    [InlineData(2, 1, 3, 0)]
    [InlineData(0, -1, 3, 2)]
    [InlineData(-1, 1, 3, 0)]
    [InlineData(-1, -1, 3, 2)]
    [InlineData(0, 1, 1, 0)]
    public void StepsGoRound(int current, int step, int count, int expected)
    {
        Assert.Equal(expected, ListStep.From(current, step, count));
    }
}
