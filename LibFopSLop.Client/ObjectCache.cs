using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;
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

        /// <summary>
        /// Does what <see cref="TryGet"/> would have to read a file for, so that the lookup itself is short. For a caller that
        /// looks up while it holds a lock; called without it.
        /// </summary>
        void Prepare(ulong regionHandle, uint localId, uint crc)
        {
        }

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

        /// <summary>
        /// The circuit to this region is closed: its rows may leave memory once they are saved. Using the region again
        /// takes that back.
        /// </summary>
        void Release(ulong regionHandle)
        {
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

        /// <summary>What <see cref="ObjectDiskCache.KeepsIndexOnly"/> starts as.</summary>
        public bool KeepsIndexOnly { get; init; }
    }

    /// <summary>
    /// Object cache with one bounded file per region (<see cref="ObjectCacheFile"/>). Rows are written when full or compressed updates
    /// arrive. The timer writes a region once it has been quiet for <see cref="s_quietInterval"/>, or at most every
    /// <see cref="s_maximumDirtyAge"/> while it keeps changing (a busy region used to be re-serialised in full every
    /// five seconds); <see cref="Flush"/> and dispose write everything. A crash loses at most a minute of updates,
    /// and files whose rows no longer match the simulator's CRCs are simply requested again.
    /// <para>
    /// A region's file is read, decompressed and parsed outside the lock (<see cref="EnsureLoaded"/>): a neighbour's
    /// file takes up to seconds on a slow machine, and the session thread stores rows of the region the agent is in
    /// while holding the object lock the interface thread needs, so a load under the shared lock froze the window
    /// for as long as it took (3.1 s measured on two processors, at login and again at every crossing that opens
    /// new neighbours). Lookups wait only for their own region's load; stores and removals never wait.
    /// </para>
    /// <para>
    /// Every region passed on a walk used to stay in memory until sign-out (tens of megabytes in a city). A region
    /// whose circuit has closed (<see cref="Release"/>) is dropped <see cref="s_releasedInterval"/> later, once it is saved.
    /// </para>
    /// <para>
    /// A file is cleaned when it is read (<see cref="SelectUsable"/>). The official viewer drops the rows a simulator has
    /// not confirmed in ten minutes (llviewerregion.cpp:820, llvocache.cpp:1829); a region here is often seen in part, so
    /// a row stays for <see cref="KeptDays"/> days after a simulator last named it.
    /// </para>
    /// <para>
    /// With <see cref="KeepsIndexOnly"/>, for a client that shows no world, a region whose rows were not asked for in
    /// <see cref="s_slimAfter"/> keeps only their local ids and CRCs: a simulator names few of them at a draw distance of
    /// 32 m, and the rest were 12 MB after one teleport and back between two regions. The file is read again when a row is
    /// asked for, or when the region is written, which then waits longer for more changes.
    /// </para>
    /// <para>
    /// The files used to be gzipped JSON, 36 MB of text for the 25,000 objects of a city region. One of those is read when
    /// there is no other for the region, and gives way to a new one with the next write.
    /// </para>
    /// </summary>
    public sealed class ObjectDiskCache : IObjectCacheStore, IDisposable
    {
        private const string Extension = ".objects";
        private const string OldExtension = ".objects.gz";
        private const int OldFormatVersion = 2;
        private const long MaximumFileBytes = 64L * 1024 * 1024;
        internal const int KeptDays = 30;
        // A hit alone does not rewrite the file until the day it records is this old
        internal const int SeenRefreshDays = 7;
        // More than any region holds, with what its visitors rez
        internal const int MostRows = 40_000;
        private static readonly TimeSpan s_flushInterval = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan s_quietInterval = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan s_maximumDirtyAge = TimeSpan.FromSeconds(60);
        // With only an index each write reads the file first
        private static readonly TimeSpan s_indexQuietInterval = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan s_indexMaximumDirtyAge = TimeSpan.FromMinutes(5);
        // A simulator names the rows it knows in the first seconds after the handshake, and again when the draw distance grows
        private static readonly TimeSpan s_slimAfter = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan s_abandonedAge = TimeSpan.FromHours(1);
        // Long enough that walking back and forth over a border does not read the file each time
        private static readonly TimeSpan s_releasedInterval = TimeSpan.FromSeconds(60);

        private static readonly JsonSerializerOptions s_oldSerializerOptions = new()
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
        // The ids the simulators gave this session, kept when a region's rows are dropped: its file may still hold an older one
        private readonly Dictionary<ulong, Guid> _cacheIds = [];
        private readonly Timer _flushTimer;

        /// <summary>Test hook: the current day, counted from year 1.</summary>
        internal Func<int> Today { get; set; } = static () => DateOnly.FromDateTime(DateTime.UtcNow).DayNumber;

        /// <summary>Test hook: called with the region handle before its file is read, outside the lock.</summary>
        internal Action<ulong>? BeforeFileRead { get; set; }

        private bool _disposeStarted;
        private bool _disposed;
        private volatile bool _keepsIndexOnly;

        /// <summary>
        /// Rows that are in the file and were not asked for lately give up their object and keep local id and CRC. May be
        /// changed at any time: rows come back from the file as they are needed.
        /// </summary>
        public bool KeepsIndexOnly
        {
            get => _keepsIndexOnly;
            set => _keepsIndexOnly = value;
        }

        public ObjectDiskCache(ObjectCacheOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            if (string.IsNullOrWhiteSpace(options.Directory))
            {
                throw new ArgumentException("An object cache directory is required.", nameof(options));
            }

            _directory = options.Directory;
            _maximumBytes = Math.Max(16L * 1024 * 1024, options.MaximumBytes);
            _keepsIndexOnly = options.KeepsIndexOnly;
            _flushTimer = new Timer(
                _ => FlushCore(force: false),
                state: null,
                s_flushInterval,
                s_flushInterval);
        }

        public bool HasEntries(ulong regionHandle)
        {
            var region = EnsureLoaded(regionHandle);
            lock (_gate)
            {
                return region.Rows.Count > 0;
            }
        }

        public bool HasEntries(ulong regionHandle, Guid cacheId)
        {
            var region = EnsureLoaded(regionHandle);
            lock (_gate)
            {
                _cacheIds[regionHandle] = cacheId;
                if (region.CacheId != cacheId)
                {
                    // The simulator's object cache id changed (restart, region move): every stored local id and
                    // parent id may now name a different object, so the rows are dropped and rewritten under the
                    // new id.
                    region.CacheId = cacheId;
                    if (region.Rows.Count > 0 || region.MaterialOverrides.Count > 0)
                    {
                        region.Rows.Clear();
                        region.Unsaved.Clear();
                        region.MaterialOverrides.Clear();
                        MarkDirtyLocked(regionHandle);
                    }
                }

                return region.Rows.Count > 0;
            }
        }

        public bool Contains(ulong regionHandle, uint localId)
        {
            var region = EnsureLoaded(regionHandle);
            lock (_gate)
            {
                return region.Rows.ContainsKey(localId);
            }
        }

        public void Prepare(ulong regionHandle, uint localId, uint crc)
        {
            var region = EnsureLoaded(regionHandle);
            lock (_gate)
            {
                // Also when nothing has to be read: the rows must not be slimmed before the lookup
                region.NeededAt = System.Diagnostics.Stopwatch.GetTimestamp();
                if (region.Rows.TryGetValue(localId, out var row) == false || row.Crc != crc || row.Snapshot is not null)
                {
                    return;
                }
            }

            Fill(regionHandle, region, isAsked: true);
        }

        public bool TryGet(ulong regionHandle, uint localId, uint crc, out WorldObjectSnapshot snapshot)
        {
            var region = EnsureLoaded(regionHandle);
            for (var isFilled = false; ; isFilled = true)
            {
                lock (_gate)
                {
                    region.NeededAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    ref var row = ref CollectionsMarshal.GetValueRefOrNullRef(region.Rows, localId);
                    if (System.Runtime.CompilerServices.Unsafe.IsNullRef(ref row) || row.Crc != crc)
                    {
                        break;
                    }

                    if (row.Snapshot is { } found)
                    {
                        var today = Today();
                        if (today - row.Seen >= SeenRefreshDays)
                        {
                            MarkDirtyLocked(regionHandle);
                        }

                        row = row with { Seen = today };
                        snapshot = found;
                        return true;
                    }

                    if (isFilled)
                    {
                        // Another reader's rows were taken out again in between: the simulator sends it
                        break;
                    }
                }

                // Only the index was kept: the simulator names the rows it knows one after the other, so all come back
                Fill(regionHandle, region, isAsked: true);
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

            if (IsPassing(snapshot))
            {
                // What the row held before is out of date now
                Remove(regionHandle, localId);
                return;
            }

            lock (_gate)
            {
                if (_disposed == true)
                {
                    return;
                }

                // Never waits for the file: a row stored while it is still being read wins over the file's row.
                var region = GetOrAddLocked(regionHandle);
                // A row with the same CRC already restores this object on the next probe; re-sent full updates
                // with unchanged content must not dirty (and re-serialise) the whole region.
                if (region.Rows.TryGetValue(localId, out var existing) == true && existing.Crc == crc)
                {
                    return;
                }

                region.Rows[localId] = new CacheRowState(crc, snapshot, Today());
                region.Unsaved.Add(localId);
                region.NoteTouchedLocked(localId);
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

                region.ReleasedAt = null;
                // While the file is still being read the row may only exist there: remember the removal so the
                // merge does not bring it back.
                region.Unsaved.Remove(localId);
                if (region.Rows.Remove(localId) | region.MaterialOverrides.Remove(localId) | region.NoteTouchedLocked(localId))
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

                var region = GetOrAddLocked(regionHandle);
                if (message is null || message.Length == 0)
                {
                    if (region.MaterialOverrides.Remove(localId) | region.NoteOverrideTouchedLocked(localId))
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
                region.NoteOverrideTouchedLocked(localId);
                MarkDirtyLocked(regionHandle);
            }
        }

        public bool TryGetMaterialOverride(ulong regionHandle, uint localId, out byte[] message)
        {
            var region = EnsureLoaded(regionHandle);
            lock (_gate)
            {
                if (region.MaterialOverrides.TryGetValue(localId, out var stored))
                {
                    message = stored;
                    return true;
                }
            }

            message = [];
            return false;
        }

        public void Release(ulong regionHandle)
        {
            lock (_gate)
            {
                if (_regions.TryGetValue(regionHandle, out var region))
                {
                    region.ReleasedAt ??= System.Diagnostics.Stopwatch.GetTimestamp();
                }
            }
        }

        /// <summary>Regions whose rows are in memory now, and how many rows that is.</summary>
        public (int Regions, int Rows) InMemory
        {
            get
            {
                lock (_gate)
                {
                    return (_regions.Count, _regions.Values.Sum(static region => region.Rows.Count));
                }
            }
        }

        private long _fills;
        private long _lostRows;

        /// <summary>How often a file was read again for rows that had kept only local id and CRC, and how many it no longer had.</summary>
        public (long Fills, long LostRows) Refilled => (Interlocked.Read(ref _fills), Interlocked.Read(ref _lostRows));

        /// <summary>The rows in memory that hold their object.</summary>
        public int RowsWithObjects
        {
            get
            {
                lock (_gate)
                {
                    return _regions.Values.Sum(static region => region.Rows.Values.Count(static row => row.Snapshot is not null));
                }
            }
        }

        /// <summary>
        /// With <see cref="KeepsIndexOnly"/>: the rows of regions not asked for in this long give up their objects, unless they
        /// are newer than the file. Returns how many did.
        /// </summary>
        internal int Slim(TimeSpan age)
        {
            if (_keepsIndexOnly == false)
            {
                return 0;
            }

            lock (_gate)
            {
                var now = System.Diagnostics.Stopwatch.GetTimestamp();
                var slimmed = 0;
                foreach (var region in _regions.Values)
                {
                    // While the file is read, rows of this session and of the file are told apart by having their object.
                    // One that is about to be written has just got its objects back for that.
                    if (region.IsSlim || region.Loaded == false || region.WritePins > 0 || System.Diagnostics.Stopwatch.GetElapsedTime(region.NeededAt, now) < age)
                    {
                        continue;
                    }

                    foreach (var localId in region.Rows.Keys)
                    {
                        ref var row = ref CollectionsMarshal.GetValueRefOrNullRef(region.Rows, localId);
                        if (row.Snapshot is not null && region.Unsaved.Contains(localId) == false)
                        {
                            row = row with { Snapshot = null };
                            region.HasBareRows = true;
                            slimmed++;
                        }
                    }

                    region.IsSlim = true;
                }

                return slimmed;
            }
        }

        /// <summary>
        /// Gives the rows that kept only local id and CRC their objects back from the file. A row the file no longer has
        /// (the folder was trimmed, or another viewer wrote the file) is gone: the simulator sends that object.
        /// Asked for by a simulator they stay a while, as more is asked for then; for a write they go when it is done.
        /// Call without the lock.
        /// </summary>
        private void Fill(ulong regionHandle, RegionCache region, bool isAsked)
        {
            ObjectCacheFile? cached = null;
            try
            {
                cached = ReadFile(regionHandle);
            }
            finally
            {
                lock (_gate)
                {
                    if (cached is not null && cached.CacheId == region.CacheId)
                    {
                        foreach (var saved in cached.Objects)
                        {
                            if (saved.Snapshot is not { } snapshot || snapshot.LocalId != saved.LocalId || snapshot.RegionHandle != regionHandle)
                            {
                                continue;
                            }

                            ref var row = ref CollectionsMarshal.GetValueRefOrNullRef(region.Rows, saved.LocalId);
                            if (System.Runtime.CompilerServices.Unsafe.IsNullRef(ref row) == false && row.Snapshot is null && row.Crc == saved.Crc)
                            {
                                row = row with { Snapshot = snapshot };
                            }
                        }
                    }

                    List<uint>? lost = null;
                    foreach (var pair in region.Rows)
                    {
                        if (pair.Value.Snapshot is null)
                        {
                            (lost ??= []).Add(pair.Key);
                        }
                    }

                    foreach (var localId in lost ?? [])
                    {
                        region.Rows.Remove(localId);
                        region.MaterialOverrides.Remove(localId);
                    }

                    Interlocked.Increment(ref _fills);
                    Interlocked.Add(ref _lostRows, lost?.Count ?? 0);

                    region.IsSlim = false;
                    region.HasBareRows = false;
                    if (isAsked)
                    {
                        region.NeededAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    }
                }
            }
        }

        /// <summary>Test hook: how long a region's rows keep their objects after one was asked for. Null: the usual time.</summary>
        internal TimeSpan? SlimAfter { get; set; }

        /// <summary>Drops the saved rows of regions released at least this long ago.</summary>
        internal int DropReleased(TimeSpan age)
        {
            lock (_gate)
            {
                var now = System.Diagnostics.Stopwatch.GetTimestamp();
                List<ulong>? dropped = null;
                foreach (var (handle, region) in _regions)
                {
                    // One that is being read, or still has something to write, waits for a later round
                    if (region.ReleasedAt is { } releasedAt
                        && System.Diagnostics.Stopwatch.GetElapsedTime(releasedAt, now) >= age
                        && region.LoadStarted == region.Loaded
                        && region.IsWriting == false
                        && _dirty.ContainsKey(handle) == false)
                    {
                        (dropped ??= []).Add(handle);
                    }
                }

                foreach (var handle in dropped ?? [])
                {
                    _regions.Remove(handle);
                }

                return dropped?.Count ?? 0;
            }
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

        private bool IsDue((long FirstChange, long LastChange) dirty, long now)
        {
            var isIndex = _keepsIndexOnly;
            return System.Diagnostics.Stopwatch.GetElapsedTime(dirty.LastChange, now) >= (isIndex ? s_indexQuietInterval : s_quietInterval)
                || System.Diagnostics.Stopwatch.GetElapsedTime(dirty.FirstChange, now) >= (isIndex ? s_indexMaximumDirtyAge : s_maximumDirtyAge);
        }

        private void FlushCore(bool force)
        {
            DropReleased(s_releasedInterval);
            Slim(SlimAfter ?? s_slimAfter);
            List<ulong>? due = null;
            lock (_gate)
            {
                if (_disposed == true || _dirty.Count == 0)
                {
                    return;
                }

                var now = System.Diagnostics.Stopwatch.GetTimestamp();
                foreach (var pair in _dirty)
                {
                    if (force == true || IsDue(pair.Value, now) == true)
                    {
                        (due ??= []).Add(pair.Key);
                    }
                }
            }

            if (due is null)
            {
                return;
            }

            // A region is written whole, so its file has to be merged in first: writing one that is still being
            // read (or that only ever had rows stored) would replace the file with the rows stored so far.
            var pinned = new List<RegionCache>(due.Count);
            foreach (var handle in due)
            {
                var loaded = EnsureLoaded(handle, isUse: false);
                bool isSlim;
                lock (_gate)
                {
                    // From here on its rows keep their objects, until they are handed to the file below
                    loaded.WritePins++;
                    pinned.Add(loaded);
                    isSlim = loaded.HasBareRows;
                }

                if (isSlim)
                {
                    // The same for rows that kept only their place
                    Fill(handle, loaded, isAsked: false);
                }
            }

            List<(ulong Handle, ObjectCacheFile File)> writes = [];
            lock (_gate)
            {
                foreach (var region in pinned)
                {
                    region.WritePins--;
                }

                if (_disposed == true)
                {
                    return;
                }

                foreach (var handle in due)
                {
                    if (_dirty.Remove(handle) == false || _regions.TryGetValue(handle, out var region) == false)
                    {
                        continue;
                    }

                    if (region.HasBareRows)
                    {
                        // Written whole at a later round, or not at all
                        MarkDirtyLocked(handle);
                        continue;
                    }

                    var rows = new List<ObjectCacheFile.Row>(region.Rows.Count);
                    foreach (var pair in region.Rows)
                    {
                        rows.Add(new ObjectCacheFile.Row
                        {
                            LocalId = pair.Key,
                            Crc = pair.Value.Crc,
                            Seen = pair.Value.Seen,
                            Snapshot = pair.Value.Snapshot,
                        });
                    }

                    List<ObjectCacheFile.Override>? overrides = null;
                    foreach (var pair in region.MaterialOverrides)
                    {
                        (overrides ??= new List<ObjectCacheFile.Override>(region.MaterialOverrides.Count)).Add(new ObjectCacheFile.Override
                        {
                            LocalId = pair.Key,
                            Message = pair.Value,
                        });
                    }

                    region.IsWriting = true;
                    writes.Add((handle, new ObjectCacheFile
                    {
                        RegionHandle = handle,
                        CacheId = region.CacheId,
                        Objects = rows,
                        MaterialOverrides = overrides,
                    }));
                }
            }

            foreach (var (handle, file) in writes)
            {
                var isWritten = false;
                try
                {
                    WriteFile(handle, file);
                    isWritten = true;
                }
                catch (Exception exception) when (IsStorageFailure(exception))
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
                finally
                {
                    lock (_gate)
                    {
                        if (_regions.TryGetValue(handle, out var region))
                        {
                            region.IsWriting = false;
                            if (isWritten)
                            {
                                NoteSavedLocked(region, file);
                            }
                        }
                    }
                }
            }

            Trim();
        }

        /// <summary>The rows the file now has as they are in memory may be slimmed.</summary>
        private static void NoteSavedLocked(RegionCache region, ObjectCacheFile file)
        {
            if (region.Unsaved.Count == 0)
            {
                return;
            }

            foreach (var written in file.Objects)
            {
                if (region.Rows.TryGetValue(written.LocalId, out var row) == false || row.Crc == written.Crc)
                {
                    region.Unsaved.Remove(written.LocalId);
                }
            }

            region.IsSlim = false;
        }

        private RegionCache GetOrAddLocked(ulong regionHandle, bool isUse = true)
        {
            if (_regions.TryGetValue(regionHandle, out var region) == false)
            {
                region = new RegionCache();
                _regions[regionHandle] = region;
            }

            if (isUse)
            {
                region.ReleasedAt = null;
            }

            return region;
        }

        /// <summary>
        /// The region with its file merged in. Call without the lock: the first caller for a region reads the file,
        /// callers that arrive meanwhile wait for that read, and other regions are not held up.
        /// </summary>
        private RegionCache EnsureLoaded(ulong regionHandle, bool isUse = true)
        {
            RegionCache region;
            var read = false;
            lock (_gate)
            {
                region = GetOrAddLocked(regionHandle, isUse);
                if (region.Loaded == true)
                {
                    return region;
                }

                if (region.LoadStarted == false)
                {
                    region.LoadStarted = true;
                    read = true;
                }
            }

            if (read == false)
            {
                region.LoadDone.Wait();
                return region;
            }

            ObjectCacheFile? cached = null;
            try
            {
                cached = ReadFile(regionHandle);
            }
            finally
            {
                lock (_gate)
                {
                    if (_cacheIds.TryGetValue(regionHandle, out var cacheId))
                    {
                        region.CacheId = cacheId;
                    }
                    else
                    {
                        cacheId = cached?.CacheId ?? Guid.Empty;
                    }

                    if (cached is not null && _disposed == false && cached.CacheId == cacheId)
                    {
                        MergeLocked(region, regionHandle, cached);
                        if (cached.Version == OldFormatVersion)
                        {
                            MarkDirtyLocked(regionHandle);
                        }
                    }

                    region.Loaded = true;
                    region.NeededAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    region.ReleaseLoadNotesLocked();
                }

                region.LoadDone.Set();
            }

            return region;
        }

        /// <summary>
        /// Objects that are gone by the next visit: temporary ones (llviewerobjectlist.cpp:499) and what residents wear,
        /// which a simulator hardly ever asks for from the cache (8 of 11,150 hits in Ahern).
        /// </summary>
        private static bool IsPassing(WorldObjectSnapshot snapshot)
        {
            return (snapshot.Flags & ObjectFlags.Temporary) != 0 || snapshot.AttachmentItemId != Guid.Empty;
        }

        /// <summary>
        /// The rows of a file that can still be of use: not older than <see cref="KeptDays"/>, one for each object (it gets
        /// a new local id when the region restarts), none whose parent is gone, and at most <see cref="MostRows"/>.
        /// </summary>
        internal static List<ObjectCacheFile.Row> SelectUsable(IReadOnlyList<ObjectCacheFile.Row> rows, int today, Func<uint, bool> isStored)
        {
            var newest = new Dictionary<Guid, ObjectCacheFile.Row>(rows.Count);
            foreach (var row in rows)
            {
                if (row.Snapshot is not { } snapshot || IsPassing(snapshot))
                {
                    continue;
                }

                if (row.Seen == 0)
                {
                    // Written before days were recorded: a week to be seen again
                    row.Seen = today - KeptDays + SeenRefreshDays;
                }

                // Rows are written in the order they came, so of two equals the later one is newer
                if (today - row.Seen <= KeptDays && (newest.TryGetValue(snapshot.Id, out var other) == false || other.Seen <= row.Seen))
                {
                    newest[snapshot.Id] = row;
                }
            }

            IEnumerable<ObjectCacheFile.Row> kept = newest.Values;
            if (newest.Count > MostRows)
            {
                kept = newest.Values.OrderByDescending(static row => row.Seen).Take(MostRows);
            }

            var usable = kept.ToList();
            var localIds = new HashSet<uint>(usable.Select(static row => row.LocalId));
            int before;
            do
            {
                // Taking out a parent can leave another row without one
                before = usable.Count;
                usable.RemoveAll(row =>
                {
                    var parent = row.Snapshot!.ParentLocalId;
                    var isOrphan = parent != 0 && localIds.Contains(parent) == false && isStored(parent) == false;
                    if (isOrphan)
                    {
                        localIds.Remove(row.LocalId);
                    }

                    return isOrphan;
                });
            }
            while (usable.Count != before);
            return usable;
        }

        /// <summary>Rows of the file join the region unless this session already stored or removed them.</summary>
        private void MergeLocked(RegionCache region, ulong regionHandle, ObjectCacheFile cached)
        {
            region.CacheId = cached.CacheId;
            // Before the merge every row is one this session stored, with its object
            var alreadyStored = region.Rows.Values.Where(static row => row.Snapshot is not null).Select(static row => row.Snapshot!.Id).ToHashSet();
            foreach (var row in SelectUsable(cached.Objects, Today(), region.Rows.ContainsKey))
            {
                if (row.Snapshot is { } snapshot
                    && row.LocalId != 0
                    && row.Crc != 0
                    && snapshot.Id != Guid.Empty
                    && snapshot.LocalId == row.LocalId
                    && snapshot.RegionHandle == regionHandle
                    && alreadyStored.Contains(snapshot.Id) == false
                    && region.WasTouchedLocked(row.LocalId) == false)
                {
                    region.Rows[row.LocalId] = new CacheRowState(row.Crc, snapshot, row.Seen);
                }
            }

            foreach (var entry in cached.MaterialOverrides ?? [])
            {
                if (entry.LocalId != 0
                    && region.Rows.ContainsKey(entry.LocalId)
                    && entry.Message is { Length: > 0 } message
                    && region.WasTouchedLocked(entry.LocalId) == false
                    && region.WasOverrideTouchedLocked(entry.LocalId) == false)
                {
                    region.MaterialOverrides[entry.LocalId] = message;
                }
            }
        }

        /// <summary>The region's file, or null when there is none or it cannot be used. Takes no lock.</summary>
        private ObjectCacheFile? ReadFile(ulong regionHandle)
        {
            BeforeFileRead?.Invoke(regionHandle);
            try
            {
                var file = File.Exists(PathFor(regionHandle)) ? ReadFile(PathFor(regionHandle)) : ReadOldFile(OldPathFor(regionHandle));
                return file?.RegionHandle == regionHandle ? file : null;
            }
            catch (Exception exception) when (IsStorageFailure(exception) || exception is JsonException)
            {
                // A corrupt or unreadable file behaves like an empty cache; the next session can replace it.
                return null;
            }
        }

        private static ObjectCacheFile? ReadFile(string path)
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.SequentialScan);
            var length = RandomAccess.GetLength(file);
            if (length <= 0 || length > MaximumFileBytes)
            {
                return null;
            }

            var buffer = ArrayPool<byte>.Shared.Rent((int)length);
            try
            {
                var bytes = buffer.AsSpan(0, (int)length);
                for (var done = 0; done < bytes.Length;)
                {
                    var read = RandomAccess.Read(file, bytes[done..], done);
                    if (read <= 0)
                    {
                        return null;
                    }

                    done += read;
                }

                return ObjectCacheFile.Read(bytes);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private static ObjectCacheFile? ReadOldFile(string path)
        {
            var info = new FileInfo(path);
            if (info.Exists == false || info.Length <= 0 || info.Length > MaximumFileBytes)
            {
                return null;
            }

            using var file = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete,
                65536,
                FileOptions.SequentialScan);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            var cached = JsonSerializer.Deserialize<ObjectCacheFile>(gzip, s_oldSerializerOptions);
            return cached is { Version: OldFormatVersion, Objects: not null } ? cached : null;
        }

        private void WriteFile(ulong regionHandle, ObjectCacheFile file)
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
                    bufferSize: 0,
                    FileOptions.None))
                {
                    DiskRoom.ThrowIfPretendedFull();
                    file.Write(stream);
                }

                File.Move(temporary, path, overwrite: true);
                File.Delete(OldPathFor(regionHandle));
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

                DeleteAbandonedWrites();
                var directory = new DirectoryInfo(_directory);
                FileInfo[] files = [.. directory.EnumerateFiles("*" + Extension), .. directory.EnumerateFiles("*" + OldExtension)];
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

        /// <summary>A viewer that is ended while it writes leaves its temporary file; another one may be writing right now.</summary>
        private void DeleteAbandonedWrites()
        {
            foreach (var file in new DirectoryInfo(_directory).EnumerateFiles("*" + Extension + ".*.tmp"))
            {
                if (DateTime.UtcNow - file.LastWriteTimeUtc < s_abandonedAge)
                {
                    continue;
                }

                try
                {
                    file.Delete();
                }
                catch (Exception exception) when (IsStorageFailure(exception))
                {
                }
            }
        }

        private string PathFor(ulong regionHandle)
        {
            return Path.Combine(_directory, $"{regionHandle:X16}{Extension}");
        }

        private string OldPathFor(ulong regionHandle)
        {
            return Path.Combine(_directory, $"{regionHandle:X16}{OldExtension}");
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

            /// <summary>Rows that are newer than the file, or not in it yet. They keep their objects.</summary>
            public HashSet<uint> Unsaved { get; } = [];

            /// <summary>Nothing more to take: every row but the <see cref="Unsaved"/> ones has given up its object.</summary>
            public bool IsSlim { get; set; }

            /// <summary>Some rows are without their object, so the region cannot be written as it is.</summary>
            public bool HasBareRows { get; set; }

            /// <summary>Flushes that have read the file for their write and not yet taken the rows.</summary>
            public int WritePins { get; set; }

            /// <summary>When a row was last asked for, or the file was read.</summary>
            public long NeededAt { get; set; } = System.Diagnostics.Stopwatch.GetTimestamp();

            /// <summary>The latest raw GLTF override message per local id (generic extras).</summary>
            public Dictionary<uint, byte[]> MaterialOverrides { get; } = [];

            /// <summary>The RegionHandshake CacheID the rows belong to.</summary>
            public Guid CacheId { get; set; }

            /// <summary>A caller has taken on reading the file.</summary>
            public bool LoadStarted { get; set; }

            /// <summary>The file's rows are merged in (or there was no usable file).</summary>
            public bool Loaded { get; set; }

            /// <summary>When the circuit to the region closed, unless the region was used since.</summary>
            public long? ReleasedAt { get; set; }

            /// <summary>Its rows are on their way to the file; a failed write needs them again.</summary>
            public bool IsWriting { get; set; }

            /// <summary>Set when the read has finished, for callers that found it under way.</summary>
            public ManualResetEventSlim LoadDone { get; } = new(false);

            // Local ids stored or removed (rows, overrides) before the file was merged; the file's copy is older.
            private HashSet<uint>? _touched;
            private HashSet<uint>? _overridesTouched;

            /// <summary>Records a row change made before the merge. True when it was recorded (still loading).</summary>
            public bool NoteTouchedLocked(uint localId)
            {
                return Loaded == false && (_touched ??= []).Add(localId);
            }

            public bool NoteOverrideTouchedLocked(uint localId)
            {
                return Loaded == false && (_overridesTouched ??= []).Add(localId);
            }

            public bool WasTouchedLocked(uint localId)
            {
                return _touched?.Contains(localId) == true;
            }

            public bool WasOverrideTouchedLocked(uint localId)
            {
                return _overridesTouched?.Contains(localId) == true;
            }

            public void ReleaseLoadNotesLocked()
            {
                _touched = null;
                _overridesTouched = null;
            }
        }

        /// <summary>
        /// <paramref name="Seen"/>: the day a simulator last sent or confirmed this row. No <paramref name="Snapshot"/>: the
        /// object is in the file only (<see cref="KeepsIndexOnly"/>).
        /// </summary>
        private readonly record struct CacheRowState(uint Crc, WorldObjectSnapshot? Snapshot, int Seen);
    }
}
