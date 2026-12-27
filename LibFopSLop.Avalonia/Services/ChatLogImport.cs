using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A folder in which another viewer kept the chats of one account.</summary>
    public sealed record ChatLogSource(string Folder, string Viewer, string Account, int Files, long Bytes);

    /// <summary>One message of such a file. The text can have several lines.</summary>
    public readonly record struct ImportedLine(DateTime LocalTime, string Text);

    public sealed record ChatLogImportResult(int Files, int Added, int Known, int Undated, IReadOnlyList<string> Unread);

    /// <summary>
    /// Brings in the chats another viewer saved. The official viewer, and those made from it, write one text file for each
    /// conversation with lines like "[2009/11/20 3:00]  Name: text" in Second Life time (lllogchat.cpp:60-83, 300-352); here there is
    /// one file for each day, in local time (<see cref="ChatLogService"/>). The other viewer's files are only read.
    /// </summary>
    public static partial class ChatLogImport
    {
        // Text files beside the chats
        private static readonly string[] s_otherFiles = ["teleport_history.txt", "typed_locations.txt", "search_history.txt"];
        private const string GroupSuffix = " (group)";

        /// <summary>The accounts of other viewers on this computer: roaming\viewer\account, or the folder the account's settings name.</summary>
        public static IReadOnlyList<ChatLogSource> Find(string roaming)
        {
            var sources = new List<ChatLogSource>();
            foreach (var viewer in Folders(roaming))
            {
                foreach (var account in Folders(viewer))
                {
                    var settings = Path.Combine(account, "settings_per_account.xml");
                    if (File.Exists(settings) == false)
                    {
                        continue;
                    }

                    var name = Path.GetFileName(account);
                    foreach (var folder in new[] { account, OwnLogFolder(settings, name) })
                    {
                        if (folder is not null
                            && sources.Any(source => string.Equals(source.Folder, folder, StringComparison.OrdinalIgnoreCase)) == false
                            && Measure(folder) is { Files: > 0 } size)
                        {
                            sources.Add(new ChatLogSource(folder, Path.GetFileName(viewer), name, size.Files, size.Bytes));
                        }
                    }
                }
            }

            return sources;
        }

        /// <summary>The text files of a folder that can be chats.</summary>
        public static IReadOnlyList<string> Files(string folder)
        {
            try
            {
                return Directory.EnumerateFiles(folder, "*.txt")
                    .Where(path => s_otherFiles.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase) == false)
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return [];
            }
        }

        /// <summary>
        /// The title the conversation has here. A name's dot is an underscore in the file name (LLLogChat::cleanFileName), a group has
        /// " (group)" after it, and the month or day can follow (makeLogFileName). <paramref name="groups"/> gives back what else was
        /// replaced in a group's name.
        /// </summary>
        public static string TitleOf(string fileName, string nearbyTitle, IEnumerable<string> groups)
        {
            var name = DateSuffix().Replace(fileName, string.Empty);
            if (string.Equals(name, "chat", StringComparison.OrdinalIgnoreCase))
            {
                return nearbyTitle;
            }

            if (name.EndsWith(GroupSuffix, StringComparison.Ordinal))
            {
                var group = name[..^GroupSuffix.Length];
                return groups.FirstOrDefault(known => string.Equals(Clean(known), group, StringComparison.OrdinalIgnoreCase)) ?? group;
            }

            return AccountFile().IsMatch(name) ? name.Replace('_', '.') : name;
        }

        /// <summary>LLLogChat::cleanFileName.</summary>
        internal static string Clean(string name)
        {
            return string.Concat(name.Select(character => "\"'\\/?*:.<>|[]{}~".Contains(character) ? '_' : character));
        }

        /// <summary>
        /// Reads the messages. Lines that begin with a space go on with the message before (lllogchat.cpp:534). A line with only a time
        /// takes the day of the line before, one without either its time too; <paramref name="undated"/> counts those with nothing before.
        /// </summary>
        public static IEnumerable<ImportedLine> Read(TextReader reader, Action undated)
        {
            DateTime? day = null;
            DateTime time = default;
            StringBuilder? text = null;
            while (reader.ReadLine() is { } line)
            {
                if (line.StartsWith(' ') && text is not null)
                {
                    text.Append(Environment.NewLine).Append(line, 1, line.Length - 1);
                    continue;
                }

                var stamp = Stamp().Match(line);
                var body = stamp.Success ? line[stamp.Length..] : line;
                if (string.IsNullOrWhiteSpace(body))
                {
                    continue;
                }

                DateTime? next = stamp.Success ? TimeOf(stamp, day) : day is null ? null : time;
                if (next is null)
                {
                    undated();
                    continue;
                }

                if (text is not null)
                {
                    yield return new ImportedLine(GridClock.ToLocal(time), text.ToString());
                }

                time = next.Value;
                day = time.Date;
                text = new StringBuilder(body);
            }

            if (text is not null)
            {
                yield return new ImportedLine(GridClock.ToLocal(time), text.ToString());
            }
        }

        /// <summary>
        /// Copies the chats of <paramref name="source"/> to <paramref name="target"/>. Messages that are there from an earlier run are
        /// left out, so it can be done again. Reads and writes the disk; call it off the UI thread.
        /// </summary>
        public static async Task<ChatLogImportResult> RunAsync(
            string source,
            string target,
            string nearbyTitle,
            IReadOnlyCollection<string> groups,
            IProgress<(int Done, int All)>? progress,
            CancellationToken token)
        {
            var files = Files(source);
            var unread = new List<string>();
            var (read, added, known, undated) = (0, 0, 0, 0);
            await ChatLogService.FlushAsync().ConfigureAwait(false);
            if (OwnFiles.Unsaved.Any(file => string.Equals(Path.GetDirectoryName(file.Path), target, StringComparison.OrdinalIgnoreCase)))
            {
                // Lines that wait would not be found among those already there, and would come twice
                throw new IOException($"The folder {target} cannot be written now.");
            }

            var failures = ChatLogService.Failures;
            for (var index = 0; index < files.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report((index, files.Count));
                try
                {
                    var title = TitleOf(Path.GetFileNameWithoutExtension(files[index]), nearbyTitle, groups);
                    using var stream = new FileStream(files[index], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    var days = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
                    var pending = new StringBuilder();
                    var path = string.Empty;
                    foreach (var line in Read(reader, () => undated++))
                    {
                        var linePath = ChatLogService.BuildLogPath(target, title, line.LocalTime);
                        if (linePath != path)
                        {
                            ChatLogService.AppendText(target, path, pending);
                            path = linePath;
                            token.ThrowIfCancellationRequested();
                        }

                        if (days.TryGetValue(path, out var there) == false)
                        {
                            days[path] = there = LinesOf(path);
                        }

                        var entry = $"{line.LocalTime:yyyy-MM-dd HH:mm:ss} {line.Text}";
                        var first = entry.ReplaceLineEndings("\n").Split('\n', 2)[0];
                        if (there.TryGetValue(first, out var count) && count > 0)
                        {
                            there[first] = count - 1;
                            known++;
                            continue;
                        }

                        pending.Append(entry).Append(Environment.NewLine);
                        added++;
                    }

                    ChatLogService.AppendText(target, path, pending);
                    // Before the next file: it can be about the same conversation
                    await ChatLogService.FlushAsync().ConfigureAwait(false);
                    read++;
                }
                catch (OperationCanceledException)
                {
                    await ChatLogService.FlushAsync().ConfigureAwait(false);
                    throw;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    unread.Add(Path.GetFileName(files[index]));
                }

                if (ChatLogService.Failures != failures)
                {
                    throw new IOException($"The folder {target} could not be written. What was read so far is kept and written as soon as that works.");
                }
            }

            progress?.Report((files.Count, files.Count));
            return new ChatLogImportResult(read, added, known, undated, unread);
        }

        private static Dictionary<string, int> LinesOf(string path)
        {
            var lines = new Dictionary<string, int>(StringComparer.Ordinal);
            if (File.Exists(path) == false)
            {
                return lines;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                lines[line] = lines.GetValueOrDefault(line) + 1;
            }

            return lines;
        }

        private static DateTime? TimeOf(Match stamp, DateTime? day)
        {
            int Number(string group) => int.Parse(stamp.Groups[group].ValueSpan, CultureInfo.InvariantCulture);
            if (stamp.Groups["year"].Success)
            {
                var (year, month, date) = (Number("year"), Number("month"), Number("day"));
                if (year < 2000 || month is < 1 or > 12 || date < 1 || date > DateTime.DaysInMonth(year, month))
                {
                    return null;
                }

                day = new DateTime(year, month, date);
            }

            var (hour, minute) = (Number("hour"), Number("minute"));
            var half = stamp.Groups["half"].Value;
            if (half.Length > 0)
            {
                hour = (hour % 12) + (half[0] is 'P' or 'p' ? 12 : 0);
            }

            var second = stamp.Groups["second"].Success ? Number("second") : 0;
            return day is null || hour > 23 || minute > 59 || second > 59 ? null : day.Value.Date.Add(new TimeSpan(hour, minute, second));
        }

        // The account can keep its chats elsewhere: InstantMessageLogPath, with a folder for the account in it (lldir.cpp, setChatLogsDir)
        private static string? OwnLogFolder(string settingsPath, string account)
        {
            try
            {
                var path = XDocument.Load(settingsPath).Descendants("key")
                    .FirstOrDefault(key => key.Value == "InstantMessageLogPath")?
                    .ElementsAfterSelf().FirstOrDefault()?
                    .Elements("key").FirstOrDefault(key => key.Value == "Value")?
                    .ElementsAfterSelf().FirstOrDefault()?.Value;
                return string.IsNullOrWhiteSpace(path) ? null : Path.Combine(path, account);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException)
            {
                return null;
            }
        }

        private static (int Files, long Bytes) Measure(string folder)
        {
            try
            {
                var files = Files(folder);
                return (files.Count, files.Sum(path => new FileInfo(path).Length));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return (0, 0);
            }
        }

        private static string[] Folders(string folder)
        {
            try
            {
                return Directory.GetDirectories(folder);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return [];
            }
        }

        [GeneratedRegex(@"^\[(?:(?<year>\d{4})/(?<month>\d{1,2})/(?<day>\d{1,2})\s+)?(?<hour>\d{1,2}):(?<minute>\d{2})(?::(?<second>\d{2}))?(?:\s(?<half>[AaPp])[Mm])?\]\s*", RegexOptions.CultureInvariant)]
        private static partial Regex Stamp();

        [GeneratedRegex(@"-\d{4}-\d{2}(-\d{2})?$", RegexOptions.CultureInvariant)]
        private static partial Regex DateSuffix();

        [GeneratedRegex("^[a-z0-9]+_[a-z0-9]+$", RegexOptions.CultureInvariant)]
        private static partial Regex AccountFile();
    }
}
