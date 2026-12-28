namespace LibFopSLop.Avalonia.Services
{
    /// <summary>How the one limit of the preferences is shared: 4 GB of decoded textures for each 5 GB of downloads.</summary>
    public static class DiskSpace
    {
        public const int DefaultMegabytes = 9 * 1024;

        public static long TextureBytes(int megabytes) => megabytes * 1024L * 1024 * 4 / 9;

        public static long DownloadBytes(int megabytes) => megabytes * 1024L * 1024 - TextureBytes(megabytes);
    }

    /// <summary>Counting and emptying a folder of cache files. Both touch every file, so never on the UI thread.</summary>
    internal static class DiskCacheFolder
    {
        public static long Measure(string directory, string pattern)
        {
            try
            {
                return Directory.Exists(directory) ? new DirectoryInfo(directory).EnumerateFiles(pattern).Sum(static file => file.Length) : 0;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return 0;
            }
        }

        /// <summary>Deletes the files and returns the bytes freed. A file in use is left.</summary>
        public static long Clear(string directory, string pattern)
        {
            long freed = 0;
            try
            {
                if (Directory.Exists(directory) == false)
                {
                    return 0;
                }

                foreach (var file in new DirectoryInfo(directory).EnumerateFiles(pattern))
                {
                    try
                    {
                        var length = file.Length;
                        file.Delete();
                        freed += length;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }

            return freed;
        }

        /// <summary>
        /// Deletes the temporary files of writes that never finished (the process was killed): <c>*.tmp</c> older than a
        /// day, so a write in progress in another process is left alone. Returns the bytes freed.
        /// </summary>
        public static long DeleteAbandonedTemporaryFiles(string directory, DateTime utcNow)
        {
            long freed = 0;
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.tmp", SearchOption.TopDirectoryOnly))
            {
                if (utcNow - file.LastWriteTimeUtc <= TimeSpan.FromDays(1))
                {
                    continue;
                }

                try
                {
                    var length = file.Length;
                    file.Delete();
                    freed += length;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }

            return freed;
        }
    }
}
