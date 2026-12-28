using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Downloaded assets on disk, by type and id, in a <see cref="PackStore"/>. Up to 2026-12 each was a file of its own
    /// (<c>type-id.asset</c>, 40 bytes of magic and SHA-256 before the asset); those are taken over as they are read.
    /// </summary>
    internal sealed class AssetDiskCache : IDisposable
    {
        private const int OldHeaderBytes = 40;

        private static readonly Dictionary<string, ViewerAssetType> s_oldNames =
            Enum.GetValues<ViewerAssetType>().DistinctBy(GridHttp.ViewerAssetTypeName).ToDictionary(GridHttp.ViewerAssetTypeName, StringComparer.Ordinal);

        // Fixed stripes bound coordination memory without retaining every requested UUID.
        private readonly SemaphoreSlim[] _requests = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
        private readonly Action<AssetCacheDiagnosticEvent> _report;
        private readonly PackStore _store;
        private readonly OldCacheFiles _oldFiles;

        public AssetCacheOptions Options { get; }

        public AssetDiskCache(AssetCacheOptions options, Action<AssetCacheDiagnosticEvent> report)
        {
            Options = options.Normalize();
            _report = report;
            var directory = Path.Combine(Options.DirectoryPath, "v1");
            _store = new PackStore(directory, Options.MaximumBytes);
            _oldFiles = new OldCacheFiles(_store, directory, "*.asset", CacheFileKind.Asset, ReadOldName, MoveOldFile);
        }

        public async Task<byte[]> GetOrDownloadAsync(ViewerAssetType type, Guid id, Func<CancellationToken, Task<byte[]>> download, CancellationToken token)
        {
            var key = KeyOf(type, id);
            var gate = _requests[(uint)key.GetHashCode() % (uint)_requests.Length];
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await OpenAsync(token).ConfigureAwait(false);
                if (Read(key) is { } cached)
                {
                    return cached;
                }

                var bytes = await download(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                Write(key, bytes);
                return bytes;
            }
            finally
            {
                gate.Release();
            }
        }

        public void Store(ViewerAssetType type, Guid id, byte[] bytes) => Write(KeyOf(type, id), bytes);

        /// <summary>Returns a cached full asset without downloading it, or null when it is not cached.</summary>
        public byte[]? TryRead(ViewerAssetType type, Guid id) => Read(KeyOf(type, id));

        /// <summary>Deletes one asset, so that the next request downloads it.</summary>
        public void Remove(ViewerAssetType type, Guid id)
        {
            _oldFiles.Remove(KeyOf(type, id));
            _store.Remove(KeyOf(type, id));
        }

        public Task ClearAsync(CancellationToken token) => Task.Run(
            () =>
            {
                _store.Clear();
                _oldFiles.Clear();
            },
            token);

        public void Dispose() => _store.Dispose();

        /// <summary>The first use opens the store and lists the old files, on the thread pool: the caller may be a window's thread.</summary>
        private Task OpenAsync(CancellationToken token) => _store.IsLoaded && _oldFiles.IsListed
            ? Task.CompletedTask
            : Task.Run(
                async () =>
                {
                    await _store.LoadAsync().ConfigureAwait(false);
                    _oldFiles.List();
                },
                token);

        private static PackKey KeyOf(ViewerAssetType type, Guid id) => new(id, (int)type);

        private byte[]? Read(PackKey key)
        {
            _oldFiles.TakeOver(key);
            return _store.Read(key);
        }

        private void Write(PackKey key, byte[] bytes)
        {
            if (bytes.Length == 0 || bytes.Length > Options.MaximumAssetBytes || bytes.Length > Options.MaximumBytes)
            {
                return;
            }

            if (_store.TryWrite(key, bytes) == false)
            {
                _report(new AssetCacheDiagnosticEvent("write", _store.LastFailure ?? string.Empty));
            }

            _oldFiles.Trim();
        }

        private static bool ReadOldName(string name, out PackKey key)
        {
            key = default;
            var dash = name.LastIndexOf('-');
            if (dash < 0
                || s_oldNames.TryGetValue(name[..dash], out var type) == false
                || Guid.TryParseExact(Path.GetFileNameWithoutExtension(name.AsSpan(dash + 1)), "N", out var id) == false)
            {
                return false;
            }

            key = KeyOf(type, id);
            return true;
        }

        /// <summary>One without the magic is no asset, and goes.</summary>
        private bool MoveOldFile(PackKey key, byte[] contents) =>
            contents.Length <= OldHeaderBytes
            || contents.AsSpan().StartsWith("LFASSET1"u8) == false
            || _store.TryWrite(key, contents.AsSpan(OldHeaderBytes));
    }
}
