using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SavedChatsDeletionTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "fopslop-log-delete-" + Guid.NewGuid().ToString("N"));

    public SavedChatsDeletionTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string In(string name) => Path.Combine(_folder, name);

    [Fact]
    public async Task AFileThatIsBeingWrittenIsDeletedAndStartsAgain()
    {
        using var writer = new ChatLogWriter();
        var path = In("2026-01-02 - Ann.log");
        writer.Enqueue(_folder, path, "first\n");
        Assert.Empty(await writer.DeleteAsync([path, In("2026-01-01 - gone.log")]));
        Assert.False(File.Exists(path));
        Assert.Equal(0, writer.OpenFileCount);

        writer.Enqueue(_folder, path, "second\n");
        await writer.FlushAsync();
        Assert.Equal("second\n", ReadShared(path));
    }

    [Fact]
    public async Task AFileAnotherProgramHoldsIsReported()
    {
        if (OperatingSystem.IsWindows() == false)
        {
            return;
        }

        using var writer = new ChatLogWriter();
        var path = In("2026-01-02 - Ann.log");
        await using var held = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        Assert.Equal([path], await writer.DeleteAsync([path]));
    }

    [Fact]
    public async Task AWriterThatHasStoppedDeletesNothing()
    {
        var writer = new ChatLogWriter();
        writer.Dispose();
        Assert.Single(await writer.DeleteAsync([In("2026-01-02 - Ann.log")]));
    }

    [Fact]
    public void OnlySavedChatsBeforeTheDayAreOld()
    {
        foreach (var name in new[] { "2026-01-01 - Ann.log", "2026-01-02 - Ann.log", "2026-01-03 - Ann.log", "conversation.log", "2025 notes.log", "2025-01-01 - Ann.txt" })
        {
            File.WriteAllText(In(name), "x");
        }

        Assert.Equal([In("2026-01-01 - Ann.log")], ChatLogLibrary.FilesBefore(_folder, new DateOnly(2026, 1, 2)));
        Assert.Empty(ChatLogLibrary.FilesBefore(In("not there"), new DateOnly(2026, 1, 2)));
    }

    [Fact]
    public void ADeletedChatLeavesTheListOfPastConversations()
    {
        var log = new ConversationLog();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        log.Touch(ConversationLogType.Direct, Guid.NewGuid(), Guid.NewGuid(), "Ann", "ann", now);
        log.Touch(ConversationLogType.Group, Guid.NewGuid(), Guid.NewGuid(), "Builders", "Builders", now);
        var path = In(ConversationLog.FileName);
        File.WriteAllText(path, log.Serialize());

        ConversationLog.RemoveFromFile(path, static entry => entry.HistoryFileName == "ann");
        ConversationLog.RemoveFromFile(In("not there"), static _ => true);

        var rest = new ConversationLog();
        rest.Load(File.ReadLines(path), now);
        Assert.Equal("Builders", Assert.Single(rest.Snapshot()).Name);
    }

    private static string ReadShared(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }
}
