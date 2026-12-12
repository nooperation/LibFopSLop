using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>
/// The nearby-chat bubble bounds mirror LLVOAvatar's constants (MAX_BUBBLE_CHAT_UTTERANCES 12,
/// MAX_BUBBLE_CHAT_LENGTH 1023, BUBBLE_CHAT_TIME 24 s); the directory mirrors the name-tag
/// directory's swap-only-on-change contract.
/// </summary>
public sealed class WorldAvatarChatBubblesTests
{
    [Fact]
    public void AppendKeepsTheNewestTwelveUtterances()
    {
        var text = string.Empty;
        for (var line = 1; line <= 15; line++)
        {
            text = WorldAvatarChatBubbleText.Append(text, $"line {line}");
        }

        var lines = text.Split('\n');
        Assert.Equal(WorldAvatarChatBubbleText.MaximumLines, lines.Length);
        Assert.Equal("line 4", lines[0]);
        Assert.Equal("line 15", lines[^1]);
    }

    [Fact]
    public void AppendDropsOldLinesBeyondTheCharacterLimit()
    {
        var first = new string('a', 1000);
        var second = new string('b', 1000);
        var text = WorldAvatarChatBubbleText.Append(WorldAvatarChatBubbleText.Append(string.Empty, first), second);

        Assert.True(text.Length <= WorldAvatarChatBubbleText.MaximumCharacters);
        Assert.Equal(second, text);
    }

    [Fact]
    public void FormatLineLabelsWhispersAndShouts()
    {
        Assert.Equal("hello", WorldAvatarChatBubbleText.FormatLine("hello", whisper: false, shout: false));
        Assert.Equal("whispers: hello", WorldAvatarChatBubbleText.FormatLine("hello", whisper: true, shout: false));
        Assert.Equal("shouts: hello", WorldAvatarChatBubbleText.FormatLine("hello", whisper: false, shout: true));
    }

    [Fact]
    public void DirectoryReusesThePreviousSnapshotUntilABubbleChanges()
    {
        var avatar = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var entries = new[]
        {
            new KeyValuePair<Guid, WorldAvatarChatBubble>(avatar, new WorldAvatarChatBubble("hello", now, false)),
        };
        var first = WorldAvatarChatBubbleDirectory.Create(WorldAvatarChatBubbleDirectory.Empty, entries);
        var same = WorldAvatarChatBubbleDirectory.Create(first, entries);
        var changed = WorldAvatarChatBubbleDirectory.Create(
            same,
            [new KeyValuePair<Guid, WorldAvatarChatBubble>(avatar, new WorldAvatarChatBubble("hello there", now, true))]);

        Assert.Same(first, same);
        Assert.NotSame(same, changed);
        Assert.Equal(first.Revision + 1, changed.Revision);
        Assert.True(changed.TryGet(avatar, out var bubble));
        Assert.Equal("hello there", bubble.Text);
        Assert.True(bubble.Typing);
    }
}
