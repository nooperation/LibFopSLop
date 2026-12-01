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

    [Fact]
    public void OwnWhisperUsesSecondPerson()
    {
        var message = ChatMessage.Create(
            DateTimeOffset.Now, Guid.NewGuid(), "Self", "psst", ChatMessageKind.Whisper, true, PlainSettings);
        Assert.Equal("You whisper: psst", message.DisplayText);
        Assert.Equal("you whispered: psst", message.AccessibleText);
    }

    [Fact]
    public void OwnShoutUsesSecondPerson()
    {
        var message = ChatMessage.Create(
            DateTimeOffset.Now, Guid.NewGuid(), "Self", "hey", ChatMessageKind.Shout, true, PlainSettings);
        Assert.Equal("You shout: hey", message.DisplayText);
    }

    [Fact]
    public void DirectMessagesAreLabelled()
    {
        var received = ChatMessage.Create(
            DateTimeOffset.Now, Guid.NewGuid(), "Alex", "hi", ChatMessageKind.Direct, false, PlainSettings);
        Assert.Equal("IM from Alex: hi", received.DisplayText);

        var sent = ChatMessage.Create(
            DateTimeOffset.Now, Guid.NewGuid(), "Self", "hi", ChatMessageKind.Direct, true, PlainSettings);
        Assert.Equal("You: hi", sent.DisplayText);
        Assert.Equal("you sent an instant message: hi", sent.AccessibleText);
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
