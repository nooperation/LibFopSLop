using LibFopSLop.Avalonia.Services;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class KeptMessagesTests
{
    private static KeptMessage Message(string text, int minutes = 0, string sender = "Ann") =>
        new(new DateTimeOffset(2026, 12, 25, 10, minutes, 0, TimeSpan.Zero), "Nearby", Guid.Empty, sender, text);

    [Fact]
    public void TheNewestComesFirstAndNoneIsKeptTwice()
    {
        var kept = new KeptMessages();

        Assert.True(kept.Add(Message("second", 2)));
        Assert.True(kept.Add(Message("first", 1)));
        Assert.True(kept.Add(Message("third", 3)));
        Assert.False(kept.Add(Message("first", 1)));

        Assert.Equal(["third", "second", "first"], kept.Find(null).Select(message => message.Text));
    }

    [Fact]
    public void TheSearchNeedsEveryWordSomewhere()
    {
        var kept = new KeptMessages();
        kept.Add(Message("The key is under the mat", sender: "Bob"));
        kept.Add(Message("What key?", 1));

        Assert.Equal("Bob", Assert.Single(kept.Find("KEY bob")).Sender);
        Assert.Equal(2, kept.Find(" nearby ").Count);
        Assert.Empty(kept.Find("key door"));
    }

    [Fact]
    public void TheListComesBackFromItsFile()
    {
        var folder = Directory.CreateTempSubdirectory("lfs-kept");
        try
        {
            var path = Path.Combine(folder.FullName, "account", KeptMessages.FileName);
            var kept = new KeptMessages();
            kept.Load(path);
            kept.Add(Message("one", 1));
            kept.Add(Message("two “quoted”", 2));
            kept.Save(path);

            var again = new KeptMessages();
            again.Load(path);

            Assert.Equal(kept.Find(null), again.Find(null));
            Assert.True(again.Remove(Message("one", 1) with { Sender = "Ann (renamed)" }));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
