using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class EmojiShortcodeTests
{
    [Fact]
    public void ExpandsEmoticonsAndNamesIntoUnicodeEmoji()
    {
        Assert.Equal("😊 😄 ❤️", EmojiShortcodes.Replace(":) :smile: <3"));
        Assert.Equal("🙁", EmojiShortcodes.Replace(":-("));
        Assert.Equal("👍🔥", EmojiShortcodes.Replace(":thumbsup::fire:"));
    }

    [Fact]
    public void TriggersAreCaseSensitiveAndLeavePlainTextAlone()
    {
        Assert.Equal(":d", EmojiShortcodes.Replace(":d"));
        Assert.Equal("😃", EmojiShortcodes.Replace(":D"));
        Assert.Equal("/123 hello", EmojiShortcodes.Replace("/123 hello"));
        Assert.Equal("https://secondlife.com", EmojiShortcodes.Replace("https://secondlife.com"));
        Assert.Equal(string.Empty, EmojiShortcodes.Replace(string.Empty));
    }

    [Fact]
    public void LongestTriggerWins()
    {
        Assert.Equal("😊", EmojiShortcodes.Replace(":-)"));
        Assert.Equal("🙁", EmojiShortcodes.Replace(":-("));
        Assert.Equal("😍", EmojiShortcodes.Replace(":heart_eyes:"));
    }

    [Fact]
    public void TriggerTableIsAvailableForDiagnostics()
    {
        Assert.True(EmojiShortcodes.Triggers.Count > 20);
        Assert.Equal("😊", EmojiShortcodes.Triggers[":)"]);
    }
}
