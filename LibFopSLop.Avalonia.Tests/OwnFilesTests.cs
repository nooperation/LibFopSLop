using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class OwnFilesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("fopslop-own-files").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string PathOf(string name) => Path.Combine(_folder, name);

    private static bool IsUnsaved(string path) => OwnFiles.Unsaved.Any(file => file.Path == path);

    [Fact]
    public void AFileThatCannotBeReplacedStaysWholeAndGetsTheLatestTextLater()
    {
        var path = PathOf("notes.json");
        OwnFiles.Write(path, "old");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<Exception>(() => OwnFiles.Write(path, "newer"));
            Assert.ThrowsAny<Exception>(() => OwnFiles.Write(path, "newest"));
            OwnFiles.Retry();
            Assert.True(IsUnsaved(path));
        }

        Assert.Equal("old", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(_folder));
        OwnFiles.Retry();
        Assert.False(IsUnsaved(path));
        Assert.Equal("newest", File.ReadAllText(path));
    }

    [Fact]
    public void LinesThatWaitComeBeforeLaterOnes()
    {
        var path = PathOf("money.log");
        OwnFiles.Append(path, "1\n");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<Exception>(() => OwnFiles.Append(path, "2\n"));
        }

        OwnFiles.Append(path, "3\n");
        Assert.False(IsUnsaved(path));
        Assert.Equal("1\n2\n3\n", File.ReadAllText(path));
    }

    [Fact]
    public void AWholeTextReplacesLinesThatWait()
    {
        var path = PathOf("money.log");
        OwnFiles.Append(path, "1\n");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<Exception>(() => OwnFiles.Append(path, "2\n"));
        }

        OwnFiles.Write(path, "whole\n");
        OwnFiles.Retry();
        Assert.Equal("whole\n", File.ReadAllText(path));
    }

    [Fact]
    public async Task ChatLinesAreKeptUntilTheFileCanBeWritten()
    {
        var path = PathOf("chat.log");
        using var writer = new ChatLogWriter(flushInterval: TimeSpan.FromHours(1), retryInterval: TimeSpan.FromMilliseconds(50));
        await File.WriteAllTextAsync(path, "earlier\n");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            writer.Enqueue(_folder, path, "one\n");
            await writer.FlushAsync();
            writer.Enqueue(_folder, path, "two\n");
            await writer.FlushAsync();
            Assert.True(IsUnsaved(path));
            Assert.Equal("earlier\n", await File.ReadAllTextAsync(path));
        }

        for (var tries = 0; tries < 200 && IsUnsaved(path); tries++)
        {
            await Task.Delay(50);
        }

        await writer.FlushAsync();
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        Assert.Equal("earlier\none\ntwo\n", await reader.ReadToEndAsync());
    }

    [Fact]
    public void AFullDiskIsToldAtOnceAndAnythingElseWhenItLasts()
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var full = new UnsavedFile(@"D:\a\notes.json", new IOException("x", unchecked((int)0x80070070)), now);
        var busy = new UnsavedFile(@"D:\a\notes.json", new IOException("The file is in use."), now);
        Assert.Contains("is full", MainViewModel.SavingTrouble([busy, full], TimeSpan.FromMinutes(1)), StringComparison.Ordinal);
        Assert.Null(MainViewModel.SavingTrouble([busy], TimeSpan.FromMinutes(1)));
        Assert.Contains("in use", MainViewModel.SavingTrouble([busy], TimeSpan.Zero), StringComparison.Ordinal);
        Assert.Null(MainViewModel.SavingTrouble([], TimeSpan.Zero));
    }

    [Fact]
    public void SettingsThatCouldNotBeSavedAreNoted()
    {
        var path = PathOf("settings.json");
        var settings = new ViewerSettings();
        settings.Save(path);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            settings.LogChat = settings.LogChat == false;
            settings.Save(path);
            Assert.True(IsUnsaved(path));
        }

        settings.Save(path);
        Assert.False(IsUnsaved(path));
        Assert.Equal(settings.LogChat, ViewerSettings.Load(path).LogChat);
    }
}
