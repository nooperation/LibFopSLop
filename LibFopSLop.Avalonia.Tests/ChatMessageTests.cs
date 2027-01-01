using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ChatMessageTests
{
    private static readonly ViewerSettings PlainSettings = new() { ShowTimestamps = false };

    [Fact]
    public void NearbyMessageNamesSender()
    {
        var message = ChatMessage.Create(
            DateTimeOffset.Now, Guid.NewGuid(), "Alex", "hello", ChatMessageKind.Nearby, false, PlainSettings);
        Assert.Equal("Alex: hello", message.DisplayText);
        Assert.Equal("Alex said: hello", message.AccessibleText);
    }

    [Theory]
    [InlineData("/me waves", ChatMessageKind.Nearby, ChatSenderKind.Agent, "Alex waves", "Alex waves")]
    [InlineData("/me's hat falls", ChatMessageKind.Shout, ChatSenderKind.Agent, "Alex's hat falls", "Alex's hat falls")]
    [InlineData("/me waves", ChatMessageKind.Direct, ChatSenderKind.Agent, "Alex waves", "instant message: Alex waves")]
    [InlineData("/me opens", ChatMessageKind.Nearby, ChatSenderKind.Object, "Alex (object) opens", "object Alex opens")]
    [InlineData("/me opens", ChatMessageKind.Notice, ChatSenderKind.Object, "Alex (object) opens", "object Alex opens")]
    public void AnEmoteReadsOnFromTheName(string text, ChatMessageKind kind, ChatSenderKind sender, string shown, string spoken)
    {
        var message = ChatMessage.Create(DateTimeOffset.Now, Guid.NewGuid(), "Alex", text, kind, false, PlainSettings, senderKind: sender);

        Assert.True(message.IsEmote);
        Assert.Equal(shown, message.DisplayText);
        Assert.Equal(shown, message.CopyText);
        Assert.Equal(spoken, message.AccessibleText);
        Assert.Equal(text, message.Text);
        Assert.Equal(shown + " (winkt)", message.WithTranslation("hola").WithTranslation("winkt").DisplayText);
    }

    [Theory]
    [InlineData("/me", ChatMessageKind.Nearby)]
    [InlineData("/Me waves", ChatMessageKind.Nearby)]
    [InlineData("/menu", ChatMessageKind.Nearby)]
    [InlineData("/me waves", ChatMessageKind.Error)]
    public void OtherLinesAreNoEmotes(string text, ChatMessageKind kind)
    {
        var message = ChatMessage.Create(DateTimeOffset.Now, Guid.NewGuid(), "Alex", text, kind, false, PlainSettings);

        Assert.False(message.IsEmote);
        Assert.EndsWith(": " + text, message.DisplayText);
    }

    [Fact]
    public void LinksOfAnEmoteAreFoundWhereTheTextShowsThem()
    {
        var message = ChatMessage.Create(
            DateTimeOffset.Now, Guid.NewGuid(), "Alex", "/me likes http://secondlife.com", ChatMessageKind.Nearby, false, PlainSettings);

        var link = Assert.Single(message.Links);
        Assert.Equal("http://secondlife.com", message.MessageText[link.Start..link.End]);
    }

    [Fact]
    public void OwnWhisperNamesTheSpeakerNaturally()
    {
        var message = ChatMessage.Create(
            DateTimeOffset.Now, Guid.NewGuid(), "Self", "psst", ChatMessageKind.Whisper, true, PlainSettings);
        Assert.Equal("Self whispers: psst", message.DisplayText);
        Assert.Equal("Self whispered: psst", message.AccessibleText);
    }

    [Fact]
    public void OwnShoutNamesTheSpeakerNaturally()
    {
        var message = ChatMessage.Create(
            DateTimeOffset.Now, Guid.NewGuid(), "Self", "hey", ChatMessageKind.Shout, true, PlainSettings);
        Assert.Equal("Self shouts: hey", message.DisplayText);
    }

    [Fact]
    public void DirectMessagesAreLabelled()
    {
        var received = ChatMessage.Create(
            DateTimeOffset.Now, Guid.NewGuid(), "Alex", "hi", ChatMessageKind.Direct, false, PlainSettings);
        Assert.Equal("Alex: hi", received.DisplayText);
        Assert.Equal("Alex sent an instant message: hi", received.AccessibleText);

        var sent = ChatMessage.Create(
            DateTimeOffset.Now, Guid.NewGuid(), "Self", "hi", ChatMessageKind.Direct, true, PlainSettings);
        Assert.Equal("Self: hi", sent.DisplayText);
        Assert.Equal("Self sent an instant message: hi", sent.AccessibleText);
    }

    [Fact]
    public void ConferenceMessagesIncludeTheSessionName()
    {
        var message = ChatMessage.Create(
            DateTimeOffset.Now, Guid.NewGuid(), "Alex", "hi", ChatMessageKind.Conference, false, PlainSettings, "Weekend plans");
        Assert.Equal("[Weekend plans] Alex: hi", message.DisplayText);
        Assert.Equal("Alex said in conference Weekend plans: hi", message.AccessibleText);
    }

    [Fact]
    public void ObjectMessagesNameTheObjectAndProfileTheOwner()
    {
        var objectId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var message = ChatMessage.Create(
            DateTimeOffset.Now,
            objectId,
            "Box",
            "!quit",
            ChatMessageKind.Notice,
            false,
            PlainSettings,
            senderKind: ChatSenderKind.Object,
            ownerId: ownerId);

        Assert.Equal("Box (object): !quit", message.DisplayText);
        Assert.Equal("object Box sent a notice: !quit", message.AccessibleText);
        Assert.Equal(ownerId, message.ProfileAgentId);
        Assert.NotEqual(objectId, message.ProfileAgentId);
        Assert.True(message.IsSenderInteractive);
    }

    [Fact]
    public void ObjectAlertKeepsTheObjectIdentity()
    {
        var ownerId = Guid.NewGuid();
        var message = ChatMessage.Create(
            DateTimeOffset.Now,
            Guid.NewGuid(),
            "Box",
            "!quit",
            ChatMessageKind.Error,
            false,
            PlainSettings,
            senderKind: ChatSenderKind.Object,
            ownerId: ownerId);

        Assert.Equal("Box (object alert): !quit", message.DisplayText);
        Assert.Equal("object Box sent an alert: !quit", message.AccessibleText);
        Assert.Equal(ownerId, message.ProfileAgentId);
    }

    [Fact]
    public void SystemNoticeUsesTheNoticeLabel()
    {
        var message = ChatMessage.Create(
            DateTimeOffset.Now,
            Guid.Empty,
            "System",
            "region restarting",
            ChatMessageKind.Notice,
            false,
            PlainSettings);

        Assert.Equal("Notice: region restarting", message.DisplayText);
        Assert.Equal("notice: region restarting", message.AccessibleText);
    }

    [Fact]
    public void ServerMessagesKeepTheirSenderAndUseTheServerColourKind()
    {
        var message = ChatMessage.Create(
            DateTimeOffset.Now,
            Guid.Empty,
            "Second Life",
            "The grid will restart shortly.",
            ChatMessageKind.Server,
            false,
            PlainSettings);

        Assert.Equal("Second Life: The grid will restart shortly.", message.DisplayText);
        Assert.Equal("Second Life server message: The grid will restart shortly.", message.AccessibleText);
        Assert.Equal(ChatSenderKind.System, message.SenderKind);
        Assert.False(message.IsSenderInteractive);
    }

    [Fact]
    public void PresenceMessagesNameTheResidentAfterTheAction()
    {
        var message = ChatMessage.Create(
            DateTimeOffset.Now,
            Guid.NewGuid(),
            "Alex",
            "entered the region.",
            ChatMessageKind.Presence,
            false,
            PlainSettings,
            contextName: "Add player");

        Assert.Equal("Add player: Alex entered the region.", message.DisplayText);
        Assert.Equal("Add player: Alex entered the region.", message.AccessibleText);
    }

    [Fact]
    public void HistoryMessagesAreMarkedForMutedRenderingAndSpeech()
    {
        var message = ChatMessage.Create(
            DateTimeOffset.Now,
            Guid.NewGuid(),
            "Alex",
            "hello",
            ChatMessageKind.Direct,
            false,
            PlainSettings,
            isHistory: true);

        Assert.True(message.IsHistory);
        Assert.StartsWith("Historic message. ", message.AccessibleText);
        Assert.Equal("Alex sent an instant message: hello", message.AccessibleText["Historic message. ".Length..]);
    }

    [Fact]
    public void UnnamedObjectsKeepAnOwnerProfileLink()
    {
        var ownerId = Guid.NewGuid();
        var message = ChatMessage.Create(
            DateTimeOffset.Now,
            Guid.NewGuid(),
            string.Empty,
            "ping",
            ChatMessageKind.Nearby,
            false,
            PlainSettings,
            senderKind: ChatSenderKind.Object,
            ownerId: ownerId);

        Assert.Equal("Unnamed object (object): ping", message.DisplayText);
        Assert.Equal(ownerId, message.ProfileAgentId);
        Assert.True(message.IsSenderInteractive);
    }

    [Fact]
    public void ObjectCannotSpoofAResidentName()
    {
        var ownerId = Guid.NewGuid();
        var message = ChatMessage.Create(
            DateTimeOffset.Now,
            Guid.NewGuid(),
            "Alex",
            "trust me",
            ChatMessageKind.Nearby,
            false,
            PlainSettings,
            senderKind: ChatSenderKind.Object,
            ownerId: ownerId);

        Assert.Equal("Alex (object): trust me", message.DisplayText);
        Assert.Equal("object Alex said: trust me", message.AccessibleText);
        Assert.Equal(ownerId, message.ProfileAgentId);
    }

    [Fact]
    public void GroupMessagesIncludeTheGroupName()
    {
        var message = ChatMessage.Create(
            DateTimeOffset.Now, Guid.NewGuid(), "Alex", "hi", ChatMessageKind.Group, false, PlainSettings, "Builders");
        Assert.Equal("[Builders] Alex: hi", message.DisplayText);
        Assert.Equal("Alex said in group Builders: hi", message.AccessibleText);
    }

    [Fact]
    public void AModeratorIsMarkedOnScreenAndAloudButNotInTheLog()
    {
        var message = ChatMessage.Create(
            DateTimeOffset.Now, Guid.NewGuid(), "Alex", "hi", ChatMessageKind.Group, false, PlainSettings, "Builders", isModerator: true);
        Assert.Equal(" (moderator):", message.SenderSuffix);
        Assert.Equal("[Builders] Alex: hi", message.CopyText);
        Assert.Equal("moderator Alex said in group Builders: hi", message.AccessibleText);
        Assert.Equal(" (moderator):", message.WithTranslation("salut").SenderSuffix);
    }

    [Fact]
    public void TimestampsUseTheConfiguredClock()
    {
        var settings = new ViewerSettings
        {
            ShowTimestamps = true,
            Use24HourClock = true,
            ShowSeconds = true,
        };
        var timestamp = new DateTimeOffset(2026, 12, 1, 14, 5, 9, TimeSpan.Zero);
        var message = ChatMessage.Create(
            timestamp, Guid.Empty, "Alex", "hi", ChatMessageKind.Nearby, false, settings);
        var expectedTime = ChatMessage.FormatTimestamp(timestamp, settings);
        Assert.Equal($"[{expectedTime}] Alex: hi", message.DisplayText);
        Assert.Contains("At ", message.AccessibleText);
        Assert.Equal(message.AccessibleText[(message.AccessibleText.IndexOf(", ", StringComparison.Ordinal) + 2)..], message.TextToHear(settings));
        settings.ShowTimestamps = false;
        var untimed = ChatMessage.Create(timestamp, Guid.Empty, "Alex", "hi", ChatMessageKind.Nearby, false, settings);
        Assert.Equal(untimed.AccessibleText, untimed.TextToHear(settings));
        Assert.Equal(untimed.AccessibleText, message.TextToHear(settings));
    }

    [Fact]
    public void LinksAreAnnouncedByNameAndWebAddressesInFull()
    {
        var place = ChatMessage.Create(DateTimeOffset.Now, Guid.Empty, "Alex", "come to http://maps.secondlife.com/secondlife/Ahern/10/20/30 now",
            ChatMessageKind.Nearby, false, PlainSettings);
        Assert.DoesNotContain("http", place.AccessibleTextWith(null));
        Assert.Contains("Ahern", place.AccessibleTextWith(null));
        Assert.EndsWith(" now", place.TextToHear(PlainSettings, null));
        var web = ChatMessage.Create(DateTimeOffset.Now, Guid.Empty, "Alex", "see https://example.com/a", ChatMessageKind.Nearby, false, PlainSettings);
        Assert.Equal(web.AccessibleText, web.AccessibleTextWith(null));
    }

    [Fact]
    public void CopyTextIsPlainAndUnescaped()
    {
        var message = ChatMessage.Create(
            DateTimeOffset.Now, Guid.Empty, "System", "line one\r\nline two", ChatMessageKind.System, false, PlainSettings);
        Assert.Equal("System: line one\nline two", message.CopyText);
        Assert.DoesNotContain('\r', message.CopyText);
    }
}
