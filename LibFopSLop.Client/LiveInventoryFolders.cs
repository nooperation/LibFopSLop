using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>
    /// The folder list of one inventory, kept current for the whole session. It starts as the login skeleton and follows folder
    /// fetches, this client's own changes and the notices of the grid, as LLInventoryModel's category map does.
    /// </summary>
    internal sealed class LiveInventoryFolders
    {
        // How long an answer that still names the old parent of a folder just moved is taken for one sent before the move.
        private const long MoveSettleMilliseconds = 10_000;
        private readonly object _gate = new();
        private readonly Dictionary<Guid, InventoryFolder> _folders = [];
        private readonly Dictionary<Guid, (Guid ParentId, long Until)> _recentMoves = [];
        private readonly Action? _changed;
        private InventorySkeleton? _snapshot;

        // Whether a list was handed out since the last call of _changed; one call covers every change until the next read.
        private bool _read = true;

        /// <param name="inventory">The folders the login answer listed.</param>
        /// <param name="changed">Called when a folder appeared, went away or got another name, place, picture or favourite flag.</param>
        public LiveInventoryFolders(LoginInventory inventory, Action? changed = null)
        {
            _changed = changed;
            RootId = inventory.RootId;
            foreach (var folder in inventory.Folders)
            {
                _folders[folder.Id] = new InventoryFolder(folder.Id, folder.ParentId, folder.Name, folder.PreferredType, folder.Version >= 0 ? folder.Version : null);
            }
        }

        public Guid RootId { get; }

        /// <summary>The folders as they are known now. The same object is returned until something changes.</summary>
        public InventorySkeleton Snapshot()
        {
            lock (_gate)
            {
                _read = true;
                return _snapshot ??= new InventorySkeleton(RootId, Array.AsReadOnly(_folders.Values.ToArray()));
            }
        }

        /// <summary>Takes over what a folder read reported about the folder and its child folders. An older answer changes nothing.</summary>
        public void Observe(InventoryContents contents)
        {
            lock (_gate)
            {
                PutLocked(contents.Folder);
                foreach (var folder in contents.Folders)
                {
                    PutLocked(folder);
                }
            }
        }

        public void Put(InventoryFolder folder)
        {
            lock (_gate)
            {
                PutLocked(folder);
            }
        }

        /// <summary>
        /// A folder row of a grid notice, which carries no version, picture or favourite flag. Its version is unknown until it is
        /// read again, and so is that of its parent when the row is new there.
        /// </summary>
        public void Notify(Guid id, Guid parentId, int preferredType, string name)
        {
            if (id == Guid.Empty)
            {
                return;
            }

            lock (_gate)
            {
                if (_folders.TryGetValue(id, out var known) == false)
                {
                    StoreLocked(new InventoryFolder(id, parentId, name, preferredType, null));
                    ForgetVersionLocked(parentId);
                    return;
                }

                if (known.ParentId != parentId)
                {
                    ForgetVersionLocked(known.ParentId);
                    ForgetVersionLocked(parentId);
                }

                StoreLocked(known with { ParentId = parentId, Name = name.Length > 0 ? name : known.Name, Version = null });
            }
        }

        /// <summary>This client put a folder under another one.</summary>
        public void Move(Guid id, Guid parentId)
        {
            lock (_gate)
            {
                if (_folders.TryGetValue(id, out var known) == false || known.ParentId == parentId || id == RootId)
                {
                    return;
                }

                ForgetVersionLocked(known.ParentId);
                ForgetVersionLocked(parentId);
                StoreLocked(known with { ParentId = parentId });
                _recentMoves[id] = (parentId, Environment.TickCount64 + MoveSettleMilliseconds);
            }
        }

        /// <summary>A picture uploaded for a folder is its picture at once; no folder answer follows.</summary>
        public void SetThumbnail(Guid id, Guid thumbnailId)
        {
            lock (_gate)
            {
                if (_folders.TryGetValue(id, out var known))
                {
                    StoreLocked(known with { ThumbnailId = thumbnailId });
                }
            }
        }

        /// <summary>The contents of a folder changed to an unknown version.</summary>
        public void ForgetVersion(Guid id)
        {
            lock (_gate)
            {
                ForgetVersionLocked(id);
            }
        }

        public void SetVersions(IReadOnlyDictionary<Guid, int> versions)
        {
            lock (_gate)
            {
                foreach (var (id, version) in versions)
                {
                    if (_folders.TryGetValue(id, out var known) && known.Version != version)
                    {
                        StoreLocked(known with { Version = version });
                    }
                }
            }
        }

        /// <summary>Forgets folders and everything below them; ids of items are ignored.</summary>
        public void Remove(IReadOnlyCollection<Guid> ids)
        {
            lock (_gate)
            {
                var gone = ids.Where(id => id != RootId && _folders.ContainsKey(id)).ToHashSet();
                if (gone.Count == 0)
                {
                    return;
                }

                var children = _folders.Values.ToLookup(static folder => folder.ParentId, static folder => folder.Id);
                var waiting = new Queue<Guid>(gone);
                while (waiting.TryDequeue(out var id))
                {
                    foreach (var child in children[id])
                    {
                        if (child != RootId && gone.Add(child))
                        {
                            waiting.Enqueue(child);
                        }
                    }
                }

                foreach (var id in gone)
                {
                    _folders.Remove(id);
                }

                _snapshot = null;
                AnnounceLocked();
            }
        }

        /// <summary>Whether a folder is <paramref name="ancestorId"/> itself or lies anywhere below it.</summary>
        public bool IsWithin(Guid folderId, Guid ancestorId)
        {
            lock (_gate)
            {
                var visited = new HashSet<Guid>();
                while (visited.Add(folderId) && _folders.TryGetValue(folderId, out var folder))
                {
                    if (folderId == ancestorId)
                    {
                        return true;
                    }

                    folderId = folder.ParentId;
                }

                return false;
            }
        }

        private void PutLocked(InventoryFolder folder)
        {
            if (folder.Id == Guid.Empty)
            {
                return;
            }

            if (_folders.TryGetValue(folder.Id, out var known) && known.Version is { } have && (folder.Version ?? have) < have)
            {
                return;
            }

            if (_recentMoves.TryGetValue(folder.Id, out var moved))
            {
                if (folder.ParentId == moved.ParentId || Environment.TickCount64 > moved.Until)
                {
                    _recentMoves.Remove(folder.Id);
                }
                else
                {
                    folder = folder with { ParentId = moved.ParentId };
                }
            }

            StoreLocked(folder);
        }

        private void ForgetVersionLocked(Guid id)
        {
            if (_folders.TryGetValue(id, out var known) && known.Version is not null)
            {
                StoreLocked(known with { Version = null });
            }
        }

        private void StoreLocked(InventoryFolder folder)
        {
            if (_folders.TryGetValue(folder.Id, out var known) && known == folder)
            {
                return;
            }

            _folders[folder.Id] = folder;
            _snapshot = null;
            if (known is null || known with { Version = folder.Version } != folder)
            {
                AnnounceLocked();
            }
        }

        private void AnnounceLocked()
        {
            if (_read)
            {
                _read = false;
                _changed?.Invoke();
            }
        }
    }
}
