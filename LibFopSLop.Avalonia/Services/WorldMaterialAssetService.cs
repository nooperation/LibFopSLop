using System.Diagnostics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    public sealed class WorldMaterialAssetService
    {
        // LLMaterialMgr keeps every material for the session (mMaterials is never erased,
        // llmaterialmgr.cpp:364,379). A 128-entry cap thrashed at busy regions, and each update of an object
        // whose material had been evicted fetched and re-applied it (a revision bump per update).
        private const int MaximumCacheEntries = 16_384;
        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, CacheEntry> _cache = [];
        private readonly SemaphoreSlim _requestSlots = new(2, 2);
        private long _accessSequence;

        public async Task<LegacyMaterial?> GetAsync(SecondLifeClient client, Guid materialId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (materialId == Guid.Empty)
            {
                return null;
            }

            Task<LegacyMaterial?> task;
            lock (_gate)
            {
                if (_cache.TryGetValue(materialId, out var existing) == true)
                {
                    existing.LastAccess = ++_accessSequence;
                    task = existing.Task;
                }
                else
                {
                    task = DownloadAsync(client, materialId);
                    _cache[materialId] = new CacheEntry(task, ++_accessSequence);
                    TrimCompletedEntries();
                }
            }

            return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// True when the material's request has finished; <paramref name="material"/> is null if it failed. Lets
        /// the object decode apply a known material synchronously, the way cached PBR documents are, so a
        /// re-decoded TextureEntry already equals the resolved faces the scene holds.
        /// </summary>
        public bool TryGetCompleted(Guid materialId, out LegacyMaterial? material)
        {
            lock (_gate)
            {
                if (_cache.TryGetValue(materialId, out var entry) == true && entry.Task.IsCompleted == true)
                {
                    entry.LastAccess = ++_accessSequence;
                    material = entry.Task.IsCompletedSuccessfully == true ? entry.Task.Result : null;
                    return true;
                }
            }

            material = null;
            return false;
        }

        private async Task<LegacyMaterial?> DownloadAsync(SecondLifeClient client, Guid materialId)
        {
            await _requestSlots.WaitAsync().ConfigureAwait(false);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var materials = await client.Objects.GetLegacyMaterialsAsync([materialId], timeout.Token).ConfigureAwait(false);
                return materials.GetValueOrDefault(materialId);
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"World material {materialId} could not be loaded: {exception}");
                return null;
            }
            finally
            {
                _requestSlots.Release();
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
                if (oldest.Equals(default(KeyValuePair<Guid, CacheEntry>)))
                {
                    return;
                }

                _cache.Remove(oldest.Key);
            }
        }

        private sealed class CacheEntry(Task<LegacyMaterial?> task, long lastAccess)
        {
            public Task<LegacyMaterial?> Task { get; } = task;

            public long LastAccess { get; set; } = lastAccess;
        }
    }
}
