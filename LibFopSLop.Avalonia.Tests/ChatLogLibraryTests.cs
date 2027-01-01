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
    public void MessagesAreFoundTheNewestFirst()
    {
        Write("2026-01-02 - ann.log", "2026-01-02 10:00:00 [10:00 AM] Ann (ann): meet me at the Café", "by the sea", "2026-01-02 10:01:00 System: The cafe is closed.");
        Write("2026-02-03 - Nearby.log", "2026-02-03 10:00:00 Bob Sample: cafe?", "2026-02-03 11:00:00 Cleo drinks a cafe latte");
        Write("2026-02-03 - Annie (ann).log", "2026-02-03 10:30:00 Annie (ann): no cafe today", "2026-02-03 10:31:00 Annie (ann): bye");

        var finds = SavedMessages.Find(_folder, "CAFE", 10, CancellationToken.None);

        Assert.False(finds.HasMore);
        Assert.Equal(["Cleo drinks a cafe latte", "no cafe today", "cafe?", "meet me at the Café\nby the sea"], finds.Messages.Select(static message => message.Text));
        Assert.Equal(["", "Annie (ann)", "Bob Sample", "Ann (ann)"], finds.Messages.Select(static message => message.Sender));
        var few = SavedMessages.Find(_folder, "cafe", 2, CancellationToken.None);
        Assert.True(few.HasMore);
        Assert.Equal(finds.Messages.Take(2), few.Messages);

        Assert.Equal([new DateOnly(2026, 1, 2), new DateOnly(2026, 2, 3)], SavedMessages.DaysOf(_folder, "Ann Resident"));
        var day = SavedMessages.ReadDay(_folder, "ann", new DateOnly(2026, 1, 2));
        Assert.Equal([finds.Messages[3], new SavedMessage("ann", new DateTime(2026, 1, 2, 10, 1, 0), "", "System: The cafe is closed.", true)], day);
    }

    [Fact]
    public void NoFolderHasNoChats()
    {
        Assert.Empty(ChatLogLibrary.List(Path.Combine(_folder, "absent")));
        Assert.Empty(SavedMessages.Find(Path.Combine(_folder, "absent"), "hi", 10, CancellationToken.None).Messages);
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
