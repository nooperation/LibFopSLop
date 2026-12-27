using System.Security.Cryptography;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed class AssetDiskCache
    {
        private const int HeaderSize = 8 + SHA256.HashSizeInBytes;

        /// <summary>How stale an entry's file time may get before a read refreshes it (the trim order's precision).</summary>
        internal static readonly TimeSpan TouchInterval = TimeSpan.FromHours(12);

        /// <summary>
        /// How often the directory is listed again. This process's own writes and removals are tracked as they
        /// happen; the listing only picks up what another process sharing the directory did, and it holds the
        /// gate while it enumerates every file (once a minute before, while assets streamed).
        /// </summary>
        internal static readonly TimeSpan ScanInterval = TimeSpan.FromMinutes(10);

        private readonly SemaphoreSlim _diskGate = new(1, 1);
        // Fixed stripes bound coordination memory without retaining every requested UUID.
        private readonly SemaphoreSlim[] _requests = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
        private readonly Action<AssetCacheDiagnosticEvent> _report;
        private readonly string _directory;
        private Dictionary<string, Entry>? _entries;
        private DateTime _nextScan;
        private long _bytes;
        private long _limit;

        public AssetCacheOptions Options { get; }

        public AssetDiskCache(AssetCacheOptions options, Action<AssetCacheDiagnosticEvent> report)
        {
            Options = options.Normalize();
            _directory = Path.Combine(Options.DirectoryPath, "v1");
            _report = report;
        }

        public async Task<byte[]> GetOrDownloadAsync(ViewerAssetType type, Guid id, Func<CancellationToken, Task<byte[]>> download, CancellationToken token)
        {
            var key = GridHttp.ViewerAssetTypeName(type) + "-" + id.ToString("N") + ".asset";
            var gate = _requests[(uint)StringComparer.Ordinal.GetHashCode(key) % (uint)_requests.Length];
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var cached = await ReadAsync(key, token).ConfigureAwait(false);
                if (cached is not null)
                {
                    return cached;
                }

                var bytes = await download(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                await WriteAsync(key, bytes, token).ConfigureAwait(false);
                return bytes;
            }
            finally
            {
                gate.Release();
            }
        }

        public Task StoreAsync(ViewerAssetType type, Guid id, byte[] bytes, CancellationToken token)
        {
            return WriteAsync(GridHttp.ViewerAssetTypeName(type) + "-" + id.ToString("N") + ".asset", bytes, token);
        }

        /// <summary>Returns a cached full asset without downloading it, or null when it is not cached.</summary>
        public Task<byte[]?> TryReadAsync(ViewerAssetType type, Guid id, CancellationToken token)
        {
            return ReadAsync(GridHttp.ViewerAssetTypeName(type) + "-" + id.ToString("N") + ".asset", token);
        }

        private async Task<byte[]?> ReadAsync(string key, CancellationToken token)
        {
            // Scan and bookkeeping are serialized, but the file read runs outside the lock so a warm
            // cache can service many asset loads in parallel.
            bool known;
            Entry entry;
            await _diskGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await ScanAsync(token).ConfigureAwait(false);
                known = _entries!.TryGetValue(key, out entry);
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                // The folder cannot be created or listed (it is gone, or not ours): a miss, so the asset is downloaded.
                _report(new AssetCacheDiagnosticEvent("scan", exception.Message));
                return null;
            }
            finally
            {
                _diskGate.Release();
            }

            if (known == false)
            {
                // The scan lists every entry and writes add theirs, so a key that is not listed is a miss
                // without asking the file system. Opening the file to find out threw and caught a
                // FileNotFoundException for every uncached asset (most meshes: the viewer keeps those in its
                // own block cache). An entry another process wrote since the scan is fetched again.
                return null;
            }

            var path = Path.Combine(_directory, key);
            try
            {
                var bytes = ReadFile(path, out var length);
                // Recency: the trim order comes from the in-memory entry within a session and from the file's
                // time across sessions, so the time is rewritten only when it is older than TouchInterval
                // (every first read of an entry in a session rewrote it: a second open, a metadata write and a
                // close per asset, done inside the gate).
                var now = DateTime.UtcNow;
                var lastTouch = entry.LastTouch;
                if (now - lastTouch >= TouchInterval)
                {
                    try
                    {
                        File.SetLastWriteTimeUtc(path, now);
                    }
                    catch (Exception exception) when (IsStorageFailure(exception))
                    {
                        _report(new AssetCacheDiagnosticEvent("touch", exception.Message));
                    }

                    lastTouch = now;
                }

                await _diskGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (_entries is not null)
                    {
                        SetEntry(key, new Entry(length, now, lastTouch));
                    }
                }
                finally
                {
                    _diskGate.Release();
                }

                return bytes;
            }
            catch (FileNotFoundException)
            {
                await RemoveEntryAsync(key).ConfigureAwait(false);
                return null;
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                _report(new AssetCacheDiagnosticEvent("read", exception.Message));
                if (exception is InvalidDataException)
                {
                    try
                    {
                        File.Delete(path);
                    }
                    catch (Exception deleteException) when (IsStorageFailure(deleteException))
                    {
                        _report(new AssetCacheDiagnosticEvent("remove", deleteException.Message));
                    }
                    await RemoveEntryAsync(key).ConfigureAwait(false);
                }
                return null;
            }
        }

        /// <summary>
        /// Reads one entry through a synchronous handle: the header and the body are each read once into exact
        /// arrays, and an overlapped read of a file the system has cached costs a completion-port round trip
        /// and a continuation where a plain read copies and returns.
        /// </summary>
        private byte[] ReadFile(string path, out long length)
        {
            using var handle = OpenTimed(path);
            length = RandomAccess.GetLength(handle);
            if (length <= HeaderSize || length - HeaderSize > Options.MaximumAssetBytes || length > Options.MaximumBytes)
            {
                throw new InvalidDataException("Cached asset size is invalid.");
            }

            Span<byte> header = stackalloc byte[HeaderSize];
            ReadExactly(handle, header, 0);
            var bytes = new byte[(int)(length - HeaderSize)];
            ReadExactly(handle, bytes, HeaderSize);
            // The checksum is written for diagnostics, but a warm read no longer hashes the whole asset
            // (SHA-256 over every cache hit cost 65–84 ms on large textures). Writes are atomic
            // (temporary file + move) and the length bounds were validated above, so a corrupt or
            // truncated file still fails deserialization later; the magic check catches foreign files.
            if (!header[..8].SequenceEqual("LFASSET1"u8))
            {
                throw new InvalidDataException("Cached asset checksum is invalid.");
            }

            return bytes;
        }

        private static Microsoft.Win32.SafeHandles.SafeFileHandle OpenTimed(string path)
        {
            var start = CacheFileOpenStats.Start();
            try
            {
                return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.SequentialScan);
            }
            finally
            {
                CacheFileOpenStats.Opened(start, CacheFileKind.Asset);
            }
        }

        private static void ReadExactly(Microsoft.Win32.SafeHandles.SafeFileHandle handle, Span<byte> buffer, long offset)
        {
            while (buffer.Length > 0)
            {
                var read = RandomAccess.Read(handle, buffer, offset);
                if (read <= 0)
                {
                    throw new EndOfStreamException();
                }

                buffer = buffer[read..];
                offset += read;
            }
        }

        private async Task RemoveEntryAsync(string key)
        {
            await _diskGate.WaitAsync().ConfigureAwait(false);
            try
            {
                RemoveEntry(key);
            }
            finally
            {
                _diskGate.Release();
            }
        }

        private async Task WriteAsync(string key, byte[] bytes, CancellationToken token)
        {
            if (bytes.Length == 0 || bytes.Length > Options.MaximumAssetBytes || (long)bytes.Length + HeaderSize > Options.MaximumBytes)
            {
                return;
            }

            await _diskGate.WaitAsync(token).ConfigureAwait(false);
            string? temporary = null;
            try
            {
                await ScanAsync(token).ConfigureAwait(false);
                temporary = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".tmp");
                var header = new byte[HeaderSize];
                "LFASSET1"u8.CopyTo(header);
                SHA256.HashData(bytes).CopyTo(header, 8);
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
                {
                    DiskRoom.ThrowIfPretendedFull();
                    await stream.WriteAsync(header, token).ConfigureAwait(false);
                    await stream.WriteAsync(bytes, token).ConfigureAwait(false);
                    await stream.FlushAsync(token).ConfigureAwait(false);
                }

                token.ThrowIfCancellationRequested();
                File.Move(temporary, Path.Combine(_directory, key), overwrite: true);
                temporary = null;
                var now = DateTime.UtcNow;
                SetEntry(key, new Entry((long)bytes.Length + HeaderSize, now, now));
                Trim();
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                _report(new AssetCacheDiagnosticEvent("write", exception.Message));
            }
            finally
            {
                if (temporary is not null)
                {
                    try
                    {
                        File.Delete(temporary);
                    }
                    catch (Exception exception) when (IsStorageFailure(exception))
                    {
                        _report(new AssetCacheDiagnosticEvent("cleanup", exception.Message));
                    }
                }
                _diskGate.Release();
            }
        }

        /// <summary>Deletes one asset, so that the next request downloads it.</summary>
        public async Task RemoveAsync(ViewerAssetType type, Guid id, CancellationToken token)
        {
            var key = GridHttp.ViewerAssetTypeName(type) + "-" + id.ToString("N") + ".asset";
            await _diskGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                File.Delete(Path.Combine(_directory, key));
                RemoveEntry(key);
            }
            catch (DirectoryNotFoundException)
            {
                // Nothing was kept yet
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                _report(new AssetCacheDiagnosticEvent("remove", exception.Message));
            }
            finally
            {
                _diskGate.Release();
            }
        }

        public async Task ClearAsync(CancellationToken token)
        {
            await _diskGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await Task.Run(() =>
                {
                    if (Directory.Exists(_directory))
                    {
                        foreach (var file in Directory.EnumerateFiles(_directory, "*.asset"))
                        {
                            token.ThrowIfCancellationRequested();
                            File.Delete(file);
                        }
                    }
                }, token).ConfigureAwait(false);
                _entries = null;
                _bytes = 0;
            }
            finally
            {
                _diskGate.Release();
            }
        }

        private Task ScanAsync(CancellationToken token)
        {
            if (_entries is not null && DateTime.UtcNow < _nextScan)
            {
                return Task.CompletedTask;
            }

            return Task.Run(() => Scan(token), token);
        }

        private void Scan(CancellationToken token)
        {
            var now = DateTime.UtcNow;
            Directory.CreateDirectory(_directory);
            var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
            long bytes = 0;
            foreach (var file in new DirectoryInfo(_directory).EnumerateFiles("*.asset"))
            {
                token.ThrowIfCancellationRequested();
                if (file.Exists)
                {
                    var lastAccess = file.LastWriteTimeUtc;
                    if (_entries is not null && _entries.TryGetValue(file.Name, out var previous) && previous.LastAccess > lastAccess)
                    {
                        lastAccess = previous.LastAccess;
                    }
                    entries[file.Name] = new Entry(file.Length, lastAccess, file.LastWriteTimeUtc);
                    bytes += file.Length;
                }
            }

            foreach (var file in new DirectoryInfo(_directory).EnumerateFiles("*.tmp"))
            {
                token.ThrowIfCancellationRequested();
                if (now - file.LastWriteTimeUtc > TimeSpan.FromDays(1))
                {
                    try
                    {
                        file.Delete();
                    }
                    catch (Exception exception) when (IsStorageFailure(exception))
                    {
                        _report(new AssetCacheDiagnosticEvent("cleanup", exception.Message));
                    }
                }
            }

            _entries = entries;
            _bytes = bytes;
            _nextScan = now.Add(ScanInterval);
            // Holds until the next look: what this cache writes takes from the free space what it adds here
            _limit = DiskRoom.LimitFor(Options.MaximumBytes, bytes, _directory);
            Trim();
        }

        private void Trim()
        {
            if (_bytes <= _limit)
            {
                return;
            }

            // Down to a tenth under the limit: a cache at its limit otherwise sorts every entry on each write.
            var target = _limit - (_limit / 10);
            foreach (var pair in _entries!.OrderBy(pair => pair.Value.LastAccess).ToArray())
            {
                try
                {
                    File.Delete(Path.Combine(_directory, pair.Key));
                    RemoveEntry(pair.Key);
                }
                catch (Exception exception) when (IsStorageFailure(exception))
                {
                    _report(new AssetCacheDiagnosticEvent("evict", exception.Message));
                }
                if (_bytes <= target)
                {
                    break;
                }
            }
        }

        private void SetEntry(string key, Entry entry)
        {
            RemoveEntry(key);
            _entries![key] = entry;
            _bytes += entry.Length;
        }

        private void RemoveEntry(string key)
        {
            if (_entries is not null && _entries.Remove(key, out var entry))
            {
                _bytes -= entry.Length;
            }
        }

        private static bool IsStorageFailure(Exception exception) => exception is IOException or InvalidDataException or UnauthorizedAccessException or System.Security.SecurityException;

        private readonly record struct Entry(long Length, DateTime LastAccess, DateTime LastTouch);
    }
}
