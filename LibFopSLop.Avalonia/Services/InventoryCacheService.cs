using System.Diagnostics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    public sealed record InventorySyncProgress(int Completed, int Total, int Fetched, int Errors, int Items);

    /// <summary>
    /// Persistent per-account inventory cache for personal and Library inventory. Folder contents are
    /// considered current only when the cached category version matches the login skeleton version,
    /// mirroring the viewer's inventory cache merge (llinventorymodel.cpp:2939-2990).
    /// </summary>
    public sealed class InventoryCacheService : IDisposable
    {
        private const int CacheSchemaVersion = 3;
        private const int SyncConcurrency = 4;
        private const int SaveBufferSize = 64 * 1024;
        private static readonly TimeSpan s_defaultQuietPeriod = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan s_defaultMaximumDelay = TimeSpan.FromSeconds(30);
        private static readonly JsonSerializerOptions s_jsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false,
        };

        private string _directory;
        private readonly object _gate = new();
        private readonly SemaphoreSlim _saveGate = new(1, 1);
        private readonly Dictionary<Guid, InventoryCachedFolder> _personalFolders = [];
        private readonly Dictionary<Guid, InventoryCachedFolder> _libraryFolders = [];
        private readonly Dictionary<Guid, InventoryItem> _personalItemsById = [];
        private readonly Dictionary<Guid, InventoryItem> _libraryItemsById = [];
        private readonly TimeSpan _quietPeriod;
        private readonly TimeSpan _maximumDelay;
        private Guid _agentId;
        private Guid _loadedAgentId;

        // Debounced persistence state, guarded by _gate. A burst of folder stores is written once
        // after a quiet period, and at least every _maximumDelay while stores keep arriving.
        private Timer? _saveTimer;
        private bool _saveTimerArmed;
        private bool _dirty;
        private long _dirtySinceTimestamp;
        private long _lastChangeTimestamp;
        private bool _disposed;
        private int _completedSaves;

        public InventoryCacheService(string directory)
            : this(directory, s_defaultQuietPeriod, s_defaultMaximumDelay)
        {
        }

        internal InventoryCacheService(string directory, TimeSpan quietPeriod, TimeSpan maximumDelay)
        {
            _directory = directory;
            _quietPeriod = quietPeriod;
            _maximumDelay = maximumDelay < quietPeriod ? quietPeriod : maximumDelay;
        }

        /// <summary>Number of cache files written so far; lets tests observe save coalescing.</summary>
        internal int CompletedSaveCount => Volatile.Read(ref _completedSaves);

        /// <summary>True while stores are waiting for a debounced save.</summary>
        public bool HasUnsavedChanges
        {
            get
            {
                lock (_gate)
                {
                    return _dirty;
                }
            }
        }

        public event EventHandler<Guid>? FolderUpdated;

        private int _syncs;

        /// <summary>Raised after a full sync finishes or is cancelled, so open inventory views can apply the cache.</summary>
        public event EventHandler? SyncCompleted;

        /// <summary>Whether every changed folder is being read, as after signing in.</summary>
        public bool IsSyncing => Volatile.Read(ref _syncs) > 0;

        /// <summary>The last full-sync counters; <see cref="InventorySyncProgress.Fetched"/> is zero on a clean delta run.</summary>
        public InventorySyncProgress? LastSyncProgress { get; private set; }

        /// <summary>Switches this service to the account directory before the first login-time load.</summary>
        public void ConfigureAccount(string accountName)
        {
            var directory = ViewerPaths.CacheDirectory(accountName);
            lock (_gate)
            {
                if (string.Equals(_directory, directory, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            // Saves are debounced, so the previous account may still have unsaved folders; write them to the
            // previous account's file before switching (every await inside uses ConfigureAwait(false)).
            FlushAsync(CancellationToken.None).GetAwaiter().GetResult();
            lock (_gate)
            {
                if (string.Equals(_directory, directory, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _directory = directory;
                _agentId = Guid.Empty;
                _loadedAgentId = Guid.Empty;
                _dirty = false;
                _personalFolders.Clear();
                _libraryFolders.Clear();
                _personalItemsById.Clear();
                _libraryItemsById.Clear();
            }
        }

        public async Task EnsureLoadedAsync(Guid agentId, CancellationToken token)
        {
            if (agentId == Guid.Empty)
            {
                return;
            }

            lock (_gate)
            {
                if (_loadedAgentId == agentId)
                {
                    return;
                }
            }

            // Write the previous agent's debounced changes before its folders are cleared below.
            await FlushAsync(token).ConfigureAwait(false);
            await _saveGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                lock (_gate)
                {
                    if (_loadedAgentId == agentId)
                    {
                        return;
                    }

                    _agentId = agentId;
                    _dirty = false;
                    _personalFolders.Clear();
                    _libraryFolders.Clear();
                    _personalItemsById.Clear();
                    _libraryItemsById.Clear();
                }

                await LoadFileAsync(agentId, token).ConfigureAwait(false);
                lock (_gate)
                {
                    _loadedAgentId = agentId;
                }
            }
            finally
            {
                _saveGate.Release();
            }
        }

        public bool TryGetCachedFolder(
            Guid folderId,
            InventorySource source,
            int? expectedVersion,
            out IReadOnlyList<InventoryItem> items,
            out IReadOnlyList<InventoryLink> links)
        {
            items = [];
            links = [];
            if (expectedVersion is null)
            {
                return false;
            }

            lock (_gate)
            {
                var folders = FoldersFor(source);
                if (folders.TryGetValue(folderId, out var folder) == false
                    || folder.Version != expectedVersion)
                {
                    return false;
                }

                items = folder.Items.Select(ToInventoryItem).ToArray();
                links = folder.Links.Select(ToInventoryLink).ToArray();
                return true;
            }
        }

        public bool TryGetItem(Guid itemId, out InventoryItem item)
        {
            lock (_gate)
            {
                return _personalItemsById.TryGetValue(itemId, out item!)
                    || _libraryItemsById.TryGetValue(itemId, out item!);
            }
        }

        public bool TryGetItem(InventorySource source, Guid itemId, out InventoryItem item)
        {
            lock (_gate)
            {
                return ItemsFor(source).TryGetValue(itemId, out item!);
            }
        }

        /// <summary>A snapshot of the cached items of one source that match <paramref name="predicate"/> (runs under the lock).</summary>
        public IReadOnlyList<InventoryItem> FindItems(InventorySource source, Func<InventoryItem, bool> predicate)
        {
            lock (_gate)
            {
                var results = new List<InventoryItem>();
                foreach (var item in ItemsFor(source).Values)
                {
                    if (predicate(item))
                    {
                        results.Add(item);
                    }
                }

                return results;
            }
        }

        /// <summary>The matching items of one folder as it was last read, current or not; null for a folder that never was.</summary>
        public IReadOnlyList<InventoryItem>? FindFolderItems(Guid folderId, InventorySource source, Func<InventoryItem, bool> predicate)
        {
            lock (_gate)
            {
                if (FoldersFor(source).TryGetValue(folderId, out var folder) == false)
                {
                    return null;
                }

                // The index holds these items decoded already
                var itemsById = ItemsFor(source);
                List<InventoryItem>? results = null;
                foreach (var row in folder.Items)
                {
                    if (itemsById.TryGetValue(row.Id, out var item) && item.ParentId == folderId && predicate(item))
                    {
                        (results ??= []).Add(item);
                    }
                }

                return results ?? (IReadOnlyList<InventoryItem>)[];
            }
        }

        /// <summary>The links of one folder as it was last read, current or not; null for a folder that never was.</summary>
        public IReadOnlyList<InventoryLink>? FindFolderLinks(Guid folderId, InventorySource source)
        {
            lock (_gate)
            {
                return FoldersFor(source).TryGetValue(folderId, out var folder) ? folder.Links.Select(ToInventoryLink).ToArray() : null;
            }
        }

        /// <summary>Finds an inventory item that owns an asset UUID, which enables the UDP sound fallback.</summary>
        public bool TryGetItemByAssetId(Guid assetId, out InventoryItem item, out InventorySource source)
        {
            lock (_gate)
            {
                foreach (var entry in _personalItemsById.Values)
                {
                    if (entry.AssetId == assetId)
                    {
                        item = entry;
                        source = InventorySource.Personal;
                        return true;
                    }
                }

                foreach (var entry in _libraryItemsById.Values)
                {
                    if (entry.AssetId == assetId)
                    {
                        item = entry;
                        source = InventorySource.Library;
                        return true;
                    }
                }
            }

            item = null!;
            source = InventorySource.Personal;
            return false;
        }

        /// <summary>
        /// Finds cached link rows that point at a target, regardless of whether the cached folder
        /// version still matches. Used by the Find All Links inventory filter.
        /// </summary>
        public IReadOnlyList<InventoryLink> FindLinksTo(Guid targetId, bool isFolderLink, InventorySource source)
        {
            lock (_gate)
            {
                var results = new List<InventoryLink>();
                foreach (var folder in FoldersFor(source).Values)
                {
                    foreach (var link in folder.Links)
                    {
                        if (link.TargetId == targetId && link.IsFolderLink == isFolderLink)
                        {
                            results.Add(ToInventoryLink(link));
                        }
                    }
                }

                return results;
            }
        }

        /// <summary>
        /// Marks folders as changed since they were read, so the next look at one fetches it again (also at the next login). What was
        /// read stays searchable until then.
        /// </summary>
        public void MarkOutdated(IEnumerable<Guid> folderIds)
        {
            lock (_gate)
            {
                var changed = false;
                foreach (var folderId in folderIds)
                {
                    if (_personalFolders.TryGetValue(folderId, out var folder) && folder.Version is not null)
                    {
                        folder.Version = null;
                        changed = true;
                    }
                }

                if (changed)
                {
                    MarkDirtyLocked();
                }
            }
        }

        /// <summary>Whether a folder was never read, or was changed since.</summary>
        public bool IsOutdated(Guid folderId, InventorySource source)
        {
            lock (_gate)
            {
                return FoldersFor(source).TryGetValue(folderId, out var folder) == false || folder.Version is null;
            }
        }

        /// <summary>Whether a personal folder was read at this version.</summary>
        public bool HasVersion(Guid folderId, int version)
        {
            lock (_gate)
            {
                return _personalFolders.TryGetValue(folderId, out var folder) && folder.Version == version;
            }
        }

        /// <summary>Drops a personal item that is gone. Returns the folder it was in, or an empty id when it was not known.</summary>
        public Guid ForgetItem(Guid itemId)
        {
            lock (_gate)
            {
                if (_personalItemsById.Remove(itemId, out var item) == false)
                {
                    return Guid.Empty;
                }

                TakeFromFolderLocked(item.ParentId, itemId, InventorySource.Personal);
                return item.ParentId;
            }
        }

        // Search goes through a folder's own list while the window has not opened it, so an item that left must leave that as well
        private void TakeFromFolderLocked(Guid folderId, Guid itemId, InventorySource source)
        {
            if (FoldersFor(source).TryGetValue(folderId, out var folder) && folder.Items.RemoveAll(existing => existing.Id == itemId) > 0)
            {
                MarkDirtyLocked();
            }
        }

        /// <summary>Adds a resolved link target to the item index without fetching its folder.</summary>
        public void RememberItem(InventoryItem item, InventorySource source = InventorySource.Personal)
        {
            lock (_gate)
            {
                ItemsFor(source)[item.Id] = item;
            }
        }

        /// <summary>
        /// Adds a just-created item to the item index and to its folder's cached contents, so the new
        /// row survives a cache-first folder reload before the server bumps the folder version.
        /// </summary>
        public void RememberItemInFolder(Guid folderId, InventoryItem item, InventorySource source)
        {
            lock (_gate)
            {
                if (ItemsFor(source).TryGetValue(item.Id, out var known) && known.ParentId != folderId)
                {
                    TakeFromFolderLocked(known.ParentId, item.Id, source);
                }

                ItemsFor(source)[item.Id] = item;
                if (FoldersFor(source).TryGetValue(folderId, out var folder))
                {
                    folder.Items.RemoveAll(existing => existing.Id == item.Id);
                    folder.Items.Add(ToCachedItem(item));
                    MarkDirtyLocked();
                }
            }
        }

        public void Store(InventoryContents contents, InventorySource source)
        {
            ArgumentNullException.ThrowIfNull(contents);
            var updatedFolder = new InventoryCachedFolder
            {
                Version = contents.Folder.Version,
                Items = contents.Items.Select(ToCachedItem).ToList(),
                Links = contents.Links.Select(ToCachedLink).ToList(),
            };

            lock (_gate)
            {
                var itemsById = ItemsFor(source);
                if (FoldersFor(source).TryGetValue(contents.Folder.Id, out var previous))
                {
                    DropItemsLocked(itemsById, contents.Folder.Id, previous, contents.Items.Select(static item => item.Id).ToHashSet());
                }

                FoldersFor(source)[contents.Folder.Id] = updatedFolder;
                foreach (var item in contents.Items)
                {
                    itemsById[item.Id] = item;
                }

                foreach (var link in contents.Links)
                {
                    if (link.Item is { } target)
                    {
                        itemsById[target.Id] = target;
                    }
                }

                MarkDirtyLocked();
            }

            FolderUpdated?.Invoke(this, contents.Folder.Id);
        }

        /// <summary>Forgets a folder's items that are gone from it. One that was moved belongs to its new folder already.</summary>
        private static void DropItemsLocked(Dictionary<Guid, InventoryItem> itemsById, Guid folderId, InventoryCachedFolder folder, HashSet<Guid> kept)
        {
            foreach (var row in folder.Items)
            {
                if (kept.Contains(row.Id) == false && itemsById.TryGetValue(row.Id, out var item) && item.ParentId == folderId)
                {
                    itemsById.Remove(row.Id);
                }
            }
        }

        /// <summary>Forgets the folders the inventory no longer has, with their items. Returns how many there were.</summary>
        internal int DropMissingFolders(IReadOnlySet<Guid> existing, InventorySource source)
        {
            lock (_gate)
            {
                var folders = FoldersFor(source);
                var gone = folders.Keys.Where(id => existing.Contains(id) == false).ToArray();
                foreach (var folderId in gone)
                {
                    DropItemsLocked(ItemsFor(source), folderId, folders[folderId], []);
                    folders.Remove(folderId);
                }

                if (gone.Length > 0)
                {
                    MarkDirtyLocked();
                }

                return gone.Length;
            }
        }

        /// <summary>Writes pending changes now, if any stores have not been saved yet, and waits for a save that is still writing.</summary>
        public async Task FlushAsync(CancellationToken token)
        {
            // A save counts as clean once it has its snapshot; the process must not end before the file is there
            await _saveGate.WaitAsync(token).ConfigureAwait(false);
            _saveGate.Release();
            lock (_gate)
            {
                if (_dirty == false)
                {
                    return;
                }
            }

            await SaveAsync(token).ConfigureAwait(false);
        }

        /// <summary>Stops the debounce timer and writes any pending changes before shutdown.</summary>
        public void Dispose()
        {
            Timer? timer;
            lock (_gate)
            {
                if (_disposed == true)
                {
                    return;
                }

                _disposed = true;
                _saveTimerArmed = false;
                timer = _saveTimer;
                _saveTimer = null;
            }

            timer?.Dispose();
            try
            {
                // SaveAsync never captures a synchronization context, so blocking here cannot deadlock.
                FlushAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Could not flush inventory cache: {exception}");
            }
        }

        private void MarkDirtyLocked()
        {
            var now = Stopwatch.GetTimestamp();
            if (_dirty == false)
            {
                _dirty = true;
                _dirtySinceTimestamp = now;
            }

            _lastChangeTimestamp = now;
            if (_saveTimerArmed == true || _disposed == true)
            {
                return;
            }

            _saveTimer ??= new Timer(OnSaveTimer, null, Timeout.Infinite, Timeout.Infinite);
            _saveTimerArmed = true;
            _saveTimer.Change(_quietPeriod, Timeout.InfiniteTimeSpan);
        }

        private void OnSaveTimer(object? state)
        {
            lock (_gate)
            {
                _saveTimerArmed = false;
                if (_dirty == false || _disposed == true || _saveTimer is null)
                {
                    return;
                }

                var now = Stopwatch.GetTimestamp();
                var quietRemaining = _quietPeriod - Stopwatch.GetElapsedTime(_lastChangeTimestamp, now);
                var deadlineRemaining = _maximumDelay - Stopwatch.GetElapsedTime(_dirtySinceTimestamp, now);
                var wait = quietRemaining < deadlineRemaining ? quietRemaining : deadlineRemaining;
                if (wait > TimeSpan.Zero)
                {
                    _saveTimerArmed = true;
                    _saveTimer.Change(wait, Timeout.InfiniteTimeSpan);
                    return;
                }
            }

            _ = SaveAsync(CancellationToken.None);
        }

        /// <summary>
        /// Fetches every personal and Library folder whose skeleton version differs from the cache.
        /// Cached folders are skipped when current, so repeat logins only fetch deltas.
        /// </summary>
        public async Task SyncAllAsync(
            SecondLifeClient client,
            Guid agentId,
            CancellationToken token,
            IProgress<InventorySyncProgress>? progress = null)
        {
            Interlocked.Increment(ref _syncs);
            try
            {
                await SyncAllCoreAsync(client, agentId, token, progress).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _syncs);
                SyncCompleted?.Invoke(this, EventArgs.Empty);
            }
        }

        private async Task SyncAllCoreAsync(SecondLifeClient client, Guid agentId, CancellationToken token, IProgress<InventorySyncProgress>? progress)
        {
            await EnsureLoadedAsync(agentId, token).ConfigureAwait(false);
            var folders = new List<(InventoryFolder Folder, InventorySource Source)>();
            AddSkeletonFolders(client, InventorySource.Personal, folders);
            AddSkeletonFolders(client, InventorySource.Library, folders);
            var personal = folders.Where(static entry => entry.Source == InventorySource.Personal).Select(static entry => entry.Folder.Id).ToHashSet();
            if (personal.Count > 0)
            {
                DropMissingFolders(personal, InventorySource.Personal);
            }

            var total = folders.Count;
            var completed = 0;
            var fetched = 0;
            var errors = 0;
            var itemCount = 0;
            progress?.Report(new InventorySyncProgress(0, total, 0, 0, 0));

            try
            {
                await Parallel.ForEachAsync(
                    folders,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = SyncConcurrency,
                        CancellationToken = token,
                    },
                    async (entry, ct) =>
                    {
                        if (IsCurrent(entry.Folder, entry.Source) == false)
                        {
                            try
                            {
                                var contents = await client.Inventory
                                    .FetchFolderAsync(entry.Folder.Id, entry.Source, ct)
                                    .ConfigureAwait(false);
                                Store(contents, entry.Source);
                                Interlocked.Increment(ref fetched);
                                Interlocked.Add(ref itemCount, contents.Items.Count + contents.Links.Count);
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception exception)
                            {
                                Interlocked.Increment(ref errors);
                                Debug.WriteLine($"Inventory cache could not fetch {entry.Source} {entry.Folder.Name}: {exception}");
                            }
                        }

                        var done = Interlocked.Increment(ref completed);
                        progress?.Report(new InventorySyncProgress(
                            done,
                            total,
                            Volatile.Read(ref fetched),
                            Volatile.Read(ref errors),
                            Volatile.Read(ref itemCount)));
                    }).ConfigureAwait(false);
            }
            finally
            {
                LastSyncProgress = new InventorySyncProgress(
                    Volatile.Read(ref completed),
                    total,
                    Volatile.Read(ref fetched),
                    Volatile.Read(ref errors),
                    Volatile.Read(ref itemCount));
                await SaveAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static void AddSkeletonFolders(
            SecondLifeClient client,
            InventorySource source,
            List<(InventoryFolder Folder, InventorySource Source)> folders)
        {
            try
            {
                var skeleton = client.Inventory.GetSkeleton(source);
                if (skeleton is null)
                {
                    return;
                }

                folders.AddRange(skeleton.Folders
                    .Where(folder => folder.Id != Guid.Empty)
                    .Select(folder => (folder, source)));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The Library API is optional on some grids and may not be granted.
                Debug.WriteLine($"Inventory cache could not read the {source} skeleton: {exception}");
            }
        }

        /// <summary>True when the cached copy of the folder matches the folder version given.</summary>
        public bool IsCurrent(InventoryFolder folder, InventorySource source)
        {
            if (folder.Version is not { } version)
            {
                return false;
            }

            lock (_gate)
            {
                return FoldersFor(source).TryGetValue(folder.Id, out var cached)
                    && cached.Version == version;
            }
        }

        public async Task SaveAsync(CancellationToken token)
        {
            await _saveGate.WaitAsync(token).ConfigureAwait(false);
            InventoryCacheDocument? document = null;
            try
            {
                string path;
                lock (_gate)
                {
                    document = CaptureSnapshotLocked();
                    _dirty = false;
                    if (document is null)
                    {
                        return;
                    }

                    path = CachePath(document.AgentId);
                }

                // The snapshot owns copies of every folder list, so serialisation runs outside the
                // lock while stores continue, and streams straight to disk instead of building one
                // multi-megabyte string.
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + ".tmp";
                var stream = new FileStream(
                    temp,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    SaveBufferSize,
                    useAsync: true);
                await using (stream.ConfigureAwait(false))
                {
                    LibFopSLop.Client.DiskRoom.ThrowIfPretendedFull();
                    await JsonSerializer.SerializeAsync(stream, document, s_jsonOptions, token).ConfigureAwait(false);
                }

                File.Move(temp, path, overwrite: true);
                Interlocked.Increment(ref _completedSaves);
            }
            catch (OperationCanceledException)
            {
                MarkUnsavedAfterFailure(document);
                throw;
            }
            catch (Exception exception)
            {
                MarkUnsavedAfterFailure(document);
                Debug.WriteLine($"Could not save inventory cache: {exception}");
            }
            finally
            {
                _saveGate.Release();
            }
        }

        private void MarkUnsavedAfterFailure(InventoryCacheDocument? document)
        {
            if (document is null)
            {
                return;
            }

            lock (_gate)
            {
                // Keep the data pending for the next store, flush or dispose without arming a retry loop.
                if (_agentId == document.AgentId && _dirty == false)
                {
                    _dirty = true;
                    _dirtySinceTimestamp = Stopwatch.GetTimestamp();
                    _lastChangeTimestamp = _dirtySinceTimestamp;
                }
            }
        }

        /// <summary>Copies the persisted state under the lock; folder lists are copied so later stores cannot race serialisation.</summary>
        internal InventoryCacheDocument? CaptureSnapshot()
        {
            lock (_gate)
            {
                return CaptureSnapshotLocked();
            }
        }

        private InventoryCacheDocument? CaptureSnapshotLocked()
        {
            if (_agentId == Guid.Empty)
            {
                return null;
            }

            return new InventoryCacheDocument
            {
                SchemaVersion = CacheSchemaVersion,
                AgentId = _agentId,
                Folders = CopyFolders(_personalFolders),
                LibraryFolders = CopyFolders(_libraryFolders),
                LastSyncUtc = LastSyncProgress is null ? null : TrueTime.UtcNow,
                LastSyncCompleted = LastSyncProgress?.Completed,
                LastSyncTotal = LastSyncProgress?.Total,
                LastSyncFetched = LastSyncProgress?.Fetched,
                LastSyncErrors = LastSyncProgress?.Errors,
                LastSyncItems = LastSyncProgress?.Items,
            };
        }

        private static Dictionary<Guid, InventoryCachedFolder> CopyFolders(Dictionary<Guid, InventoryCachedFolder> source)
        {
            var copy = new Dictionary<Guid, InventoryCachedFolder>(source.Count);
            foreach (var (folderId, folder) in source)
            {
                copy[folderId] = new InventoryCachedFolder
                {
                    Version = folder.Version,
                    Items = new List<InventoryCachedItem>(folder.Items),
                    Links = new List<InventoryCachedLink>(folder.Links),
                };
            }

            return copy;
        }

        private async Task LoadFileAsync(Guid agentId, CancellationToken token)
        {
            var path = CachePath(agentId);
            if (File.Exists(path) == false)
            {
                return;
            }

            try
            {
                var json = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
                var document = JsonSerializer.Deserialize<InventoryCacheDocument>(json, s_jsonOptions);
                if (document is null
                    || document.SchemaVersion is < 1 or > CacheSchemaVersion
                    || document.AgentId != agentId)
                {
                    return;
                }

                lock (_gate)
                {
                    _personalFolders.Clear();
                    _libraryFolders.Clear();
                    _personalItemsById.Clear();
                    _libraryItemsById.Clear();
                    LoadFolders(document.Folders ?? [], _personalFolders, _personalItemsById);
                    LoadFolders(document.LibraryFolders ?? [], _libraryFolders, _libraryItemsById);
                    if (document.SchemaVersion < CacheSchemaVersion)
                    {
                        // Written without the items' dates: use what is here, but read every folder again
                        foreach (var folder in _personalFolders.Values.Concat(_libraryFolders.Values))
                        {
                            folder.Version = null;
                        }
                    }

                    if (document.LastSyncCompleted is { } syncCompleted)
                    {
                        LastSyncProgress = new InventorySyncProgress(
                            syncCompleted,
                            document.LastSyncTotal ?? syncCompleted,
                            document.LastSyncFetched ?? 0,
                            document.LastSyncErrors ?? 0,
                            document.LastSyncItems ?? 0);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Could not read inventory cache: {exception}");
            }
        }

        private static void LoadFolders(
            Dictionary<Guid, InventoryCachedFolder> source,
            Dictionary<Guid, InventoryCachedFolder> destination,
            Dictionary<Guid, InventoryItem> itemsById)
        {
            foreach (var (folderId, folder) in source)
            {
                destination[folderId] = folder;
                foreach (var item in folder.Items)
                {
                    var decoded = ToInventoryItem(item);
                    itemsById[decoded.Id] = decoded;
                }

                foreach (var link in folder.Links)
                {
                    if (link.Item is { } target)
                    {
                        var decoded = ToInventoryItem(target);
                        itemsById[decoded.Id] = decoded;
                    }
                }
            }
        }

        private Dictionary<Guid, InventoryCachedFolder> FoldersFor(InventorySource source)
        {
            return source == InventorySource.Library ? _libraryFolders : _personalFolders;
        }

        private Dictionary<Guid, InventoryItem> ItemsFor(InventorySource source)
        {
            return source == InventorySource.Library ? _libraryItemsById : _personalItemsById;
        }

        private string CachePath(Guid agentId)
        {
            return Path.Combine(_directory, $"inventory-cache-{agentId:D}.json");
        }

        private static InventoryCachedItem ToCachedItem(InventoryItem item)
        {
            return new InventoryCachedItem
            {
                Id = item.Id,
                ParentId = item.ParentId,
                Name = item.Name,
                Description = item.Description,
                AssetType = item.AssetType,
                InventoryType = item.InventoryType,
                Flags = item.Flags,
                ThumbnailId = item.ThumbnailId,
                Favorite = item.Favorite,
                AssetId = item.AssetId,
                CreatedAt = item.CreatedAt,
                CreatorId = item.CreatorId,
                OwnerId = item.OwnerId,
                GroupId = item.GroupId,
                BaseMask = item.BaseMask,
                OwnerMask = item.OwnerMask,
                GroupMask = item.GroupMask,
                EveryoneMask = item.EveryoneMask,
                NextOwnerMask = item.NextOwnerMask,
                IsGroupOwned = item.IsGroupOwned,
            };
        }

        private static InventoryCachedLink ToCachedLink(InventoryLink link)
        {
            return new InventoryCachedLink
            {
                Id = link.Id,
                ParentId = link.ParentId,
                Name = link.Name,
                Description = link.Description,
                TargetId = link.TargetId,
                IsFolderLink = link.IsFolderLink,
                Item = link.Item is { } item ? ToCachedItem(item) : null,
            };
        }

        private static InventoryItem ToInventoryItem(InventoryCachedItem item)
        {
            return new InventoryItem(
                item.Id,
                item.ParentId,
                item.Name,
                item.Description,
                item.AssetType,
                item.InventoryType,
                item.Flags,
                item.ThumbnailId,
                item.Favorite)
            {
                AssetId = item.AssetId,
                CreatedAt = item.CreatedAt,
                CreatorId = item.CreatorId,
                OwnerId = item.OwnerId,
                GroupId = item.GroupId,
                BaseMask = item.BaseMask,
                OwnerMask = item.OwnerMask,
                GroupMask = item.GroupMask,
                EveryoneMask = item.EveryoneMask,
                NextOwnerMask = item.NextOwnerMask,
                IsGroupOwned = item.IsGroupOwned,
            };
        }

        private static InventoryLink ToInventoryLink(InventoryCachedLink link)
        {
            return new InventoryLink(
                link.Id,
                link.ParentId,
                link.Name,
                link.Description,
                link.TargetId,
                link.IsFolderLink,
                link.Item is { } item ? ToInventoryItem(item) : null,
                null);
        }

        internal sealed class InventoryCacheDocument
        {
            public int SchemaVersion { get; set; }
            public Guid AgentId { get; set; }
            public Dictionary<Guid, InventoryCachedFolder> Folders { get; set; } = [];
            public Dictionary<Guid, InventoryCachedFolder> LibraryFolders { get; set; } = [];
            public DateTimeOffset? LastSyncUtc { get; set; }
            public int? LastSyncCompleted { get; set; }
            public int? LastSyncTotal { get; set; }
            public int? LastSyncFetched { get; set; }
            public int? LastSyncErrors { get; set; }
            public int? LastSyncItems { get; set; }
        }

        internal sealed class InventoryCachedFolder
        {
            public int? Version { get; set; }
            public List<InventoryCachedItem> Items { get; set; } = [];
            public List<InventoryCachedLink> Links { get; set; } = [];
        }

        internal sealed class InventoryCachedItem
        {
            public Guid Id { get; set; }
            public Guid ParentId { get; set; }
            public string Name { get; set; } = string.Empty;
            public string Description { get; set; } = string.Empty;
            public int? AssetType { get; set; }
            public int? InventoryType { get; set; }
            public int? Flags { get; set; }
            public Guid? ThumbnailId { get; set; }
            public bool Favorite { get; set; }
            public Guid? AssetId { get; set; }
            public uint? CreatedAt { get; set; }
            public Guid? CreatorId { get; set; }
            public Guid? OwnerId { get; set; }
            public Guid? GroupId { get; set; }
            public uint? BaseMask { get; set; }
            public uint? OwnerMask { get; set; }
            public uint? GroupMask { get; set; }
            public uint? EveryoneMask { get; set; }
            public uint? NextOwnerMask { get; set; }
            public bool? IsGroupOwned { get; set; }
        }

        internal sealed class InventoryCachedLink
        {
            public Guid Id { get; set; }
            public Guid ParentId { get; set; }
            public string Name { get; set; } = string.Empty;
            public string Description { get; set; } = string.Empty;
            public Guid TargetId { get; set; }
            public bool IsFolderLink { get; set; }
            public InventoryCachedItem? Item { get; set; }
        }
    }
}
