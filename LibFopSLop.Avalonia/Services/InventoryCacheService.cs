using System.Diagnostics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    public sealed record InventorySyncProgress(int Completed, int Total, int Fetched, int Errors, int Items);

    /// <summary>
    /// Persistent per-account inventory cache. Folder contents are considered current only when the
    /// cached category version matches the login skeleton version, mirroring the viewer's inventory
    /// cache merge (llinventorymodel.cpp:2939-2990).
    /// </summary>
    public sealed class InventoryCacheService
    {
        private const int CacheSchemaVersion = 1;
        private const int SyncConcurrency = 4;
        private static readonly JsonSerializerOptions s_jsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false,
        };

        private readonly string _directory;
        private readonly object _gate = new();
        private readonly SemaphoreSlim _saveGate = new(1, 1);
        private readonly Dictionary<Guid, InventoryCachedFolder> _folders = [];
        private readonly Dictionary<Guid, InventoryItem> _itemsById = [];
        private Guid _agentId;
        private Guid _loadedAgentId;
        private int _storesSinceSave;

        public InventoryCacheService(string directory)
        {
            _directory = directory;
        }

        public event EventHandler<Guid>? FolderUpdated;

        /// <summary>Raised after a full sync finishes or is cancelled, so open inventory views can apply the cache.</summary>
        public event EventHandler? SyncCompleted;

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
                    _folders.Clear();
                    _itemsById.Clear();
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
                if (_folders.TryGetValue(folderId, out var folder) == false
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
                return _itemsById.TryGetValue(itemId, out item!);
            }
        }

        /// <summary>Adds a resolved link target to the item index without fetching its folder.</summary>
        public void RememberItem(InventoryItem item)
        {
            lock (_gate)
            {
                _itemsById[item.Id] = item;
            }
        }

        public void Store(InventoryContents contents)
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
                _folders[contents.Folder.Id] = updatedFolder;
                foreach (var item in contents.Items)
                {
                    _itemsById[item.Id] = item;
                }

                foreach (var link in contents.Links)
                {
                    if (link.Item is { } target)
                    {
                        _itemsById[target.Id] = target;
                    }
                }
            }

            FolderUpdated?.Invoke(this, contents.Folder.Id);
            if (Interlocked.Increment(ref _storesSinceSave) >= 10)
            {
                Interlocked.Exchange(ref _storesSinceSave, 0);
                _ = SaveAsync(CancellationToken.None);
            }
        }

        /// <summary>
        /// Fetches every personal folder whose skeleton version differs from the cache. Cached
        /// folders and their children are skipped when current, so repeat logins only fetch deltas.
        /// </summary>
        public async Task SyncAllAsync(
            SecondLifeClient client,
            Guid agentId,
            CancellationToken token,
            IProgress<InventorySyncProgress>? progress = null)
        {
            await EnsureLoadedAsync(agentId, token).ConfigureAwait(false);
            var skeleton = client.Inventory.GetSkeleton(InventorySource.Personal);
            if (skeleton is null)
            {
                return;
            }

            var folders = skeleton.Folders
                .Where(folder => folder.Id != Guid.Empty)
                .ToArray();
            var total = folders.Length;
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
                    async (folder, ct) =>
                    {
                        if (IsCurrent(folder) == false)
                        {
                            try
                            {
                                var contents = await client.Inventory
                                    .FetchFolderAsync(folder.Id, InventorySource.Personal, ct)
                                    .ConfigureAwait(false);
                                Store(contents);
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
                                Debug.WriteLine($"Inventory cache could not fetch {folder.Name}: {exception}");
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
                await SaveAsync(CancellationToken.None).ConfigureAwait(false);
                SyncCompleted?.Invoke(this, EventArgs.Empty);
            }
        }

        private bool IsCurrent(InventoryFolder folder)
        {
            if (folder.Version is not { } version)
            {
                return false;
            }

            lock (_gate)
            {
                return _folders.TryGetValue(folder.Id, out var cached)
                    && cached.Version == version;
            }
        }

        public async Task SaveAsync(CancellationToken token)
        {
            await _saveGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                InventoryCacheDocument document;
                lock (_gate)
                {
                    if (_agentId == Guid.Empty)
                    {
                        return;
                    }

                    document = new InventoryCacheDocument
                    {
                        SchemaVersion = CacheSchemaVersion,
                        AgentId = _agentId,
                        Folders = _folders.ToDictionary(entry => entry.Key, entry => entry.Value),
                    };
                }

                Directory.CreateDirectory(_directory);
                var path = CachePath(document.AgentId);
                var temp = path + ".tmp";
                var json = JsonSerializer.Serialize(document, s_jsonOptions);
                await File.WriteAllTextAsync(temp, json, token).ConfigureAwait(false);
                File.Move(temp, path, overwrite: true);
                Interlocked.Exchange(ref _storesSinceSave, 0);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Could not save inventory cache: {exception}");
            }
            finally
            {
                _saveGate.Release();
            }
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
                    || document.SchemaVersion != CacheSchemaVersion
                    || document.AgentId != agentId)
                {
                    return;
                }

                lock (_gate)
                {
                    _folders.Clear();
                    _itemsById.Clear();
                    foreach (var (folderId, folder) in document.Folders)
                    {
                        _folders[folderId] = folder;
                        foreach (var item in folder.Items)
                        {
                            var decoded = ToInventoryItem(item);
                            _itemsById[decoded.Id] = decoded;
                        }

                        foreach (var link in folder.Links)
                        {
                            if (link.Item is { } target)
                            {
                                var decoded = ToInventoryItem(target);
                                _itemsById[decoded.Id] = decoded;
                            }
                        }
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

        private sealed class InventoryCacheDocument
        {
            public int SchemaVersion { get; set; }
            public Guid AgentId { get; set; }
            public Dictionary<Guid, InventoryCachedFolder> Folders { get; set; } = [];
        }

        private sealed class InventoryCachedFolder
        {
            public int? Version { get; set; }
            public List<InventoryCachedItem> Items { get; set; } = [];
            public List<InventoryCachedLink> Links { get; set; } = [];
        }

        private sealed class InventoryCachedItem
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

        private sealed class InventoryCachedLink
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
