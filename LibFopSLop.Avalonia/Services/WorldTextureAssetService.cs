using System.Diagnostics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    public sealed class WorldTextureAssetService
    {
        private const int MaximumCacheEntries = 96;
        private const long MaximumCacheBytes = 96L * 1024 * 1024;
        private const int MaximumSourceBytes = 32 * 1024 * 1024;
        private const int MaximumDimension = 4096;

        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, CacheEntry> _cache = [];
        private readonly SemaphoreSlim _decoderSlots = new(2, 2);
        private long _accessSequence;
        private long _completedBytes;

        public async Task<WorldTextureAsset?> GetAsync(SecondLifeClient client, Guid assetId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (assetId == Guid.Empty)
            {
                return null;
            }

            Task<WorldTextureAsset?> task;
            lock (_gate)
            {
                if (_cache.TryGetValue(assetId, out var existing) == true)
                {
                    existing.LastAccess = ++_accessSequence;
                    task = existing.Task;
                }
                else
                {
                    task = DownloadAndDecodeAsync(client, assetId);
                    var entry = new CacheEntry(task, ++_accessSequence);
                    _cache[assetId] = entry;
                    _ = task.ContinueWith(
                        completed => RecordCompletion(assetId, entry, completed),
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                    TrimCompletedEntries();
                }
            }

            return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<WorldTextureAsset?> DownloadAndDecodeAsync(SecondLifeClient client, Guid assetId)
        {
            await _decoderSlots.WaitAsync().ConfigureAwait(false);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var bytes = await client.Inventory.GetTextureAsync(assetId, timeout.Token).ConfigureAwait(false);
                if (bytes.Length == 0 || bytes.Length > MaximumSourceBytes)
                {
                    return null;
                }

                var decoded = await Task.Run(() => TextureImageService.DecodeTextureToRgba(bytes)).ConfigureAwait(false);
                if (decoded is null
                    || decoded.Width > MaximumDimension
                    || decoded.Height > MaximumDimension
                    || decoded.Rgba.LongLength > MaximumCacheBytes)
                {
                    return null;
                }

                return new WorldTextureAsset(assetId, decoded.Width, decoded.Height, decoded.Rgba, decoded.HasAlpha);
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"World texture {assetId} could not be loaded: {exception}");
                return null;
            }
            finally
            {
                _decoderSlots.Release();
            }
        }

        private void RecordCompletion(Guid assetId, CacheEntry entry, Task<WorldTextureAsset?> completed)
        {
            lock (_gate)
            {
                if (_cache.TryGetValue(assetId, out var current) == false || ReferenceEquals(current, entry) == false)
                {
                    return;
                }

                entry.ByteCount = completed.Status == TaskStatus.RanToCompletion ? completed.Result?.ByteCount ?? 0 : 0;
                _completedBytes += entry.ByteCount;
                TrimCompletedEntries();
            }
        }

        private void TrimCompletedEntries()
        {
            while (_cache.Count > MaximumCacheEntries || _completedBytes > MaximumCacheBytes)
            {
                var oldest = _cache
                    .Where(pair => pair.Value.Task.IsCompleted == true)
                    .OrderBy(pair => pair.Value.LastAccess)
                    .FirstOrDefault();
                if (oldest.Equals(default(KeyValuePair<Guid, CacheEntry>)))
                {
                    return;
                }

                _cache.Remove(oldest.Key);
                _completedBytes -= oldest.Value.ByteCount;
            }
        }

        private sealed class CacheEntry(Task<WorldTextureAsset?> task, long lastAccess)
        {
            public Task<WorldTextureAsset?> Task { get; } = task;

            public long LastAccess { get; set; } = lastAccess;

            public long ByteCount { get; set; }
        }
    }
}
