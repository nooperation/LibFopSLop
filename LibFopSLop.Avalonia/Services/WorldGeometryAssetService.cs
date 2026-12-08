using System.Diagnostics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    public sealed class WorldGeometryAssetService
    {
        private const int MaximumCacheEntries = 256;
        private static readonly int s_parallelDecodes = Math.Clamp(Environment.ProcessorCount, 4, 8);
        private readonly Lock _gate = new();
        private readonly Dictionary<AssetKey, CacheEntry> _cache = [];
        private readonly SemaphoreSlim _decoderSlots = new(s_parallelDecodes, s_parallelDecodes);
        private readonly SemaphoreSlim _downloadSlots = new(16, 16);
        private long _accessSequence;

        public async Task<WorldObjectMesh?> GetAsync(
            SecondLifeClient client,
            Guid assetId,
            byte sculptType,
            CancellationToken cancellationToken,
            int meshLod = 2)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (assetId == Guid.Empty)
            {
                return null;
            }

            Task<WorldObjectMesh?> task;
            lock (_gate)
            {
                // Sculpt-map decoding does not depend on mesh LOD; keying it by LOD decoded the same
                // map once per nearby prim LOD. Only mesh/glTF assets need separate LOD entries.
                var kind = sculptType & 0x3F;
                var key = new AssetKey(assetId, sculptType, kind is 5 or 6 ? meshLod : 0);
                if (_cache.TryGetValue(key, out var existing) == true)
                {
                    existing.LastAccess = ++_accessSequence;
                    task = existing.Task;
                }
                else
                {
                    task = DownloadAndDecodeAsync(client, key);
                    _cache[key] = new CacheEntry(task, ++_accessSequence);
                    TrimCompletedEntries();
                }
            }

            return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<WorldObjectMesh?> DownloadAndDecodeAsync(SecondLifeClient client, AssetKey key)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var sculptKind = key.SculptType & 0x3F;
                if (sculptKind == 5)
                {
                    var meshAsset = await DownloadAsync(() =>
                        client.Inventory.GetAssetAsync(key.AssetId, ViewerAssetType.Mesh, timeout.Token)).ConfigureAwait(false);
                    return await DecodeAsync(() =>
                        SecondLifeAssetMeshDecoder.DecodeMesh(meshAsset, key.MeshLod)).ConfigureAwait(false);
                }

                if (sculptKind == 6)
                {
                    var gltfAsset = await DownloadAsync(() =>
                        client.Inventory.GetAssetAsync(key.AssetId, ViewerAssetType.Gltf, timeout.Token)).ConfigureAwait(false);
                    var bufferIds = SecondLifeGltfMeshDecoder.ReadBufferAssetIds(gltfAsset);
                    var bufferTasks = bufferIds
                        .Select(bufferId => DownloadAsync(() =>
                            client.Inventory.GetAssetAsync(bufferId, ViewerAssetType.GltfBinary, timeout.Token)))
                        .ToArray();
                    var buffers = await Task.WhenAll(bufferTasks).ConfigureAwait(false);
                    return await DecodeAsync(() =>
                        SecondLifeGltfMeshDecoder.Decode(gltfAsset, buffers)).ConfigureAwait(false);
                }

                var sculptTexture = await DownloadAsync(() =>
                    client.Inventory.GetTextureAsync(key.AssetId, timeout.Token)).ConfigureAwait(false);
                var decoded = await DecodeAsync(() =>
                    SecondLifeAssetMeshDecoder.DecodeSculptMap(sculptTexture, key.SculptType)).ConfigureAwait(false);
                DiagnosticsHub.Record("geometry", "Decoded sculpt map.", new
                {
                    assetId = key.AssetId,
                    sculptType = key.SculptType,
                    width = decoded.SculptMap?.Width,
                    height = decoded.SculptMap?.Height,
                });
                return decoded;
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("geometry", "World geometry could not be loaded.", new
                {
                    assetId = key.AssetId,
                    sculptType = key.SculptType,
                    type = exception.GetType().Name,
                    message = exception.Message,
                });
                Debug.WriteLine($"World geometry {key.AssetId} could not be loaded: {exception}");
                return null;
            }
        }

        /// <summary>Downloads are I/O-bound and can run well ahead of the CPU decoders.</summary>
        private async Task<T> DownloadAsync<T>(Func<Task<T>> download)
        {
            await _downloadSlots.WaitAsync().ConfigureAwait(false);
            try
            {
                return await download().ConfigureAwait(false);
            }
            finally
            {
                _downloadSlots.Release();
            }
        }

        private async Task<T> DecodeAsync<T>(Func<T> decode)
        {
            await _decoderSlots.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(decode).ConfigureAwait(false);
            }
            finally
            {
                _decoderSlots.Release();
            }
        }

        private void TrimCompletedEntries()
        {
            while (_cache.Count > MaximumCacheEntries)
            {
                var oldest = _cache
                    .Where(pair => pair.Value.Task.IsCompleted == true)
                    .OrderBy(pair => pair.Value.LastAccess)
                    .FirstOrDefault();
                if (oldest.Equals(default(KeyValuePair<AssetKey, CacheEntry>)))
                {
                    return;
                }

                _cache.Remove(oldest.Key);
            }
        }

        private readonly record struct AssetKey(Guid AssetId, byte SculptType, int MeshLod);

        private sealed class CacheEntry(Task<WorldObjectMesh?> task, long lastAccess)
        {
            public Task<WorldObjectMesh?> Task { get; } = task;

            public long LastAccess { get; set; } = lastAccess;
        }
    }
}
