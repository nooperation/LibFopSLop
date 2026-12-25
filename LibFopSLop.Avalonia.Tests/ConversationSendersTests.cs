using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ConversationSendersTests
{
    private static void Say(ConversationViewModel chat, string text, ChatSenderKind kind, bool isOwn = false)
    {
        chat.AddMessage(ChatMessage.Create(DateTimeOffset.Now, Guid.NewGuid(), "Somebody", text, ChatMessageKind.Nearby, isOwn, new ViewerSettings(), senderKind: kind), markUnread: false, isActive: true);
    }

    [Theory]
    [InlineData("Door (object): Hello", true)]
    [InlineData("Door (object) shouts: Hello", true)]
    [InlineData("Door (object alert): Script error", true)]
    [InlineData("Some Body (some.body): my door (object): broken", false)]
    [InlineData("Some Body: hello", false)]
    [InlineData("Shelf (objects): hello", false)]
    public void ALoggedLineTellsWhetherAnObjectSaidIt(string text, bool isObject)
    {
        Assert.Equal(isObject, ChatMessage.CreateLogged(DateTimeOffset.Now, text).IsFromObject);
    }

    [Fact]
    public void LinesOfObjectsGoAndComeBack()
    {
        var chat = new ConversationViewModel(ConversationKind.Nearby, Guid.Empty, "Nearby");
        Say(chat, "person one", ChatSenderKind.Agent);
        Say(chat, "object one", ChatSenderKind.Object);
        chat.ShownSenders = ShownSenders.People;
        Say(chat, "object two", ChatSenderKind.Object);
        Say(chat, "mine", ChatSenderKind.Agent, isOwn: true);
        Say(chat, "region restarts", ChatSenderKind.System);
        Assert.Equal(["person one", "mine", "region restarts"], chat.DisplayMessages.Select(static message => message.Text));
        Assert.True(chat.HidesSenders);
        chat.FilterText = "one";
        Assert.Equal(["person one"], chat.DisplayMessages.Select(static message => message.Text));
        chat.ShownSenders = ShownSenders.Objects;
        Assert.Equal(["object one"], chat.DisplayMessages.Select(static message => message.Text));
        chat.FilterText = string.Empty;
        chat.ShownSenders = ShownSenders.Everyone;
        Assert.Equal(5, chat.DisplayMessages.Count);
        Assert.False(chat.HidesSenders);
    }
}
