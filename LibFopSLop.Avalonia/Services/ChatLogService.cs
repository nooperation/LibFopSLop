using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using LibFopSLop.Avalonia.Models;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Optional per-conversation text logs written when the user enables logging.</summary>
    public static class ChatLogService
    {
        private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(2);
        private static readonly ChatLogWriter Writer = CreateWriter();

        public static void Append(ViewerSettings settings, string conversationTitle, ChatMessage message)
        {
            if (settings.LogChat == false)
            {
                return;
            }

            var folder = settings.ResolvedChatLogDirectory;
            var path = BuildLogPath(folder, conversationTitle, DateTime.Now);
            var line = FormatLine(message);
            Writer.Enqueue(folder, path, line);
        }

        /// <summary>Writes every queued line to disk, waiting up to two seconds.</summary>
        public static void Flush()
        {
            Writer.Flush(ShutdownTimeout);
        }

        /// <summary>LLLogChat's LOG_RECALL_SIZE: only this many bytes from the end of a transcript are read back.</summary>
        internal const int RecallBytes = 20480;

        /// <summary>
        /// The tail of the newest log for <paramref name="conversationTitle"/>, oldest line first, as
        /// LLLogChat::loadChatHistoryExact reads it (lllogchat.cpp:497-530): seek to the last 20 KiB, drop the first
        /// partial line, return whole lines. Each line is (local timestamp, text as it was displayed). Empty when
        /// logging is off or there is no log. Reads the disk; call it off the UI thread.
        /// </summary>
        public static IReadOnlyList<(DateTime Timestamp, string Text)> ReadRecentHistory(ViewerSettings settings, string conversationTitle)
        {
            if (settings.LogChat == false)
            {
                return [];
            }

            Flush();
            var folder = settings.ResolvedChatLogDirectory;
            if (Directory.Exists(folder) == false)
            {
                return [];
            }

            // Files are "yyyy-MM-dd - Title.log", so the ordinal maximum is the newest day.
            var newest = Directory.EnumerateFiles(folder, $"* - {Sanitize(conversationTitle)}.log")
                .Max(StringComparer.Ordinal);
            return newest is null ? [] : ReadTail(newest);
        }

        internal static IReadOnlyList<(DateTime Timestamp, string Text)> ReadTail(string path)
        {
            byte[] bytes;
            bool partialFirstLine;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                partialFirstLine = stream.Length > RecallBytes;
                if (partialFirstLine)
                {
                    stream.Seek(-RecallBytes, SeekOrigin.End);
                }

                bytes = new byte[Math.Min(stream.Length, RecallBytes)];
                stream.ReadExactly(bytes);
            }

            var lines = Encoding.UTF8.GetString(bytes).Split('\n');
            var result = new List<(DateTime, string)>(lines.Length);
            for (var index = partialFirstLine ? 1 : 0; index < lines.Length; index++)
            {
                var line = lines[index].TrimEnd('\r');
                // "yyyy-MM-dd HH:mm:ss text" (FormatLine).
                if (line.Length > 20
                    && DateTime.TryParseExact(
                        line.AsSpan(0, 19),
                        "yyyy-MM-dd HH:mm:ss",
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeLocal,
                        out var timestamp))
                {
                    result.Add((timestamp, line[20..]));
                }
            }

            return result;
        }

        internal static string BuildLogPath(string folder, string conversationTitle, DateTime date)
        {
            var safeTitle = Sanitize(conversationTitle);
            return Path.Combine(folder, $"{date:yyyy-MM-dd} - {safeTitle}.log");
        }

        internal static string FormatLine(ChatMessage message)
        {
            return $"{message.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm:ss} {message.CopyText}{Environment.NewLine}";
        }

        private static ChatLogWriter CreateWriter()
        {
            var writer = new ChatLogWriter();
            AppDomain.CurrentDomain.ProcessExit += (_, _) => writer.Dispose(ShutdownTimeout);
            return writer;
        }

        private static string Sanitize(string title)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var characters = title.Trim().Select(character => invalid.Contains(character) ? '_' : character).ToArray();
            var value = new string(characters);
            if (value.Length == 0)
            {
                return "conversation";
            }

            return value.Length <= 80 ? value : value[..80];
        }
    }

    /// <summary>
    /// Single background consumer for chat log lines. Log files stay open between lines (at most
    /// <see cref="MaxOpenFiles"/>, least recently used closed first) and are flushed periodically,
    /// on <see cref="Flush"/>, and on dispose.
    /// </summary>
    internal sealed class ChatLogWriter : IDisposable
    {
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

        private readonly Channel<Entry> _channel = Channel.CreateUnbounded<Entry>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        private readonly Dictionary<string, LinkedListNode<OpenLog>> _open;
        private readonly LinkedList<OpenLog> _recent = new();
        private readonly TimeSpan _flushInterval;
        private readonly Task _consumer;
        private readonly Stopwatch _sinceFlush = Stopwatch.StartNew();
        private bool _dirty;
        private int _disposed;
        private int _openCount;

        public ChatLogWriter(int maxOpenFiles = 8, TimeSpan? flushInterval = null)
        {
            MaxOpenFiles = Math.Max(1, maxOpenFiles);
            _flushInterval = flushInterval ?? TimeSpan.FromSeconds(1.5);
            _open = new Dictionary<string, LinkedListNode<OpenLog>>(
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            _consumer = Task.Run(ConsumeAsync);
        }

        public int MaxOpenFiles { get; }

        /// <summary>Number of log files currently held open. Only meaningful once the queue is idle.</summary>
        internal int OpenFileCount => Volatile.Read(ref _openCount);

        /// <summary>Queues one already-formatted line (including its line ending) for the given file.</summary>
        public bool Enqueue(string folder, string path, string line)
        {
            return _channel.Writer.TryWrite(new Entry(folder, path, line, null));
        }

        /// <summary>Completes once every line queued before the call is flushed to disk.</summary>
        public Task FlushAsync()
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_channel.Writer.TryWrite(new Entry(string.Empty, string.Empty, string.Empty, completion)) == false)
            {
                // The writer has been disposed; everything was flushed then.
                completion.TrySetResult();
            }

            return completion.Task;
        }

        public bool Flush(TimeSpan timeout)
        {
            try
            {
                return FlushAsync().Wait(timeout);
            }
            catch (AggregateException)
            {
                return false;
            }
        }

        public void Dispose()
        {
            Dispose(TimeSpan.FromSeconds(5));
        }

        /// <summary>Stops accepting lines, writes the queue, and closes every file.</summary>
        public void Dispose(TimeSpan timeout)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _channel.Writer.TryComplete();
            try
            {
                _consumer.Wait(timeout);
            }
            catch (AggregateException exception)
            {
                Debug.WriteLine($"Chat log writer stopped with an error: {exception}");
            }
        }

        private async Task ConsumeAsync()
        {
            var reader = _channel.Reader;
            while (true)
            {
                bool more;
                if (_dirty == true)
                {
                    var remaining = _flushInterval - _sinceFlush.Elapsed;
                    if (remaining <= TimeSpan.Zero)
                    {
                        FlushAll();
                        continue;
                    }

                    using var timeout = new CancellationTokenSource(remaining);
                    try
                    {
                        more = await reader.WaitToReadAsync(timeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        FlushAll();
                        continue;
                    }
                }
                else
                {
                    more = await reader.WaitToReadAsync().ConfigureAwait(false);
                }

                if (more == false)
                {
                    break;
                }

                while (reader.TryRead(out var entry))
                {
                    Process(entry);
                }

                if (_dirty == true && _sinceFlush.Elapsed >= _flushInterval)
                {
                    FlushAll();
                }
            }

            FlushAll();
            CloseAll();
        }

        private void Process(Entry entry)
        {
            if (entry.FlushCompletion is { } completion)
            {
                FlushAll();
                completion.TrySetResult();
                return;
            }

            StreamWriter? writer = null;
            try
            {
                writer = GetWriter(entry.Folder, entry.Path);
                writer.Write(entry.Line);
                _dirty = true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Debug.WriteLine($"Chat log write failed: {exception}");
                if (writer is not null)
                {
                    Close(entry.Path);
                }
            }
        }

        private StreamWriter GetWriter(string folder, string path)
        {
            if (_open.TryGetValue(path, out var node) == true)
            {
                if (ReferenceEquals(_recent.First, node) == false)
                {
                    _recent.Remove(node);
                    _recent.AddFirst(node);
                }

                return node.Value.Writer;
            }

            while (_open.Count >= MaxOpenFiles && _recent.Last is { } oldest)
            {
                Close(oldest.Value.Path);
            }

            Directory.CreateDirectory(folder);
            var stream = new FileStream(
                path,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete);
            var writer = new StreamWriter(stream, Utf8NoBom);
            var added = _recent.AddFirst(new OpenLog(path, writer));
            _open[path] = added;
            Volatile.Write(ref _openCount, _open.Count);
            return writer;
        }

        private void Close(string path)
        {
            if (_open.Remove(path, out var node) == false)
            {
                return;
            }

            _recent.Remove(node);
            Volatile.Write(ref _openCount, _open.Count);
            try
            {
                node.Value.Writer.Dispose();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"Chat log close failed: {exception}");
            }
        }

        private void FlushAll()
        {
            _dirty = false;
            _sinceFlush.Restart();
            List<string>? failed = null;
            foreach (var log in _recent)
            {
                try
                {
                    log.Writer.Flush();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Debug.WriteLine($"Chat log flush failed: {exception}");
                    (failed ??= []).Add(log.Path);
                }
            }

            if (failed is not null)
            {
                foreach (var path in failed)
                {
                    Close(path);
                }
            }
        }

        private void CloseAll()
        {
            while (_recent.First is { } node)
            {
                Close(node.Value.Path);
            }
        }

        private sealed record Entry(string Folder, string Path, string Line, TaskCompletionSource? FlushCompletion);

        private sealed record OpenLog(string Path, StreamWriter Writer);
    }
}
