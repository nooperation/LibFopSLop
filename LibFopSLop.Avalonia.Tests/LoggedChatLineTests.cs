using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class LoggedChatLineTests
{
    [Theory]
    [InlineData("[1:18 AM] Alex Example (alex.example): Hello; so we meet again.", "Alex Example (alex.example)", "Hello; so we meet again.", false, "")]
    [InlineData("[13:05] Alex (alex): look: a bird", "Alex (alex)", "look: a bird", false, "")]
    [InlineData("Alex (alex): no time shown", "Alex (alex)", "no time shown", false, "")]
    [InlineData("[1:18 AM] alex.example: by user name", "alex.example", "by user name", false, "")]
    [InlineData("[1:18 AM] Alex (alex) whispers: psst", "Alex (alex)", "psst", false, "whispers")]
    [InlineData("[1:18 AM] Alex (alex) shouts: HEY", "Alex (alex)", "HEY", false, "shouts")]
    [InlineData("[1:18 AM] Welcome sign (object): Hello there", "Welcome sign", "Hello there", true, "")]
    [InlineData("[1:18 AM] A long name of a thing that greets (object) shouts: Hello", "A long name of a thing that greets", "Hello", true, "shouts")]
    [InlineData("[1:18 AM] Broken thing (object alert): Stack-heap collision", "Broken thing", "Stack-heap collision", true, "")]
    public void WhoSaidWhatIsReadFromALoggedLine(string line, string sender, string text, bool isFromObject, string manner)
    {
        Assert.True(LoggedChatLine.TryRead(line, out var read));

        Assert.Equal(new LoggedChatLine(sender, text, isFromObject, manner), read);
        Assert.Equal(text, line[read.TextStart(line)..]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("You are signed in as alex Resident in Dore.")]
    [InlineData("[1:18 AM] Alex (alex) waves")]
    [InlineData("[1:18 AM] Alex leans over the table and says: hello")]
    [InlineData("[1:18 AM] Alex (alex) thinks: hello")]
    [InlineData("[1:18 AM] System: The region restarts in 5 minutes.")]
    [InlineData("[1:18 AM] Error: Could not teleport.")]
    [InlineData("[Bad Coders] Alex (alex): in a group, which has its own history")]
    [InlineData("[1:18 AM] Alex (alex):")]
    [InlineData("[1:18 AM] : nobody")]
    [InlineData("first\nsecond: line")]
    public void WhatNobodySaidIsLeftAsItWasWritten(string line)
    {
        Assert.False(LoggedChatLine.TryRead(line, out _));
    }
}
