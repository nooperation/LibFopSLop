using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ChatLogLibraryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "fopslop-log-library-" + Guid.NewGuid().ToString("N"));

    public ChatLogLibraryTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private void Write(string name, params string[] lines) => File.WriteAllLines(Path.Combine(_folder, name), lines);

    [Fact]
    public void AChatIsOneEntryWhateverNameItWasSavedUnder()
    {
        Write("2026-01-02 - Ann Resident.log", "2026-01-02 10:00:00 Ann: hi");
        Write("2026-02-03 - Annie (ann).log", "2026-02-03 10:00:00 Annie: hi");
        Write("2026-02-03 - ann.log", "2026-02-03 09:00:00 Ann: earlier", "and a second line", "2026-02-03 11:00:00 [11:00] Ann: [sic] later");
        Write("2026-01-05 - Nearby.log", "2026-01-05 10:00:00 Bob: hello");
        Write("notes.log", "not a chat");

        var chats = ChatLogLibrary.List(_folder);
        Assert.Equal([2, 1], chats.Select(static chat => chat.Days.Count));
        Assert.Equal("Nearby", chats[1].Name);
        Assert.Equal(new DateOnly(2026, 2, 3), chats[0].Days[0].Day);

        // Both files of the day in the order of the time, without the date
        Assert.Equal(["09:00:00 Ann: earlier", "and a second line", "10:00:00 Annie: hi", "11:00:00 Ann: [sic] later"], ChatLogLibrary.Read(chats[0].Days[0]));
    }

    [Fact]
    public void AVeryLongDayKeepsItsEnd()
    {
        Write("2026-01-02 - Nearby.log", [.. Enumerable.Range(0, ChatLogLibrary.MaximumLines + 5).Select(static index => $"2026-01-02 10:00:00 line {index}")]);
        var lines = ChatLogLibrary.Read(ChatLogLibrary.List(_folder)[0].Days[0]);
        Assert.Equal(ChatLogLibrary.MaximumLines, lines.Count);
        Assert.Equal("10:00:00 line 5", lines[0]);
    }

    [Fact]
    public void NoFolderHasNoChats()
    {
        Assert.Empty(ChatLogLibrary.List(Path.Combine(_folder, "absent")));
    }

    [Fact]
    public void BeforeSigningInOnlyRememberedAccountsAreOffered()
    {
        Assert.Empty(ChatLogLibrary.FindSources(new ViewerSettings { ChatLogDirectory = _folder }));

        var settings = new ViewerSettings { SavedAccounts = [new SavedAccount("Ann.Smith", null), new SavedAccount("bob", null)] };
        Assert.Equal(["Ann.Smith", "bob"], ChatLogLibrary.FindSources(settings).Select(static source => source.Account));
        Assert.Equal([ViewerPaths.LogsDirectory("ann smith"), ViewerPaths.LogsDirectory("Bob Resident")], ChatLogLibrary.FindSources(settings).Select(static source => source.Folder));

        // One folder for all
        settings.ChatLogDirectory = _folder;
        Assert.Equal(_folder, Assert.Single(ChatLogLibrary.FindSources(settings)).Folder);
    }
}
