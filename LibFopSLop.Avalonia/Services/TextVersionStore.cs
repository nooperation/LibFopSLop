using System.Globalization;
using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A kept text of a script or notecard. <paramref name="WasSaved"/> is false for the text it had before the first save here.</summary>
    public sealed record TextVersion(string Path, DateTime KeptUtc, bool WasSaved);

    /// <summary>
    /// The earlier texts of scripts and notecards that were saved with this viewer, one folder per item under the account
    /// folder. The grid keeps only the last text of an item.
    /// </summary>
    public sealed class TextVersionStore
    {
        internal const int MostVersions = 30;
        internal const int MostItems = 500;
        private const string TimeFormat = "yyyyMMddHHmmssfff";
        private const string SavedEnding = "-saved.txt";
        private const string EarlierEnding = "-earlier.txt";
        private readonly string _directory;

        public TextVersionStore(string directory)
        {
            _directory = directory;
        }

        public static TextVersionStore ForAccount(string accountName) =>
            new(Path.Combine(ViewerPaths.AccountDirectory(accountName), "text-versions"));

        private string FolderFor(Guid itemId, Guid objectId) =>
            Path.Combine(_directory, objectId == Guid.Empty ? $"{itemId:N}" : $"{objectId:N}-{itemId:N}");

        /// <summary>The kept texts, newest first.</summary>
        public IReadOnlyList<TextVersion> List(Guid itemId, Guid objectId)
        {
            try
            {
                var folder = new DirectoryInfo(FolderFor(itemId, objectId));
                return folder.Exists
                    ? [.. folder.EnumerateFiles("*.txt").Select(static file => Parse(file.FullName)).OfType<TextVersion>().OrderByDescending(static version => version.KeptUtc)]
                    : [];
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }

        public string? Read(TextVersion version)
        {
            try
            {
                return File.ReadAllText(version.Path, Encoding.UTF8);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Keeps a saved text, and the one it replaced when that is not known yet.</summary>
        /// <returns>False when it could not be written.</returns>
        public bool Keep(Guid itemId, Guid objectId, string? before, string saved, DateTime utcNow)
        {
            var versions = List(itemId, objectId);
            var newest = versions.Count > 0 ? Read(versions[0]) : null;
            try
            {
                var folder = Directory.CreateDirectory(FolderFor(itemId, objectId)).FullName;
                // Two saves in the same millisecond do not happen; a clock that was set back does
                var time = versions.Count > 0 && versions[0].KeptUtc >= utcNow ? versions[0].KeptUtc.AddMilliseconds(2) : utcNow;
                if (string.IsNullOrEmpty(before) == false && before != newest && before != saved)
                {
                    Write(folder, time.AddMilliseconds(-1), EarlierEnding, before);
                }

                if (saved != newest)
                {
                    Write(folder, time, SavedEnding, saved);
                }

                foreach (var old in List(itemId, objectId).Skip(MostVersions))
                {
                    File.Delete(old.Path);
                }

                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>Forgets the items that were not saved for the longest time, when there are very many.</summary>
        public void Trim()
        {
            try
            {
                foreach (var folder in new DirectoryInfo(_directory).EnumerateDirectories().OrderByDescending(static folder => folder.LastWriteTimeUtc).Skip(MostItems).ToArray())
                {
                    folder.Delete(recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        private static void Write(string folder, DateTime time, string ending, string text)
        {
            var path = Path.Combine(folder, time.ToString(TimeFormat, CultureInfo.InvariantCulture) + ending);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, text, Encoding.UTF8);
            File.Move(temporary, path, overwrite: true);
        }

        private static TextVersion? Parse(string path)
        {
            var name = Path.GetFileName(path);
            return name.Length > TimeFormat.Length
                && DateTime.TryParseExact(name[..TimeFormat.Length], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
                    ? new TextVersion(path, time, name.EndsWith(SavedEnding, StringComparison.Ordinal))
                    : null;
        }
    }
}
