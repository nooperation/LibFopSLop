using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Pictures of the world view that go to disk without a question (File > Snapshot to disk; official File.TakeSnapshotToDisk,
    /// llviewermenufile.cpp:1082).
    /// </summary>
    public static class SnapshotFiles
    {
        private const int MostNames = 1000;

        /// <summary>The chosen folder, or one of the viewer's own in the user's pictures.</summary>
        public static string Folder(ViewerSettings settings)
        {
            return settings.SnapshotFolder is { Length: > 0 } chosen
                ? Path.GetFullPath(chosen)
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "LibFopSLop");
        }

        public static string Name(DateTime now) => "Snapshot_" + now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);

        /// <summary>Writes a new file and never over another one: two pictures of the same second get a number.</summary>
        public static string Write(string folder, byte[] bytes, SnapshotFormat format, DateTime now)
        {
            Directory.CreateDirectory(folder);
            var name = Name(now);
            for (var number = 1; ; number++)
            {
                var path = Path.Combine(folder, name + (number == 1 ? string.Empty : $"_{number}") + SnapshotEncoder.Extension(format));
                if (File.Exists(path) && number < MostNames)
                {
                    continue;
                }

                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                file.Write(bytes);
                return path;
            }
        }
    }
}
