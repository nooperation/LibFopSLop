using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>One line of a saved transcript that holds the text searched for.</summary>
    public sealed record ChatLogHit(string Path, string Conversation, DateOnly Day, int LineNumber, string Line);

    public sealed record ChatLogSearchResult(IReadOnlyList<ChatLogHit> Hits, int FilesRead, bool Truncated);

    /// <summary>Finds a text in every saved transcript, newest day first.</summary>
    public static class ChatLogSearch
    {
        public const int MaximumHits = 500;
        private const int DateLength = 10;
        private const string Separator = " - ";
        private const string Extension = ".log";

        /// <summary>Reads the disk; call it off the UI thread. A file that cannot be read is skipped.</summary>
        public static ChatLogSearchResult Search(string folder, string text, CancellationToken token, int maximumHits = MaximumHits)
        {
            ArgumentNullException.ThrowIfNull(folder);
            ArgumentException.ThrowIfNullOrWhiteSpace(text);
            var hits = new List<ChatLogHit>();
            var filesRead = 0;
            if (Directory.Exists(folder) == false)
            {
                return new ChatLogSearchResult(hits, 0, false);
            }

            var files = Directory.EnumerateFiles(folder, "*" + Extension)
                .Select(path => (Path: path, Parsed: TryParseName(Path.GetFileName(path), out var day, out var title), Day: day, Title: title))
                .Where(file => file.Parsed)
                .OrderByDescending(file => file.Day)
                .ThenBy(file => file.Title, StringComparer.CurrentCultureIgnoreCase);
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var number = 0;
                    foreach (var line in ReadLines(file.Path))
                    {
                        number++;
                        if (line.Contains(text, StringComparison.CurrentCultureIgnoreCase) == false)
                        {
                            continue;
                        }

                        if (hits.Count >= maximumHits)
                        {
                            return new ChatLogSearchResult(hits, filesRead + 1, true);
                        }

                        hits.Add(new ChatLogHit(file.Path, file.Title, file.Day, number, line));
                    }

                    filesRead++;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Removed or held by another program since the folder was listed
                }
            }

            return new ChatLogSearchResult(hits, filesRead, false);
        }

        /// <summary>The lines around a hit, and where in the returned text the hit starts.</summary>
        public static (string Text, int HitOffset) ReadContext(ChatLogHit hit, int linesAround = 15)
        {
            ArgumentNullException.ThrowIfNull(hit);
            var first = Math.Max(1, hit.LineNumber - linesAround);
            var lines = ReadLines(hit.Path).Skip(first - 1).Take(hit.LineNumber - first + linesAround + 1).ToList();
            var offset = lines.Take(hit.LineNumber - first).Sum(line => line.Length + 1);
            return (string.Join('\n', lines), offset);
        }

        /// <summary>Reads "yyyy-MM-dd - Title.log" (<see cref="ChatLogService.BuildLogPath"/>).</summary>
        internal static bool TryParseName(string fileName, out DateOnly day, out string title)
        {
            title = string.Empty;
            day = default;
            if (fileName.Length <= DateLength + Separator.Length + Extension.Length
                || DateOnly.TryParseExact(fileName.AsSpan(0, DateLength), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day) == false
                || fileName.AsSpan(DateLength).StartsWith(Separator, StringComparison.Ordinal) == false)
            {
                return false;
            }

            title = fileName[(DateLength + Separator.Length)..^Extension.Length];
            return true;
        }

        internal static IEnumerable<string> ReadLines(string path)
        {
            // The log writer keeps today's files open
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                yield return line;
            }
        }
    }
}
