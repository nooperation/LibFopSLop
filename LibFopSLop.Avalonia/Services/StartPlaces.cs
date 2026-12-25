using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A place the sign-in form offers to start at. <paramref name="Location"/> is as typed there: Region/x/y/z.</summary>
    public sealed record StartPlace(string Name, string Location, Guid LandmarkId = default);

    /// <summary>
    /// Where an account may want to start: its favourite landmarks, kept in a file because the inventory is not there before the
    /// sign-in (LLPanelLogin::addFavoritesToStartLocation, llpanellogin.cpp:343), and where it was last.
    /// </summary>
    public static class StartPlaces
    {
        public const string FileName = "start_places.json";
        public const int MostRecent = 8;

        /// <summary>The folder of an account by the name it signs in with: "first last", "first.last" or a single name.</summary>
        public static string Directory(string accountName)
        {
            var parts = accountName.Split([' ', '.'], StringSplitOptions.RemoveEmptyEntries);
            return ViewerPaths.AccountDirectory(parts.Length == 1 ? $"{parts[0]} Resident" : string.Join(' ', parts));
        }

        /// <summary>Empty when nothing is kept, or the file cannot be read.</summary>
        public static IReadOnlyList<StartPlace> LoadFavorites(string directory)
        {
            try
            {
                var path = Path.Combine(directory, FileName);
                return File.Exists(path) ? JsonSerializer.Deserialize<StartPlace[]>(File.ReadAllText(path)) ?? [] : [];
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                DiagnosticsHub.Record("start-places", "The favourite places were not read.", new { error = exception.Message });
                return [];
            }
        }

        public static void SaveFavorites(string directory, IReadOnlyList<StartPlace> places)
        {
            try
            {
                System.IO.Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, FileName), JsonSerializer.Serialize(places));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsHub.Record("start-places", "The favourite places were not written.", new { error = exception.Message });
            }
        }

        public static void Forget(string directory)
        {
            try
            {
                File.Delete(Path.Combine(directory, FileName));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Without the folder there is no file either
            }
        }

        /// <summary>The regions of the teleport history, the last visited first, each once.</summary>
        public static IReadOnlyList<StartPlace> LoadRecent(string directory)
        {
            try
            {
                var path = Path.Combine(directory, TeleportHistoryStore.FileName);
                if (File.Exists(path) == false)
                {
                    return [];
                }

                var history = new TeleportHistoryStore();
                history.Load(File.ReadAllLines(path));
                return PickRecent(history.Snapshot());
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }

        internal static IReadOnlyList<StartPlace> PickRecent(IEnumerable<TeleportHistoryEntry> newestFirst)
        {
            return newestFirst
                .Where(static entry => entry.RegionName.Length > 0)
                .DistinctBy(static entry => entry.RegionName)
                .Take(MostRecent)
                .Select(static entry => new StartPlace(entry.Title, SlUrl.FormatLocation(entry.RegionName, entry.LocalPosition)))
                .ToArray();
        }
    }
}
