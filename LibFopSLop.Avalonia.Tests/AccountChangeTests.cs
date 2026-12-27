using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AccountChangeTests
{
    [Fact]
    public void NearbyChatStartsOverForAnotherAccount()
    {
        var chat = new ConversationViewModel(ConversationKind.Nearby, Guid.Empty, "Nearby");
        Assert.True(chat.TryBeginHistoryLoad());
        chat.PrependHistory([ChatMessage.Create(DateTimeOffset.Now, Guid.NewGuid(), "Pat", "for the first account", ChatMessageKind.Nearby, isOwn: false, new ViewerSettings(), contextName: null)]);
        chat.Draft = "half a sentence";
        chat.SentLines.Add("said before");
        Assert.False(chat.TryBeginHistoryLoad());

        chat.StartOver();

        Assert.Empty(chat.Messages);
        Assert.Empty(chat.DisplayMessages);
        Assert.Equal(string.Empty, chat.Draft);
        Assert.Null(chat.SentLines.Older(string.Empty));
        Assert.True(chat.TryBeginHistoryLoad());
    }

    [Theory]
    [InlineData("hello", "hello", "")]
    [InlineData("hello and more", "hello", "and more")]
    [InlineData("another text", "/im pat", "another text")]
    [InlineData("", "hello", "")]
    public void OnlyWhatWasSentLeavesTheTextBox(string box, string sent, string left)
    {
        Assert.Equal(left, MainViewModel.WithoutSent(box, sent));
    }
}
