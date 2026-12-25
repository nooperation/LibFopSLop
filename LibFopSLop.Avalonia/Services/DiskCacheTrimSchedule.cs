namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Decides when a disk cache has to list its directory to see whether it is over its size limit.
    /// <para>
    /// A listing is the only way to know the size, and it costs a file-system round trip and an object or two for
    /// every file: the texture cache of a visited city is tens of thousands of files, and listing it once a minute
    /// while it was being written was 11 MB of names kept alive across collections plus the processor time, on
    /// pool threads that run above the frame. One listing gives the room left under the limit, and the cache's
    /// own writes since then say when that room may be used up; until then no listing is needed. A long interval
    /// still forces one, for a directory shared with another process.
    /// </para>
    /// </summary>
    internal sealed class DiskCacheTrimSchedule
    {
        private readonly Lock _gate = new();
        private readonly TimeSpan _minimumInterval;
        private readonly TimeSpan _maximumInterval;
        private DateTime _lastScanUtc = DateTime.MinValue;
        private long _roomBytes;
        private long _writtenBytes;
        private long _scans;

        public DiskCacheTrimSchedule(TimeSpan? minimumInterval = null, TimeSpan? maximumInterval = null)
        {
            _minimumInterval = minimumInterval ?? TimeSpan.FromMinutes(1);
            _maximumInterval = maximumInterval ?? TimeSpan.FromMinutes(30);
        }

        /// <summary>Directory listings so far.</summary>
        public long Scans => Interlocked.Read(ref _scans);

        /// <summary>
        /// Records <paramref name="writtenBytes"/> just written and says whether the directory must be listed now.
        /// After a true the caller lists it, trims, and reports with <see cref="Scanned"/>.
        /// </summary>
        public bool ShouldScan(long writtenBytes, DateTime utcNow)
        {
            lock (_gate)
            {
                _writtenBytes += Math.Max(0, writtenBytes);
                var sinceScan = utcNow - _lastScanUtc;
                if (sinceScan < _minimumInterval
                    || (_writtenBytes < _roomBytes && sinceScan < _maximumInterval))
                {
                    return false;
                }

                _lastScanUtc = utcNow;
                _writtenBytes = 0;
                // Until Scanned reports, anything written counts as over the limit.
                _roomBytes = 0;
                _scans++;
                return true;
            }
        }

        /// <summary>The listing found (or the trim left) <paramref name="bytes"/> under a limit of <paramref name="maximumBytes"/>.</summary>
        public void Scanned(long bytes, long maximumBytes)
        {
            lock (_gate)
            {
                _roomBytes = Math.Max(0, maximumBytes - bytes);
            }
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

        /// <summary>
        /// What a trim cuts an over-full cache down to: a twentieth under the limit, so that the next listing is
        /// that much writing away instead of a minute away.
        /// </summary>
        public static long TrimTarget(long maximumBytes)
        {
            return maximumBytes - (maximumBytes / 20);
        }
    }
}
