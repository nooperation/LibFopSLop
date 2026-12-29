using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// The classic normal and specular materials of the objects in view. Each region is asked about its own objects, first
    /// for everything it knows, then for what is still missing in groups (LLMaterialMgr::processGetQueue,
    /// llmaterialmgr.cpp:608-690): a region answers about four requests a second, so one request for each material took
    /// minutes in a built-up region.
    /// </summary>
    public sealed class WorldMaterialAssetService
    {
        /// <summary>Asks one region for these materials, or for all it knows with null.</summary>
        internal delegate Task<IReadOnlyDictionary<Guid, LegacyMaterial>> Fetch(ulong regionHandle, IReadOnlyList<Guid>? materialIds, CancellationToken token);

        // LLMaterialMgr keeps every material for the session (mMaterials is never erased,
        // llmaterialmgr.cpp:364,379). A 128-entry cap thrashed at busy regions, and each update of an object
        // whose material had been evicted fetched and re-applied it (a revision bump per update).
        private const int MaximumCacheEntries = 16_384;
        private const int MaximumBatch = 50;
        private const int MaximumTries = 4;
        private static readonly TimeSpan s_requestTimeout = TimeSpan.FromSeconds(45);

        /// <summary>A material that the region did not know, or could not be asked for, is asked for again after this.</summary>
        internal static readonly TimeSpan UnknownDelay = TimeSpan.FromMinutes(5);
        internal static readonly TimeSpan FailedDelay = TimeSpan.FromSeconds(10);

        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, CacheEntry> _cache = [];
        private readonly Dictionary<ulong, RegionQueue> _regions = [];
        private readonly TimeProvider _clock;
        private WeakReference<object>? _session;
        private long _accessSequence;
        private long _loaded;
        private long _unknown;
        private long _failed;
        private long _requests;
        private long _refusals;

        public WorldMaterialAssetService(TimeProvider? clock = null) => _clock = clock ?? TrueTime.Provider;

        /// <summary>Diagnostics: materials received, not known to the region and not answered for; requests sent and refused ones.</summary>
        public object Counts => new
        {
            loaded = Interlocked.Read(ref _loaded),
            unknown = Interlocked.Read(ref _unknown),
            failed = Interlocked.Read(ref _failed),
            requests = Interlocked.Read(ref _requests),
            refusals = Interlocked.Read(ref _refusals),
        };

        /// <param name="regionHandle">The region that holds the object with the material.</param>
        public Task<LegacyMaterial?> GetAsync(SecondLifeClient client, ulong regionHandle, Guid materialId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            return GetAsync(
                client,
                (region, ids, token) => ids is null
                    ? client.Objects.GetAllLegacyMaterialsForRegionAsync(region, token)
                    : client.Objects.GetLegacyMaterialsForRegionAsync(region, ids, token),
                regionHandle,
                materialId,
                cancellationToken);
        }

        internal async Task<LegacyMaterial?> GetAsync(object session, Fetch fetch, ulong regionHandle, Guid materialId, CancellationToken cancellationToken)
        {
            if (materialId == Guid.Empty)
            {
                return null;
            }

            Task<LegacyMaterial?> task;
            lock (_gate)
            {
                if (_session is null || _session.TryGetTarget(out var known) == false || ReferenceEquals(known, session) == false)
                {
                    // Another sign-in: each region is asked for all its materials once more
                    _session = new WeakReference<object>(session);
                    _regions.Clear();
                }

                if (_cache.TryGetValue(materialId, out var existing) && IsUsable(existing, regionHandle))
                {
                    existing.LastAccess = ++_accessSequence;
                    task = existing.Answer.Task;
                }
                else
                {
                    var entry = new CacheEntry(regionHandle) { LastAccess = ++_accessSequence };
                    _cache[materialId] = entry;
                    TrimCompletedEntries();
                    if (_regions.TryGetValue(regionHandle, out var queue) == false)
                    {
                        _regions[regionHandle] = queue = new RegionQueue(regionHandle);
                    }

                    queue.Waiting[materialId] = entry;
                    if (queue.IsRunning == false)
                    {
                        queue.IsRunning = true;
                        _ = Task.Run(() => ServeAsync(queue, fetch), CancellationToken.None);
                    }

                    task = entry.Answer.Task;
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
                if (_cache.TryGetValue(materialId, out var entry) == true && entry.Answer.Task.IsCompleted == true)
                {
                    entry.LastAccess = ++_accessSequence;
                    material = entry.Answer.Task.Result;
                    return true;
                }
            }

            material = null;
            return false;
        }

        // Waiting or known; an empty answer counts for a while, and only for the region that gave it
        private bool IsUsable(CacheEntry entry, ulong regionHandle)
        {
            return entry.Answer.Task.IsCompleted == false
                || entry.Answer.Task.Result is not null
                || (entry.RegionHandle == regionHandle && _clock.GetElapsedTime(entry.AnsweredAt) < (entry.IsFailure ? FailedDelay : UnknownDelay));
        }

        private async Task ServeAsync(RegionQueue queue, Fetch fetch)
        {
            var tries = 0;
            while (true)
            {
                // The objects of a region come in quick succession: let some gather
                await Task.Delay(TimeSpan.FromMilliseconds(100), _clock).ConfigureAwait(false);
                Guid[]? batch = null;
                lock (_gate)
                {
                    if (queue.Waiting.Count == 0)
                    {
                        queue.IsRunning = false;
                        return;
                    }

                    if (queue.HasAskedForAll)
                    {
                        batch = queue.Waiting.Keys.Take(MaximumBatch).ToArray();
                    }
                }

                try
                {
                    Interlocked.Increment(ref _requests);
                    using var timeout = new CancellationTokenSource(s_requestTimeout, _clock);
                    var materials = await fetch(queue.RegionHandle, batch, timeout.Token).ConfigureAwait(false);
                    tries = 0;
                    Take(queue, batch, materials);
                    continue;
                }
                catch (Exception exception)
                {
                    Interlocked.Increment(ref _refusals);
                    DiagnosticsHub.Record("material", "Legacy materials could not be loaded.", new
                    {
                        regionHandle = queue.RegionHandle,
                        materials = batch?.Length,
                        type = exception.GetType().Name,
                        status = (exception as GridException)?.HttpStatus,
                        message = exception.Message,
                    });
                }

                // A neighbour that has no capabilities yet, a busy region (503) or no network
                if (++tries < MaximumTries)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1 << tries), _clock).ConfigureAwait(false);
                    continue;
                }

                tries = 0;
                GiveUp(queue, batch);
            }
        }

        private void Take(RegionQueue queue, Guid[]? batch, IReadOnlyDictionary<Guid, LegacyMaterial> materials)
        {
            var answers = new List<(CacheEntry Entry, LegacyMaterial? Material)>();
            lock (_gate)
            {
                queue.HasAskedForAll = true;
                foreach (var (id, material) in materials)
                {
                    if (queue.Waiting.Remove(id, out var waiting))
                    {
                        answers.Add((waiting, material));
                    }
                    else if (_cache.TryGetValue(id, out var held) == false || (held.Answer.Task.IsCompleted && held.Answer.Task.Result is null))
                    {
                        // Objects that come later find it here
                        var entry = new CacheEntry(queue.RegionHandle) { LastAccess = ++_accessSequence };
                        _cache[id] = entry;
                        answers.Add((entry, material));
                    }
                }

                foreach (var id in batch ?? [])
                {
                    if (queue.Waiting.Remove(id, out var waiting))
                    {
                        waiting.AnsweredAt = _clock.GetTimestamp();
                        answers.Add((waiting, null));
                    }
                }

                TrimCompletedEntries();
            }

            Answer(answers);
        }

        private void GiveUp(RegionQueue queue, Guid[]? batch)
        {
            var answers = new List<(CacheEntry Entry, LegacyMaterial? Material)>();
            lock (_gate)
            {
                foreach (var id in batch ?? queue.Waiting.Keys.ToArray())
                {
                    if (queue.Waiting.Remove(id, out var waiting))
                    {
                        waiting.IsFailure = true;
                        waiting.AnsweredAt = _clock.GetTimestamp();
                        answers.Add((waiting, null));
                    }
                }
            }

            Interlocked.Add(ref _failed, answers.Count);
            Answer(answers, isFailure: true);
        }

        private void Answer(List<(CacheEntry Entry, LegacyMaterial? Material)> answers, bool isFailure = false)
        {
            foreach (var (entry, material) in answers)
            {
                if (isFailure == false)
                {
                    Interlocked.Increment(ref material is null ? ref _unknown : ref _loaded);
                }

                entry.Answer.TrySetResult(material);
            }
        }

        private void TrimCompletedEntries()
        {
            // One pass for the least recently used finished entry (see WorldGeometryAssetService): no sort of the
            // whole cache and no reflective struct comparison per insert.
            while (_cache.Count > MaximumCacheEntries)
            {
                var found = false;
                Guid oldestKey = default;
                var oldestAccess = long.MaxValue;
                foreach (var pair in _cache)
                {
                    if (pair.Value.Answer.Task.IsCompleted == true && pair.Value.LastAccess < oldestAccess)
                    {
                        found = true;
                        oldestKey = pair.Key;
                        oldestAccess = pair.Value.LastAccess;
                    }
                }

                if (found == false)
                {
                    return;
                }

                _cache.Remove(oldestKey);
            }
        }

        private sealed class RegionQueue(ulong regionHandle)
        {
            public ulong RegionHandle { get; } = regionHandle;

            public Dictionary<Guid, CacheEntry> Waiting { get; } = [];

            public bool HasAskedForAll { get; set; }

            public bool IsRunning { get; set; }
        }

        private sealed class CacheEntry(ulong regionHandle)
        {
            public TaskCompletionSource<LegacyMaterial?> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public ulong RegionHandle { get; } = regionHandle;

            public long LastAccess { get; set; }

            public long AnsweredAt { get; set; }

            public bool IsFailure { get; set; }
        }
    }
}
