using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Cross-session store of full object updates, keyed by region handle, local id and CRC. A hit lets an
    /// ObjectUpdateCached probe restore the object locally instead of requesting it from the simulator.
    /// </summary>
    public interface IObjectCacheStore
    {
        /// <summary>True when this region has at least one usable cached row, so the handshake can advertise it.</summary>
        bool HasEntries(ulong regionHandle);

        /// <summary>
        /// Binds the region's RegionHandshake CacheID and reports whether usable rows remain. Rows stored under a
        /// different CacheID are discarded first, as LLVOCache::readFromCache rejects a file whose id differs.
        /// </summary>
        bool HasEntries(ulong regionHandle, Guid cacheId)
        {
            return HasEntries(regionHandle);
        }

        /// <summary>True when a row for this local id is stored, whatever its CRC; used to check a restored row's parent.</summary>
        bool Contains(ulong regionHandle, uint localId)
        {
            return false;
        }

        /// <summary>Looks up a row whose CRC matches the probe; a mismatch means the cache is stale.</summary>
        bool TryGet(ulong regionHandle, uint localId, uint crc, out WorldObjectSnapshot snapshot);

        void Store(ulong regionHandle, uint localId, uint crc, WorldObjectSnapshot snapshot);

        void Remove(ulong regionHandle, uint localId);

        /// <summary>
        /// Persists the latest GLTF material override message of a local id (LLVOCache generic extras,
        /// LLViewerRegion::cacheFullUpdateGLTFOverride); null erases it. Removing the row erases it too.
        /// </summary>
        void StoreMaterialOverride(ulong regionHandle, uint localId, byte[]? message)
        {
        }

        /// <summary>The stored override message for a local id restored from this cache.</summary>
        bool TryGetMaterialOverride(ulong regionHandle, uint localId, out byte[] message)
        {
            message = [];
            return false;
        }

        /// <summary>Writes dirty regions to disk. Safe to call from any thread.</summary>
        void Flush();
    }

    /// <summary>Where the per-region object cache lives and how large it may grow.</summary>
    public sealed class ObjectCacheOptions
    {
        public bool Enabled { get; init; } = true;
        public string Directory { get; init; } = string.Empty;
        public long MaximumBytes { get; init; } = 256L * 1024 * 1024;
    }

    /// <summary>
    /// Gzipped JSON object cache, one bounded file per region. Rows are written when full or compressed updates
    /// arrive. The timer writes a region once it has been quiet for <see cref="s_quietInterval"/>, or at most every
    /// <see cref="s_maximumDirtyAge"/> while it keeps changing (a busy region used to be re-serialised in full every
    /// five seconds); <see cref="Flush"/> and dispose write everything. A crash loses at most a minute of updates,
    /// and files whose rows no longer match the simulator's CRCs are simply requested again.
    /// </summary>
    public sealed class ObjectDiskCache : IObjectCacheStore, IDisposable
    {
        // 2: terse texture entries are stored without their S32 length prefix, and the file records the CacheID.
        private const int FormatVersion = 2;
        private const long MaximumFileBytes = 64L * 1024 * 1024;
        private static readonly TimeSpan s_flushInterval = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan s_quietInterval = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan s_maximumDirtyAge = TimeSpan.FromSeconds(60);

        private static readonly JsonSerializerOptions s_serializerOptions = new()
        {
            IncludeFields = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        private readonly Lock _gate = new();
        private readonly string _directory;
        private readonly long _maximumBytes;
        private readonly Dictionary<ulong, RegionCache> _regions = [];
        // Dirty regions with the timestamps of their first and latest unsaved change.
        private readonly Dictionary<ulong, (long FirstChange, long LastChange)> _dirty = [];
        private readonly Timer _flushTimer;
        private bool _disposeStarted;
        private bool _disposed;

        public ObjectDiskCache(ObjectCacheOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            if (string.IsNullOrWhiteSpace(options.Directory))
            {
                throw new ArgumentException("An object cache directory is required.", nameof(options));
            }

            _directory = options.Directory;
            _maximumBytes = Math.Max(16L * 1024 * 1024, options.MaximumBytes);
            _flushTimer = new Timer(
                _ => FlushCore(force: false),
                state: null,
                s_flushInterval,
                s_flushInterval);
        }

        public bool HasEntries(ulong regionHandle)
        {
            lock (_gate)
            {
                var region = EnsureLoadedLocked(regionHandle);
                return region.Rows.Count > 0;
            }
        }

        public bool HasEntries(ulong regionHandle, Guid cacheId)
        {
            lock (_gate)
            {
                var region = EnsureLoadedLocked(regionHandle);
                if (region.CacheId != cacheId)
                {
                    // The simulator's object cache id changed (restart, region move): every stored local id and
                    // parent id may now name a different object, so the rows are dropped and rewritten under the
                    // new id.
                    region.CacheId = cacheId;
                    if (region.Rows.Count > 0 || region.MaterialOverrides.Count > 0)
                    {
                        region.Rows.Clear();
                        region.MaterialOverrides.Clear();
                        MarkDirtyLocked(regionHandle);
                    }
                }

                return region.Rows.Count > 0;
            }
        }

        public bool Contains(ulong regionHandle, uint localId)
        {
            lock (_gate)
            {
                return EnsureLoadedLocked(regionHandle).Rows.ContainsKey(localId);
            }
        }

        public bool TryGet(ulong regionHandle, uint localId, uint crc, out WorldObjectSnapshot snapshot)
        {
            lock (_gate)
            {
                var region = EnsureLoadedLocked(regionHandle);
                if (region.Rows.TryGetValue(localId, out var row) == true && row.Crc == crc)
                {
                    snapshot = row.Snapshot;
                    return true;
                }
            }

            snapshot = null!;
            return false;
        }

        public void Store(ulong regionHandle, uint localId, uint crc, WorldObjectSnapshot snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            if (regionHandle == 0 || localId == 0 || crc == 0 || snapshot.Id == Guid.Empty)
            {
                return;
            }

            lock (_gate)
            {
                if (_disposed == true)
                {
                    return;
                }

                var region = EnsureLoadedLocked(regionHandle);
                // A row with the same CRC already restores this object on the next probe; re-sent full updates
                // with unchanged content must not dirty (and re-serialise) the whole region.
                if (region.Rows.TryGetValue(localId, out var existing) == true && existing.Crc == crc)
                {
                    return;
                }

                region.Rows[localId] = new CacheRowState(crc, snapshot);
                MarkDirtyLocked(regionHandle);
            }
        }

        public void Remove(ulong regionHandle, uint localId)
        {
            lock (_gate)
            {
                if (_regions.TryGetValue(regionHandle, out var region) == false)
                {
                    return;
                }

                if (region.Rows.Remove(localId) | region.MaterialOverrides.Remove(localId))
                {
                    MarkDirtyLocked(regionHandle);
                }
            }
        }

        public void StoreMaterialOverride(ulong regionHandle, uint localId, byte[]? message)
        {
            if (regionHandle == 0 || localId == 0)
            {
                return;
            }

            lock (_gate)
            {
                if (_disposed == true)
                {
                    return;
                }

                var region = EnsureLoadedLocked(regionHandle);
                if (message is null || message.Length == 0)
                {
                    if (region.MaterialOverrides.Remove(localId))
                    {
                        MarkDirtyLocked(regionHandle);
                    }

                    return;
                }

                if (region.MaterialOverrides.TryGetValue(localId, out var existing) && existing.AsSpan().SequenceEqual(message))
                {
                    return;
                }

                region.MaterialOverrides[localId] = message;
                MarkDirtyLocked(regionHandle);
            }
        }

        public bool TryGetMaterialOverride(ulong regionHandle, uint localId, out byte[] message)
        {
            lock (_gate)
            {
                if (EnsureLoadedLocked(regionHandle).MaterialOverrides.TryGetValue(localId, out var stored))
                {
                    message = stored;
                    return true;
                }
            }

            message = [];
            return false;
        }

        /// <summary>Writes every dirty region now.</summary>
        public void Flush()
        {
            FlushCore(force: true);
        }

        private void MarkDirtyLocked(ulong regionHandle)
        {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            _dirty[regionHandle] = _dirty.TryGetValue(regionHandle, out var dirty)
                ? (dirty.FirstChange, now)
                : (now, now);
        }

        private static bool IsDue((long FirstChange, long LastChange) dirty, long now)
        {
            return System.Diagnostics.Stopwatch.GetElapsedTime(dirty.LastChange, now) >= s_quietInterval
                || System.Diagnostics.Stopwatch.GetElapsedTime(dirty.FirstChange, now) >= s_maximumDirtyAge;
        }

        private void FlushCore(bool force)
        {
            List<(ulong Handle, CacheFile File)> writes = [];
            lock (_gate)
            {
                if (_disposed == true || _dirty.Count == 0)
                {
                    return;
                }

                var now = System.Diagnostics.Stopwatch.GetTimestamp();
                List<ulong>? due = null;
                foreach (var pair in _dirty)
                {
                    if (force == true || IsDue(pair.Value, now) == true)
                    {
                        (due ??= []).Add(pair.Key);
                    }
                }

                if (due is null)
                {
                    return;
                }

                foreach (var handle in due)
                {
                    _dirty.Remove(handle);
                    if (_regions.TryGetValue(handle, out var region) == false)
                    {
                        continue;
                    }

                    var rows = new List<CacheRowFile>(region.Rows.Count);
                    foreach (var pair in region.Rows)
                    {
                        rows.Add(new CacheRowFile
                        {
                            LocalId = pair.Key,
                            Crc = pair.Value.Crc,
                            Snapshot = pair.Value.Snapshot,
                        });
                    }

                    List<CacheOverrideFile>? overrides = null;
                    foreach (var pair in region.MaterialOverrides)
                    {
                        (overrides ??= new List<CacheOverrideFile>(region.MaterialOverrides.Count)).Add(new CacheOverrideFile
                        {
                            LocalId = pair.Key,
                            Message = pair.Value,
                        });
                    }

                    writes.Add((handle, new CacheFile
                    {
                        Version = FormatVersion,
                        RegionHandle = handle,
                        CacheId = region.CacheId,
                        Objects = rows,
                        MaterialOverrides = overrides,
                    }));
                }
            }

            foreach (var (handle, file) in writes)
            {
                try
                {
                    WriteFile(handle, file);
                }
                catch (Exception exception) when (IsStorageFailure(exception) || exception is JsonException)
                {
                    lock (_gate)
                    {
                        if (_disposed == false)
                        {
                            // Keep the region dirty so a later flush retries it.
                            MarkDirtyLocked(handle);
                        }
                    }
                }
            }

            Trim();
        }

        private RegionCache EnsureLoadedLocked(ulong regionHandle)
        {
            if (_regions.TryGetValue(regionHandle, out var region) == true)
            {
                return region;
            }

            region = new RegionCache();
            _regions[regionHandle] = region;
            var path = PathFor(regionHandle);
            try
            {
                var info = new FileInfo(path);
                if (info.Exists == false || info.Length <= 0 || info.Length > MaximumFileBytes)
                {
                    return region;
                }

                using var file = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read | FileShare.Delete,
                    65536,
                    FileOptions.SequentialScan);
                using var gzip = new GZipStream(file, CompressionMode.Decompress);
                var cached = JsonSerializer.Deserialize<CacheFile>(gzip, s_serializerOptions);
                if (cached is not { Version: FormatVersion, Objects: { } rows }
                    || cached.RegionHandle != regionHandle)
                {
                    return region;
                }

                region.CacheId = cached.CacheId;
                foreach (var row in rows)
                {
                    if (row.Snapshot is { } snapshot
                        && row.LocalId != 0
                        && row.Crc != 0
                        && snapshot.Id != Guid.Empty
                        && snapshot.LocalId == row.LocalId
                        && snapshot.RegionHandle == regionHandle)
                    {
                        region.Rows[row.LocalId] = new CacheRowState(row.Crc, snapshot);
                    }
                }

                foreach (var entry in cached.MaterialOverrides ?? [])
                {
                    if (entry.LocalId != 0 && entry.Message is { Length: > 0 } message)
                    {
                        region.MaterialOverrides[entry.LocalId] = message;
                    }
                }
            }
            catch (Exception exception) when (IsStorageFailure(exception) || exception is JsonException)
            {
                // A corrupt or unreadable file behaves like an empty cache; the next session can replace it.
                region.Rows.Clear();
                region.MaterialOverrides.Clear();
            }

            return region;
        }

        private void WriteFile(ulong regionHandle, CacheFile file)
        {
            Directory.CreateDirectory(_directory);
            var path = PathFor(regionHandle);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    65536,
                    FileOptions.None))
                using (var gzip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: false))
                {
                    JsonSerializer.Serialize(gzip, file, s_serializerOptions);
                }

                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                try
                {
                    if (File.Exists(temporary) == true)
                    {
                        File.Delete(temporary);
                    }
                }
                catch (Exception exception) when (IsStorageFailure(exception))
                {
                }
            }
        }

        private void Trim()
        {
            try
            {
                if (Directory.Exists(_directory) == false)
                {
                    return;
                }

                var files = new DirectoryInfo(_directory).EnumerateFiles("*.objects.gz").ToArray();
                long bytes = 0;
                foreach (var file in files)
                {
                    bytes += file.Length;
                }

                if (bytes <= _maximumBytes)
                {
                    return;
                }

                foreach (var file in files.OrderBy(candidate => candidate.LastWriteTimeUtc))
                {
                    bytes -= file.Length;
                    try
                    {
                        file.Delete();
                    }
                    catch (Exception exception) when (IsStorageFailure(exception))
                    {
                    }

                    if (bytes <= _maximumBytes)
                    {
                        break;
                    }
                }
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
            }
        }

        private string PathFor(ulong regionHandle)
        {
            return Path.Combine(_directory, $"{regionHandle:X16}.objects.gz");
        }

        private static bool IsStorageFailure(Exception exception)
        {
            return exception is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or System.Security.SecurityException
                or NotSupportedException;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposeStarted == true)
                {
                    return;
                }

                _disposeStarted = true;
            }

            _flushTimer.Dispose();
            // Dispose is the last chance to persist this session's updates.
            Flush();
            lock (_gate)
            {
                _disposed = true;
                _regions.Clear();
                _dirty.Clear();
            }
        }

        private sealed class RegionCache
        {
            public Dictionary<uint, CacheRowState> Rows { get; } = [];

            /// <summary>The latest raw GLTF override message per local id (generic extras).</summary>
            public Dictionary<uint, byte[]> MaterialOverrides { get; } = [];

            /// <summary>The RegionHandshake CacheID the rows belong to.</summary>
            public Guid CacheId { get; set; }
        }

        private readonly record struct CacheRowState(uint Crc, WorldObjectSnapshot Snapshot);

        private sealed class CacheFile
        {
            public int Version { get; set; }
            public ulong RegionHandle { get; set; }
            public Guid CacheId { get; set; }
            public List<CacheRowFile> Objects { get; set; } = [];

            // Optional: files written before overrides were persisted simply have none.
            public List<CacheOverrideFile>? MaterialOverrides { get; set; }
        }

        private sealed class CacheOverrideFile
        {
            public uint LocalId { get; set; }
            public byte[]? Message { get; set; }
        }

        private sealed class CacheRowFile
        {
            public uint LocalId { get; set; }
            public uint Crc { get; set; }
            public WorldObjectSnapshot? Snapshot { get; set; }
        }
    }
}
