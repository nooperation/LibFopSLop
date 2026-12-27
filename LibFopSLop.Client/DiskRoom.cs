using System.Globalization;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Keeps the caches from filling the disk: however much they may take, some space stays free for everything else, and
    /// what is free is asked again whenever a cache looks through its folder.
    /// </summary>
    public static class DiskRoom
    {
        /// <summary>
        /// The space left to other programs, 4 GB. Windows cannot install updates or grow its page file with much less.
        /// <c>LIBFOPSLOP_LEAST_FREE_DISK_MB</c> changes it for a test.
        /// </summary>
        public static long LeastFreeBytes { get; } =
            long.TryParse(System.Environment.GetEnvironmentVariable("LIBFOPSLOP_LEAST_FREE_DISK_MB"), NumberStyles.None, CultureInfo.InvariantCulture, out var megabytes)
                ? megabytes * 1024 * 1024
                : 4L * 1024 * 1024 * 1024;

        /// <summary>A cache keeps this much on a full disk too; with nothing kept, the same things are downloaded over and over.</summary>
        public const long SmallestCacheBytes = 128L * 1024 * 1024;

        private static long s_pretendedFullUntil;

        /// <summary>Lets this program's writes fail for a while as on a full disk, for a test; nothing is written to the disk for it.</summary>
        public static void PretendFull(TimeSpan time) => Volatile.Write(ref s_pretendedFullUntil, System.Environment.TickCount64 + (long)time.TotalMilliseconds);

        /// <summary>Asked where files are written.</summary>
        public static void ThrowIfPretendedFull()
        {
            if (System.Environment.TickCount64 < Volatile.Read(ref s_pretendedFullUntil))
            {
                throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
            }
        }

        /// <summary>What a cache may take now.</summary>
        /// <param name="chosen">The limit the user chose.</param>
        /// <param name="used">What the cache takes already.</param>
        /// <param name="free">What is free on its disk; null when that is not known.</param>
        public static long LimitFor(long chosen, long used, long? free, long leastFree)
        {
            return free is { } left
                ? Math.Min(chosen, Math.Max(SmallestCacheBytes, used + left - leastFree))
                : chosen;
        }

        public static long LimitFor(long chosen, long used, string directory) => LimitFor(chosen, used, FindFreeBytes(directory), LeastFreeBytes);

        /// <summary>The bytes the user may still write where the folder is; null for a place that cannot be asked, such as a network share.</summary>
        private static long? FindFreeBytes(string directory)
        {
            try
            {
                return Path.GetPathRoot(Path.GetFullPath(directory)) is { Length: > 0 } root ? new DriveInfo(root).AvailableFreeSpace : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }
    }
}
