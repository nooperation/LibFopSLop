using LibFopSLop.Avalonia.Services;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ChatLogNamesTests
{
    [Theory]
    [InlineData("nopbot Resident", "nopbot")]
    [InlineData("First Last", "first.last")]
    [InlineData("first.last", "first.last")]
    public void AFileCarriesTheAccountName(string fullName, string expected)
    {
        Assert.Equal(expected, ChatLogNames.ForAccount(fullName));
    }

    [Theory]
    [InlineData("Boop Beep (nopbot)", "nopbot")]
    [InlineData("Ann (x) (first.last)", "first.last")]
    [InlineData("Boop Beep", "Boop Beep")]
    [InlineData("()", "()")]
    public void AnUnknownAccountIsReadFromTheTitleOrLeftAsItIs(string title, string expected)
    {
        Assert.Equal(expected, ChatLogNames.ForTitle(title));
    }

    [Theory]
    [InlineData("nopbot", true)]
    [InlineData("nopbot Resident", true)]
    [InlineData("Boop Beep (nopbot)", true)]
    [InlineData("Boop Beep", false)]
    [InlineData("nopbot2", false)]
    [InlineData("nopbot (other)", false)]
    public void OlderFilesOfAResidentAreFound(string title, bool expected)
    {
        Assert.Equal(expected, ChatLogNames.IsOf(title, "nopbot Resident"));
    }

    [Fact]
    public void ATranscriptGathersEveryDayAndName()
    {
        var folder = Directory.CreateTempSubdirectory("transcript").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "2026-12-24 - nopbot Resident.log"), "2026-12-24 10:00:00 one\n2026-12-24 12:00:00 three\n");
            File.WriteAllText(Path.Combine(folder, "2026-12-24 - nopbot.log"), "2026-12-24 11:00:00 two\n");
            File.WriteAllText(Path.Combine(folder, "2026-12-25 - Boop Beep (nopbot).log"), "2026-12-25 09:00:00 four\n");
            File.WriteAllText(Path.Combine(folder, "2026-12-25 - Nearby.log"), "2026-12-25 09:00:00 not this\n");
            File.WriteAllText(Path.Combine(folder, "conversation.log"), "2026-12-25 09:00:00 nor this\n");

            var lines = ChatLogService.ReadTranscript(folder, title => ChatLogNames.IsOf(title, "nopbot"));

            Assert.Equal(["one", "two", "three", "four"], lines.Select(line => line.Text));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
