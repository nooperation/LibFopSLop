using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ConversationParticipantsTests
{
    private static readonly ChatParticipantViewModel s_ann = new(Guid.NewGuid(), "Ann Baker", false, false);
    private static readonly ChatParticipantViewModel s_ben = new(Guid.NewGuid(), "Ben Cook", true, false);
    private static readonly ChatParticipantViewModel s_cat = new(Guid.NewGuid(), "Cat Baker", false, false);

    private static ConversationViewModel Chat(ConversationKind kind = ConversationKind.Group)
    {
        var chat = new ConversationViewModel(kind, Guid.NewGuid(), "Test");
        chat.SetParticipants([s_cat, s_ann, s_ben]);
        return chat;
    }

    private static void Say(ConversationViewModel chat, ChatParticipantViewModel person, int second)
    {
        var time = new DateTimeOffset(2026, 12, 25, 12, 0, second, TimeSpan.Zero);
        chat.AddMessage(ChatMessage.Create(time, person.AgentId, person.Name, "hello", ChatMessageKind.Group, isOwn: false, new ViewerSettings()), markUnread: false, isActive: true);
    }

    [Fact]
    public void TheOrderIsByNameUntilSpeakersAreWanted()
    {
        var chat = Chat();
        Say(chat, s_cat, 1);
        Say(chat, s_ben, 2);
        Assert.Equal([s_ann, s_ben, s_cat], chat.ShownParticipants);
        chat.ShowsSpeakersFirst = true;
        Assert.Equal([s_ben, s_cat, s_ann], chat.ShownParticipants);
        Say(chat, s_ann, 3);
        Assert.Equal([s_ann, s_ben, s_cat], chat.ShownParticipants);
        // A line that arrives late does not go before a newer one
        Say(chat, s_cat, 2);
        Assert.Equal(s_ann, chat.ShownParticipants[0]);
        // A new list from the grid keeps the order
        chat.SetParticipants([s_ann, s_ben, s_cat with { IsTextMuted = true }]);
        Assert.Equal(s_ann, chat.ShownParticipants[0]);
        Assert.Equal(3, chat.ShownParticipants.Count);
        chat.ShowsSpeakersFirst = false;
        Assert.Equal("Cat Baker", chat.ShownParticipants[^1].Name);
    }

    [Fact]
    public void ANameIsFoundByAnyOfItsWords()
    {
        var chat = Chat();
        chat.ParticipantSearch = "bak";
        Assert.Equal([s_ann, s_cat], chat.ShownParticipants);
        chat.ParticipantSearch = "baker c";
        Assert.Equal([s_cat], chat.ShownParticipants);
        // The whole list still counts for the rest of the viewer
        Assert.Equal(3, chat.ParticipantCount);
        chat.ParticipantSearch = "";
        Assert.Equal(3, chat.ShownParticipants.Count);
    }
}
