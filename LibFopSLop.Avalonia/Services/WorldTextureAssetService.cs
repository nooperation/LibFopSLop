using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    public sealed class WorldTextureAssetService : ITrimmableCache
    {
        // Entries outlive their pixels: a released entry keeps only its decode dimension, preview/refine state and
        // download delegates (a few hundred bytes), which demand upgrades and preview refinement need. Capping the
        // entries at 256 evicted nearly every texture of a crowded region (7,000+ at London City) right after it
        // completed, so no preview was ever refined (progressiveRefinements 0). Pixels are bounded by bytes below;
        // entries by the scene's texture cap.
        private const int MaximumCacheEntries = 32_768;
        // The scene keeps only the BC payload once a texture is uploaded, but this cache's entries still hold
        // the decoded RGBA (~3 MB each), so a large cap duplicated ~275 MB live; re-requests are served by the
        // decoded-texture disk cache. Note the cap also bounds the largest single decoded result kept.
        private const long MaximumCacheBytes = 96L * 1024 * 1024;
        private const int MaximumSourceBytes = 32 * 1024 * 1024;
        private const int MaximumDimension = 4096;
        private const int MaximumAvatarBakedDimension = 512;

        /// <summary>
        /// Lite mode: the skins of avatars further than a few metres, most of which are pictures of 256 pixels there.
        /// </summary>
        private const int LiteAvatarBakedDimension = 256;

        /// <summary>
        /// The self avatar's bakes decode up to this size. The official viewer boosts its own bakes
        /// (BOOST_AVATAR_BAKED_SELF >= BOOST_HIGH skips the resolution clamp, llviewertexture.cpp:1755) and
        /// sizes remote bakes from the avatar's pixel area; remote bakes stay at 512 here to bound memory
        /// (a 1024 RGBA bake with mips is ~5.3 MB, eleven slots per avatar).
        /// </summary>
        public const int MaximumSelfAvatarBakedDimension = 1024;
        // Output levels at or above this many pixels (e.g. a 1024x1024 downsample) are split across
        // free work-budget slots; smaller levels (including most mip levels) are cheaper inline than
        // the task handoff overhead.
        private const long ParallelFilterPixels = 512L * 1024;

        // A texture without an on-screen demand bucket yet decodes at the full tier cap; the first demand
        // refresh (within a second) downgrades queued copies that are only visible far away.
        private const int DefaultDownloadPriority = 0;

        // BOOST_AVATAR_BAKED (llviewertexture.cpp): server bakes decide whether an avatar leaves the
        // loading cloud, so they download ahead of every world texture bucket.
        internal const int BakedDownloadPriority = -1;

        // The official fetcher retries a failed texture instead of caching the failure; these are the
        // waits before the 1st, 2nd and later retries of one id. Bakes stop retrying on their own after
        // MaximumBakeRetries; world textures retry whenever they are requested or demanded again.
        private static readonly TimeSpan[] s_retryDelays =
        [
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(15),
            TimeSpan.FromSeconds(60),
        ];
        private const int MaximumBakeRetries = 5;
        private const int MaximumFailureEntries = 4096;
        private static readonly TimeSpan s_refusedRetryDelay = TimeSpan.FromMinutes(10);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _refusedAssets = new();
        private long _refusedDownloads;

        /// <summary>Failures answered with HTTP 403/404/410; these back off for ten minutes instead of one.</summary>
        public long RefusedDownloads => Interlocked.Read(ref _refusedDownloads);

        /// <summary>Marks an id the grid refused (HTTP 403/404/410); its failure entry then backs off for ten minutes.</summary>
        internal void MarkRefused(Guid assetId) => _refusedAssets.TryAdd(assetId, 0);

        /// <summary>
        /// HTTP 403/404/410 from either the capability client (<see cref="GridException"/>) or a plain
        /// <see cref="System.Net.Http.HttpRequestException"/> (the texture fetch path raises the latter, so London City's
        /// 28 refused textures were retried on the 5/15/60 s failure backoff instead of the 10-minute refusal delay).
        /// </summary>
        internal static bool IsRefusal(Exception exception) => exception switch
        {
            GridException { HttpStatus: 403 or 404 or 410 } => true,
            System.Net.Http.HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone } => true,
            _ => false,
        };

        // Only the network fetch is bounded; the wait for a work-budget slot and the decode itself are not,
        // so a decode starved during the login burst is no longer cancelled (T2).
        private static readonly TimeSpan s_fetchTimeout = TimeSpan.FromSeconds(45);

        // A slot covers the probe and the network fetch only; it is released before the decode
        // (ReleaseSlotAfterFetch), so the window follows fetch time. The official viewer keeps up to 40 texture
        // requests in flight without pipelining, 100 with it (lltexturefetch.cpp HTTP_*_REQUESTS_HIGH_WATER).
        private const int InitialDownloadConcurrency = 12;
        private const int MinimumDownloadConcurrency = 4;
        private static readonly bool s_legacyFetchSlots = Environment.GetEnvironmentVariable("LIBFOPSLOP_TEXTURE_FETCH_SLOTS") == "legacy";
        // LIBFOPSLOP_TEXTURE_FETCH_SLOTS=legacy: slots held through the decode, window 4-16 (A/B only).
        private static readonly int MaximumDownloadConcurrency = s_legacyFetchSlots ? 16 : 32;

        // Fetched codestreams waiting for or in a decode; new network loads wait while this many are pending, so a
        // fetch window wider than decode throughput cannot pile up undecoded bytes.
        private const int MaximumAwaitingDecode = 48;
        private int _awaitingDecode;

        // Coarse first (lite mode): what waits is mostly the first 8 KB of a file, so the line may be long. Then the fetches do not wait
        // for the decodes, and the average colour of everything is known early (TextureColors).
        private const int MaximumAwaitingCoarse = 4096;
        private const long MaximumAwaitingBytes = 32L * 1024 * 1024;
        private long _awaitingBytes;
        private readonly PriorityLine _decodeLine = new(WorldWorkBudget.Capacity + 1);
        private static readonly AsyncLocal<DownloadSlot?> s_slot = new();

        private sealed class DownloadSlot(long started, CacheEntry entry)
        {
            public CacheEntry Entry { get; } = entry;

            /// <summary>Size of what was fetched, counted in _awaitingBytes.</summary>
            public int Bytes { get; set; }

            public long Started { get; } = started;

            public bool Released { get; set; }
        }

        private readonly Lock _gate = new();
        private readonly Dictionary<TextureKey, CacheEntry> _cache = [];
        private readonly Dictionary<TextureKey, FailedTexture> _failures = [];
        private readonly PriorityQueue<CacheEntry, (int Priority, long Sequence)> _downloads = new();
        // Decode/mip/compression work shares the process-wide CPU work budget with mesh builds and
        // static-cell workers; the budget leaves two cores for the render thread, UI and GC.
        // Upgrades mostly wait for the network. Two at a time took 30 s for the 350 of a turn in a city; the nearest go
        // first.
        private const int UpgradeConcurrency = 8;
        private readonly SemaphoreSlim _upgradeSlots = new(UpgradeConcurrency, UpgradeConcurrency);
        private readonly PauseGate _pause = new();
        private readonly AdaptiveDownloadConcurrency _downloadConcurrency =
            new(InitialDownloadConcurrency, MinimumDownloadConcurrency, MaximumDownloadConcurrency);
        private readonly DecodedTextureDiskCache? _diskCache;
        private int _maximumDecodedDimension = 1024;
        private int _activeDownloads;
        // Likely disk-cache hits (DecodedTextureDiskCache.MayContain) run in their own lane: a warm London City login
        // left them 43 s (p50) in the network queue behind loads waiting for a decode slot, for a 7 ms read.
        private readonly PriorityQueue<CacheEntry, (int Priority, long Sequence)> _cachedDownloads = new();
        private const int CacheLaneConcurrency = 4;
        private int _activeCacheLoads;
        private long _cacheLaneStarts;
        private long _cacheLaneNetworkFetches;
        private static readonly AsyncLocal<bool> s_inCacheLane = new();
        private static readonly AsyncLocal<bool> s_noLowerCache = new();
        private long _accessSequence;
        private long _completedBytes;
        private long _demandUpgrades;
        private long _demandDowngrades;
        private long _completedDownloads;
        private long _textureUpgrades;
        private int _pendingUpgrades;
        private long _releasedReloads;

        // Diagnostics: decode work (disk-cache read or JPEG2000 decode) per asset, to spot textures that keep
        // reloading in a settled scene.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (int Count, int Dimension, int Network)> _loadCounts = new();
        private long _previewCacheHits;
        private long _progressivePreviews;
        private long _progressiveFallbacks;
        private long _progressiveRefinements;
        private long _decodedAllocatedBytes;
        private long _decodeImageAllocatedBytes;
        private long _decodeMipAllocatedBytes;
        private long _decodeCompressAllocatedBytes;
        private long _lastMipDecodeTicks;
        private long _lastCompressDecodeTicks;
        private long _jpeg2000DecodeTicksTotal;
        private long _jpeg2000Decodes;
        private readonly (long Count, long Ticks)[] _decodesBySize = new (long, long)[12];
        private static readonly TimeSpan s_slowDecode = TimeSpan.FromMilliseconds(50);
        private long _bcCompressTicksTotal;
        private long _bcCompressions;
        private long _bcCompressSkippedNoBcHost;
        private long _bcCompressSkippedNotSmaller;
        private long _bcCompressSkippedInvalid;
        private long _previewDecodeAllocatedBytes;
        private long _fullDecodeAllocatedBytes;
        private long _smallAssetPreviewSkips;

        // Below this total asset size a preview decode is a net loss: the whole asset arrives in
        // roughly the same number of round trips, and every preview decode re-parses the codestream
        // and runs tier-1 on its received packets before the full decode repeats the work.
        private const int SmallAssetWholeDownloadBytes = 48 * 1024;

        /// <summary>Worker-thread bytes allocated by JPEG2000 decode, mip generation and BC compression.</summary>
        public long DecodedAllocatedBytes => Interlocked.Read(ref _decodedAllocatedBytes);

        /// <summary>Of <see cref="DecodedAllocatedBytes"/>: decode + downsample into managed RGBA.</summary>
        public long DecodeImageAllocatedBytes => Interlocked.Read(ref _decodeImageAllocatedBytes);

        /// <summary>Of <see cref="DecodedAllocatedBytes"/>: RGBA mip-chain construction.</summary>
        public long DecodeMipAllocatedBytes => Interlocked.Read(ref _decodeMipAllocatedBytes);

        /// <summary>Of <see cref="DecodedAllocatedBytes"/>: BC1/BC3 block compression.</summary>
        public long DecodeCompressAllocatedBytes => Interlocked.Read(ref _decodeCompressAllocatedBytes);

        /// <summary>Wall-clock milliseconds spent building the mip chain for the latest decoded texture.</summary>
        public double DecodeMipLastMilliseconds =>
            Interlocked.Read(ref _lastMipDecodeTicks) * 1000.0 / Stopwatch.Frequency;

        /// <summary>Wall-clock milliseconds spent BC-compressing the latest decoded texture chain.</summary>
        public double DecodeCompressLastMilliseconds =>
            Interlocked.Read(ref _lastCompressDecodeTicks) * 1000.0 / Stopwatch.Frequency;

        /// <summary>Cumulative wall-clock milliseconds spent in JPEG2000 decode (decoder A/B metric).</summary>
        public double Jpeg2000DecodeTotalMilliseconds =>
            Interlocked.Read(ref _jpeg2000DecodeTicksTotal) * 1000.0 / Stopwatch.Frequency;

        /// <summary>Decodes and their milliseconds by the size asked for, avatar skins apart.</summary>
        public object[] DescribeDecodesBySize() =>
        [
            .. _decodesBySize
                .Select(static (item, index) => new { size = 128 << (index % 6), bake = index >= 6, decodes = item.Count, milliseconds = item.Ticks / 1000 })
                .Where(static item => item.decodes > 0),
        ];

        /// <summary>JPEG2000 decodes counted in <see cref="Jpeg2000DecodeTotalMilliseconds"/>.</summary>
        public long Jpeg2000Decodes => Interlocked.Read(ref _jpeg2000Decodes);

        /// <summary>Textures whose BC1/BC3 chain was built by the decode workers (fresh decodes and warm-cache rebuilds).</summary>
        public long BcCompressions => Interlocked.Read(ref _bcCompressions);

        /// <summary>Compressions skipped because a GL context already reported no S3TC support.</summary>
        public long BcCompressionSkipsNoBcHost => Interlocked.Read(ref _bcCompressSkippedNoBcHost);

        /// <summary>Compressions skipped because the BC payload would not be smaller than the RGBA (sub-block textures).</summary>
        public long BcCompressionSkipsNotSmaller => Interlocked.Read(ref _bcCompressSkippedNotSmaller);

        /// <summary>Compressions skipped or failed for dimensions the compressor rejects.</summary>
        public long BcCompressionSkipsInvalid => Interlocked.Read(ref _bcCompressSkippedInvalid);

        /// <summary>Cumulative wall-clock milliseconds spent in BC compression on the decode workers.</summary>
        public double BcCompressionMillisecondsTotal =>
            Interlocked.Read(ref _bcCompressTicksTotal) * 1000.0 / Stopwatch.Frequency;

        /// <summary>Of <see cref="DecodedAllocatedBytes"/>: progressive prefix preview decodes.</summary>
        public long PreviewDecodeAllocatedBytes => Interlocked.Read(ref _previewDecodeAllocatedBytes);

        /// <summary>Of <see cref="DecodedAllocatedBytes"/>: whole-asset (and refinement) decodes.</summary>
        public long FullDecodeAllocatedBytes => Interlocked.Read(ref _fullDecodeAllocatedBytes);

        /// <summary>Previews skipped because the whole asset is small enough to fetch directly.</summary>
        public long SmallAssetPreviewSkips => Interlocked.Read(ref _smallAssetPreviewSkips);

        private long _failedDownloads;
        private long _retriedDownloads;
        private long _suppressedRetries;

        /// <summary>Downloads or decodes that produced no texture; each schedules a retry instead of caching null.</summary>
        public long FailedDownloads => Interlocked.Read(ref _failedDownloads);

        /// <summary>Failed textures that were downloaded again after their backoff.</summary>
        public long RetriedDownloads => Interlocked.Read(ref _retriedDownloads);

        /// <summary>Requests answered with no texture because the id was still inside its retry backoff.</summary>
        public long SuppressedRetries => Interlocked.Read(ref _suppressedRetries);

        /// <summary>Ids waiting for a retry after a failed download or decode.</summary>
        public int FailedEntryCount
        {
            get
            {
                lock (_gate)
                {
                    return _failures.Count;
                }
            }
        }

        /// <summary>Clock for the retry backoff in Stopwatch ticks; tests replace it.</summary>
        internal Func<long> Clock { get; set; } = Stopwatch.GetTimestamp;

        /// <summary>The wait before retrying a texture that has failed <paramref name="failures"/> times.</summary>
        internal static TimeSpan RetryDelay(int failures)
        {
            return s_retryDelays[Math.Clamp(failures, 1, s_retryDelays.Length) - 1];
        }

        /// <summary>What a progressive Range response should do next.</summary>
        public enum ProgressiveRangeDecision
        {
            /// <summary>The response already holds the whole asset; decode it once without a preview.</summary>
            DecodeWholeAsset,
            /// <summary>The asset is small; skip the preview decode and fetch the whole asset.</summary>
            DownloadWholeAsset,
            /// <summary>Decode the prefix as a preview and refine later.</summary>
            Preview,
        }

        /// <summary>
        /// Decides whether a Range response is worth a preview decode. A preview decode is
        /// thrown away once the full asset arrives, so for a small asset that the
        /// demand pass will refine anyway (one preview decode plus one full decode) the whole asset is
        /// cheaper to fetch directly. Small assets that will not be refined keep their preview: it
        /// saves downloading the whole asset even though it costs the same single decode.
        /// </summary>
        internal static ProgressiveRangeDecision DecideProgressiveRange(
            long? totalBytes,
            int receivedBytes,
            bool willRefine)
        {
            if (totalBytes is not { } total || receivedBytes <= 0)
            {
                return ProgressiveRangeDecision.Preview;
            }

            if (receivedBytes >= total)
            {
                return ProgressiveRangeDecision.DecodeWholeAsset;
            }

            return willRefine && total <= SmallAssetWholeDownloadBytes
                ? ProgressiveRangeDecision.DownloadWholeAsset
                : ProgressiveRangeDecision.Preview;
        }

        /// <summary>Previews served from a codestream prefix instead of a whole-asset download.</summary>
        public long ProgressivePreviews => Interlocked.Read(ref _progressivePreviews);

        /// <summary>Demand-capped requests where Range was unavailable/ignored or the prefix undecodable.</summary>
        public long ProgressiveFallbacks => Interlocked.Read(ref _progressiveFallbacks);

        /// <summary>
        /// Background refinements started for previews whose on-screen demand justifies the full download.
        /// A refinement is the normal full fetch decoded at the demand dimension, published through
        /// <see cref="TextureUpgraded"/> like any other demand upgrade.
        /// </summary>
        public long ProgressiveRefinements => Interlocked.Read(ref _progressiveRefinements);

        // Read once: the variable is a launch-time switch, and the per-request lookup showed in UI-thread profiles.
        private static readonly string? s_progressiveTexturesSetting =
            Environment.GetEnvironmentVariable(ProgressiveTexturesEnvironmentVariable);

        private static bool ProgressiveTexturesEnabled => IsProgressiveTexturesEnabled(s_progressiveTexturesSetting);

        /// <summary>Environment variable that opts out of (0/false/off) or forces (2) progressive previews.</summary>
        internal const string ProgressiveTexturesEnvironmentVariable = "LIBFOPSLOP_PROGRESSIVE_TEXTURES";

        /// <summary>
        /// Demand-capped progressive previews are on by default (validated live at Moose Beach on
        /// 2026-12-11: 79 previews, 0 fallbacks, 0 warnings, crisp captures, textures settled to 0).
        /// <c>LIBFOPSLOP_PROGRESSIVE_TEXTURES=0</c> (or false/off) restores whole-asset downloads;
        /// <c>=2</c> additionally forces previews for full-detail surfaces as a diagnostics mode.
        /// </summary>
        internal static bool IsProgressiveTexturesEnabled(string? value)
        {
            return string.Equals(value, "0", StringComparison.Ordinal) == false
                && string.Equals(value, "false", StringComparison.OrdinalIgnoreCase) == false
                && string.Equals(value, "off", StringComparison.OrdinalIgnoreCase) == false;
        }

        /// <summary>Diagnostics override (env value 2): use the progressive preview for full-detail surfaces too.</summary>
        private static bool ProgressiveForceAll =>
            string.Equals(s_progressiveTexturesSetting, "2", StringComparison.Ordinal);

        /// <summary>Number of queued downloads moved to a better bucket by on-screen demand.</summary>
        public long DemandUpgrades => Interlocked.Read(ref _demandUpgrades);

        /// <summary>Textures that were re-decoded at a higher dimension after coming closer to the camera.</summary>
        public long TextureUpgrades => Interlocked.Read(ref _textureUpgrades);

        /// <summary>Those of them that wait or run.</summary>
        public int PendingUpgrades => Volatile.Read(ref _pendingUpgrades);

        /// <summary>Requests that reloaded an entry whose pixels the memory budget had released.</summary>
        public long ReleasedReloads => Interlocked.Read(ref _releasedReloads);

        /// <summary>Assets loaded more than once (disk-cache read or decode), most repeated first.</summary>
        public object DescribeRepeatedLoads(int top)
        {
            var repeated = _loadCounts.Where(pair => pair.Value.Count > 1).ToArray();
            return new
            {
                distinct = _loadCounts.Count,
                repeatedAssets = repeated.Length,
                repeatedLoads = repeated.Sum(pair => pair.Value.Count - 1),
                // Network fetches beyond the first per asset: each is a decoded-disk-cache miss for a texture seen before.
                repeatedNetworkLoads = _loadCounts.Sum(pair => Math.Max(pair.Value.Network - 1, 0)),
                top = repeated
                    .OrderByDescending(pair => pair.Value.Count)
                    .Take(top)
                    .Select(pair => new { id = pair.Key, loads = pair.Value.Count, network = pair.Value.Network, lastDimension = pair.Value.Dimension })
                    .ToArray(),
            };
        }

        private void CountLoad(Guid assetId, int dimension, bool network)
        {
            _loadCounts.AddOrUpdate(
                assetId,
                (1, dimension, network ? 1 : 0),
                (_, value) => (value.Count + 1, dimension, value.Network + (network ? 1 : 0)));
        }

        /// <summary>Progressive previews served from the decoded disk cache instead of a range fetch.</summary>
        public long PreviewCacheHits => Interlocked.Read(ref _previewCacheHits);

        /// <summary>Diagnostics: decoded assets currently retained by the session cache.</summary>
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

        /// <summary>Diagnostics: completed decoded bytes the cache is budgeting against.</summary>
        public long CachedBytes
        {
            get
            {
                lock (_gate)
                {
                    return _completedBytes;
                }
            }
        }

        /// <summary>
        /// Diagnostics: bytes held by demand-upgraded replacements. Entries can retain both the
        /// originally decoded asset and its upgrade, so this is the part the byte budget does not
        /// otherwise see.
        /// </summary>
        public long UpgradedBytes
        {
            get
            {
                lock (_gate)
                {
                    long bytes = 0;
                    foreach (var entry in _cache.Values)
                    {
                        bytes += entry.UpgradedAsset?.RetainedByteCount ?? 0;
                    }

                    return bytes;
                }
            }
        }

        /// <summary>
        /// Diagnostics: bytes actually reachable from completed entry results. Compare with
        /// <see cref="CachedBytes"/>; a much larger value means a completion path bypassed the byte
        /// budget and the cache is over-retaining decoded assets.
        /// </summary>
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
                            && entry.Task.Result is { } asset)
                        {
                            bytes += asset.RetainedByteCount;
                        }
                    }

                    return bytes;
                }
            }
        }

        /// <summary>The network is back: failed downloads, except the ones the grid refused, need not wait any longer.</summary>
        public void RetryFailuresSoon()
        {
            lock (_gate)
            {
                var now = Clock();
                foreach (var pair in _failures.Where(static pair => pair.Value.IsRefused == false).ToArray())
                {
                    _failures[pair.Key] = pair.Value with { Attempts = 0, RetryAt = now };
                }
            }
        }

        /// <summary>Diagnostics: drops every cached download so the next request re-decodes.</summary>
        public int ClearCache()
        {
            lock (_gate)
            {
                var count = _cache.Count;
                _cache.Clear();
                _failures.Clear();
                _downloads.Clear();
                _cachedDownloads.Clear();
                _completedBytes = 0;
                return count;
            }
        }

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
                    return _downloads.Count + _cachedDownloads.Count;
                }
            }
        }

        /// <summary>The lowest demand bucket: after everything visible, at 128 pixels.</summary>
        internal const int OffScreenPriority = 4;

        /// <summary>
        /// Demand bucket for a surface: 0 for large or near coverage through 3 for tiny/distant surfaces,
        /// and 4 for surfaces outside the view cone so visible work wins while they are hidden.
        /// </summary>
        public static int DemandPriority(float projectedRadiusOverDistance, bool offScreen)
        {
            if (offScreen == true)
            {
                return OffScreenPriority;
            }

            return projectedRadiusOverDistance >= 0.25f
                ? 0
                : projectedRadiusOverDistance >= 0.08f
                    ? 1
                    : projectedRadiusOverDistance >= 0.02f
                        ? 2
                        : 3;
        }

        /// <summary>Current adaptive texture-download window (network fetches in flight), between 4 and 32.</summary>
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

        public void SetDiskCacheLimit(long bytes) => _diskCache?.SetLimit(bytes);

        public long MeasureDiskCache() => _diskCache?.Measure() ?? 0;

        public long ClearDiskCache() => (_diskCache?.Clear() ?? 0) + TextureColors.Shared.Clear();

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

        private volatile bool _fittingReads;

        /// <summary>
        /// Lite mode: a texture is read from the decoded cache at the size it is uploaded at, not at the tier's largest. Of 1,300
        /// textures read at 512 pixels in a city some 90 were near enough for it; the card got 256 pixels of the others.
        /// </summary>
        public bool FittingReads
        {
            get => _fittingReads;
            set => _fittingReads = value;
        }

        /// <summary>The smallest size a warm texture is read at while <see cref="FittingReads"/> is on: what lite mode uploads at least.</summary>
        internal const int FittingReadFloor = Controls.WorldViewport.LiteDemandUploadDimension;

        /// <summary>The size a texture wanted at <paramref name="wanted"/> pixels is looked up at first in the decoded cache.</summary>
        internal static int SelectWarmDimension(int wanted, int largest, bool fitting) =>
            fitting ? Math.Min(largest, Math.Max(wanted, FittingReadFloor)) : largest;

        private volatile bool _coarseFirst;
        private long _coarseStarts;
        private long _coarseSkins;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, RoughSkin> _roughSkins = new();

        /// <summary>
        /// Lite mode: while many textures wait, each comes at <see cref="CoarseDimension"/> from the beginning of its file first,
        /// and what is wanted larger follows when nothing else is left to decode. On two processors in a city 246 textures at
        /// 512 pixels took 13.6 s, and 2,500 small ones that need 7 s together stood behind them.
        /// </summary>
        public bool CoarseFirst
        {
            get => _coarseFirst;
            set => _coarseFirst = value;
        }

        /// <summary>A region is being entered: everything comes coarse first, before the line has grown.</summary>
        public bool IsSettling
        {
            get => _isSettling;
            set => _isSettling = value;
        }

        private volatile bool _isSettling;

        internal const int CoarseDimension = 128;

        /// <summary>
        /// The smallest size that is worth two decodes: 256 pixels from the beginning of the file take 9 ms, against 5 ms for the
        /// coarse picture and 21 ms for the whole file later.
        /// </summary>
        private const int CoarseFrom = 512;
        private const int CoarseBytes = 8192;

        /// <summary>With fewer loads waiting than this, each comes at its size at once.</summary>
        internal const int CoarseBacklog = 32;

        /// <summary>World textures and avatar skins that came coarse first.</summary>
        public (long World, long Skins) CoarseStarts => (Interlocked.Read(ref _coarseStarts), Interlocked.Read(ref _coarseSkins));

        private WorldWorkPriority UpgradePriority => _coarseFirst ? WorldWorkPriority.Low : WorldWorkPriority.Normal;

        /// <summary>A skin of which only a rough picture was made yet: its file, and the one job that makes the finished one.</summary>
        private sealed record RoughSkin(byte[] Bytes, int Dimension, bool PixelsRequired)
        {
            public Lazy<Task>? Finish { get; set; }
        }

        private volatile bool _savesData;
        private volatile IReadOnlySet<Guid> _fullDetail = new HashSet<Guid>();

        /// <summary>
        /// For a metered connection: new textures come one step coarser than their size on the screen asks for, and only their
        /// beginning is fetched, never the whole asset. What is there already stays, and the next <see cref="UpdateDemand"/>
        /// after it is switched off makes up for it.
        /// </summary>
        public bool SavesData
        {
            get => _savesData;
            set => _savesData = value;
        }

        /// <summary>What <see cref="SavesData"/> leaves alone: a HUD cannot be read otherwise.</summary>
        internal void SetFullDetail(IReadOnlySet<Guid> textures) => _fullDetail = textures;

        private bool IsReduced(Guid assetId) => _savesData && _fullDetail.Contains(assetId) == false;

        private int DemandDimension(Guid assetId, int demandPriority) =>
            SelectDemandDecodeDimension(IsReduced(assetId) ? Math.Max(demandPriority, 0) + 1 : demandPriority, MaximumDecodedDimension);

        /// <param name="pixelsRequired">
        /// False for callers that only upload the texture (the world scene): a result with a compressed chain
        /// this host can upload then carries no RGBA, only the alpha-mask verdict and the pick mask. A later
        /// caller that needs the pixels reloads them.
        /// </param>
        /// <param name="demandPriority">
        /// The caller's demand bucket for this texture (<see cref="DemandPriority"/>), when it already knows one.
        /// A new load then queues and decodes at that bucket's dimension from the start instead of at the tier cap
        /// until the next demand update reaches it, which a load that starts at once never waits for.
        /// </param>
        public Task<WorldTextureAsset?> GetAsync(
            SecondLifeClient client,
            Guid assetId,
            CancellationToken cancellationToken,
            bool prioritize = false,
            bool pixelsRequired = true,
            int? demandPriority = null)
        {
            var startPriority = prioritize ? 0 : Math.Clamp(demandPriority ?? DefaultDownloadPriority, 0, 4);
            ArgumentNullException.ThrowIfNull(client);
            if (assetId == Guid.Empty)
            {
                return Task.FromResult<WorldTextureAsset?>(null);
            }

            if (assetId == LocalTextureRegistry.DefaultTexture || LocalTextureRegistry.Shared.IsRemoved(assetId))
            {
                // IMG_DEFAULT is a viewer-made image, never on the asset service: LLViewerTexture::initClass fills it
                // with 0x7f grey (llviewertexture.cpp:384-410). A removed local texture's ids show it too
                // (LL_LOCAL_REPLACE_ON_DEL). Keyed by the requested id, since the scene applies by asset id.
                return Task.FromResult<WorldTextureAsset?>(DefaultImage(assetId));
            }

            if (LocalTextureRegistry.Shared.TryGetPath(assetId, out var localPath))
            {
                // A local texture (LT1): the file replaces the grid fetch. It is never written to the decoded disk cache,
                // since a changed file gets a new id and the old one is dropped.
                return GetOrCreateAsync(
                    new TextureKey(assetId, Bake: false),
                    dimension => DownloadAndDecodeAsync(
                        assetId,
                        token => File.ReadAllBytesAsync(localPath, token),
                        maximumDimension: dimension,
                        retain: false,
                        writeDiskCache: false,
                        pixelsRequired: pixelsRequired),
                    fixedDimension: null,
                    cancellationToken,
                    startPriority,
                    retainResult: prioritize,
                    fullDownload: null,
                    pixelsRequired: pixelsRequired);
            }

            var progressive = ProgressiveTexturesEnabled;
            var progressiveForceAll = ProgressiveForceAll;
            Task<WorldTextureAsset?> FullDownload(int dimension) => DownloadAndDecodeAsync(
                assetId,
                token => client.Inventory.GetTextureAsync(assetId, token),
                maximumDimension: dimension,
                retain: false,
                // Every whole-asset decode is cached, per dimension (the file name carries it): a reload
                // after a payload release and the next visit then skip the JPEG2000 decode.
                writeDiskCache: true,
                pixelsRequired: pixelsRequired);
            // A first load may start from a smaller cached decode (refined like a progressive preview); a refinement
            // (FullDownload above) must not.
            Task<WorldTextureAsset?> InitialFullDownload(int dimension) => DownloadAndDecodeAsync(
                assetId,
                token => client.Inventory.GetTextureAsync(assetId, token),
                maximumDimension: dimension,
                retain: false,
                writeDiskCache: true,
                pixelsRequired: pixelsRequired,
                allowLowerCached: progressive);
            return GetOrCreateAsync(
                new TextureKey(assetId, Bake: false),
                dimension => progressive && (progressiveForceAll || IsReduced(assetId) || dimension < MaximumDecodedDimension)
                    ? DownloadProgressivePreviewAsync(client, assetId, dimension, pixelsRequired)
                    : InitialFullDownload(dimension),
                fixedDimension: null,
                cancellationToken,
                startPriority,
                retainResult: prioritize,
                fullDownload: progressive ? FullDownload : null,
                pixelsRequired: pixelsRequired,
                coarse: progressive == false || pixelsRequired ? CoarseUse.Never : prioritize == false && demandPriority is not null ? CoarseUse.UntilDemand : CoarseUse.UntilIdle);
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
            CancellationToken cancellationToken,
            int maximumDimension = MaximumAvatarBakedDimension,
            bool pixelsRequired = true,
            bool startOnly = false)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (avatarId == Guid.Empty || assetId == Guid.Empty)
            {
                return Task.FromResult<WorldTextureAsset?>(null);
            }

            maximumDimension = Math.Clamp(maximumDimension, LiteAvatarBakedDimension, MaximumSelfAvatarBakedDimension);
            var bakeKey = new TextureKey(assetId, Bake: true);
            lock (_gate)
            {
                if (_cache.TryGetValue(bakeKey, out var existing) == true
                    && ShouldRedecodeBake(existing, maximumDimension, _bakeSourceDimensions.TryGetValue(assetId, out var source) ? source : 0))
                {
                    // A nearer avatar now wants a sharper level than the cached decode, or a boosted one
                    // moved away and drops back to the remote cap (V11): drop the entry so this request
                    // decodes the wanted size (the decoded disk cache is keyed by size).
                    _cache.Remove(bakeKey);
                    _completedBytes -= existing.ByteCount;
                    Interlocked.Increment(ref _bakeUpgrades);
                    DiagnosticsHub.Record("avatar-texture", "Baked avatar texture re-decoded.", new
                    {
                        avatarId,
                        assetId,
                        from = existing.FixedDimension,
                        to = maximumDimension,
                        source,
                    });
                }
            }

            return GetOrCreateAsync(
                bakeKey,
                _ => DownloadAndDecodeAsync(
                    assetId,
                    token => startOnly
                        ? client.Inventory.GetAvatarBakedTextureStartAsync(avatarId, textureName, assetId, SelectBakeStart(maximumDimension), token)
                        : client.Inventory.GetAvatarBakedTextureAsync(avatarId, textureName, assetId, token),
                    maximumDimension: maximumDimension,
                    retain: true,
                    writeDiskCache: true,
                    bake: true,
                    pixelsRequired: pixelsRequired),
                fixedDimension: maximumDimension,
                cancellationToken,
                BakedDownloadPriority,
                retainResult: true,
                pixelsRequired: pixelsRequired);
        }

        /// <summary>
        /// Finishes a skin that came coarse first (<see cref="CoarseFirst"/>), after everything else that waits for a decode; the
        /// next request then gets it.
        /// </summary>
        public Task FinishAvatarBakedAsync(Guid assetId)
        {
            if (_roughSkins.TryGetValue(assetId, out var skin) == false)
            {
                return Task.CompletedTask;
            }

            lock (skin)
            {
                skin.Finish ??= new Lazy<Task>(() => FinishAsync(assetId, skin));
            }

            return skin.Finish.Value;
        }

        private async Task FinishAsync(Guid assetId, RoughSkin skin)
        {
            WorldTextureAsset? finished = null;
            try
            {
                finished = await DecodeAssetBytesAsync(
                    assetId,
                    skin.Bytes,
                    skin.Dimension,
                    retain: true,
                    writeDiskCache: true,
                    CancellationToken.None,
                    bake: true,
                    pixelsRequired: skin.PixelsRequired,
                    priority: WorldWorkPriority.Low).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // The rough picture stays
                DiagnosticsHub.Record("texture", "A skin could not be finished.", new
                {
                    assetId,
                    type = exception.GetType().Name,
                    message = exception.Message,
                });
            }
            finally
            {
                _roughSkins.TryRemove(new KeyValuePair<Guid, RoughSkin>(assetId, skin));
            }

            if (finished is null)
            {
                return;
            }

            lock (_gate)
            {
                if (_cache.TryGetValue(new TextureKey(assetId, Bake: true), out var entry)
                    && entry.PayloadReleased == false
                    && entry.Task.IsCompletedSuccessfully
                    && entry.Task.Result is { Preview: true })
                {
                    _completedBytes += finished.RetainedByteCount - entry.ByteCount;
                    entry.ByteCount = finished.RetainedByteCount;
                    entry.UpgradedAsset = finished;
                }
            }
        }

        /// <summary>
        /// How much of a skin's file is read for a size: the picture then differs from the whole file's at that size by 0.2 of
        /// 255 on average (the worst tenth of 186 skins and large textures by 0.9), and takes two thirds of the time to decode.
        /// </summary>
        internal static int SelectBakeStart(int dimension) => Math.Max(dimension, 128) * dimension;

        /// <summary>
        /// The size an avatar's skins are decoded at. A skin of 1024 or 2048 pixels takes 200-500 ms at 512 on a laptop
        /// core, and a crowd brings hundreds of them.
        /// </summary>
        internal static int SelectBakeDimension(bool isSelf, bool isNear, bool lite) => (isSelf || isNear, lite) switch
        {
            (true, false) => MaximumSelfAvatarBakedDimension,
            (false, true) => LiteAvatarBakedDimension,
            _ => MaximumAvatarBakedDimension,
        };

        /// <summary>
        /// True when a completed bake should be decoded again for <paramref name="requestedDimension"/>:
        /// upward when it was clamped at a smaller cap and the source is (or may be) larger, downward
        /// when it holds more texels than the requested cap.
        /// </summary>
        internal static bool ShouldRedecodeBake(int? fixedDimension, WorldTextureAsset? current, int requestedDimension, int sourceDimension)
        {
            if (fixedDimension is not { } cachedDimension || cachedDimension == requestedDimension || current is null)
            {
                return false;
            }

            var decoded = Math.Max(current.Width, current.Height);
            if (cachedDimension < requestedDimension)
            {
                // A decode smaller than its cap was the whole source; otherwise it was clamped (or
                // exactly the cap), and the source size recorded at download decides.
                return decoded >= cachedDimension && (sourceDimension == 0 || sourceDimension > cachedDimension);
            }

            return decoded > requestedDimension;
        }

        private static bool ShouldRedecodeBake(CacheEntry existing, int requestedDimension, int sourceDimension)
        {
            return existing.PayloadReleased == false
                && existing.Task.IsCompletedSuccessfully
                && existing.Task.Result is not null
                // A rough first picture says nothing about the size of the source
                && (existing.Task.Result.Preview
                    ? existing.FixedDimension != requestedDimension
                    : ShouldRedecodeBake(existing.FixedDimension, existing.Task.Result, requestedDimension, sourceDimension));
        }

        /// <summary>Bakes re-decoded at another size (nearer or farther avatar) since start-up.</summary>
        public long BakeUpgrades => Interlocked.Read(ref _bakeUpgrades);

        private long _bakeUpgrades;

        // Largest source dimension of each downloaded bake (J2K header), for ShouldUpgradeBake.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _bakeSourceDimensions = new();

        /// <summary>
        /// Test seam: requests one texture through the cache with an arbitrary download, as a world texture or
        /// as a bake, so key separation, priorities and the failure backoff can be checked without a grid.
        /// </summary>
        /// <summary>Test seam: one decode of JPEG2000 bytes as a world texture, without the disk cache write.</summary>
        internal Task<WorldTextureAsset?> DecodeForTestAsync(byte[] bytes, int maximumDimension, bool pixelsRequired, Guid? assetId = null)
        {
            return DecodeAssetBytesAsync(assetId ?? Guid.NewGuid(), bytes, maximumDimension, retain: false, writeDiskCache: false, CancellationToken.None, pixelsRequired: pixelsRequired);
        }

        internal Task<WorldTextureAsset?> GetForTestAsync(
            Guid assetId,
            bool bake,
            Func<int, Task<WorldTextureAsset?>> download,
            Func<int, Task<WorldTextureAsset?>>? fullDownload = null,
            bool pixelsRequired = true,
            int demandPriority = DefaultDownloadPriority,
            CoarseUse coarse = CoarseUse.Never)
        {
            return GetOrCreateAsync(
                new TextureKey(assetId, bake),
                download,
                fixedDimension: bake ? MaximumAvatarBakedDimension : null,
                CancellationToken.None,
                bake ? BakedDownloadPriority : demandPriority,
                retainResult: bake,
                fullDownload: fullDownload,
                pixelsRequired: pixelsRequired,
                coarse: coarse);
        }

        /// <summary>Test seam: an avatar skin from the bytes of its file.</summary>
        internal Task<WorldTextureAsset?> GetSkinForTestAsync(Guid assetId, byte[] bytes, int dimension)
        {
            return GetOrCreateAsync(
                new TextureKey(assetId, Bake: true),
                _ => DownloadAndDecodeAsync(assetId, _ => Task.FromResult(bytes), dimension, retain: true, writeDiskCache: false, bake: true, pixelsRequired: false),
                fixedDimension: dimension,
                CancellationToken.None,
                BakedDownloadPriority,
                retainResult: true,
                pixelsRequired: false);
        }

        private const int DefaultImageDimension = 8;
        private static readonly byte[] s_defaultImageRgba = CreateDefaultImageRgba();

        private static byte[] CreateDefaultImageRgba()
        {
            var rgba = new byte[DefaultImageDimension * DefaultImageDimension * 4];
            for (var index = 0; index < rgba.Length; index += 4)
            {
                rgba[index] = 0x7f;
                rgba[index + 1] = 0x7f;
                rgba[index + 2] = 0x7f;
                rgba[index + 3] = 0xff;
            }

            return rgba;
        }

        /// <summary>The solid grey IMG_DEFAULT image under <paramref name="assetId"/> (a fresh array: the scene may keep it).</summary>
        public static WorldTextureAsset DefaultImage(Guid assetId)
        {
            return new WorldTextureAsset(assetId, DefaultImageDimension, DefaultImageDimension, (byte[])s_defaultImageRgba.Clone(), HasAlpha: false);
        }

        private async Task<WorldTextureAsset?> GetOrCreateAsync(
            TextureKey key,
            Func<int, Task<WorldTextureAsset?>> create,
            int? fixedDimension,
            CancellationToken cancellationToken,
            int priority,
            bool retainResult,
            Func<int, Task<WorldTextureAsset?>>? fullDownload = null,
            bool pixelsRequired = true,
            CoarseUse coarse = CoarseUse.Never)
        {
            var texture = await GetOrCreateCoreAsync(key, create, fixedDimension, cancellationToken, priority, retainResult, fullDownload, pixelsRequired, coarse).ConfigureAwait(false);
            if (pixelsRequired == true && IsUploadOnly(texture) == true)
            {
                // This caller joined an upload-only load that was still in flight; the completed entry is now
                // reloaded with pixels.
                Interlocked.Increment(ref _pixelReloads);
                texture = await GetOrCreateCoreAsync(key, create, fixedDimension, cancellationToken, priority, retainResult, fullDownload, pixelsRequired).ConfigureAwait(false);
            }

            return texture;
        }

        /// <summary>A compressed result without RGBA (an upload-only read), which a pixel reader cannot use.</summary>
        private static bool IsUploadOnly(WorldTextureAsset? texture)
        {
            return texture is { Rgba.Length: 0, Compressed: not null };
        }

        /// <summary>Loads that needed pixels and found an upload-only entry, so read the texture again.</summary>
        public long PixelReloads => Interlocked.Read(ref _pixelReloads);

        private long _pixelReloads;

        private async Task<WorldTextureAsset?> GetOrCreateCoreAsync(
            TextureKey key,
            Func<int, Task<WorldTextureAsset?>> create,
            int? fixedDimension,
            CancellationToken cancellationToken,
            int priority,
            bool retainResult,
            Func<int, Task<WorldTextureAsset?>>? fullDownload,
            bool pixelsRequired,
            CoarseUse coarse = CoarseUse.Never)
        {
            Task<WorldTextureAsset?> task;
            lock (_gate)
            {
                if (_cache.TryGetValue(key, out var existing) == true
                    && existing.PayloadReleased == false
                    && existing.FixedDimension is null
                    && existing.UpgradeInFlight == false
                    && existing.Task.IsCompletedSuccessfully == true
                    && (existing.Task.Result is { Compressed.IsReleased: true }
                        || (pixelsRequired == true && IsUploadOnly(existing.Task.Result) == true)))
                {
                    // Also taken when this caller needs pixels the completed upload-only entry does not hold.
                    // The scene dropped this asset's payload in place after the GPU upload and the notice
                    // has not arrived yet; the cached asset can no longer be uploaded.
                    _completedBytes -= existing.ByteCount;
                    existing.ByteCount = 0;
                    existing.ReleasePayload();
                }

                if (existing is not null && existing.PayloadReleased == true)
                {
                    // The memory budget dropped this entry's decoded pixels. Load it again at the quality
                    // it had reached, never as a fresh low-detail preview: the scene may still hold the
                    // full texture and a preview arriving now would replace it (visible as flicker).
                    task = StartEntryLocked(key, create, fullDownload, fixedDimension, priority, attempts: 0, publishOnComplete: false);
                    var restarted = _cache[key];
                    restarted.RestoreDimension = existing.RequestedDimension;
                    restarted.RestoreFull = existing.ProgressivePreview == false;
                    restarted.ProgressiveRefined = existing.ProgressiveRefined;
                    Interlocked.Increment(ref _releasedReloads);
                }
                else if (existing is not null)
                {
                    existing.LastAccess = ++_accessSequence;
                    task = existing.Task;
                    if (priority < existing.Priority && !existing.Started)
                    {
                        existing.Priority = priority;
                        EnqueueDownloadLocked(existing, (priority, existing.LastAccess));
                    }
                }
                else if (_failures.TryGetValue(key, out var failed) == true && Clock() < failed.RetryAt)
                {
                    // Still inside this id's backoff: answer without another download. The retry runs when
                    // the id is requested or demanded after the wait (bakes also on the demand sweep).
                    Interlocked.Increment(ref _suppressedRetries);
                    return null;
                }
                else
                {
                    var attempts = 0;
                    if (_failures.Remove(key, out var retried) == true)
                    {
                        attempts = retried.Attempts;
                        Interlocked.Increment(ref _retriedDownloads);
                    }

                    task = StartEntryLocked(key, create, fullDownload, fixedDimension, priority, attempts, publishOnComplete: false);
                    _cache[key].Coarse = coarse;
                }
                StartQueuedDownloads();
            }

            var texture = await task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return retainResult && texture is not null && !texture.Retain
                ? texture with { Retain = true }
                : texture;
        }

        private Task<WorldTextureAsset?> StartEntryLocked(
            TextureKey key,
            Func<int, Task<WorldTextureAsset?>> create,
            Func<int, Task<WorldTextureAsset?>>? fullDownload,
            int? fixedDimension,
            int priority,
            int attempts,
            bool publishOnComplete)
        {
            var entry = new CacheEntry(create, fullDownload, fixedDimension, ++_accessSequence, priority)
            {
                Attempts = attempts,
                PublishOnComplete = publishOnComplete,
                TraceId = key.Bake ? Guid.Empty : key.Id,
            };
            TextureLoadTrace.Queued(entry.TraceId);
            var task = entry.Task;
            _cache[key] = entry;
            entry.CacheLane = key.Bake == false && _diskCache?.MayContain(key.Id) == true;
            EnqueueDownloadLocked(entry, (entry.Priority, entry.LastAccess));
            _ = task.ContinueWith(
                completed => RecordCompletion(key, entry, completed),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            TrimCompletedEntries();
            return task;
        }

        /// <summary>
        /// Restarts failed downloads whose backoff has passed: world textures the current demand still asks
        /// for, and avatar bakes (which demand never lists) up to <see cref="MaximumBakeRetries"/> times. The
        /// replacement is published through <see cref="TextureUpgraded"/> because its original callers
        /// already received null.
        /// </summary>
        private void RetryDueFailuresLocked(IReadOnlyDictionary<Guid, int> demand)
        {
            if (_failures.Count == 0)
            {
                return;
            }

            var now = Clock();
            List<KeyValuePair<TextureKey, FailedTexture>>? due = null;
            foreach (var pair in _failures)
            {
                if (now < pair.Value.RetryAt || _cache.ContainsKey(pair.Key) == true)
                {
                    continue;
                }

                var wanted = pair.Key.Bake
                    ? pair.Value.Attempts <= MaximumBakeRetries
                    : demand.TryGetValue(pair.Key.Id, out var demandPriority) && demandPriority >= 0;
                if (wanted == true)
                {
                    (due ??= []).Add(pair);
                }
            }

            if (due is null)
            {
                return;
            }

            foreach (var pair in due)
            {
                _failures.Remove(pair.Key);
                Interlocked.Increment(ref _retriedDownloads);
                var priority = pair.Key.Bake
                    ? BakedDownloadPriority
                    : demand.GetValueOrDefault(pair.Key.Id, pair.Value.Priority);
                _ = StartEntryLocked(
                    pair.Key,
                    pair.Value.Create,
                    pair.Value.FullDownload,
                    pair.Value.FixedDimension,
                    priority,
                    pair.Value.Attempts,
                    publishOnComplete: true);
            }

            StartQueuedDownloads();
        }

        /// <summary>
        /// Applies on-screen demand buckets (lower downloads first) to queued textures. Priorities move both
        /// ways: a texture that leaves the view cone can fall behind on-screen work, and re-entering the view
        /// restores it. Completed textures that were decoded at a low dimension for a distant surface are
        /// re-decoded when demand improves. Repeated calls with unchanged demand do nothing.
        /// </summary>
        /// <summary>
        /// Drops a completed texture from the in-memory cache so the next request downloads/decodes it
        /// again (LLVOAvatar::reloadAvatar's restart_texture_fetch). An in-flight download keeps running
        /// for its existing callers; the disk cache may still satisfy the fresh request unless
        /// <paramref name="alsoFromDisk"/> is set.
        /// </summary>
        public bool Forget(Guid assetId, bool alsoFromDisk = false)
        {
            if (alsoFromDisk)
            {
                _diskCache?.Remove(assetId);
            }

            lock (_gate)
            {
                var forgotten = false;
                for (var index = 0; index < 2; index++)
                {
                    var key = new TextureKey(assetId, Bake: index == 1);
                    // A reload is an explicit retry: drop any backoff too.
                    forgotten |= _failures.Remove(key);
                    if (_cache.Remove(key, out var entry) == true)
                    {
                        _completedBytes -= entry.ByteCount;
                        forgotten = true;
                    }
                }

                return forgotten;
            }
        }

        public void UpdateDemand(IReadOnlyDictionary<Guid, int> demand)
        {
            ArgumentNullException.ThrowIfNull(demand);
            List<(Guid AssetId, CacheEntry Entry, int Priority, bool ForceFull, bool Refetch)>? upgrades = null;
            lock (_gate)
            {
                var changed = false;
                foreach (var pair in demand)
                {
                    if (pair.Value < 0 || _cache.TryGetValue(new TextureKey(pair.Key, Bake: false), out var entry) == false)
                    {
                        continue;
                    }

                    if (entry.Task.IsCompleted == true)
                    {
                        if (entry.FixedDimension is null
                            && entry.UpgradeInFlight == false
                            && entry.RequestedDimension is int decodedDimension)
                        {
                            var reduced = IsReduced(pair.Key);
                            var target = DemandDimension(pair.Key, pair.Value);
                            // Also refine a preview smaller than this demand's dimension (a smaller cached decode served
                            // a first load, TryReadLowerCachedAsync), whatever the bucket.
                            var isTooSmall = entry.ProgressivePreview
                                && entry.ProgressiveRefined == false
                                && entry.FullDownload is not null
                                && entry.PreviewDimension > 0
                                && entry.PreviewDimension < target;
                            var refine = reduced == false && (isTooSmall || ShouldRefinePreview(pair.Value, entry.ProgressivePreview, entry.ProgressiveRefined));
                            // While saving data a longer beginning is asked for instead, once for each size
                            var refetch = reduced && isTooSmall && entry.ReducedTarget < target;
                            if (target > decodedDimension || refine || refetch)
                            {
                                entry.UpgradeInFlight = true;
                                if (refine == true)
                                {
                                    // A preview is about to be replaced by the whole asset at this demand
                                    // dimension; never schedule a second refinement for this entry.
                                    entry.ProgressiveRefined = true;
                                }

                                if (reduced == true)
                                {
                                    entry.ReducedTarget = target;
                                }

                                (upgrades ??= []).Add((pair.Key, entry, pair.Value, refine, refetch));
                            }
                        }

                        continue;
                    }

                    if (entry.Started == true)
                    {
                        if (_coarseFirst)
                        {
                            // It may stand in the line for a decode
                            entry.Priority = pair.Value;
                        }

                        continue;
                    }

                    if (pair.Value == entry.Priority)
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
                    EnqueueDownloadLocked(entry, (pair.Value, ++_accessSequence));
                    changed = true;
                }

                if (changed == true)
                {
                    StartQueuedDownloads();
                }

                RetryDueFailuresLocked(demand);
            }

            if (upgrades is not null)
            {
                foreach (var upgrade in upgrades.OrderBy(static upgrade => upgrade.Priority))
                {
                    StartTextureUpgrade(upgrade.AssetId, upgrade.Entry, upgrade.Priority, upgrade.ForceFull, upgrade.Refetch);
                }
            }
        }

        /// <summary>
        /// True when a completed progressive preview should get its one background whole-asset download.
        /// Refining only buckets 0 and 1 keeps the progressive goal intact: distant or tiny surfaces keep
        /// their compact preview rather than pulling every full texture into the cache.
        /// </summary>
        internal static bool ShouldRefinePreview(int demandPriority, bool progressivePreview, bool alreadyRefined)
        {
            return progressivePreview && alreadyRefined == false && demandPriority <= 1;
        }

        /// <summary>
        /// Re-decodes a completed low-detail texture at the dimension its improved demand calls for and
        /// publishes the replacement through <see cref="TextureUpgraded"/>. Upgrades are capped at
        /// <see cref="UpgradeConcurrency"/> so a camera turn does not flood the CPU. <paramref name="forceFull"/> makes
        /// a progressive preview perform its one whole-asset refinement even when the target dimension
        /// equals the preview's requested dimension (the prefix may be soft at that size).
        /// </summary>
        private void StartTextureUpgrade(Guid assetId, CacheEntry entry, int demandPriority, bool forceFull = false, bool refetch = false)
        {
            var target = DemandDimension(assetId, demandPriority);
            if (entry.RequestedDimension is not int currentDimension || (forceFull == false && refetch == false && target <= currentDimension))
            {
                entry.UpgradeInFlight = false;
                return;
            }

            var download = forceFull && entry.FullDownload is { } fullDownload
                ? fullDownload
                : entry.Download;
            if (forceFull)
            {
                Interlocked.Increment(ref _progressiveRefinements);
            }

            Interlocked.Increment(ref _textureUpgrades);
            Interlocked.Increment(ref _pendingUpgrades);
            _ = Task.Run(async () =>
            {
                await _pause.WaitAsync().ConfigureAwait(false);
                await _upgradeSlots.WaitAsync().ConfigureAwait(false);
                try
                {
                    // An upgrade wants this dimension: a smaller cached decode is not an answer.
                    s_noLowerCache.Value = true;
                    var asset = await download(target).ConfigureAwait(false);
                    if (asset is null)
                    {
                        return;
                    }

                    lock (_gate)
                    {
                        if (_cache.TryGetValue(new TextureKey(assetId, Bake: false), out var current) == false || ReferenceEquals(current, entry) == false)
                        {
                            return;
                        }

                        _completedBytes += asset.RetainedByteCount - entry.ByteCount;
                        entry.ByteCount = asset.RetainedByteCount;
                        entry.RequestedDimension = Math.Max(target, Math.Max(asset.Width, asset.Height));
                        if (asset.Preview == false)
                        {
                            entry.ProgressivePreview = false;
                        }
                        else
                        {
                            entry.PreviewDimension = Math.Max(entry.PreviewDimension, Math.Max(asset.Width, asset.Height));
                        }

                        entry.UpgradedAsset = asset;
                    }

                    TextureUpgraded?.Invoke(asset);
                }
                finally
                {
                    entry.UpgradeInFlight = false;
                    _upgradeSlots.Release();
                    Interlocked.Decrement(ref _pendingUpgrades);
                }
            });
        }

        private void EnqueueDownloadLocked(CacheEntry entry, (int Priority, long Sequence) order)
        {
            (entry.CacheLane ? _cachedDownloads : _downloads).Enqueue(entry, order);
        }

        /// <summary>Starts no queued load while paused; the running ones end, and requests still queue.</summary>
        public void SetPaused(bool isPaused)
        {
            lock (_gate)
            {
                if (_pause.Set(isPaused) == true && isPaused == false)
                {
                    StartQueuedDownloads();
                }
            }
        }

        private void StartQueuedDownloads()
        {
            if (_pause.IsPaused == true)
            {
                return;
            }

            while (_activeCacheLoads < CacheLaneConcurrency && _cachedDownloads.TryDequeue(out var cached, out _))
            {
                if (cached.Started)
                {
                    continue;
                }

                cached.Started = true;
                _activeCacheLoads++;
                _cacheLaneStarts++;
                TextureLoadTrace.Started(cached.TraceId);
                _ = Task.Run(() => StartLoad(cached, cacheLane: true));
            }

            while (_activeDownloads < _downloadConcurrency.Limit
                && MayFetchMore()
                && _downloads.TryDequeue(out var entry, out _))
            {
                if (entry.Started)
                {
                    continue;
                }

                entry.Started = true;
                _activeDownloads++;
                TextureLoadTrace.Started(entry.TraceId);
                // The download's synchronous prefix (decoded and asset disk-cache probes, file opens) used to
                // run on the caller: the UI thread when a render object queued the texture, 7% of its time in
                // a crowded region, and inside _gate when a completion started the next download.
                _ = Task.Run(() => StartLoad(entry, cacheLane: false));
            }
        }

        private bool MayFetchMore()
        {
            return _coarseFirst
                ? _awaitingDecode < MaximumAwaitingCoarse && _awaitingBytes < MaximumAwaitingBytes
                : _awaitingDecode < MaximumAwaitingDecode;
        }

        /// <summary>Loads started in the disk-cache lane, and those that missed and fetched from the network.</summary>
        public (long Starts, long NetworkFetches) CacheLane => (Interlocked.Read(ref _cacheLaneStarts), Interlocked.Read(ref _cacheLaneNetworkFetches));

        /// <summary>Fetched network loads waiting for or in a decode (bounded by MaximumAwaitingDecode).</summary>
        public int AwaitingDecode
        {
            get
            {
                lock (_gate)
                {
                    return _awaitingDecode;
                }
            }
        }

        /// <summary>World asset ids the decoded disk cache index holds.</summary>
        public int DiskCacheIndexedAssets => _diskCache?.IndexedAssets ?? 0;

        public object? DiskCacheReads => _diskCache?.DescribeReads();

        /// <summary>
        /// Called before every network fetch. A disk-cache lane load that reaches one missed the cache (another
        /// dimension or a preview was cached): it goes back to the network queue rather than fetching and decoding
        /// inside the small lane, where 329 such misses held the four lane slots for most of a warm login.
        /// </summary>
        private static void ThrowIfCacheLane()
        {
            if (s_inCacheLane.Value == true)
            {
                throw new CacheLaneMissException();
            }
        }

        private sealed class CacheLaneMissException : Exception
        {
        }

        /// <summary>
        /// Called when a network-lane load's fetch completed: frees its window slot for the next fetch and counts it
        /// as awaiting decode until the load finishes. The window learns from the fetch time.
        /// </summary>
        private void ReleaseSlotAfterFetch(int bytes)
        {
            if (s_legacyFetchSlots == true || s_slot.Value is not { Released: false } slot)
            {
                return;
            }

            lock (_gate)
            {
                slot.Released = true;
                slot.Bytes = bytes;
                _awaitingBytes += bytes;
                _activeDownloads--;
                _awaitingDecode++;
                _downloadConcurrency.Record(Stopwatch.GetElapsedTime(slot.Started), succeeded: true);
                StartQueuedDownloads();
            }
        }

        /// <summary>
        /// Starts a load with the pool thread at background priority for the part that runs before the first real
        /// wait. For a texture the decoded cache holds that is the whole load: the file opens and reads are
        /// synchronous, and at normal priority they ran above the frame's threads on one or two processors (a walk
        /// through a city reads several hundred cache entries a second). The scope ends on this thread when the
        /// load first waits; what follows the wait starts at the pool's own priority.
        /// </summary>
        private Task StartLoad(CacheEntry entry, bool cacheLane)
        {
            using (WorldWorkBudget.EnterBackground(paced: false))
            {
                return CompleteDownloadAsync(entry, cacheLane);
            }
        }

        /// <summary>What sharpens a texture that came coarse first.</summary>
        internal enum CoarseUse
        {
            /// <summary>It never comes coarse.</summary>
            Never,

            /// <summary>The demand scan knows it and asks for the size it then needs.</summary>
            UntilDemand,

            /// <summary>Nothing does (terrain, worn things, a surface the scan has not seen): it follows on its own.</summary>
            UntilIdle,
        }

        private bool StartsCoarse()
        {
            if (_coarseFirst == false || IsSettling)
            {
                return _coarseFirst;
            }

            lock (_gate)
            {
                return _downloads.Count + _awaitingDecode >= CoarseBacklog;
            }
        }

        private async Task CompleteDownloadAsync(CacheEntry entry, bool cacheLane)
        {
            var started = Stopwatch.GetTimestamp();
            var succeeded = false;
            s_inCacheLane.Value = cacheLane;
            var sharpen = false;
            var slot = cacheLane ? null : new DownloadSlot(started, entry);
            s_slot.Value = slot;
            try
            {
                // The demand bucket at start time picks the decode cap; a texture that comes closer later
                // is re-decoded by the upgrade path in UpdateDemand.
                var dimension = entry.FixedDimension
                    ?? Math.Max(
                        DemandDimension(entry.TraceId, entry.Priority),
                        Math.Min(entry.RestoreDimension ?? 0, MaximumDecodedDimension));
                var isCoarse = cacheLane == false && dimension >= CoarseFrom && entry is { Coarse: not CoarseUse.Never, RestoreDimension: null }
                    && IsReduced(entry.TraceId) == false && StartsCoarse();
                var wanted = dimension;
                if (isCoarse)
                {
                    dimension = CoarseDimension;
                    Interlocked.Increment(ref _coarseStarts);
                }

                entry.RequestedDimension = dimension;
                var download = entry.RestoreFull == true && entry.FullDownload is { } restoreFull
                    ? restoreFull
                    : entry.Download;
                var result = await download(dimension).ConfigureAwait(false);
                if (result is not null)
                {
                    TextureLoadTrace.Completed(entry.TraceId);
                    if (entry.FixedDimension is null && result.Preview == false)
                    {
                        // A cached decode larger than the request answered it: record what is resident, or the
                        // first demand step up reads the same file again and republishes the same texture.
                        entry.RequestedDimension = Math.Max(dimension, Math.Max(result.Width, result.Height));
                    }
                }

                entry.Completion.SetResult(result);
                succeeded = true;
                sharpen = isCoarse && entry.Coarse == CoarseUse.UntilIdle && result is not null && Math.Max(result.Width, result.Height) < wanted;
            }
            catch (CacheLaneMissException)
            {
                // Not completed: requeue in the network lane at its current priority (released in finally first).
                if (Interlocked.Increment(ref _cacheLaneNetworkFetches) <= 8 && _diskCache is not null)
                {
                    DiagnosticsHub.Record("texture", "Disk-cache lane miss.", new
                    {
                        assetId = entry.TraceId,
                        requestedDimension = entry.RequestedDimension,
                        restoreFull = entry.RestoreFull,
                        progressive = entry.FullDownload is not null,
                        files = _diskCache.ListEntries(entry.TraceId),
                    });
                }

                lock (_gate)
                {
                    entry.CacheLane = false;
                    entry.Started = false;
                    _downloads.Enqueue(entry, (entry.Priority, ++_accessSequence));
                }
            }
            catch (Exception exception)
            {
                entry.Completion.SetException(exception);
            }
            finally
            {
                lock (_gate)
                {
                    if (cacheLane == true)
                    {
                        _activeCacheLoads--;
                    }
                    else if (slot is { Released: true })
                    {
                        _awaitingDecode--;
                        _awaitingBytes -= slot.Bytes;
                    }
                    else
                    {
                        // Disk-cache hits and failed fetches end here with their slot: completion time (or the
                        // failure) is the pressure signal; fetched loads reported their fetch time already.
                        _activeDownloads--;
                        _downloadConcurrency.Record(Stopwatch.GetElapsedTime(started), succeeded);
                    }

                    StartQueuedDownloads();
                    sharpen = sharpen && entry.UpgradeInFlight == false;
                    if (sharpen)
                    {
                        entry.UpgradeInFlight = true;
                        entry.ProgressiveRefined = true;
                    }
                }
            }

            if (sharpen)
            {
                StartTextureUpgrade(entry.TraceId, entry, entry.Priority, forceFull: true);
            }
        }

        /// <summary>
        /// Tries the decoded disk cache at the given dimension. A warm hit skips the network fetch, the
        /// JPEG2000 decode, mip generation and (for version-2 entries) the BC compression pass. The
        /// progressive preview path checks the cache first as well, so a warm full asset is never
        /// replaced by a prefix fetch.
        /// </summary>
        private async Task<WorldTextureAsset?> TryReadCachedAssetAsync(
            Guid assetId,
            int maximumDimension,
            bool retain,
            CancellationToken cancellationToken,
            bool bake = false,
            bool preview = false,
            bool pixelsRequired = true)
        {
            if (_diskCache is null)
            {
                return null;
            }

            var cacheDimension = Math.Clamp(maximumDimension, 128, MaximumDimension);
            var cached = _diskCache.TryRead(assetId, cacheDimension, bake, preview, pixelsRequired);
            if (cached is null && preview == false && pixelsRequired == false)
            {
                cached = _diskCache.TryReadLarger(assetId, cacheDimension, bake);
            }

            if (cached is null)
            {
                return null;
            }

            if (_coarseFirst && bake == false && cached.Compressed is not null
                && TextureColors.Shared.Knows(assetId) == false
                && TextureColors.TryReadAverage(cached.Compressed, out var color))
            {
                TextureColors.Shared.Learn(assetId, color);
            }

            if (cached.Compressed is not null)
            {
                // Version-4 entries drop the RGBA mips of compressed textures. A BC-capable context never
                // reads them (the scene releases RGBA at apply time), so only rebuild them when the GL
                // context cannot upload BC (or has not confirmed it yet) and would upload RGBA instead.
                // A slim entry (no RGBA) read before the context reported BC is returned as is: there is nothing to
                // rebuild mips from, and a BC host confirms the format when the World view starts.
                if (cached.MipLevels is not null
                    || cached.Rgba.Length == 0
                    || WorldTextureCompressionSupport.CanUpload(cached.Compressed.Format) == true)
                {
                    return cached with { Retain = retain };
                }

                using var mipLease = await WorldWorkBudget.AcquireAsync(WorldWorkPriority.Normal, cancellationToken).ConfigureAwait(false);
                // Budgeted work runs at background priority like the jobs started through RunAsync.
                using var mipScope = WorldWorkBudget.EnterBackground();
                var rebuildStarted = Stopwatch.GetTimestamp();
                var rebuiltMips = BuildMipLevels(cached.Width, cached.Height, cached.Rgba);
                Interlocked.Exchange(ref _lastMipDecodeTicks, Stopwatch.GetTimestamp() - rebuildStarted);
                return cached with
                {
                    Retain = retain,
                    MipLevels = rebuiltMips,
                    // A host that reported no S3TC never uploads the cached BC chain, and a chain of the other
                    // family (an ETC2 entry on a BC host or the reverse) never uploads either; do not carry it.
                    Compressed = CachedChainStillWanted(cached.Compressed) ? cached.Compressed : null,
                };
            }

            using var lease = await WorldWorkBudget.AcquireAsync(WorldWorkPriority.Normal, cancellationToken).ConfigureAwait(false);
            using var compressScope = WorldWorkBudget.EnterBackground();
            var cachedMips = cached.MipLevels;
            var cachedCompressed = CompressForGpu(
                cached.Width,
                cached.Height,
                cached.Rgba,
                cached.HasAlpha,
                cachedMips,
                fuseMipChain: cachedMips is null);
            if (cachedMips is null && cachedCompressed is null)
            {
                var mipStarted = Stopwatch.GetTimestamp();
                cachedMips = BuildMipLevels(cached.Width, cached.Height, cached.Rgba);
                Interlocked.Exchange(ref _lastMipDecodeTicks, Stopwatch.GetTimestamp() - mipStarted);
            }

            var settled = cached with
            {
                Retain = retain,
                MipLevels = cachedMips,
                Compressed = cachedCompressed,
            };
            if (pixelsRequired || cachedCompressed is null)
            {
                return settled;
            }

            // The entry had no compressed chain. Kept with one now, or it would be compressed again at every visit
            _diskCache.Write(settled, cacheDimension, bake, preview, keepPixels: false);
            return StripForUpload(settled);
        }


        /// <summary>
        /// A smaller decode of the asset already on disk (whole or preview, largest first), returned as a preview so
        /// a near texture is refined with the whole asset (<see cref="ShouldRefinePreview"/>). The decoded cache keeps
        /// one file per dimension, and demand moves textures between dimensions between visits: a warm London City
        /// login asked for 1024 while only a 128 or 512 decode was cached for ~2,000 assets, and fetched and decoded
        /// all of them before showing anything. The official viewer likewise shows a cached discard level first
        /// (LLTextureFetch reads the cache, then requests the rest).
        /// </summary>
        private async Task<WorldTextureAsset?> TryReadLowerCachedAsync(Guid assetId, int dimension, bool includeSamePreview, bool pixelsRequired)
        {
            if (s_noLowerCache.Value == true || _diskCache?.MayContain(assetId) != true)
            {
                return null;
            }

            var top = Math.Clamp(dimension, 128, MaximumDimension);
            for (var lower = includeSamePreview ? top : top / 2; lower >= 128; lower /= 2)
            {
                var cached = (lower == top ? null : await TryReadCachedAssetAsync(assetId, lower, retain: false, CancellationToken.None, pixelsRequired: pixelsRequired).ConfigureAwait(false))
                    ?? await TryReadCachedAssetAsync(assetId, lower, retain: false, CancellationToken.None, preview: true, pixelsRequired: pixelsRequired).ConfigureAwait(false);
                if (cached is not null)
                {
                    Interlocked.Increment(ref _lowerCacheHits);
                    return cached with { Preview = true };
                }
            }

            return null;
        }

        private long _lowerCacheHits;

        /// <summary>First loads served from a smaller cached decode while the wanted dimension was not cached.</summary>
        public long LowerCacheHits => Interlocked.Read(ref _lowerCacheHits);

        private async Task<WorldTextureAsset?> DownloadAndDecodeAsync(
            Guid assetId,
            Func<CancellationToken, Task<byte[]>> download,
            int maximumDimension,
            bool retain,
            bool writeDiskCache,
            bool bake = false,
            bool pixelsRequired = true,
            bool allowLowerCached = false)
        {
            try
            {
                // Only the network fetch is bounded by the timeout; the disk read, the wait for a decode
                // slot and the decode itself run to completion (T2).
                var cached = await TryReadCachedAssetAsync(assetId, maximumDimension, retain, CancellationToken.None, bake, pixelsRequired: pixelsRequired).ConfigureAwait(false);
                if (cached is not null)
                {
                    CountLoad(assetId, maximumDimension, network: false);
                    return cached;
                }

                if (allowLowerCached == true
                    && await TryReadLowerCachedAsync(assetId, maximumDimension, includeSamePreview: true, pixelsRequired).ConfigureAwait(false) is { } lower)
                {
                    return lower;
                }

                ThrowIfCacheLane();
                CountLoad(assetId, maximumDimension, network: true);
                byte[] bytes;
                var fetchStarted = TextureLoadTrace.FetchStart(assetId);
                using (var timeout = new CancellationTokenSource(s_fetchTimeout))
                {
                    bytes = await download(timeout.Token).ConfigureAwait(false);
                }

                TextureLoadTrace.FetchEnd(assetId, fetchStarted);
                ReleaseSlotAfterFetch(bytes.Length);

                if (bake && _coarseFirst && pixelsRequired == false && maximumDimension > CoarseDimension && bytes.Length > CoarseBytes * 2
                    && await DecodeAssetBytesAsync(assetId, bytes[..CoarseBytes], CoarseDimension, retain, writeDiskCache: false, CancellationToken.None, strictPrefix: true, bake: true, pixelsRequired: false).ConfigureAwait(false) is { } rough)
                {
                    Interlocked.Increment(ref _coarseSkins);
                    _roughSkins[assetId] = new RoughSkin(bytes, maximumDimension, pixelsRequired);
                    return rough with { Preview = true };
                }

                return await DecodeAssetBytesAsync(assetId, bytes, maximumDimension, retain, writeDiskCache, CancellationToken.None, bake: bake, pixelsRequired: pixelsRequired).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not CacheLaneMissException)
            {
                if (IsRefusal(exception))
                {
                    // The grid refuses or does not have the asset: retrying every minute only repeats the
                    // refusal. RecordCompletion turns this into a long negative-cache entry.
                    MarkRefused(assetId);
                }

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

        /// <summary>
        /// Decodes one already-downloaded (or prefix) codestream into a texture asset: size gate, JPEG2000
        /// decode (strict prefix variant when requested), downsample, mip chain, BC compression and the
        /// optional decoded-disk-cache write. Shared by the full download and progressive preview paths.
        /// </summary>
        private async Task<WorldTextureAsset?> DecodeAssetBytesAsync(
            Guid assetId,
            byte[] bytes,
            int maximumDimension,
            bool retain,
            bool writeDiskCache,
            CancellationToken token,
            bool strictPrefix = false,
            bool bake = false,
            bool pixelsRequired = true,
            bool writePreviewCache = false,
            WorldWorkPriority? priority = null)
        {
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

            if (bake == true
                && strictPrefix == false
                && LibFopSLop.Jpeg2000.Jpeg2000Decoder.TryReadInfo(bytes, out var bakeInfo) == true)
            {
                // What the bake service actually sends, so the bake-resolution cap can be checked live.
                _bakeSourceDimensions[assetId] = Math.Max(bakeInfo.Width, bakeInfo.Height);
                DiagnosticsHub.Record("avatar-texture", "Baked avatar texture source.", new
                {
                    assetId,
                    sourceWidth = bakeInfo.Width,
                    sourceHeight = bakeInfo.Height,
                    maximumDimension,
                });
            }

            var isInLine = false;
            if (_coarseFirst)
            {
                if (bake == false)
                {
                    LearnColor(assetId, bytes);
                }

                if (priority is null && s_noLowerCache.Value == false && s_slot.Value is { Released: true } waiting)
                {
                    await _decodeLine.EnterAsync(() => waiting.Entry.Priority).ConfigureAwait(false);
                    isInLine = true;
                }
            }

            try
            {
                return await DecodeInTurnAsync(
                    assetId, bytes, maximumDimension, retain, writeDiskCache, token, strictPrefix, bake, pixelsRequired, writePreviewCache, priority).ConfigureAwait(false);
            }
            finally
            {
                if (isInLine)
                {
                    _decodeLine.Leave();
                }
            }
        }

        /// <summary>
        /// The average colour from the coarsest picture in the file, 0.1 ms. Not a job of the work budget: there it would wait behind
        /// the decodes it is to be ahead of.
        /// </summary>
        private static void LearnColor(Guid assetId, byte[] bytes)
        {
            if (TextureColors.Shared.Knows(assetId))
            {
                return;
            }

            try
            {
                using var background = WorldWorkBudget.EnterBackground(paced: false);
                var start = bytes.Length > ColorBytes ? bytes[..ColorBytes] : bytes;
                if (DecodeTextureRgba(start, ColorDimension, strictPrefix: true) is { } image)
                {
                    TextureColors.Shared.Learn(assetId, TextureColors.Average(image.Rgba));
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The real decode reports what is wrong with the file
                Debug.WriteLine($"No colour for {assetId}: {exception.Message}");
            }
        }

        private const int ColorBytes = 1024;
        private const int ColorDimension = 16;

        private async Task<WorldTextureAsset?> DecodeInTurnAsync(
            Guid assetId,
            byte[] bytes,
            int maximumDimension,
            bool retain,
            bool writeDiskCache,
            CancellationToken token,
            bool strictPrefix,
            bool bake,
            bool pixelsRequired,
            bool writePreviewCache,
            WorldWorkPriority? priority)
        {
            var decodeEntered = Stopwatch.GetTimestamp();
            long decodeSlotTaken = 0;
            var decodedResult = await WorldWorkBudget.RunAsync(priority ?? (s_noLowerCache.Value ? UpgradePriority : WorldWorkPriority.Normal), token, () =>
            {
                decodeSlotTaken = Stopwatch.GetTimestamp();
                var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                try
                {
                    var decodeStarted = Stopwatch.GetTimestamp();
                    // Upload-only decodes write into pooled buffers, returned once the asset is stripped below.
                    var image = DecodeTextureRgba(bytes, maximumDimension, strictPrefix, pooledOutput: pixelsRequired == false);
                    var decodeTook = Stopwatch.GetElapsedTime(decodeStarted);
                    Interlocked.Add(ref _jpeg2000DecodeTicksTotal, Stopwatch.GetTimestamp() - decodeStarted);
                    Interlocked.Increment(ref _jpeg2000Decodes);
                    var size = Math.Clamp(System.Numerics.BitOperations.Log2((uint)Math.Max(1, maximumDimension)) - 7, 0, 5) + (bake ? 6 : 0);
                    Interlocked.Increment(ref _decodesBySize[size].Count);
                    Interlocked.Add(ref _decodesBySize[size].Ticks, (long)(decodeTook.TotalMilliseconds * 1000));
                    if (decodeTook > s_slowDecode)
                    {
                        DiagnosticsHub.Record("texture", "A texture took long to decode.", new
                        {
                            assetId,
                            milliseconds = (int)decodeTook.TotalMilliseconds,
                            sourceBytes = bytes.Length,
                            maximumDimension,
                            width = image?.Width,
                            height = image?.Height,
                            bake,
                            isPrefix = strictPrefix,
                            isCached = writeDiskCache || writePreviewCache,
                            pixelsRequired,
                        });
                    }

                    var imageAllocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                    Interlocked.Add(ref _decodeImageAllocatedBytes, imageAllocated);
                    if (image is null)
                    {
                        return default;
                    }
                    if (Math.Max(image.Width, image.Height) > maximumDimension)
                    {
                        var full = image;
                        image = Downsample(image, maximumDimension);
                        if (pixelsRequired == false && ReferenceEquals(full.Rgba, image.Rgba) == false)
                        {
                            TextureImageService.ReturnDecodeBuffer(full.Rgba);
                        }
                    }

                    // Build the mip chain on the decode worker so the render thread can upload it
                    // without a glGenerateMipmap stall for every power-of-two texture. S3TC payloads are
                    // built here too; only the render thread's glCompressedTexImage2D remains.
                    // A texture that compresses builds its mips inside the compressor from pooled scratch; only an
                    // uncompressed texture keeps an RGBA mip chain.
                    var compressStarted = GC.GetAllocatedBytesForCurrentThread();
                    var compressed = CompressForGpu(image.Width, image.Height, image.Rgba, image.HasAlpha, mipLevels: null, fuseMipChain: true);
                    var compressAllocated = GC.GetAllocatedBytesForCurrentThread() - compressStarted;
                    Interlocked.Add(ref _decodeCompressAllocatedBytes, compressAllocated);
                    IReadOnlyList<byte[]>? mipLevels = null;
                    if (compressed is null)
                    {
                        var mipStarted = GC.GetAllocatedBytesForCurrentThread();
                        var mipTimestamp = Stopwatch.GetTimestamp();
                        mipLevels = BuildMipLevels(image.Width, image.Height, image.Rgba);
                        Interlocked.Exchange(ref _lastMipDecodeTicks, Stopwatch.GetTimestamp() - mipTimestamp);
                        var mipAllocated = GC.GetAllocatedBytesForCurrentThread() - mipStarted;
                        Interlocked.Add(ref _decodeMipAllocatedBytes, mipAllocated);
                    }

                    return new DecodedTextureResult(image, mipLevels, compressed);
                }
                finally
                {
                    var totalAllocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                    Interlocked.Add(ref _decodedAllocatedBytes, totalAllocated);
                    if (strictPrefix == true)
                    {
                        Interlocked.Add(ref _previewDecodeAllocatedBytes, totalAllocated);
                    }
                    else
                    {
                        Interlocked.Add(ref _fullDecodeAllocatedBytes, totalAllocated);
                    }
                }
            }).ConfigureAwait(false);
            if (decodeSlotTaken != 0)
            {
                TextureLoadTrace.Decoded(assetId, decodeSlotTaken - decodeEntered, Stopwatch.GetTimestamp() - decodeSlotTaken);
            }

            var decoded = decodedResult.Image;
            if (decoded is null
                || decoded.Width > MaximumDimension
                || decoded.Height > MaximumDimension
                || decoded.Rgba.LongLength > MaximumCacheBytes)
            {
                if (decoded is not null && pixelsRequired == false)
                {
                    TextureImageService.ReturnDecodeBuffer(decoded.Rgba);
                }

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
            // Analyze the 1-bit alpha verdict here, on the decode worker, rather than later on the
            // apply path; the result is cached on the record and survives the RGBA release.
            _ = asset.IsAlphaMask;
            // The scene keeps only this 1-bit pick mask once the BC payload replaces the RGBA; build it here
            // too instead of under the scene lock on the UI thread.
            if (asset.Compressed is not null)
            {
                _ = asset.PickAlphaMaskOrBuild();
            }

            // Entries are keyed by dimension, so a demand-capped whole-asset decode
            // (128/256/512 px) gets its own entry next to any higher-resolution one. Prefix (preview) decodes
            // write the separate -start entry below instead.
            if (_diskCache is not null && writeDiskCache == true)
            {
                var cacheDimension = Math.Clamp(maximumDimension, 128, MaximumDimension);
                _diskCache.Write(asset, cacheDimension, bake, keepPixels: pixelsRequired);
            }

            if (_diskCache is not null && writePreviewCache == true)
            {
                _diskCache.Write(asset, Math.Clamp(maximumDimension, 128, MaximumDimension), bake: false, preview: true, keepPixels: pixelsRequired);
            }

            if (pixelsRequired == true)
            {
                return asset;
            }

            var stripped = StripForUpload(asset);
            if (stripped.Rgba.Length == 0)
            {
                // Nothing references the decode buffer any more: the verdict and pick mask are settled, the
                // disk-cache writes have completed, and the returned record holds no RGBA.
                TextureImageService.ReturnDecodeBuffer(decoded.Rgba);
            }

            return stripped;
        }

        /// <summary>
        /// For an upload-only caller: drops the RGBA of a texture whose compressed chain this host can upload. The
        /// scene would drop it at apply anyway; dropping it here also keeps it out of the completed-entry cache.
        /// The alpha-mask verdict and pick mask are settled first and the record copy keeps them.
        /// </summary>
        internal static WorldTextureAsset StripForUpload(WorldTextureAsset asset)
        {
            if (asset.Rgba.Length == 0
                || asset.Compressed is not { } uploadable
                || WorldTextureCompressionSupport.CanUpload(uploadable.Format) == false)
            {
                return asset;
            }

            _ = asset.IsAlphaMask;
            return asset with
            {
                Rgba = [],
                MipLevels = null,
                PickAlphaMask = asset.PickAlphaMaskOrBuild(),
            };
        }

        /// <summary>
        /// Progressive preview for a demand-capped texture: fetch a small codestream prefix through the
        /// ViewerAsset Range endpoint, decode it at the demand dimension and return it immediately instead of
        /// downloading the whole asset. A later demand upgrade fetches the full asset through the normal path.
        /// A server that ignores Range (200), an unusable prefix and transport failures fall back to the
        /// whole-asset download. On by default; <c>LIBFOPSLOP_PROGRESSIVE_TEXTURES=0</c> opts out and
        /// <c>=2</c> forces full-detail surfaces through previews as a diagnostics mode. The checkpoint
        /// sizes come from the live 512x512 measurement (128 px converges ~8 KB,
        /// 256 px ~32 KB, 512 px ~64 KB, mean error <= ~1.6/255 versus the full decode).
        /// </summary>
        private async Task<WorldTextureAsset?> DownloadProgressivePreviewAsync(
            SecondLifeClient client,
            Guid assetId,
            int maximumDimension,
            bool pixelsRequired = true)
        {
            try
            {
                // Warm cache first: the full decoded asset at the tier cap is always at least as good as
                // a prefix and avoids both the range request and the prefix decode. Lite mode takes no more of it than it uploads.
                var warm = SelectWarmDimension(maximumDimension, MaximumDecodedDimension, FittingReads && pixelsRequired == false);
                var cached = await TryReadCachedAssetAsync(
                    assetId,
                    warm,
                    retain: false,
                    CancellationToken.None,
                    pixelsRequired: pixelsRequired).ConfigureAwait(false);
                if (cached is not null)
                {
                    return cached;
                }

                var target = Math.Clamp(maximumDimension, 128, MaximumDimension);
                if (target != warm)
                {
                    // A whole-asset decode at this size, then a preview decoded on an earlier visit or
                    // before a payload release: both skip the range request and the JPEG2000 decode.
                    cached = await TryReadCachedAssetAsync(assetId, target, retain: false, CancellationToken.None, pixelsRequired: pixelsRequired).ConfigureAwait(false);
                    if (cached is not null)
                    {
                        return cached;
                    }
                }

                cached = await TryReadCachedAssetAsync(assetId, target, retain: false, CancellationToken.None, preview: true, pixelsRequired: pixelsRequired).ConfigureAwait(false);
                if (cached is not null)
                {
                    Interlocked.Increment(ref _progressivePreviews);
                    Interlocked.Increment(ref _previewCacheHits);
                    return cached with { Preview = true };
                }

                if (await TryReadLowerCachedAsync(assetId, target, includeSamePreview: false, pixelsRequired).ConfigureAwait(false) is { } lower)
                {
                    Interlocked.Increment(ref _progressivePreviews);
                    return lower;
                }

                var prefixBytes = target <= 128 ? 8192 : target <= 256 ? 32768 : 65536;
                ViewerAssetRange range;
                try
                {
                    // Only the range fetch is bounded; the decodes below are not (T2).
                    using var timeout = new CancellationTokenSource(s_fetchTimeout);
                    ThrowIfCacheLane();
                    var fetchStarted = TextureLoadTrace.FetchStart(assetId);
                    range = await client.Inventory.GetAssetRangeAsync(
                        assetId,
                        ViewerAssetType.Texture,
                        0,
                        prefixBytes,
                        timeout.Token).ConfigureAwait(false);
                    TextureLoadTrace.FetchEnd(assetId, fetchStarted);
                    ReleaseSlotAfterFetch(range.Bytes.Length);
                }
                catch (Exception exception) when (exception is not (OutOfMemoryException or CacheLaneMissException))
                {
                    Interlocked.Increment(ref _progressiveFallbacks);
                    return await FullDownloadAsync().ConfigureAwait(false);
                }

                if (range.Partial == false)
                {
                    // The server ignored Range and sent the whole asset. Decode it once with no extra fetch, and
                    // cache it at this dimension (the whole-asset read above finds it on the next load).
                    Interlocked.Increment(ref _progressiveFallbacks);
                    return await DecodeAssetBytesAsync(
                        assetId,
                        range.Bytes,
                        maximumDimension,
                        retain: false,
                        writeDiskCache: true,
                        CancellationToken.None,
                        pixelsRequired: pixelsRequired).ConfigureAwait(false);
                }

                switch (DecideProgressiveRange(
                    range.TotalLength,
                    range.Bytes.Length,
                    willRefine: maximumDimension >= 512 && IsReduced(assetId) == false))
                {
                    case ProgressiveRangeDecision.DecodeWholeAsset:
                        // The "prefix" already covers the whole asset; decode it once, not as a preview. Small assets
                        // land here, and without a cache entry every reload (idle eviction, GPU budget downscale) went
                        // back to the network: London City showed 489 assets fetched 2–5 times at 128 px.
                        return await DecodeAssetBytesAsync(
                            assetId,
                            range.Bytes,
                            maximumDimension,
                            retain: false,
                            writeDiskCache: true,
                            CancellationToken.None,
                            pixelsRequired: pixelsRequired).ConfigureAwait(false);
                    case ProgressiveRangeDecision.DownloadWholeAsset:
                        // A second decode costs more than waiting for the small remainder.
                        Interlocked.Increment(ref _smallAssetPreviewSkips);
                        return await FullDownloadAsync().ConfigureAwait(false);
                }

                // The decode writes the preview cache entry (target is the same clamp of maximumDimension) before it
                // strips an upload-only result.
                var preview = await DecodeAssetBytesAsync(
                    assetId,
                    range.Bytes,
                    maximumDimension,
                    retain: false,
                    writeDiskCache: false,
                    CancellationToken.None,
                    strictPrefix: true,
                    pixelsRequired: pixelsRequired,
                    writePreviewCache: true).ConfigureAwait(false);
                if (preview is not null)
                {
                    Interlocked.Increment(ref _progressivePreviews);
                    return preview with { Preview = true };
                }

                Interlocked.Increment(ref _progressiveFallbacks);
                return await FullDownloadAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not (OutOfMemoryException or CacheLaneMissException))
            {
                if (IsRefusal(exception))
                {
                    MarkRefused(assetId);
                }

                DiagnosticsHub.Record("texture", "Progressive texture preview failed.", new
                {
                    assetId,
                    type = exception.GetType().Name,
                    status = (exception as GridException)?.HttpStatus,
                    message = exception.Message,
                });
                Debug.WriteLine($"Progressive texture {assetId} preview failed: {exception.Message}");
                return null;
            }

            async Task<WorldTextureAsset?> FullDownloadAsync()
            {
                return await DownloadAndDecodeAsync(
                    assetId,
                    token => client.Inventory.GetTextureAsync(assetId, token),
                    maximumDimension,
                    retain: false,
                    writeDiskCache: true,
                    pixelsRequired: pixelsRequired).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Decodes a JPEG2000 texture to RGBA with the official channel mapping (LLImageJ2COJ::decodeImpl keeps
        /// the first min(n, 4) components; one channel uploads as luminance and two as luminance-alpha).
        /// <paramref name="strictPrefix"/> decodes a progressive prefix (null when the header is not yet complete).
        /// </summary>
        internal static TextureImageService.DecodedTexture? DecodeTextureRgba(byte[] bytes, int maximumDimension, bool strictPrefix, bool pooledOutput = false)
        {
            return strictPrefix
                ? TextureImageService.DecodeTextureToRgbaPrefix(bytes, maximumDimension, pooledOutput)
                : TextureImageService.DecodeTextureToRgba(bytes, maximumDimension, pooledOutput);
        }

        /// <summary>Box-filter downscale used to keep several avatars' baked textures inside the CPU/GPU budgets.</summary>
        internal static TextureImageService.DecodedTexture Downsample(
            TextureImageService.DecodedTexture source,
            int maximumDimension,
            bool useSimd = true)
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
            var simd = useSimd && Vector128.IsHardwareAccelerated;
            if (simd && source.Width == width * 2 && source.Height == height * 2)
            {
                BoxFilter2x2Simd(
                    source.Rgba,
                    source.Width,
                    source.Height,
                    pixels,
                    width,
                    height,
                    roundingBias: 0);
                return new TextureImageService.DecodedTexture(width, height, pixels, source.HasAlpha);
            }

            if (simd && (long)width * height >= ParallelFilterPixels && height > 1)
            {
                WorldWorkBudget.RunIndexed(
                    height,
                    y => DownsampleRow(source.Rgba, source.Width, source.Height, pixels, width, height, y),
                    maximumHelpers: 3);
            }
            else
            {
                for (var y = 0; y < height; y++)
                {
                    DownsampleRow(source.Rgba, source.Width, source.Height, pixels, width, height, y);
                }
            }

            return new TextureImageService.DecodedTexture(width, height, pixels, source.HasAlpha);
        }

        private static void DownsampleRow(
            byte[] sourceRgba,
            int sourceWidth,
            int sourceHeight,
            byte[] destination,
            int width,
            int height,
            int y)
        {
            var sourceYStart = y * sourceHeight / height;
            var sourceYEnd = Math.Max(sourceYStart + 1, (y + 1) * sourceHeight / height);
            for (var x = 0; x < width; x++)
            {
                var sourceXStart = x * sourceWidth / width;
                var sourceXEnd = Math.Max(sourceXStart + 1, (x + 1) * sourceWidth / width);
                long red = 0;
                long green = 0;
                long blue = 0;
                long alpha = 0;
                var count = 0;
                for (var sourceY = sourceYStart; sourceY < sourceYEnd; sourceY++)
                {
                    var rowOffset = sourceY * sourceWidth * 4;
                    for (var sourceX = sourceXStart; sourceX < sourceXEnd; sourceX++)
                    {
                        var offset = rowOffset + sourceX * 4;
                        red += sourceRgba[offset];
                        green += sourceRgba[offset + 1];
                        blue += sourceRgba[offset + 2];
                        alpha += sourceRgba[offset + 3];
                        count++;
                    }
                }

                var destinationOffset = (y * width + x) * 4;
                destination[destinationOffset] = (byte)(red / count);
                destination[destinationOffset + 1] = (byte)(green / count);
                destination[destinationOffset + 2] = (byte)(blue / count);
                destination[destinationOffset + 3] = (byte)(alpha / count);
            }
        }

        /// <summary>
        /// Box-filtered mip chain (levels 1..n down to 1x1) for power-of-two textures, generated on the decode
        /// worker. The renderer uploads these levels instead of calling glGenerateMipmap on the render thread.
        /// Non-power-of-two textures keep their existing no-mip sampling.
        /// </summary>
        /// <summary>
        /// Builds the mip chain exactly as <see cref="BuildMipLevels"/> does and compresses each level as soon as it
        /// exists, ping-ponging two pooled buffers, so a compressed texture never allocates (or keeps) its RGBA mips.
        /// They were 10% of all bytes allocated while a crowded region streamed in; uploads use the compressed chain
        /// and data textures that upload as RGBA regenerate mips on the GPU, as warm disk-cache loads always did.
        /// </summary>
        internal static WorldCompressedTexture CompressWithMipChain(
            int width,
            int height,
            byte[] rgba,
            WorldTextureCompression format,
            bool useSimd = true)
        {
            var levels = new List<byte[]> { WorldTextureCompressor.CompressSingleLevel(width, height, rgba, format, useSimd) };
            if (IsPowerOfTwo(width) == false
                || IsPowerOfTwo(height) == false
                || (width <= 1 && height <= 1)
                || rgba.Length != checked(width * height * 4))
            {
                return new WorldCompressedTexture(format, width, height, levels);
            }

            var simd = useSimd && Vector128.IsHardwareAccelerated;
            var firstBytes = checked(Math.Max(1, width / 2) * Math.Max(1, height / 2) * 4);
            var ping = System.Buffers.ArrayPool<byte>.Shared.Rent(firstBytes);
            var pong = System.Buffers.ArrayPool<byte>.Shared.Rent(firstBytes);
            try
            {
                var source = rgba;
                var target = ping;
                var sourceWidth = width;
                var sourceHeight = height;
                while (sourceWidth > 1 || sourceHeight > 1)
                {
                    var nextWidth = Math.Max(1, sourceWidth / 2);
                    var nextHeight = Math.Max(1, sourceHeight / 2);
                    if (simd && sourceWidth >= 2 && sourceHeight >= 2)
                    {
                        BoxFilter2x2Simd(source, sourceWidth, sourceHeight, target, nextWidth, nextHeight, roundingBias: 2);
                    }
                    else
                    {
                        BuildMipLevelScalar(source, sourceWidth, sourceHeight, target, nextWidth, nextHeight);
                    }

                    levels.Add(WorldTextureCompressor.CompressSingleLevel(nextWidth, nextHeight, target, format, useSimd));
                    source = target;
                    target = ReferenceEquals(target, ping) ? pong : ping;
                    sourceWidth = nextWidth;
                    sourceHeight = nextHeight;
                }
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(ping);
                System.Buffers.ArrayPool<byte>.Shared.Return(pong);
            }

            return new WorldCompressedTexture(format, width, height, levels);
        }

        internal static IReadOnlyList<byte[]>? BuildMipLevels(
            int width,
            int height,
            byte[] rgba,
            bool useSimd = true)
        {
            if (IsPowerOfTwo(width) == false
                || IsPowerOfTwo(height) == false
                || (width <= 1 && height <= 1)
                || rgba.Length != checked(width * height * 4))
            {
                return null;
            }

            var simd = useSimd && Vector128.IsHardwareAccelerated;
            var levels = new List<byte[]>();
            var source = rgba;
            var sourceWidth = width;
            var sourceHeight = height;
            while (sourceWidth > 1 || sourceHeight > 1)
            {
                var nextWidth = Math.Max(1, sourceWidth / 2);
                var nextHeight = Math.Max(1, sourceHeight / 2);
                var next = new byte[checked(nextWidth * nextHeight * 4)];
                if (simd && sourceWidth >= 2 && sourceHeight >= 2)
                {
                    BoxFilter2x2Simd(
                        source,
                        sourceWidth,
                        sourceHeight,
                        next,
                        nextWidth,
                        nextHeight,
                        roundingBias: 2);
                }
                else
                {
                    BuildMipLevelScalar(source, sourceWidth, sourceHeight, next, nextWidth, nextHeight);
                }

                levels.Add(next);
                source = next;
                sourceWidth = nextWidth;
                sourceHeight = nextHeight;
            }

            return levels;
        }

        private static void BuildMipLevelScalar(
            byte[] source,
            int sourceWidth,
            int sourceHeight,
            byte[] next,
            int nextWidth,
            int nextHeight)
        {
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
        }

        /// <summary>
        /// Vectorized 2x2 box filter for exact 2:1 dimensions. <paramref name="roundingBias"/> is 0 for
        /// truncating averages (Downsample) and 2 for the rounded mip-chain average ((sum + 2) >> 2).
        /// </summary>
        private static void BoxFilter2x2Simd(
            byte[] source,
            int sourceWidth,
            int sourceHeight,
            byte[] destination,
            int destinationWidth,
            int destinationHeight,
            int roundingBias)
        {
            if ((long)destinationWidth * destinationHeight >= ParallelFilterPixels && destinationHeight > 1)
            {
                WorldWorkBudget.RunIndexed(
                    destinationHeight,
                    y => BoxFilter2x2Row(source, sourceWidth, destination, destinationWidth, y, roundingBias),
                    maximumHelpers: 3);
                return;
            }

            for (var y = 0; y < destinationHeight; y++)
            {
                BoxFilter2x2Row(source, sourceWidth, destination, destinationWidth, y, roundingBias);
            }
        }

        private static void BoxFilter2x2Row(
            byte[] source,
            int sourceWidth,
            byte[] destination,
            int destinationWidth,
            int y,
            int roundingBias)
        {
            var sourceStride = sourceWidth * 4;
            var destinationStride = destinationWidth * 4;
            var row0 = y * 2 * sourceStride;
            var row1 = row0 + sourceStride;
            var destRow = y * destinationStride;
            ref byte sourceRef = ref MemoryMarshal.GetReference(source.AsSpan());
            var swapPairs = Vector128.Create((ushort)4, 5, 6, 7, 0, 1, 2, 3);
            var bias = Vector128.Create((ushort)roundingBias);
            var x = 0;
            for (; x + 1 < destinationWidth; x += 2)
            {
                var sourceOffset = x * 8;
                var top = Vector128.LoadUnsafe(ref sourceRef, (nuint)(row0 + sourceOffset));
                var bottom = Vector128.LoadUnsafe(ref sourceRef, (nuint)(row1 + sourceOffset));
                var topWide = Vector128.Widen(top);
                var bottomWide = Vector128.Widen(bottom);
                var lower = Vector128.Add(topWide.Lower, bottomWide.Lower);
                var upper = Vector128.Add(topWide.Upper, bottomWide.Upper);
                var pair0 = Vector128.Add(lower, Vector128.Shuffle(lower, swapPairs));
                var pair1 = Vector128.Add(upper, Vector128.Shuffle(upper, swapPairs));
                var sums = Vector128.Create(pair0.GetLower(), pair1.GetLower());
                var averaged = Vector128.ShiftRightLogical(Vector128.Add(sums, bias), 2);
                var narrowed = Vector128.Narrow(averaged, Vector128<ushort>.Zero);
                BinaryPrimitives.WriteUInt64LittleEndian(
                    destination.AsSpan(destRow + x * 4, 8),
                    narrowed.AsUInt64().GetElement(0));
            }

            if (x < destinationWidth)
            {
                var sourceOffset = x * 8;
                var topOffset = row0 + sourceOffset;
                var bottomOffset = row1 + sourceOffset;
                for (var channel = 0; channel < 4; channel++)
                {
                    var sum = source[topOffset + channel]
                        + source[topOffset + 4 + channel]
                        + source[bottomOffset + channel]
                        + source[bottomOffset + 4 + channel];
                    destination[destRow + x * 4 + channel] = (byte)((sum + roundingBias) >> 2);
                }
            }
        }

        private static bool IsPowerOfTwo(int value)
        {
            return value > 0 && (value & (value - 1)) == 0;
        }

        /// <summary>
        /// True when a cached compressed chain is still worth keeping: it belongs to the family this host
        /// produces, and for BC the host has not reported missing S3TC.
        /// </summary>
        internal static bool CachedChainStillWanted(WorldCompressedTexture compressed)
        {
            if (WorldTextureCompressionSupport.IsBlockAligned(compressed.Width, compressed.Height) == false)
            {
                // Written before the block-alignment rule; the cached RGBA uploads instead.
                return false;
            }

            var family = WorldTextureCompressionSupport.FamilyOf(compressed.Format);
            if (family != WorldTextureCompressionSupport.PreferredFamily)
            {
                return false;
            }

            return family == WorldTextureCompressionFamily.Etc2 || WorldTextureCompressionSupport.ShouldCompressBc;
        }

        private WorldCompressedTexture? CompressForGpu(
            int width,
            int height,
            byte[] rgba,
            bool hasAlpha,
            IReadOnlyList<byte[]>? mipLevels,
            bool fuseMipChain = false)
        {
            // Textures decode before the World tab initializes GL, so compression stays speculative until a
            // context reports its formats (the scene then releases the RGBA of BC textures). Once a context
            // reported no S3TC the payload would never upload, and sub-block textures gain nothing from BC.
            switch (WorldTextureCompressionSupport.Decide(width, height, hasAlpha))
            {
                case WorldBcCompressionDecision.SkipNoBcHost:
                    Interlocked.Increment(ref _bcCompressSkippedNoBcHost);
                    return null;
                case WorldBcCompressionDecision.SkipNotSmaller:
                    Interlocked.Increment(ref _bcCompressSkippedNotSmaller);
                    return null;
                case WorldBcCompressionDecision.SkipInvalid:
                case WorldBcCompressionDecision.SkipNotBlockAligned:
                    Interlocked.Increment(ref _bcCompressSkippedInvalid);
                    return null;
            }

            var started = Stopwatch.GetTimestamp();
            var compressed = fuseMipChain == true
                ? CompressWithMipChain(width, height, rgba, WorldTextureCompressor.SelectFormat(hasAlpha, WorldTextureCompressionSupport.PreferredFamily))
                : WorldTextureCompressor.Compress(
                    width,
                    height,
                    rgba,
                    hasAlpha,
                    mipLevels,
                    WorldTextureCompressionSupport.PreferredFamily);
            var elapsed = Stopwatch.GetTimestamp() - started;
            Interlocked.Exchange(ref _lastCompressDecodeTicks, elapsed);
            Interlocked.Add(ref _bcCompressTicksTotal, elapsed);
            if (compressed is not null)
            {
                Interlocked.Increment(ref _bcCompressions);
            }
            else
            {
                Interlocked.Increment(ref _bcCompressSkippedInvalid);
            }

            return compressed;
        }

        private readonly record struct DecodedTextureResult(
            TextureImageService.DecodedTexture? Image,
            IReadOnlyList<byte[]>? MipLevels,
            WorldCompressedTexture? Compressed);

        private void RecordCompletion(TextureKey key, CacheEntry entry, Task<WorldTextureAsset?> completed)
        {
            WorldTextureAsset? publish = null;
            lock (_gate)
            {
                if (_cache.TryGetValue(key, out var current) == false || ReferenceEquals(current, entry) == false)
                {
                    return;
                }

                if (completed.Status != TaskStatus.RanToCompletion || completed.Result is null)
                {
                    // T1: a failed download or decode is not cached for the session. Drop the entry and retry
                    // after a backoff (5 s, 15 s, then 60 s) when the id is requested or demanded again.
                    _cache.Remove(key);
                    Interlocked.Increment(ref _failedDownloads);
                    if (_failures.Count >= MaximumFailureEntries)
                    {
                        _failures.Clear();
                    }

                    var attempts = entry.Attempts + 1;
                    var delay = RetryDelay(attempts);
                    var isRefused = _refusedAssets.TryRemove(key.Id, out _);
                    if (isRefused)
                    {
                        // HTTP 403/404/410: negative-cache for ten minutes and stop bake retries outright.
                        delay = s_refusedRetryDelay;
                        attempts = Math.Max(attempts, MaximumBakeRetries + 1);
                        Interlocked.Increment(ref _refusedDownloads);
                    }

                    _failures[key] = new FailedTexture(
                        entry.Download,
                        entry.FullDownload,
                        entry.FixedDimension,
                        entry.Priority,
                        attempts,
                        Clock() + (long)(delay.TotalSeconds * Stopwatch.Frequency),
                        isRefused);
                    return;
                }

                if (entry.PublishOnComplete == true)
                {
                    publish = completed.Result;
                }

                entry.ByteCount = completed.Status == TaskStatus.RanToCompletion ? completed.Result?.RetainedByteCount ?? 0 : 0;
                _completedBytes += entry.ByteCount;
                if (completed.Status == TaskStatus.RanToCompletion && completed.Result is not null)
                {
                    Interlocked.Increment(ref _completedDownloads);
                    // The asset's actual size may exceed the requested dimension (warm cache hit) or be
                    // smaller (a small source texture); keep RequestedDimension from overstating either.
                    entry.RequestedDimension = Math.Max(
                        entry.RequestedDimension ?? 0,
                        Math.Max(completed.Result.Width, completed.Result.Height));
                    if (completed.Result.Preview)
                    {
                        entry.ProgressivePreview = true;
                        entry.PreviewDimension = Math.Max(completed.Result.Width, completed.Result.Height);
                    }
                }
                TrimCompletedEntries();
            }

            if (publish is not null)
            {
                TextureUpgraded?.Invoke(publish);
            }
        }

        /// <summary>
        /// The scene dropped a world texture's compressed payload after its GPU upload
        /// (<see cref="LibFopSLop.Avalonia.World.WorldScene.ReleaseTexturePayload"/>). The cached asset shares
        /// that payload, so release the rest of it (RGBA, mips) and keep only the entry's state: a later
        /// request reloads the texture at the dimension it had.
        /// </summary>
        public void NotePayloadReleased(Guid assetId)
        {
            lock (_gate)
            {
                if (_cache.TryGetValue(new TextureKey(assetId, Bake: false), out var entry) == false
                    || entry.PayloadReleased == true
                    || entry.UpgradeInFlight == true
                    || entry.Task.IsCompletedSuccessfully == false
                    || entry.Task.Result is not { Compressed.IsReleased: true })
                {
                    return;
                }

                _completedBytes -= entry.ByteCount;
                entry.ByteCount = 0;
                entry.ReleasePayload();
            }
        }

        string ITrimmableCache.Name => "textureService";

        // Completed entries hold decoded RGBA the scene has usually already released to BC; a later
        // request is served by the decoded disk cache, so this cache is cheap to lose.
        int ITrimmableCache.TrimPriority => 10;

        long ITrimmableCache.EstimatedBytes => CachedBytes;

        /// <summary>Elevated: halve the completed bytes. Critical: drop every completed entry.</summary>
        long ITrimmableCache.Trim(MemoryPressure level)
        {
            return level switch
            {
                MemoryPressure.Critical => TrimCompletedTo(0),
                MemoryPressure.Elevated => TrimCompletedTo(CachedBytes / 2),
                _ => 0,
            };
        }

        /// <summary>
        /// Releases the decoded pixels of least-recently-used completed entries until the completed bytes
        /// are at or below <paramref name="targetBytes"/>. In-flight downloads and upgrades are kept
        /// (dropping them would duplicate the work); the entries themselves stay so their state survives.
        /// Returns the bytes released.
        /// </summary>
        internal long TrimCompletedTo(long targetBytes)
        {
            lock (_gate)
            {
                if (_completedBytes <= targetBytes)
                {
                    return 0;
                }

                var before = _completedBytes;
                var completed = new List<KeyValuePair<TextureKey, CacheEntry>>(_cache.Count);
                foreach (var pair in _cache)
                {
                    if (pair.Value.Task.IsCompleted == true)
                    {
                        completed.Add(pair);
                    }
                }

                completed.Sort(static (left, right) => left.Value.LastAccess.CompareTo(right.Value.LastAccess));
                foreach (var pair in completed)
                {
                    if (_completedBytes <= targetBytes)
                    {
                        break;
                    }

                    if (pair.Value.PayloadReleased == true || pair.Value.UpgradeInFlight == true)
                    {
                        continue;
                    }

                    // Keep the entry (decode dimension, preview/refine state, download delegates) and drop
                    // only its pixels: demand upgrades keep working and a later request reloads the same
                    // quality from the disk cache.
                    _completedBytes -= pair.Value.ByteCount;
                    pair.Value.ByteCount = 0;
                    pair.Value.ReleasePayload();
                }

                return Math.Max(0, before - _completedBytes);
            }
        }

        /// <summary>
        /// Over the byte budget, the least recently used completed entries drop their pixels (kept as released
        /// entries); over the entry cap, the least recently used completed entries go. Each trim works down to
        /// three quarters of the limit, so one sort serves many completions instead of one per completion.
        /// </summary>
        private void TrimCompletedEntries()
        {
            var overBytes = _completedBytes > MaximumCacheBytes;
            var overEntries = _cache.Count > MaximumCacheEntries;
            if (overBytes == false && overEntries == false)
            {
                return;
            }

            var completed = _trimScratch;
            completed.Clear();
            foreach (var pair in _cache)
            {
                if (pair.Value.Task.IsCompleted == true && pair.Value.UpgradeInFlight == false)
                {
                    completed.Add(pair);
                }
            }

            completed.Sort(static (left, right) => left.Value.LastAccess.CompareTo(right.Value.LastAccess));
            if (overBytes == true)
            {
                var targetBytes = MaximumCacheBytes / 4 * 3;
                foreach (var pair in completed)
                {
                    if (_completedBytes <= targetBytes)
                    {
                        break;
                    }

                    if (pair.Value.PayloadReleased == true || pair.Value.ByteCount == 0)
                    {
                        continue;
                    }

                    _completedBytes -= pair.Value.ByteCount;
                    pair.Value.ByteCount = 0;
                    pair.Value.ReleasePayload();
                }
            }

            if (overEntries == true)
            {
                var targetEntries = MaximumCacheEntries / 4 * 3;
                foreach (var pair in completed)
                {
                    if (_cache.Count <= targetEntries)
                    {
                        break;
                    }

                    _cache.Remove(pair.Key);
                    _completedBytes -= pair.Value.ByteCount;
                }
            }

            completed.Clear();
        }

        private readonly List<KeyValuePair<TextureKey, CacheEntry>> _trimScratch = [];

        /// <summary>
        /// Cache key. A server bake and a world texture come from different services, so they are cached
        /// separately even when their ids match (T4).
        /// </summary>
        private readonly record struct TextureKey(Guid Id, bool Bake);

        /// <summary>A failed id waiting for its retry; keeps the download recipe so a retry needs no caller.</summary>
        private sealed record FailedTexture(
            Func<int, Task<WorldTextureAsset?>> Create,
            Func<int, Task<WorldTextureAsset?>>? FullDownload,
            int? FixedDimension,
            int Priority,
            int Attempts,
            long RetryAt,
            bool IsRefused);

        private sealed class CacheEntry(
            Func<int, Task<WorldTextureAsset?>> download,
            Func<int, Task<WorldTextureAsset?>>? fullDownload,
            int? fixedDimension,
            long lastAccess,
            int priority)
        {
            private WorldTextureAsset? _upgradedAsset;
            private Task<WorldTextureAsset?>? _upgradedTask;

            public Func<int, Task<WorldTextureAsset?>> Download { get; } = download;

            /// <summary>The whole-asset download used to refine a progressive preview; null without progressive.</summary>
            public Func<int, Task<WorldTextureAsset?>>? FullDownload { get; } = fullDownload;

            /// <summary>The current asset came from a progressive prefix and still deserves one full refine.</summary>
            public bool ProgressivePreview { get; set; }

            /// <summary>A full refinement was started; do not schedule another.</summary>
            public bool ProgressiveRefined { get; set; }

            /// <summary>The preview's decoded maximum dimension, for texture diagnostics.</summary>
            public int PreviewDimension { get; set; }

            /// <summary>The largest size asked for while saving data.</summary>
            public int ReducedTarget { get; set; }

            /// <summary>Set for textures with a fixed decode size (avatar bakes); they never demand-upgrade.</summary>
            public int? FixedDimension { get; } = fixedDimension;

            private static readonly TaskCompletionSource<WorldTextureAsset?> s_releasedCompletion = CreateReleasedCompletion();

            public TaskCompletionSource<WorldTextureAsset?> Completion { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            /// <summary>The memory budget dropped the decoded pixels; the next request reloads them.</summary>
            public bool PayloadReleased { get; private set; }

            /// <summary>Decode dimension a reload must reach again (set on the replacement of a released entry).</summary>
            public int? RestoreDimension { get; set; }

            /// <summary>The released entry held the whole asset, so the reload must not be a preview.</summary>
            public bool RestoreFull { get; set; }

            public void ReleasePayload()
            {
                _upgradedAsset = null;
                _upgradedTask = null;
                Completion = s_releasedCompletion;
                PayloadReleased = true;
            }

            private static TaskCompletionSource<WorldTextureAsset?> CreateReleasedCompletion()
            {
                var completion = new TaskCompletionSource<WorldTextureAsset?>();
                completion.SetResult(null);
                return completion;
            }

            public Task<WorldTextureAsset?> Task => _upgradedTask ?? Completion.Task;

            public bool Started { get; set; }

            /// <summary>Failed attempts before this one; drives the retry backoff.</summary>
            public int Attempts { get; init; }

            /// <summary>The asset id for <see cref="TextureLoadTrace"/>; empty for bakes.</summary>
            public Guid TraceId { get; init; }

            /// <summary>Whether it may come coarse first, and what asks for its size later.</summary>
            public CoarseUse Coarse { get; set; }

            /// <summary>Queued in the disk-cache lane (the decoded cache index lists the asset).</summary>
            public bool CacheLane { get; set; }

            /// <summary>A background retry: its original callers already got null, so publish the result.</summary>
            public bool PublishOnComplete { get; init; }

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
                    if (value is not null)
                    {
                        PayloadReleased = false;
                    }
                }
            }
        }
    }
}
