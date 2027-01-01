using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>One day of a saved chat. It has several files when the chat was shown with several names.</summary>
    public sealed record SavedChatDay(DateOnly Day, IReadOnlyList<string> Paths)
    {
        public override string ToString() => Day.ToString("D", CultureInfo.CurrentCulture);
    }

    /// <summary>All saved days of a person, a group or the nearby chat, the newest first.</summary>
    public sealed record SavedChat(string Name, IReadOnlyList<SavedChatDay> Days)
    {
        public string Detail => $"{(Days.Count == 1 ? "1 day" : $"{Days.Count} days")}, last {Days[0].Day.ToString("d", CultureInfo.CurrentCulture)}";

        public string AccessibleName => $"{Name}, {Detail}";

        public override string ToString() => AccessibleName;
    }

    /// <summary>A folder with saved chats, and the account they are of; no name when all accounts share the folder.</summary>
    public sealed record SavedChatSource(string Account, string Folder)
    {
        public override string ToString() => Account;
    }

    /// <summary>The saved chats of an account, to read them day by day. Reads the disk; call it off the UI thread.</summary>
    public static class ChatLogLibrary
    {
        /// <summary>More of a day is left out at the beginning.</summary>
        public const int MaximumLines = 20_000;

        private const string TimeFormat = "yyyy-MM-dd HH:mm:ss";

        /// <summary>
        /// Where chats can be read before signing in: only accounts that are remembered on this computer, so that the form does not
        /// give away the others.
        /// </summary>
        public static IReadOnlyList<SavedChatSource> FindSources(ViewerSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (settings.SavedAccounts.Count == 0)
            {
                return [];
            }

            return string.IsNullOrWhiteSpace(settings.ChatLogDirectory)
                ? [.. settings.SavedAccounts.Select(static account => new SavedChatSource(account.Name, Path.Combine(StartPlaces.Directory(account.Name), ViewerPaths.LogsFolderName)))]
                : [new SavedChatSource(string.Empty, settings.ChatLogDirectory)];
        }

        /// <summary>The chat last written to comes first.</summary>
        public static IReadOnlyList<SavedChat> List(string folder)
        {
            ArgumentNullException.ThrowIfNull(folder);
            if (Directory.Exists(folder) == false)
            {
                return [];
            }

            return [.. Directory.EnumerateFiles(folder, "*.log")
                .Select(static path => (Path: path, Fits: ChatLogSearch.TryParseName(Path.GetFileName(path), out var day, out var title), Day: day, Title: title))
                .Where(static file => file.Fits)
                .GroupBy(static file => ChatLogNames.Key(file.Title), StringComparer.Ordinal)
                .Select(static files => new SavedChat(
                    files.MaxBy(static file => file.Day).Title,
                    [.. files.GroupBy(static file => file.Day).OrderByDescending(static day => day.Key).Select(static day => new SavedChatDay(day.Key, [.. day.Select(static file => file.Path)]))]))
                .OrderByDescending(static chat => chat.Days[0].Day)
                .ThenBy(static chat => chat.Name, StringComparer.CurrentCultureIgnoreCase)];
        }

        /// <summary>The files of the days before <paramref name="first"/>; nothing but saved chats.</summary>
        public static IReadOnlyList<string> FilesBefore(string folder, DateOnly first)
        {
            ArgumentNullException.ThrowIfNull(folder);
            return Directory.Exists(folder)
                ? [.. Directory.EnumerateFiles(folder, "*.log").Where(path => ChatLogSearch.TryParseName(Path.GetFileName(path), out var day, out _) && day < first)]
                : [];
        }

        /// <summary>The lines of a day with the time but without the date, in order.</summary>
        public static IReadOnlyList<string> Read(SavedChatDay day)
        {
            ArgumentNullException.ThrowIfNull(day);
            var lines = new List<(DateTime Time, string Text)>();
            foreach (var path in day.Paths)
            {
                var time = DateTime.MinValue;
                foreach (var line in ChatLogSearch.ReadLines(path))
                {
                    if (TryReadTime(line, out var written, out var words))
                    {
                        time = written;
                        lines.Add((time, $"{line.AsSpan(11, 8)} {words}"));
                    }
                    else
                    {
                        // The next line of a message with several
                        lines.Add((time, line));
                    }
                }
            }

            // Sorted stably, so the lines of a message stay together
            var ordered = day.Paths.Count > 1 ? lines.OrderBy(static line => line.Time) : lines.AsEnumerable();
            return [.. ordered.Skip(lines.Count - MaximumLines).Select(static line => line.Text)];
        }

        /// <summary>False for the next line of a message with several.</summary>
        internal static bool TryReadTime(string line, out DateTime time, out string words)
        {
            words = string.Empty;
            time = default;
            if (line.Length <= TimeFormat.Length
                || DateTime.TryParseExact(line.AsSpan(0, TimeFormat.Length), TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out time) == false)
            {
                return false;
            }

            words = WithoutTime(line[(TimeFormat.Length + 1)..]);
            return true;
        }

        /// <summary>Our own lines have the time a second time, as the chat shows it: "[1:51 AM] Ann: hi".</summary>
        private static string WithoutTime(string text)
        {
            const int longestTime = 14;
            var end = text.StartsWith('[') ? text.IndexOf("] ", StringComparison.Ordinal) : -1;
            return end is > 1 and <= longestTime && text.AsSpan(1, end - 1).Contains(':') && DateTime.TryParse(text.AsSpan(1, end - 1), CultureInfo.CurrentCulture, out _)
                ? text[(end + 2)..]
                : text;
        }
    }
}
