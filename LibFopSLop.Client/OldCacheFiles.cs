using System.Collections.Concurrent;

namespace LibFopSLop.Client
{
    /// <summary>
    /// The files of a cache from the time when each entry was one, beside the <see cref="PackStore"/> that took their place. A
    /// file moves into the store when its entry is asked for. The rest counts against the store's limit and goes first, oldest
    /// first.
    /// </summary>
    public sealed class OldCacheFiles
    {
        /// <summary>The key of a file by its name; false for a file to leave alone, a key with an empty id for one to delete.</summary>
        public delegate bool NameReader(string name, out PackKey key);

        /// <summary>Puts a file's bytes into the store; false when the disk is full, and the file stays.</summary>
        public delegate bool Mover(PackKey key, byte[] contents);

        private readonly PackStore _store;
        private readonly string _directory;
        private readonly string _pattern;
        private readonly NameReader _readName;
        private readonly Mover _move;
        private readonly CacheFileKind _kind;
        private readonly Lock _listGate = new();
        private readonly Lock _trimGate = new();
        // Two parts of one entry are asked for at the same time: the second waits until the file has been moved
        private readonly Lock[] _moveGates = [.. Enumerable.Range(0, 16).Select(static _ => new Lock())];
        private readonly ConcurrentDictionary<PackKey, FileInfo> _files = new();
        private readonly Queue<PackKey> _byAge = new();
        private volatile bool _isListed;
        private long _bytes;

        public OldCacheFiles(PackStore store, string directory, string pattern, CacheFileKind kind, NameReader readName, Mover move)
        {
            _store = store;
            _directory = directory;
            _pattern = pattern;
            _kind = kind;
            _readName = readName;
            _move = move;
        }

        public bool IsListed => _isListed;

        public long Bytes
        {
            get
            {
                List();
                return Interlocked.Read(ref _bytes);
            }
        }

        public ICollection<PackKey> Keys
        {
            get
            {
                List();
                return _files.Keys;
            }
        }

        public bool Contains(PackKey key)
        {
            List();
            return _files.ContainsKey(key);
        }

        /// <summary>Lists the folder, once. Any use does it, so do it first where waiting is no trouble.</summary>
        public void List()
        {
            if (_isListed)
            {
                return;
            }

            lock (_listGate)
            {
                if (_isListed)
                {
                    return;
                }

                try
                {
                    if (Directory.Exists(_directory))
                    {
                        var abandoned = DateTime.UtcNow - TimeSpan.FromDays(1);
                        foreach (var file in new DirectoryInfo(_directory).EnumerateFiles("*.tmp"))
                        {
                            if (file.LastWriteTimeUtc < abandoned)
                            {
                                TryDelete(file.FullName);
                            }
                        }

                        foreach (var file in new DirectoryInfo(_directory).EnumerateFiles(_pattern).OrderBy(static file => file.LastWriteTimeUtc))
                        {
                            if (_readName(file.Name, out var key) == false)
                            {
                                continue;
                            }

                            if (key.Id == Guid.Empty)
                            {
                                TryDelete(file.FullName);
                            }
                            else if (_files.TryAdd(key, file))
                            {
                                _byAge.Enqueue(key);
                                _bytes += file.Length;
                            }
                        }
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }

                // Not trimmed yet: the limit the user chose may come later
                _isListed = true;
            }
        }

        /// <summary>Moves the entry's file into the store, if it has one.</summary>
        public void TakeOver(PackKey key)
        {
            List();
            if (_files.IsEmpty || _files.ContainsKey(key) == false)
            {
                return;
            }

            lock (_moveGates[(uint)key.GetHashCode() % (uint)_moveGates.Length])
            {
                if (_files.TryGetValue(key, out var file) == false)
                {
                    return;
                }

                try
                {
                    if (_move(key, ReadWhole(file.FullName)))
                    {
                        TryDelete(file.FullName);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }

                Forget(key);
            }
        }

        public void Remove(PackKey key)
        {
            List();
            if (Forget(key) is { } file)
            {
                TryDelete(file.FullName);
            }
        }

        /// <summary>Deletes all of them and returns the bytes freed.</summary>
        public long Clear()
        {
            List();
            long freed = 0;
            foreach (var key in _files.Keys)
            {
                if (Forget(key) is { } file && TryDelete(file.FullName))
                {
                    freed += file.Length;
                }
            }

            return freed;
        }

        /// <summary>Call after a write: deletes the oldest files until they fit beside the store.</summary>
        public void Trim()
        {
            if (_isListed == false || Interlocked.Read(ref _bytes) == 0 || HasRoom(0))
            {
                return;
            }

            lock (_trimGate)
            {
                // Some more, or the next write would be here again
                while (HasRoom(_store.Limit / 50) == false && _byAge.TryDequeue(out var key))
                {
                    if (Forget(key) is { } file)
                    {
                        TryDelete(file.FullName);
                    }
                }
            }
        }

        private bool HasRoom(long more) => _store.Bytes + Interlocked.Read(ref _bytes) + more <= _store.Limit;

        private FileInfo? Forget(PackKey key)
        {
            if (_files.TryRemove(key, out var file) == false)
            {
                return null;
            }

            Interlocked.Add(ref _bytes, -file.Length);
            return file;
        }

        private byte[] ReadWhole(string path)
        {
            var start = CacheFileOpenStats.Start();
            Microsoft.Win32.SafeHandles.SafeFileHandle handle;
            try
            {
                handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.SequentialScan);
            }
            finally
            {
                CacheFileOpenStats.Opened(start, _kind);
            }

            using (handle)
            {
                var bytes = GC.AllocateUninitializedArray<byte>(checked((int)Math.Min(RandomAccess.GetLength(handle), Array.MaxLength)));
                for (var done = 0; done < bytes.Length;)
                {
                    var read = RandomAccess.Read(handle, bytes.AsSpan(done), done);
                    if (read <= 0)
                    {
                        throw new EndOfStreamException();
                    }

                    done += read;
                }

                return bytes;
            }
        }

        private static bool TryDelete(string path)
        {
            try
            {
                File.Delete(path);
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
