using System.Numerics;
using System.Diagnostics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    public sealed class WorldGeometryAssetService : ITrimmableCache
    {
        private readonly MeshBlockDiskCache? _meshBlocks;
        private readonly SculptMapDiskCache? _sculptMaps;
        private long _meshRangeFetches;
        private long _meshBlockCacheHits;
        private long _meshWholeDownloads;
        private long _meshRangeFallbacks;

        public long MeasureDiskCache() => (_meshBlocks?.Measure() ?? 0) + (_sculptMaps?.Measure() ?? 0);

        public long ClearDiskCache() => (_meshBlocks?.Clear() ?? 0) + (_sculptMaps?.Clear() ?? 0);

        public WorldGeometryAssetService(MeshBlockDiskCache? meshBlocks = null, SculptMapDiskCache? sculptMaps = null)
        {
            _meshBlocks = meshBlocks;
            _sculptMaps = sculptMaps;
        }

        /// <summary>LOD and skin blocks fetched through HTTP Range instead of the whole mesh asset.</summary>
        public long MeshRangeFetches => Interlocked.Read(ref _meshRangeFetches);

        /// <summary>Mesh loads served entirely from the block cache.</summary>
        public long MeshBlockCacheHits => Interlocked.Read(ref _meshBlockCacheHits);

        private long _meshBlocksPrepared;

        /// <summary>Levels and skins unpacked from the asset's own form; the rest came prepared from the disk (<see cref="PreparedMesh"/>).</summary>
        public long MeshBlocksPrepared => Interlocked.Read(ref _meshBlocksPrepared);

        /// <summary>Sculpt maps read finished from disk, and those decoded and written there.</summary>
        public (long Hits, long Writes) SculptMapCache => (_sculptMaps?.Hits ?? 0, _sculptMaps?.Writes ?? 0);

        /// <summary>Range requests the server answered with the whole asset.</summary>
        public long MeshWholeDownloads => Interlocked.Read(ref _meshWholeDownloads);

        /// <summary>Range mesh loads that failed and fell back to a normal full download.</summary>
        public long MeshRangeFallbacks => Interlocked.Read(ref _meshRangeFallbacks);

        private long _finerLoads;

        /// <summary>Loads answered with a finer level than asked for (<see cref="FinerMeshBytes"/>).</summary>
        public long FinerLoads => Interlocked.Read(ref _finerLoads);

        /// <summary>The largest block that stands in for a coarser level's; 0 for the level asked for.</summary>
        public Func<int> FinerMeshBytes { get; set; } = static () => 0;

        private long _loadsStarted;
        private long _repeatLoads;
        private long _liveReuses;

        /// <summary>Geometry loads started (a fetch or cache read plus a decode each).</summary>
        public long LoadsStarted => Interlocked.Read(ref _loadsStarted);

        /// <summary>Of those, loads of an asset and LOD that had been loaded before and had left the session cache.</summary>
        public long RepeatLoads => Interlocked.Read(ref _repeatLoads);

        /// <summary>Requests answered with a decoded mesh that had left the session cache but was still in use by an object.</summary>
        public long LiveReuses => Interlocked.Read(ref _liveReuses);

        private const int MaximumCacheEntries = 256;
        // A failed geometry load is retried after this window when something asks for it again.
        private static readonly TimeSpan s_failedRetryDelay = TimeSpan.FromSeconds(15);
        private const int InitialDownloadConcurrency = 16;
        private const int MinimumDownloadConcurrency = 4;
        private const int MaximumDownloadConcurrency = 24;

        /// <summary>
        /// Avatar bodies, heads and worn mesh linksets download through their own lane. During a busy
        /// region entry the static stream fills the adaptive gate for tens of seconds; clothes and mesh
        /// bodies must not queue behind it or the avatar stays headless/undressed while the scene fills.
        /// </summary>
        private const int PriorityDownloadConcurrency = 8;
        private const int MaximumPriorityDownloadConcurrency = 24;
        private readonly Lock _gate = new();
        private readonly Dictionary<AssetKey, CacheEntry> _cache = [];
        // Meshes that left _cache, held weakly: while a scene object still uses one, the next object with the same
        // asset and LOD gets that instance instead of a second decode. A city street repeats its lamps, windows
        // and shop fittings further apart than the 256 entries the session cache holds.
        private readonly Dictionary<AssetKey, WeakReference<WorldObjectMesh>> _evicted = [];
        private int _evictedSweepAt = 1024;
        private readonly PauseGate _pause = new();
        private readonly AdaptiveDownloadGate _priorityDownloads =
            new(new AdaptiveDownloadConcurrency(PriorityDownloadConcurrency, MinimumDownloadConcurrency, MaximumPriorityDownloadConcurrency));
        private readonly AdaptiveDownloadGate _downloadGate =
            new(new AdaptiveDownloadConcurrency(InitialDownloadConcurrency, MinimumDownloadConcurrency, MaximumDownloadConcurrency));
        private long _accessSequence;
        // Calls off the loads of a scene that is gone; replaced by DropWaiting.
        private CancellationTokenSource _wanted = new();
        private long _headerBlocks;

        /// <summary>
        /// How long one transfer may take. It does not include the wait for a slot: when it did, everything still
        /// queued 45 s after a crowd came into view failed in the same second, and counted against the connection.
        /// </summary>
        private static readonly TimeSpan s_transferTimeout = TimeSpan.FromSeconds(45);

        /// <summary>LOD and skin blocks that came with the header's 4 KB and took no request of their own.</summary>
        public long HeaderBlocks => Interlocked.Read(ref _headerBlocks);

        /// <summary>Downloads waiting for a slot: worn shapes, and the others.</summary>
        public (int Worn, int World) Waiting => (_priorityDownloads.Waiting, _downloadGate.Waiting);

        /// <summary>
        /// The scene is gone: loads that have not finished are called off and forgotten, so that a shape that is
        /// wanted again starts anew.
        /// </summary>
        public void DropWaiting()
        {
            CancellationTokenSource dropped;
            lock (_gate)
            {
                foreach (var key in _cache.Where(static pair => pair.Value.Task.IsCompleted == false).Select(static pair => pair.Key).ToArray())
                {
                    _cache.Remove(key);
                }

                dropped = _wanted;
                _wanted = new CancellationTokenSource();
            }

            dropped.Cancel();
        }

        /// <summary>Whether a shape is on its way, so that asking again would change nothing.</summary>
        internal bool IsLoading(Guid assetId, byte sculptType, int meshLod)
        {
            lock (_gate)
            {
                return _cache.TryGetValue(KeyOf(assetId, sculptType, meshLod), out var entry) && entry.Task.IsCompleted == false;
            }
        }

        // Sculpt-map decoding does not depend on mesh LOD; keying it by LOD decoded the same
        // map once per nearby prim LOD. Only mesh/glTF assets need separate LOD entries.
        private static AssetKey KeyOf(Guid assetId, byte sculptType, int meshLod) =>
            new(assetId, sculptType, (sculptType & 0x3F) is 5 or 6 ? meshLod : 0);

        /// <summary>Current adaptive mesh/download window, between 4 and 24 requests.</summary>
        public int DownloadConcurrency => _downloadGate.Limit;

        /// <summary>Diagnostics: decoded meshes currently retained by the session cache.</summary>
        public int CachedEntryCount
        {
            get
            {
                lock (_gate)
                {
                    return _cache.Count;
                }
            }
        }

        /// <summary>Diagnostics: managed bytes held by completed cache entries.</summary>
        public long LiveResultBytes
        {
            get
            {
                lock (_gate)
                {
                    long bytes = 0;
                    foreach (var entry in _cache.Values)
                    {
                        if (entry.Task.IsCompletedSuccessfully == true
                            && entry.Task.Result is { } mesh)
                        {
                            bytes += mesh.EstimateMemoryBytes();
                        }
                    }

                    return bytes;
                }
            }
        }

        /// <summary>Drops every cached decode of one asset (all sculpt types and LODs), e.g. an edited local sculpt map.</summary>
        public int Forget(Guid assetId)
        {
            lock (_gate)
            {
                var removed = 0;
                List<AssetKey>? keys = null;
                foreach (var key in _cache.Keys)
                {
                    if (key.AssetId == assetId)
                    {
                        (keys ??= []).Add(key);
                    }
                }

                if (keys is not null)
                {
                    foreach (var key in keys)
                    {
                        removed += _cache.Remove(key) ? 1 : 0;
                    }
                }

                // A trimmed entry whose mesh a scene object still holds would otherwise answer the next
                // request with the decode this call is meant to throw away.
                keys?.Clear();
                foreach (var key in _evicted.Keys)
                {
                    if (key.AssetId == assetId)
                    {
                        (keys ??= []).Add(key);
                    }
                }

                if (keys is not null)
                {
                    foreach (var key in keys)
                    {
                        _evicted.Remove(key);
                    }
                }

                return removed;
            }
        }

        /// <summary>Diagnostics: drops every decoded mesh so the next request re-downloads/decodes.</summary>
        public int ClearCache()
        {
            lock (_gate)
            {
                var count = _cache.Count;
                _cache.Clear();
                _evicted.Clear();
                return count;
            }
        }

        /// <summary>Diagnostics: what became of a request for a shape.</summary>
        internal string DescribeState(Guid assetId, byte sculptType, int meshLod)
        {
            lock (_gate)
            {
                var key = KeyOf(assetId, sculptType, meshLod);
                return _cache.TryGetValue(key, out var entry) == false ? _evicted.ContainsKey(key) ? "let go of" : "never asked for"
                    : entry.FailedTimestamp != 0 ? "failed"
                    : entry.Task.IsCompleted ? "loaded"
                    : "loading";
            }
        }

        /// <param name="distance">From the camera, in metres: the nearest waiting download goes first.</param>
        public async Task<WorldObjectMesh?> GetAsync(
            SecondLifeClient client,
            Guid assetId,
            byte sculptType,
            CancellationToken cancellationToken,
            int meshLod = 2,
            bool prioritize = false,
            float distance = 0)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (assetId == Guid.Empty)
            {
                return null;
            }

            Task<WorldObjectMesh?> task;
            lock (_gate)
            {
                var key = KeyOf(assetId, sculptType, meshLod);
                var retryDue = _cache.TryGetValue(key, out var existing) == true
                    && existing.FailedTimestamp != 0
                    && Stopwatch.GetElapsedTime(existing.FailedTimestamp) >= s_failedRetryDelay;
                if (_cache.TryGetValue(key, out existing) == true && retryDue == false)
                {
                    existing.LastAccess = ++_accessSequence;
                    existing.Urgency.Raise(distance);
                    task = existing.Task;
                }
                else
                {
                    // A failed load stays cached for a short window, then a later request retries it.
                    // Without this, one transient HTTP/decode failure left worn meshes missing for
                    // the entire session because objects only request geometry when they update.
                    WorldObjectMesh? live = null;
                    if (_evicted.Remove(key, out var weak) == true && weak.TryGetTarget(out live) == false)
                    {
                        Interlocked.Increment(ref _repeatLoads);
                    }

                    var urgency = new DownloadUrgency(distance);
                    if (live is not null)
                    {
                        Interlocked.Increment(ref _liveReuses);
                        task = Task.FromResult<WorldObjectMesh?>(live);
                    }
                    else
                    {
                        Interlocked.Increment(ref _loadsStarted);
                        // On the pool: the synchronous prefix (mesh block disk-cache probe and file open) otherwise
                        // runs on the caller's thread, usually the UI thread, inside this lock. At background
                        // priority until the load first waits (for a cached asset: until it queues for its decode
                        // slot), so that the cache reads of a few thousand loads do not run above the frame's threads.
                        var request = new LoadRequest(prioritize, urgency, _wanted.Token);
                        task = Task.Run(async () =>
                        {
                            await _pause.WaitAsync().ConfigureAwait(false);
                            return await StartLoad(client, key, request).ConfigureAwait(false);
                        });
                    }

                    _cache[key] = TrackFailure(task, ++_accessSequence, urgency);
                    TrimCompletedEntries();
                }
            }

            return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        // Not in an async method: the scope belongs to this thread, and an await would leave it on another
        private Task<WorldObjectMesh?> StartLoad(SecondLifeClient client, AssetKey key, LoadRequest request)
        {
            using (WorldWorkBudget.EnterBackground(paced: false))
            {
                return DownloadAndDecodeAsync(client, key, request);
            }
        }

        /// <summary>Starts no new load while paused; the running ones end, and requests wait.</summary>
        public void SetPaused(bool isPaused) => _pause.Set(isPaused);

        private CacheEntry TrackFailure(Task<WorldObjectMesh?> task, long sequence, DownloadUrgency urgency)
        {
            var entry = new CacheEntry(task, sequence, urgency);
            if (task.IsCompleted == false)
            {
                _ = task.ContinueWith(
                    completed =>
                    {
                        if (completed.Status == TaskStatus.RanToCompletion && completed.Result is not null)
                        {
                            return;
                        }

                        entry.FailedTimestamp = Stopwatch.GetTimestamp();
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
            else if (task.Status != TaskStatus.RanToCompletion || task.Result is null)
            {
                entry.FailedTimestamp = Stopwatch.GetTimestamp();
            }

            return entry;
        }

        private async Task<WorldObjectMesh?> DownloadAndDecodeAsync(SecondLifeClient client, AssetKey key, LoadRequest request)
        {
            try
            {
                var sculptKind = key.SculptType & 0x3F;
                if (sculptKind == 5)
                {
                    return await LoadMeshAsync(client, key, request).ConfigureAwait(false);
                }

                if (sculptKind == 6)
                {
                    var gltfAsset = await DownloadAsync(token =>
                        client.Inventory.GetAssetAsync(key.AssetId, ViewerAssetType.Gltf, token), request).ConfigureAwait(false);
                    var bufferIds = SecondLifeGltfMeshDecoder.ReadBufferAssetIds(gltfAsset);
                    var bufferTasks = bufferIds
                        .Select(bufferId => DownloadAsync(token =>
                            client.Inventory.GetAssetAsync(bufferId, ViewerAssetType.GltfBinary, token), request))
                        .ToArray();
                    var buffers = await Task.WhenAll(bufferTasks).ConfigureAwait(false);
                    return await DecodeAsync(() =>
                        SecondLifeGltfMeshDecoder.Decode(gltfAsset, buffers)).ConfigureAwait(false);
                }

                // A local texture id (LT2b) builds from its file, as LLLocalBitmap feeds the sculpt fetch.
                var isLocal = LocalTextureRegistry.Shared.TryGetPath(key.AssetId, out var localSculptPath);
                var isKnownKind = sculptKind <= 4;
                if (isLocal == false && isKnownKind && _sculptMaps?.TryRead(key.AssetId, key.SculptType) is { } finished)
                {
                    return new WorldObjectMesh([], [], [], []) { SculptMap = finished };
                }

                var sculptTexture = isLocal
                    ? await File.ReadAllBytesAsync(localSculptPath!, request.Wanted).ConfigureAwait(false)
                    : await DownloadAsync(token =>
                        client.Inventory.GetTextureAsync(key.AssetId, token), request).ConfigureAwait(false);
                var decoded = await DecodeAsync(() =>
                    SecondLifeAssetMeshDecoder.DecodeSculptMap(sculptTexture, key.SculptType)).ConfigureAwait(false);
                DiagnosticsHub.Record("geometry", "Decoded sculpt map.", new
                {
                    assetId = key.AssetId,
                    sculptType = key.SculptType,
                    width = decoded.SculptMap?.Width,
                    height = decoded.SculptMap?.Height,
                });
                if (isLocal == false && decoded.SculptMap is { } map)
                {
                    _sculptMaps?.Write(key.AssetId, map);
                }

                return decoded;
            }
            catch (OperationCanceledException) when (request.Wanted.IsCancellationRequested)
            {
                return null;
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

        /// <summary>
        /// Loads one mesh asset, preferring the full-asset disk cache and then an HTTP Range fetch of only
        /// the requested LOD block and skin. A server that ignores Range, or any malformed header, falls
        /// back to the normal whole-asset download so behavior never depends on Range support.
        /// </summary>
        private async Task<WorldObjectMesh?> LoadMeshAsync(
            SecondLifeClient client,
            AssetKey key,
            LoadRequest request)
        {
            var token = request.Wanted;
            if (LocalMeshRegistry.Shared.Find(key.AssetId) is { } local)
            {
                return await DecodeAsync(() => SecondLifeAssetMeshDecoder.DecodeMesh(local, key.MeshLod)).ConfigureAwait(false);
            }

            var cached = await client.Inventory
                .TryGetCachedAssetAsync(ViewerAssetType.Mesh, key.AssetId, token)
                .ConfigureAwait(false);
            if (cached is not null)
            {
                return await DecodeAsync(() =>
                    SecondLifeAssetMeshDecoder.DecodeMesh(cached, key.MeshLod)).ConfigureAwait(false);
            }

            // Only this level's blocks; a write keeps the others that are on disk.
            var finerBytes = FinerMeshBytes();
            var stored = _meshBlocks?.TryRead(key.AssetId, layout => SecondLifeAssetMeshDecoder.FinerLodWhereSmall(layout, key.MeshLod, finerBytes));

            try
            {
                return await LoadMeshRangeAsync(client, key, request, stored, finerBytes).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                Interlocked.Increment(ref _meshRangeFallbacks);
                DiagnosticsHub.Record("geometry", "Mesh range load fell back to the full asset.", new
                {
                    assetId = key.AssetId,
                    type = exception.GetType().Name,
                    message = exception.Message,
                });
                var meshAsset = await DownloadAsync(transfer =>
                    client.Inventory.GetAssetAsync(key.AssetId, ViewerAssetType.Mesh, transfer), request).ConfigureAwait(false);
                return await DecodeAsync(() =>
                    SecondLifeAssetMeshDecoder.DecodeMesh(meshAsset, key.MeshLod)).ConfigureAwait(false);
            }
        }

        private async Task<WorldObjectMesh?> LoadMeshRangeAsync(
            SecondLifeClient client,
            AssetKey key,
            LoadRequest request,
            SecondLifeMeshBlockSet? stored,
            int finerBytes)
        {
            const int HeaderRequestBytes = 4096;
            var headerBytes = stored?.Header;
            if (headerBytes is null)
            {
                var headerResponse = await DownloadAsync(
                    transfer => client.Inventory.GetAssetRangeAsync(
                        key.AssetId,
                        ViewerAssetType.Mesh,
                        0,
                        HeaderRequestBytes,
                        transfer),
                    request).ConfigureAwait(false);
                if (headerResponse.Partial == false)
                {
                    // The server ignored Range and sent the whole asset; keep it for warm visits.
                    Interlocked.Increment(ref _meshWholeDownloads);
                    await client.Inventory
                        .StoreCachedAssetAsync(ViewerAssetType.Mesh, key.AssetId, headerResponse.Bytes, request.Wanted)
                        .ConfigureAwait(false);
                    return await DecodeAsync(() =>
                        SecondLifeAssetMeshDecoder.DecodeMesh(headerResponse.Bytes, key.MeshLod)).ConfigureAwait(false);
                }

                headerBytes = headerResponse.Bytes;
            }

            if (SecondLifeAssetMeshDecoder.TryReadLayout(headerBytes, out var layout) == false || layout is null)
            {
                throw new FormatException("MeshHeaderUnreadable");
            }

            var lod = SecondLifeAssetMeshDecoder.FinerLodWhereSmall(layout, key.MeshLod, finerBytes);
            if (lod != key.MeshLod)
            {
                Interlocked.Increment(ref _finerLoads);
            }

            var blocks = stored is null
                ? new Dictionary<string, byte[]>(StringComparer.Ordinal)
                : new Dictionary<string, byte[]>(stored.Blocks, StringComparer.Ordinal);
            // The coarse levels are a few hundred bytes and follow the header, so most came with it
            // (LLMeshRepoThread::fetchMeshLOD reads them from the header's cache entry, mLodInCache).
            var missing = new List<string>(2);
            foreach (var name in GetRequiredMeshBlocks(layout, lod))
            {
                if (blocks.ContainsKey(name))
                {
                    continue;
                }

                if (SecondLifeAssetMeshDecoder.TakeBlock(headerBytes, layout, name) is { } taken)
                {
                    blocks[name] = taken;
                    Interlocked.Increment(ref _headerBlocks);
                }
                else
                {
                    missing.Add(name);
                }
            }

            var fetched = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            if (missing.Count > 0)
            {
                var transfers = await Task.WhenAll(missing.Select(name => FetchMeshBlockAsync(client, key.AssetId, layout, name, request)))
                    .ConfigureAwait(false);
                for (var index = 0; index < missing.Count; index++)
                {
                    blocks[missing[index]] = transfers[index];
                    fetched[missing[index]] = transfers[index];
                }
            }

            var isCached = stored is not null && missing.Count == 0;
            if (isCached)
            {
                Interlocked.Increment(ref _meshBlockCacheHits);
            }

            var (mesh, prepared) = await DecodeAsync(() =>
                (SecondLifeAssetMeshDecoder.DecodeMesh(layout, headerBytes, blocks, lod, out var ready), ready)).ConfigureAwait(false);
            if (_meshBlocks is not null && (isCached == false || prepared is not null))
            {
                foreach (var (name, block) in prepared ?? [])
                {
                    fetched[name] = block;
                    Interlocked.Increment(ref _meshBlocksPrepared);
                }

                _meshBlocks.Write(key.AssetId, new SecondLifeMeshBlockSet(headerBytes, fetched));
            }

            ShareWithOtherLevels(key, mesh, layout, finerBytes);
            return mesh;
        }

        /// <summary>
        /// The physics data the physics shape view draws for a mesh (LLMeshRepository::fetchDecomposition and
        /// fetchPhysicsShape): the <c>physics_convex</c> decomposition, plus the <c>physics_mesh</c> triangles when the
        /// decomposition has no hulls. Null when the asset has neither block.
        /// </summary>
        public async Task<SecondLifeMeshPhysics?> LoadMeshPhysicsAsync(SecondLifeClient client, Guid assetId, CancellationToken token)
        {
            var request = new LoadRequest(false, new DownloadUrgency(0), token);
            var headerBytes = _meshBlocks?.TryReadHeader(assetId);
            if (headerBytes is null)
            {
                var response = await DownloadAsync(
                    transfer => client.Inventory.GetAssetRangeAsync(assetId, ViewerAssetType.Mesh, 0, 4096, transfer),
                    request).ConfigureAwait(false);
                headerBytes = response.Bytes;
            }

            if (SecondLifeAssetMeshDecoder.TryReadLayout(headerBytes, out var layout) == false || layout is null)
            {
                return null;
            }

            IReadOnlyList<Vector3[]> hulls = [];
            Vector3[] baseHull = [];
            Vector3[]? physicsPositions = null;
            uint[]? physicsIndices = null;
            var hasConvex = layout.Blocks.ContainsKey("physics_convex");
            if (hasConvex)
            {
                var block = await FetchMeshBlockAsync(client, assetId, layout, "physics_convex", request).ConfigureAwait(false);
                (hulls, baseHull) = SecondLifeAssetMeshDecoder.DecodeDecomposition(block);
            }

            if (hulls.Count == 0 && layout.Blocks.ContainsKey("physics_mesh"))
            {
                var block = await FetchMeshBlockAsync(client, assetId, layout, "physics_mesh", request).ConfigureAwait(false);
                (physicsPositions, physicsIndices) = SecondLifeAssetMeshDecoder.DecodePhysicsMesh(block);
            }
            else if (hasConvex == false)
            {
                return null;
            }

            return new SecondLifeMeshPhysics(hulls, baseHull, physicsPositions, physicsIndices);
        }

        /// <summary>
        /// Levels made of the same block get the same mesh. An object that comes nearer then keeps its shape through such a step:
        /// nothing is read, decoded or built again.
        /// </summary>
        private void ShareWithOtherLevels(AssetKey key, WorldObjectMesh mesh, SecondLifeMeshLayout layout, int finerBytes)
        {
            WeakReference<WorldObjectMesh>? shared = null;
            lock (_gate)
            {
                foreach (var level in SecondLifeAssetMeshDecoder.LevelsWithSameBlock(layout, key.MeshLod, finerBytes))
                {
                    var other = key with { MeshLod = level };
                    if (_cache.ContainsKey(other) == false)
                    {
                        _evicted[other] = shared ??= new WeakReference<WorldObjectMesh>(mesh);
                    }
                }
            }
        }

        private async Task<byte[]> FetchMeshBlockAsync(
            SecondLifeClient client,
            Guid assetId,
            SecondLifeMeshLayout layout,
            string name,
            LoadRequest request)
        {
            var block = layout.Blocks[name];
            var response = await DownloadAsync(
                transfer => client.Inventory.GetAssetRangeAsync(
                    assetId,
                    ViewerAssetType.Mesh,
                    layout.HeaderSize + block.Offset,
                    block.Size,
                    transfer),
                request).ConfigureAwait(false);
            if (response.Partial == false)
            {
                throw new FormatException("MeshRangeUnsupported");
            }

            Interlocked.Increment(ref _meshRangeFetches);
            if (response.Bytes.Length < block.Size)
            {
                throw new FormatException("MeshBlockTruncated");
            }

            return response.Bytes;
        }

        private static IReadOnlyList<string> GetRequiredMeshBlocks(SecondLifeMeshLayout layout, int requestedLod)
        {
            var required = new List<string>(2);
            foreach (var name in SecondLifeAssetMeshDecoder.GetLodBlockNames(requestedLod))
            {
                if (layout.Blocks.ContainsKey(name) == true)
                {
                    required.Add(name);
                    break;
                }
            }

            if (required.Count == 0)
            {
                throw new FormatException("MeshLodMissingOrInvalid");
            }

            if (layout.Blocks.ContainsKey("skin") == true)
            {
                required.Add("skin");
            }

            return required;
        }

        /// <summary>Downloads are I/O-bound and can run well ahead of the CPU decoders.</summary>
        private async Task<T> DownloadAsync<T>(Func<CancellationToken, Task<T>> download, LoadRequest request)
        {
            var gate = request.Prioritize ? _priorityDownloads : _downloadGate;
            await gate.AcquireAsync(request.Urgency, request.Wanted).ConfigureAwait(false);
            var started = Stopwatch.GetTimestamp();
            var succeeded = false;
            try
            {
                using var transfer = CancellationTokenSource.CreateLinkedTokenSource(request.Wanted);
                transfer.CancelAfter(s_transferTimeout);
                var result = await download(transfer.Token).ConfigureAwait(false);
                succeeded = true;
                return result;
            }
            finally
            {
                if (succeeded == false && request.Wanted.IsCancellationRequested)
                {
                    gate.ReleaseUnmeasured();
                }
                else
                {
                    gate.Release(Stopwatch.GetElapsedTime(started), succeeded);
                }
            }
        }

        private async Task<T> DecodeAsync<T>(Func<T> decode)
        {
            return await WorldWorkBudget.RunAsync(
                WorldWorkPriority.Normal,
                CancellationToken.None,
                decode).ConfigureAwait(false);
        }

        string ITrimmableCache.Name => "geometryService";

        // Most cached meshes are also referenced by scene objects, so trimming only frees those no
        // longer in the scene; keep a working set so revisiting objects does not re-download.
        int ITrimmableCache.TrimPriority => 20;

        long ITrimmableCache.EstimatedBytes => LiveResultBytes;

        /// <summary>Elevated: keep the 128 most recent entries. Critical: keep 32.</summary>
        long ITrimmableCache.Trim(MemoryPressure level)
        {
            return level switch
            {
                MemoryPressure.Critical => TrimCompletedTo(32),
                MemoryPressure.Elevated => TrimCompletedTo(128),
                _ => 0,
            };
        }

        /// <summary>
        /// Evicts least-recently-used completed entries until at most <paramref name="maximumEntries"/>
        /// remain. Returns the estimated bytes of the evicted meshes; a mesh still used by the scene is
        /// not actually freed until those objects go.
        /// </summary>
        internal long TrimCompletedTo(int maximumEntries)
        {
            lock (_gate)
            {
                if (_cache.Count <= maximumEntries)
                {
                    return 0;
                }

                var completed = new List<KeyValuePair<AssetKey, CacheEntry>>(_cache.Count);
                foreach (var pair in _cache)
                {
                    if (pair.Value.Task.IsCompleted == true)
                    {
                        completed.Add(pair);
                    }
                }

                completed.Sort(static (left, right) => left.Value.LastAccess.CompareTo(right.Value.LastAccess));
                long released = 0;
                foreach (var pair in completed)
                {
                    if (_cache.Count <= maximumEntries)
                    {
                        break;
                    }

                    _cache.Remove(pair.Key);
                    if (pair.Value.Task.IsCompletedSuccessfully == true && pair.Value.Task.Result is { } mesh)
                    {
                        released += mesh.EstimateMemoryBytes();
                    }
                }

                return released;
            }
        }

        /// <summary>Requests between two trims of the cache: the cache may exceed its limit by this many finished entries.</summary>
        private const int TrimInterval = 64;

        private int _requestsSinceTrim;
        private readonly List<(long LastAccess, AssetKey Key)> _trimScratch = [];

        private void TrimCompletedEntries()
        {
            // Called under the gate for every new request, on the interface thread. Unfinished loads cannot be
            // evicted, so during a scene load the cache is over its limit at every request; a pass over it for each
            // one (thousands of entries while loads are queued) was 0.27 s of interface-thread time in a 20 s walk
            // through a city. One pass every TrimInterval requests evicts everything that is due, oldest first.
            if (_cache.Count <= MaximumCacheEntries || ++_requestsSinceTrim < TrimInterval)
            {
                return;
            }

            _requestsSinceTrim = 0;
            _trimScratch.Clear();
            foreach (var pair in _cache)
            {
                if (pair.Value.Task.IsCompleted == true)
                {
                    _trimScratch.Add((pair.Value.LastAccess, pair.Key));
                }
            }

            var excess = Math.Min(_cache.Count - MaximumCacheEntries, _trimScratch.Count);
            if (excess > 0)
            {
                _trimScratch.Sort(static (left, right) => left.LastAccess.CompareTo(right.LastAccess));
                for (var index = 0; index < excess; index++)
                {
                    var key = _trimScratch[index].Key;
                    if (_cache.Remove(key, out var removed) == true
                        && removed.Task.IsCompletedSuccessfully == true
                        && removed.Task.Result is { } mesh)
                    {
                        _evicted[key] = new WeakReference<WorldObjectMesh>(mesh);
                    }
                }
            }

            _trimScratch.Clear();
            if (_evicted.Count >= _evictedSweepAt)
            {
                // Drop the entries whose mesh nothing uses any more; they would only be repeat loads.
                List<AssetKey>? dead = null;
                foreach (var pair in _evicted)
                {
                    if (pair.Value.TryGetTarget(out _) == false)
                    {
                        (dead ??= []).Add(pair.Key);
                    }
                }

                if (dead is not null)
                {
                    foreach (var key in dead)
                    {
                        _evicted.Remove(key);
                    }
                }

                _evictedSweepAt = Math.Max(1024, _evicted.Count * 2);
            }
        }

        private readonly record struct AssetKey(Guid AssetId, byte SculptType, int MeshLod);

        /// <param name="Wanted">Cancelled when the scene the load is for is gone.</param>
        private readonly record struct LoadRequest(bool Prioritize, DownloadUrgency Urgency, CancellationToken Wanted);

        private sealed class CacheEntry(Task<WorldObjectMesh?> task, long lastAccess, DownloadUrgency urgency)
        {
            public DownloadUrgency Urgency { get; } = urgency;

            public Task<WorldObjectMesh?> Task { get; } = task;

            public long LastAccess { get; set; } = lastAccess;

            /// <summary>When the load failed (completed with null), for the retry window; 0 otherwise.</summary>
            public long FailedTimestamp { get; set; }
        }
    }
}
