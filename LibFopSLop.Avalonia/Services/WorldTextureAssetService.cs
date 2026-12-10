using System.Diagnostics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    public sealed class WorldTextureAssetService
    {
        private const int MaximumCacheEntries = 256;
        private const long MaximumCacheBytes = 256L * 1024 * 1024;
        private const int MaximumSourceBytes = 32 * 1024 * 1024;
        private const int MaximumDimension = 4096;
        private const int MaximumAvatarBakedDimension = 512;

        // A texture without an on-screen demand bucket yet decodes at the full tier cap; the first demand
        // refresh (within a second) downgrades queued copies that are only visible far away.
        private const int DefaultDownloadPriority = 0;

        private const int InitialDownloadConcurrency = 12;
        private const int MinimumDownloadConcurrency = 4;
        private const int MaximumDownloadConcurrency = 16;

        // Decoding JPEG2000 at full resolution is CPU-bound; leaving a core for the UI and render threads keeps
        // the viewer responsive while a streaming region fills its texture queue.
        private static readonly int s_decodeParallelism = Math.Max(1, Environment.ProcessorCount - 1);

        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, CacheEntry> _cache = [];
        private readonly PriorityQueue<CacheEntry, (int Priority, long Sequence)> _downloads = new();
        private readonly SemaphoreSlim _decodeSlots = new(s_decodeParallelism, s_decodeParallelism);
        private readonly SemaphoreSlim _upgradeSlots = new(2, 2);
        private readonly AdaptiveDownloadConcurrency _downloadConcurrency =
            new(InitialDownloadConcurrency, MinimumDownloadConcurrency, MaximumDownloadConcurrency);
        private readonly DecodedTextureDiskCache? _diskCache;
        private int _maximumDecodedDimension = 1024;
        private int _activeDownloads;
        private long _accessSequence;
        private long _completedBytes;
        private long _demandUpgrades;
        private long _demandDowngrades;
        private long _completedDownloads;
        private long _textureUpgrades;

        /// <summary>Number of queued downloads moved to a better bucket by on-screen demand.</summary>
        public long DemandUpgrades => Interlocked.Read(ref _demandUpgrades);

        /// <summary>Textures that were re-decoded at a higher dimension after coming closer to the camera.</summary>
        public long TextureUpgrades => Interlocked.Read(ref _textureUpgrades);

        /// <summary>Raised when a demand upgrade replaces a texture with a higher-resolution decode.</summary>
        public event Action<WorldTextureAsset>? TextureUpgraded;

        /// <summary>Queued downloads deferred after their surface left the view cone.</summary>
        public long DemandDowngrades => Interlocked.Read(ref _demandDowngrades);

        /// <summary>Textures that finished downloading and decoding successfully.</summary>
        public long CompletedDownloads => Interlocked.Read(ref _completedDownloads);

        /// <summary>Downloads waiting for a window slot, excluding those already in flight.</summary>
        public int QueuedDownloads
        {
            get
            {
                lock (_gate)
                {
                    return _downloads.Count;
                }
            }
        }

        /// <summary>
        /// Demand bucket for a surface: 0 for large or near coverage through 3 for tiny/distant surfaces,
        /// and 4 for surfaces outside the view cone so visible work wins while they are hidden.
        /// </summary>
        public static int DemandPriority(float projectedRadiusOverDistance, bool offScreen)
        {
            if (offScreen == true)
            {
                return 4;
            }

            return projectedRadiusOverDistance >= 0.25f
                ? 0
                : projectedRadiusOverDistance >= 0.08f
                    ? 1
                    : projectedRadiusOverDistance >= 0.02f
                        ? 2
                        : 3;
        }

        /// <summary>Current adaptive texture-download window, between 4 and 16 requests.</summary>
        public int DownloadConcurrency => _downloadConcurrency.Limit;

        /// <summary>Texture downloads currently in flight.</summary>
        public int ActiveDownloads
        {
            get
            {
                lock (_gate)
                {
                    return _activeDownloads;
                }
            }
        }

        internal WorldTextureAssetService(DecodedTextureDiskCache? diskCache = null)
        {
            _diskCache = diskCache;
        }

        /// <summary>
        /// Largest dimension kept after decoding world textures. It matches the renderer's GPU upload cap by
        /// default, so full-resolution RGBA is not held on the CPU only to be downscaled on upload; the Low
        /// quality tier lowers it to 512 px and Ultra raises it to 2048 px.
        /// </summary>
        public int MaximumDecodedDimension
        {
            get => _maximumDecodedDimension;
            set => _maximumDecodedDimension = Math.Clamp(value, 128, MaximumDimension);
        }

        /// <summary>Decoded-texture cap for a quality tier: Low 512 px, Balanced/High 1024 px, Ultra 2048 px.</summary>
        public static int SelectDecodeDimension(int qualityLevel)
        {
            return qualityLevel <= 0 ? 512 : qualityLevel >= 3 ? 2048 : 1024;
        }

        /// <summary>
        /// Decode dimension for one on-screen demand bucket. Near/large surfaces (0) keep the tier cap;
        /// distant or tiny surfaces decode at 512/256/128 px and upgrade if they later come closer.
        /// </summary>
        public static int SelectDemandDecodeDimension(int demandPriority, int maximumDecodedDimension)
        {
            var cap = Math.Clamp(maximumDecodedDimension, 128, MaximumDimension);
            return demandPriority switch
            {
                <= 0 => cap,
                1 => Math.Min(cap, 512),
                2 => Math.Min(cap, 256),
                _ => Math.Min(cap, 128),
            };
        }

        public Task<WorldTextureAsset?> GetAsync(SecondLifeClient client, Guid assetId, CancellationToken cancellationToken, bool prioritize = false)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (assetId == Guid.Empty)
            {
                return Task.FromResult<WorldTextureAsset?>(null);
            }

            return GetOrCreateAsync(
                assetId,
                dimension => DownloadAndDecodeAsync(
                    assetId,
                    token => client.Inventory.GetTextureAsync(assetId, token),
                    maximumDimension: dimension,
                    retain: false,
                    writeDiskCache: dimension >= MaximumDecodedDimension),
                fixedDimension: null,
                cancellationToken,
                prioritize);
        }

        /// <summary>
        /// Fetches a server-baked avatar texture from the login's agent-appearance service. These assets are not
        /// available through ViewerAsset or the public texture CDN; the service URL embeds the avatar and part.
        /// </summary>
        public Task<WorldTextureAsset?> GetAvatarBakedAsync(
            SecondLifeClient client,
            Guid avatarId,
            string textureName,
            Guid assetId,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (avatarId == Guid.Empty || assetId == Guid.Empty)
            {
                return Task.FromResult<WorldTextureAsset?>(null);
            }

            return GetOrCreateAsync(
                assetId,
                _ => DownloadAndDecodeAsync(
                    assetId,
                    token => client.Inventory.GetAvatarBakedTextureAsync(avatarId, textureName, assetId, token),
                    maximumDimension: MaximumAvatarBakedDimension,
                    retain: true,
                    writeDiskCache: true),
                fixedDimension: MaximumAvatarBakedDimension,
                cancellationToken,
                prioritize: true);
        }

        private async Task<WorldTextureAsset?> GetOrCreateAsync(
            Guid assetId,
            Func<int, Task<WorldTextureAsset?>> create,
            int? fixedDimension,
            CancellationToken cancellationToken,
            bool prioritize)
        {
            Task<WorldTextureAsset?> task;
            lock (_gate)
            {
                if (_cache.TryGetValue(assetId, out var existing) == true)
                {
                    existing.LastAccess = ++_accessSequence;
                    task = existing.Task;
                    if (prioritize && existing.Priority > 0 && !existing.Started)
                    {
                        existing.Priority = 0;
                        _downloads.Enqueue(existing, (0, existing.LastAccess));
                    }
                }
                else
                {
                    var entry = new CacheEntry(create, fixedDimension, ++_accessSequence, prioritize ? 0 : DefaultDownloadPriority);
                    task = entry.Task;
                    _cache[assetId] = entry;
                    _downloads.Enqueue(entry, (entry.Priority, entry.LastAccess));
                    _ = task.ContinueWith(
                        completed => RecordCompletion(assetId, entry, completed),
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                    TrimCompletedEntries();
                }
                StartQueuedDownloads();
            }

            var texture = await task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return prioritize && texture is not null && !texture.Retain
                ? texture with { Retain = true }
                : texture;
        }

        /// <summary>
        /// Applies on-screen demand buckets (lower downloads first) to queued textures. Priorities move both
        /// ways: a texture that leaves the view cone can fall behind on-screen work, and re-entering the view
        /// restores it. Completed textures that were decoded at a low dimension for a distant surface are
        /// re-decoded when demand improves. Repeated calls with unchanged demand do nothing.
        /// </summary>
        public void UpdateDemand(IReadOnlyDictionary<Guid, int> demand)
        {
            ArgumentNullException.ThrowIfNull(demand);
            List<(Guid AssetId, CacheEntry Entry, int Priority)>? upgrades = null;
            lock (_gate)
            {
                var changed = false;
                foreach (var pair in demand)
                {
                    if (pair.Value < 0 || _cache.TryGetValue(pair.Key, out var entry) == false)
                    {
                        continue;
                    }

                    if (entry.Task.IsCompleted == true)
                    {
                        if (entry.FixedDimension is null
                            && entry.UpgradeInFlight == false
                            && entry.RequestedDimension is int decodedDimension
                            && SelectDemandDecodeDimension(pair.Value, MaximumDecodedDimension) > decodedDimension)
                        {
                            entry.UpgradeInFlight = true;
                            (upgrades ??= []).Add((pair.Key, entry, pair.Value));
                        }

                        continue;
                    }

                    if (entry.Started == true || pair.Value == entry.Priority)
                    {
                        continue;
                    }

                    if (pair.Value < entry.Priority)
                    {
                        Interlocked.Increment(ref _demandUpgrades);
                    }
                    else
                    {
                        Interlocked.Increment(ref _demandDowngrades);
                    }

                    entry.Priority = pair.Value;
                    _downloads.Enqueue(entry, (pair.Value, ++_accessSequence));
                    changed = true;
                }

                if (changed == true)
                {
                    StartQueuedDownloads();
                }
            }

            if (upgrades is not null)
            {
                foreach (var upgrade in upgrades)
                {
                    StartTextureUpgrade(upgrade.AssetId, upgrade.Entry, upgrade.Priority);
                }
            }
        }

        /// <summary>
        /// Re-decodes a completed low-detail texture at the dimension its improved demand calls for and
        /// publishes the replacement through <see cref="TextureUpgraded"/>. Upgrades are capped at two
        /// concurrent decodes so a camera turn does not flood the CPU.
        /// </summary>
        private void StartTextureUpgrade(Guid assetId, CacheEntry entry, int demandPriority)
        {
            var target = SelectDemandDecodeDimension(demandPriority, MaximumDecodedDimension);
            if (entry.RequestedDimension is not int currentDimension || target <= currentDimension)
            {
                entry.UpgradeInFlight = false;
                return;
            }

            Interlocked.Increment(ref _textureUpgrades);
            _ = Task.Run(async () =>
            {
                await _upgradeSlots.WaitAsync().ConfigureAwait(false);
                try
                {
                    var asset = await entry.Download(target).ConfigureAwait(false);
                    if (asset is null)
                    {
                        return;
                    }

                    lock (_gate)
                    {
                        if (_cache.TryGetValue(assetId, out var current) == false || ReferenceEquals(current, entry) == false)
                        {
                            return;
                        }

                        _completedBytes += asset.RetainedByteCount - entry.ByteCount;
                        entry.ByteCount = asset.RetainedByteCount;
                        entry.RequestedDimension = target;
                        entry.UpgradedAsset = asset;
                    }

                    TextureUpgraded?.Invoke(asset);
                }
                finally
                {
                    entry.UpgradeInFlight = false;
                    _upgradeSlots.Release();
                }
            });
        }

        private void StartQueuedDownloads()
        {
            while (_activeDownloads < _downloadConcurrency.Limit && _downloads.TryDequeue(out var entry, out _))
            {
                if (entry.Started)
                {
                    continue;
                }

                entry.Started = true;
                _activeDownloads++;
                _ = CompleteDownloadAsync(entry);
            }
        }

        private async Task CompleteDownloadAsync(CacheEntry entry)
        {
            var started = Stopwatch.GetTimestamp();
            var succeeded = false;
            try
            {
                // The demand bucket at start time picks the decode cap; a texture that comes closer later
                // is re-decoded by the upgrade path in UpdateDemand.
                var dimension = entry.FixedDimension
                    ?? SelectDemandDecodeDimension(entry.Priority, MaximumDecodedDimension);
                entry.RequestedDimension = dimension;
                entry.Completion.SetResult(await entry.Download(dimension).ConfigureAwait(false));
                succeeded = true;
            }
            catch (Exception exception)
            {
                entry.Completion.SetException(exception);
            }
            finally
            {
                lock (_gate)
                {
                    _activeDownloads--;
                    // End-to-end completion (fetch, decode, mip chain) is the pressure signal: when assets
                    // are finishing quickly the window grows, when they stall or fail it shrinks.
                    _downloadConcurrency.Record(Stopwatch.GetElapsedTime(started), succeeded);
                    StartQueuedDownloads();
                }
            }
        }

        private async Task<WorldTextureAsset?> DownloadAndDecodeAsync(
            Guid assetId,
            Func<CancellationToken, Task<byte[]>> download,
            int maximumDimension,
            bool retain,
            bool writeDiskCache)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var cacheDimension = Math.Clamp(maximumDimension, 128, MaximumDimension);
                if (_diskCache is not null)
                {
                    // A warm decoded cache hit skips the network fetch, the JPEG2000 decode, mip generation
                    // and (for version-2 entries) the BC compression pass.
                    var cached = await _diskCache.TryReadAsync(assetId, cacheDimension, timeout.Token).ConfigureAwait(false);
                    if (cached is not null)
                    {
                        if (cached.Compressed is not null)
                        {
                            return cached with { Retain = retain };
                        }

                        var cachedMips = cached.MipLevels ?? BuildMipLevels(cached.Width, cached.Height, cached.Rgba);
                        WorldCompressedTexture? cachedCompressed;
                        await _decodeSlots.WaitAsync(timeout.Token).ConfigureAwait(false);
                        try
                        {
                            cachedCompressed = CompressForGpu(cached.Width, cached.Height, cached.Rgba, cached.HasAlpha, cachedMips);
                        }
                        finally
                        {
                            _decodeSlots.Release();
                        }

                        return cached with
                        {
                            Retain = retain,
                            MipLevels = cachedMips,
                            Compressed = cachedCompressed,
                        };
                    }
                }

                var bytes = await download(timeout.Token).ConfigureAwait(false);
                if (bytes.Length == 0 || bytes.Length > MaximumSourceBytes)
                {
                    DiagnosticsHub.Record("texture", "Texture source size was rejected.", new
                    {
                        assetId,
                        bytes = bytes.Length,
                        maximum = MaximumSourceBytes,
                    });
                    return null;
                }

                DecodedTextureResult decodedResult;
                await _decodeSlots.WaitAsync(timeout.Token).ConfigureAwait(false);
                try
                {
                    decodedResult = await Task.Run(() =>
                    {
                        var image = TextureImageService.DecodeTextureToRgba(bytes, maximumDimension);
                        if (image is null)
                        {
                            return default;
                        }
                        if (Math.Max(image.Width, image.Height) > maximumDimension)
                        {
                            image = Downsample(image, maximumDimension);
                        }

                        // Build the mip chain on the decode worker so the render thread can upload it
                        // without a glGenerateMipmap stall for every power-of-two texture. S3TC payloads are
                        // built here too; only the render thread's glCompressedTexImage2D remains.
                        var mipLevels = BuildMipLevels(image.Width, image.Height, image.Rgba);
                        return new DecodedTextureResult(
                            image,
                            mipLevels,
                            CompressForGpu(image.Width, image.Height, image.Rgba, image.HasAlpha, mipLevels));
                    }, timeout.Token).ConfigureAwait(false);
                }
                finally
                {
                    _decodeSlots.Release();
                }

                var decoded = decodedResult.Image;
                if (decoded is null
                    || decoded.Width > MaximumDimension
                    || decoded.Height > MaximumDimension
                    || decoded.Rgba.LongLength > MaximumCacheBytes)
                {
                    DiagnosticsHub.Record("texture", "Texture decoding was rejected.", new
                    {
                        assetId,
                        sourceBytes = bytes.Length,
                        width = decoded?.Width,
                        height = decoded?.Height,
                        decodedBytes = decoded?.Rgba.LongLength,
                    });
                    return null;
                }

                var asset = new WorldTextureAsset(assetId, decoded.Width, decoded.Height, decoded.Rgba, decoded.HasAlpha)
                {
                    Retain = retain,
                    MipLevels = decodedResult.MipLevels,
                    Compressed = decodedResult.Compressed,
                };
                // Demand-capped decodes are transient: writing a 128/256/512 px copy would replace a
                // higher-resolution cached variant, so only full-detail decodes (and avatar bakes)
                // populate the decoded disk cache.
                if (_diskCache is not null && writeDiskCache == true)
                {
                    await _diskCache.WriteAsync(asset, cacheDimension, CancellationToken.None).ConfigureAwait(false);
                }

                return asset;
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("texture", "Texture download or decode failed.", new
                {
                    assetId,
                    type = exception.GetType().Name,
                    status = (exception as GridException)?.HttpStatus,
                    message = exception.Message,
                });
                Debug.WriteLine($"World texture {assetId} could not be loaded: {exception}");
                return null;
            }
        }

        /// <summary>Box-filter downscale used to keep several avatars' baked textures inside the CPU/GPU budgets.</summary>
        private static TextureImageService.DecodedTexture Downsample(TextureImageService.DecodedTexture source, int maximumDimension)
        {
            if (source.Width <= 0
                || source.Height <= 0
                || source.Rgba.Length != checked(source.Width * source.Height * 4)
                || maximumDimension <= 0)
            {
                return source;
            }

            var scale = maximumDimension / (float)Math.Max(source.Width, source.Height);
            var width = Math.Max(1, (int)Math.Round(source.Width * scale));
            var height = Math.Max(1, (int)Math.Round(source.Height * scale));
            if (width == source.Width && height == source.Height)
            {
                return source;
            }

            var pixels = new byte[checked(width * height * 4)];
            for (var y = 0; y < height; y++)
            {
                var sourceYStart = y * source.Height / height;
                var sourceYEnd = Math.Max(sourceYStart + 1, (y + 1) * source.Height / height);
                for (var x = 0; x < width; x++)
                {
                    var sourceXStart = x * source.Width / width;
                    var sourceXEnd = Math.Max(sourceXStart + 1, (x + 1) * source.Width / width);
                    long red = 0;
                    long green = 0;
                    long blue = 0;
                    long alpha = 0;
                    var count = 0;
                    for (var sourceY = sourceYStart; sourceY < sourceYEnd; sourceY++)
                    {
                        var rowOffset = sourceY * source.Width * 4;
                        for (var sourceX = sourceXStart; sourceX < sourceXEnd; sourceX++)
                        {
                            var offset = rowOffset + sourceX * 4;
                            red += source.Rgba[offset];
                            green += source.Rgba[offset + 1];
                            blue += source.Rgba[offset + 2];
                            alpha += source.Rgba[offset + 3];
                            count++;
                        }
                    }

                    var destinationOffset = (y * width + x) * 4;
                    pixels[destinationOffset] = (byte)(red / count);
                    pixels[destinationOffset + 1] = (byte)(green / count);
                    pixels[destinationOffset + 2] = (byte)(blue / count);
                    pixels[destinationOffset + 3] = (byte)(alpha / count);
                }
            }

            return new TextureImageService.DecodedTexture(width, height, pixels, source.HasAlpha);
        }

        /// <summary>
        /// Box-filtered mip chain (levels 1..n down to 1x1) for power-of-two textures, generated on the decode
        /// worker. The renderer uploads these levels instead of calling glGenerateMipmap on the render thread.
        /// Non-power-of-two textures keep their existing no-mip sampling.
        /// </summary>
        private static IReadOnlyList<byte[]>? BuildMipLevels(int width, int height, byte[] rgba)
        {
            if (IsPowerOfTwo(width) == false
                || IsPowerOfTwo(height) == false
                || (width <= 1 && height <= 1)
                || rgba.Length != checked(width * height * 4))
            {
                return null;
            }

            var levels = new List<byte[]>();
            var source = rgba;
            var sourceWidth = width;
            var sourceHeight = height;
            while (sourceWidth > 1 || sourceHeight > 1)
            {
                var nextWidth = Math.Max(1, sourceWidth / 2);
                var nextHeight = Math.Max(1, sourceHeight / 2);
                var next = new byte[checked(nextWidth * nextHeight * 4)];
                for (var y = 0; y < nextHeight; y++)
                {
                    var sourceY0 = y * 2;
                    var sourceY1 = Math.Min(sourceY0 + 1, sourceHeight - 1);
                    for (var x = 0; x < nextWidth; x++)
                    {
                        var sourceX0 = x * 2;
                        var sourceX1 = Math.Min(sourceX0 + 1, sourceWidth - 1);
                        var offset00 = (sourceY0 * sourceWidth + sourceX0) * 4;
                        var offset01 = (sourceY0 * sourceWidth + sourceX1) * 4;
                        var offset10 = (sourceY1 * sourceWidth + sourceX0) * 4;
                        var offset11 = (sourceY1 * sourceWidth + sourceX1) * 4;
                        var destinationOffset = (y * nextWidth + x) * 4;
                        for (var channel = 0; channel < 4; channel++)
                        {
                            next[destinationOffset + channel] = (byte)(
                                (source[offset00 + channel]
                                    + source[offset01 + channel]
                                    + source[offset10 + channel]
                                    + source[offset11 + channel] + 2) / 4);
                        }
                    }
                }

                levels.Add(next);
                source = next;
                sourceWidth = nextWidth;
                sourceHeight = nextHeight;
            }

            return levels;
        }

        private static bool IsPowerOfTwo(int value)
        {
            return value > 0 && (value & (value - 1)) == 0;
        }

        private static WorldCompressedTexture? CompressForGpu(
            int width,
            int height,
            byte[] rgba,
            bool hasAlpha,
            IReadOnlyList<byte[]>? mipLevels)
        {
            // Compression is unconditional: textures can decode before the World tab initializes GL, and
            // the renderer decides at upload time whether the context accepts S3TC. Doing it here keeps
            // the payload on the texture so an already-cached texture can still upload compressed.
            return WorldTextureCompressor.Compress(width, height, rgba, hasAlpha, mipLevels);
        }

        private readonly record struct DecodedTextureResult(
            TextureImageService.DecodedTexture? Image,
            IReadOnlyList<byte[]>? MipLevels,
            WorldCompressedTexture? Compressed);

        private void RecordCompletion(Guid assetId, CacheEntry entry, Task<WorldTextureAsset?> completed)
        {
            lock (_gate)
            {
                if (_cache.TryGetValue(assetId, out var current) == false || ReferenceEquals(current, entry) == false)
                {
                    return;
                }

                entry.ByteCount = completed.Status == TaskStatus.RanToCompletion ? completed.Result?.RetainedByteCount ?? 0 : 0;
                _completedBytes += entry.ByteCount;
                if (completed.Status == TaskStatus.RanToCompletion && completed.Result is not null)
                {
                    Interlocked.Increment(ref _completedDownloads);
                }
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

        private sealed class CacheEntry(Func<int, Task<WorldTextureAsset?>> download, int? fixedDimension, long lastAccess, int priority)
        {
            private WorldTextureAsset? _upgradedAsset;
            private Task<WorldTextureAsset?>? _upgradedTask;

            public Func<int, Task<WorldTextureAsset?>> Download { get; } = download;

            /// <summary>Set for textures with a fixed decode size (avatar bakes); they never demand-upgrade.</summary>
            public int? FixedDimension { get; } = fixedDimension;

            public TaskCompletionSource<WorldTextureAsset?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public Task<WorldTextureAsset?> Task => _upgradedTask ?? Completion.Task;

            public bool Started { get; set; }

            /// <summary>Download bucket; lower runs sooner and only improves.</summary>
            public int Priority { get; set; } = priority;

            public long LastAccess { get; set; } = lastAccess;

            public long ByteCount { get; set; }

            /// <summary>The dimension this entry was decoded at, for later demand upgrades.</summary>
            public int? RequestedDimension { get; set; }

            /// <summary>An upgrade decode is running; further demand updates leave it alone.</summary>
            public bool UpgradeInFlight { get; set; }

            /// <summary>The higher-resolution replacement, returned to callers after an upgrade.</summary>
            public WorldTextureAsset? UpgradedAsset
            {
                get => _upgradedAsset;
                set
                {
                    _upgradedAsset = value;
                    _upgradedTask = value is null ? null : System.Threading.Tasks.Task.FromResult<WorldTextureAsset?>(value);
                }
            }
        }
    }
}
