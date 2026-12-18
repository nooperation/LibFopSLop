using System.Text;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ChatLogWriterTests
{
    private static string CreateFolder()
    {
        return Path.Combine(Path.GetTempPath(), "fopslop-chatlog-" + Guid.NewGuid().ToString("N"));
    }

    private static void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Reads a log that the writer may still hold open.</summary>
    private static byte[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    [Fact]
    public void WritesLinesInOrderAndFlushesOnDispose()
    {
        var folder = CreateFolder();
        try
        {
            var first = Path.Combine(folder, "2026-12-15 - Nearby.log");
            var second = Path.Combine(folder, "2026-12-15 - Alex.log");
            var expectedFirst = new StringBuilder();
            var expectedSecond = new StringBuilder();
            using (var writer = new ChatLogWriter(flushInterval: TimeSpan.FromHours(1)))
            {
                for (var index = 0; index < 200; index++)
                {
                    var line = $"line {index} ünïcode{Environment.NewLine}";
                    if (index % 3 == 0)
                    {
                        Assert.True(writer.Enqueue(folder, second, line));
                        expectedSecond.Append(line);
                    }
                    else
                    {
                        Assert.True(writer.Enqueue(folder, first, line));
                        expectedFirst.Append(line);
                    }
                }
            }

            Assert.Equal(expectedFirst.ToString(), File.ReadAllText(first, Encoding.UTF8));
            Assert.Equal(expectedSecond.ToString(), File.ReadAllText(second, Encoding.UTF8));
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    [Fact]
    public async Task FlushAsyncWritesQueuedLinesWhileTheFileStaysOpen()
    {
        var folder = CreateFolder();
        try
        {
            var path = Path.Combine(folder, "log.log");
            using var writer = new ChatLogWriter(flushInterval: TimeSpan.FromHours(1));
            writer.Enqueue(folder, path, "one\n");
            writer.Enqueue(folder, path, "two\n");
            await writer.FlushAsync().WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal("one\ntwo\n", Encoding.UTF8.GetString(ReadShared(path)));
            Assert.Equal(1, writer.OpenFileCount);

            writer.Enqueue(folder, path, "three\n");
            await writer.FlushAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("one\ntwo\nthree\n", Encoding.UTF8.GetString(ReadShared(path)));
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    [Fact]
    public async Task PeriodicFlushWritesWithoutAnExplicitFlush()
    {
        var folder = CreateFolder();
        try
        {
            var path = Path.Combine(folder, "periodic.log");
            using var writer = new ChatLogWriter(flushInterval: TimeSpan.FromMilliseconds(50));
            writer.Enqueue(folder, path, "tick\n");

            var deadline = DateTime.UtcNow.AddSeconds(10);
            var content = string.Empty;
            while (DateTime.UtcNow < deadline)
            {
                if (File.Exists(path))
                {
                    content = Encoding.UTF8.GetString(ReadShared(path));
                    if (content.Length > 0)
                    {
                        break;
                    }
                }

                await Task.Delay(20);
            }

            Assert.Equal("tick\n", content);
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    [Fact]
    public async Task LeastRecentlyUsedLogsAreClosedBeyondTheOpenLimit()
    {
        var folder = CreateFolder();
        try
        {
            var paths = Enumerable.Range(0, 4).Select(index => Path.Combine(folder, $"log {index}.log")).ToArray();
            using (var writer = new ChatLogWriter(maxOpenFiles: 2, flushInterval: TimeSpan.FromHours(1)))
            {
                for (var round = 0; round < 3; round++)
                {
                    foreach (var path in paths)
                    {
                        writer.Enqueue(folder, path, $"{round}\n");
                    }
                }

                await writer.FlushAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(2, writer.OpenFileCount);
            }

            foreach (var path in paths)
            {
                Assert.Equal("0\n1\n2\n", File.ReadAllText(path));
            }
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    [Fact]
    public void AppendsToAnExistingLogWithoutAByteOrderMark()
    {
        var folder = CreateFolder();
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "existing.log");
            File.WriteAllText(path, "earlier\n");
            using (var writer = new ChatLogWriter(flushInterval: TimeSpan.FromHours(1)))
            {
                writer.Enqueue(folder, path, "later\n");
            }

            Assert.Equal(Encoding.UTF8.GetBytes("earlier\nlater\n"), File.ReadAllBytes(path));
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    [Fact]
    public void LinesQueuedAfterDisposeAreRejected()
    {
        var folder = CreateFolder();
        try
        {
            var writer = new ChatLogWriter();
            writer.Dispose();

            Assert.False(writer.Enqueue(folder, Path.Combine(folder, "late.log"), "late\n"));
            Assert.True(writer.FlushAsync().IsCompleted);
            Assert.False(Directory.Exists(folder));
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    [Fact]
    public void LogPathKeepsTheDateAndSanitizedTitleFormat()
    {
        var folder = Path.Combine(Path.GetTempPath(), "logs");
        var path = ChatLogService.BuildLogPath(folder, "  Group/Chat  ", new DateTime(2026, 12, 15, 23, 59, 0));

        Assert.Equal(Path.Combine(folder, "2026-12-15 - Group_Chat.log"), path);
        Assert.Equal(
            Path.Combine(folder, "2026-01-02 - conversation.log"),
            ChatLogService.BuildLogPath(folder, "   ", new DateTime(2026, 1, 2)));
    }
    [Fact]
    public void RecentHistoryReadsWholeLinesFromTheNewestLog()
    {
        var folder = CreateFolder();
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "2026-12-17 - Nearby.log"), "2026-12-17 10:00:00 Old: day\n");
            File.WriteAllText(
                Path.Combine(folder, "2026-12-18 - Nearby.log"),
                "2026-12-18 09:30:01 Ann: hello\r\nnot a log line\n2026-12-18 09:30:05 [09:30] Bob: hi there\n");
            var settings = new ViewerSettings { LogChat = true, ChatLogDirectory = folder };

            var lines = ChatLogService.ReadRecentHistory(settings, "Nearby");

            Assert.Equal(2, lines.Count);
            Assert.Equal(new DateTime(2026, 12, 18, 9, 30, 1), lines[0].Timestamp);
            Assert.Equal("Ann: hello", lines[0].Text);
            Assert.Equal("[09:30] Bob: hi there", lines[1].Text);
            Assert.Empty(ChatLogService.ReadRecentHistory(new ViewerSettings { LogChat = false, ChatLogDirectory = folder }, "Nearby"));
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    [Fact]
    public void RecentHistoryReadsOnlyTheRecallSizeAndDropsThePartialFirstLine()
    {
        var folder = CreateFolder();
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "2026-12-18 - Nearby.log");
            var builder = new StringBuilder();
            for (var index = 0; index < 2000; index++)
            {
                builder.Append(FormattableString.Invariant($"2026-12-18 10:00:00 line {index:D5}\n"));
            }

            File.WriteAllText(path, builder.ToString());
            var lines = ChatLogService.ReadTail(path);

            // Each line is 31 bytes; a 20 KiB tail holds 660 whole lines after the cut one.
            Assert.Equal(ChatLogService.RecallBytes / 31, lines.Count);
            Assert.Equal("line 01999", lines[^1].Text);
            Assert.All(lines, line => Assert.StartsWith("line ", line.Text));
        }
        finally
        {
            DeleteFolder(folder);
        }
    }
}
