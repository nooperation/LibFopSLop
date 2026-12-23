using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    public sealed class WorldPbrMaterialAssetService
    {
        private const int MaximumCacheEntries = 128;
        private static readonly TimeSpan FailureRetryDelay = TimeSpan.FromSeconds(30);
        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, CacheEntry> _cache = [];
        private readonly SemaphoreSlim _requestSlots = new(2, 2);
        private long _accessSequence;

        public WorldSurfaceMaterial? GetCached(Guid assetId)
        {
            lock (_gate)
            {
                if (_cache.TryGetValue(assetId, out var entry) && entry.Task.IsCompletedSuccessfully)
                {
                    entry.LastAccess = ++_accessSequence;
                    return entry.Task.Result;
                }

                return null;
            }
        }

        public async Task<WorldSurfaceMaterial?> GetAsync(SecondLifeClient client, Guid assetId, CancellationToken cancellationToken)
        {
            Task<WorldSurfaceMaterial?> task;
            lock (_gate)
            {
                if (_cache.TryGetValue(assetId, out var failed)
                    && failed.Task.IsCompletedSuccessfully
                    && failed.Task.Result is null
                    && DateTimeOffset.UtcNow - failed.CreatedAt >= FailureRetryDelay)
                {
                    _cache.Remove(assetId);
                }

                if (_cache.TryGetValue(assetId, out var entry))
                {
                    entry.LastAccess = ++_accessSequence;
                    task = entry.Task;
                }
                else
                {
                    task = DownloadAsync(client, assetId);
                    _cache[assetId] = new CacheEntry(task, ++_accessSequence);
                    while (_cache.Count > MaximumCacheEntries)
                    {
                        // One pass for the least recently used finished entry, not a sort per insert.
                        var found = false;
                        Guid oldestKey = default;
                        var oldestAccess = long.MaxValue;
                        foreach (var pair in _cache)
                        {
                            if (pair.Value.Task.IsCompleted == true && pair.Value.LastAccess < oldestAccess)
                            {
                                found = true;
                                oldestKey = pair.Key;
                                oldestAccess = pair.Value.LastAccess;
                            }
                        }

                        if (found == false)
                        {
                            break;
                        }

                        _cache.Remove(oldestKey);
                    }
                }
            }

            return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<WorldSurfaceMaterial?> DownloadAsync(SecondLifeClient client, Guid assetId)
        {
            await _requestSlots.WaitAsync().ConfigureAwait(false);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var bytes = await client.Inventory.GetAssetAsync(assetId, ViewerAssetType.Material, timeout.Token).ConfigureAwait(false);
                var asset = MaterialCodec.Decode(bytes);
                return SecondLifeGltfMeshDecoder.DecodeMaterial(System.Text.Encoding.UTF8.GetBytes(asset.GltfJson)) with { PbrMaterialId = assetId };
            }
            catch (Exception exception) when (exception is GridException or FormatException or InvalidDataException or System.Text.Json.JsonException or OperationCanceledException or InvalidOperationException)
            {
                DiagnosticsHub.Record("material", "PBR material could not be loaded.", new
                {
                    assetId,
                    type = exception.GetType().Name,
                    code = (exception as GridException)?.Code.ToString(),
                    status = (exception as GridException)?.HttpStatus,
                    message = exception.Message,
                });
                return null;
            }
            finally
            {
                _requestSlots.Release();
            }
        }

        private sealed class CacheEntry(Task<WorldSurfaceMaterial?> task, long lastAccess)
        {
            public Task<WorldSurfaceMaterial?> Task { get; } = task;
            public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;
            public long LastAccess { get; set; } = lastAccess;
        }
    }
}
