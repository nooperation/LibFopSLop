using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using LibFopSLop.Client;
using LibFopSLop.Jpeg2000;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using SkiaSharp;
using AvaloniaAlphaFormat = Avalonia.Platform.AlphaFormat;
using AvaloniaPixelFormat = Avalonia.Platform.PixelFormat;
using AvaloniaPixelSize = Avalonia.PixelSize;
using AvaloniaVector = Avalonia.Vector;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Downloads profile and object textures through the ViewerAsset capability and decodes Second Life
    /// JPEG2000 textures into Avalonia bitmaps. Compressed downloads and decoded bitmaps are cached per
    /// asset (bitmaps per asset and display size) in bounded LRU caches for the session.
    /// </summary>
    public sealed class TextureImageService
    {
        /// <summary>
        /// Default longest-edge cap for UI pictures (profile images, insignia, pick snapshots). The
        /// JPEG2000 decoder discards resolution levels up front, so a 1024 px profile image decodes at
        /// 512 instead of paying for the full-size wavelet reconstruction.
        /// </summary>
        public const int DefaultMaximumDimension = 512;

        /// <summary>For the small picture in front of a row: a sixteenth of the memory, times as many rows as there are groups.</summary>
        public const int RowDimension = 128;

        // Every profile, group, texture preview and pick snapshot is fetched and decoded on demand.
        // Bound both caches: browsing a large inventory or many groups otherwise retains every asset
        // until logout. Bitmaps evicted here are only dropped, never disposed, because a view may
        // still be displaying the shared instance; the GC releases them once no view references them.
        private const int MaximumCachedDownloads = 128;
        private const long MaximumCachedDownloadBytes = 48L * 1024 * 1024;
        private const int MaximumCachedBitmaps = 128;
        private const long MaximumCachedBitmapBytes = 96L * 1024 * 1024;

        private readonly UiImageCache<Guid, TextureDownload> _downloads =
            new(MaximumCachedDownloads, MaximumCachedDownloadBytes, download => download.Texture.LongLength, "uiTextureDownloads");

        private readonly UiImageCache<(Guid AssetId, int MaximumDimension), Bitmap> _bitmaps =
            new(MaximumCachedBitmaps, MaximumCachedBitmapBytes, MeasureBitmap, "uiTextureBitmaps");

        /// <summary>The bounded caches, for <see cref="MemoryBudget"/> registration.</summary>
        public IEnumerable<ITrimmableCache> TrimmableCaches => [_downloads, _bitmaps];

        /// <summary>Compressed downloads currently retained by the session cache.</summary>
        public int CachedDownloadCount => _downloads.Count;

        /// <summary>Decoded bitmaps currently retained by the session cache.</summary>
        public int CachedBitmapCount => _bitmaps.Count;

        /// <summary>
        /// Returns the texture as a bitmap whose longest edge is reduced toward
        /// <paramref name="maximumDimension"/> (0 = full resolution). Decoding runs off the UI thread under
        /// <see cref="UiImageDecodeGate.Shared"/>, and repeated requests share one cached instance, so
        /// callers must not dispose the returned bitmap.
        /// </summary>
        public async Task<Bitmap?> GetTextureAsync(
            SecondLifeClient client,
            Guid assetId,
            CancellationToken cancellationToken,
            int maximumDimension = DefaultMaximumDimension)
        {
            if (assetId == Guid.Empty)
            {
                return null;
            }

            var dimension = Math.Max(0, maximumDimension);
            var task = _bitmaps.GetOrAdd(
                (assetId, dimension),
                key => LoadBitmapAsync(client, key.AssetId, key.MaximumDimension));
            try
            {
                return await task.WaitAsync(cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        /// <summary>The texture's downloaded codestream from the shared session cache, or null when it cannot be fetched.</summary>
        public async Task<byte[]?> GetTextureBytesAsync(SecondLifeClient client, Guid assetId, CancellationToken cancellationToken)
        {
            if (assetId == Guid.Empty)
            {
                return null;
            }

            var download = await GetDownloadTask(client, assetId).WaitAsync(cancellationToken).ConfigureAwait(true);
            return download?.Texture;
        }

        /// <summary>Returns the uploader information embedded in a texture's JPEG2000 comment, if present.</summary>
        public async Task<TextureComment?> GetCommentAsync(SecondLifeClient client, Guid assetId, CancellationToken cancellationToken)
        {
            if (assetId == Guid.Empty)
            {
                return null;
            }

            try
            {
                var download = await GetDownloadTask(client, assetId).WaitAsync(cancellationToken).ConfigureAwait(true);
                return download?.Comment;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        private Task<TextureDownload?> GetDownloadTask(SecondLifeClient client, Guid assetId)
        {
            return _downloads.GetOrAdd(assetId, id => DownloadAsync(client, id));
        }

        private async Task<Bitmap?> LoadBitmapAsync(SecondLifeClient client, Guid assetId, int maximumDimension)
        {
            var download = await GetDownloadTask(client, assetId).ConfigureAwait(false);
            if (download is null)
            {
                return null;
            }

            try
            {
                return await UiImageDecodeGate.Shared
                    .RunAsync(() => DecodeTextureToBitmap(download.Texture, maximumDimension))
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Debug.WriteLine($"Texture {assetId} could not be decoded: {exception}");
                return null;
            }
        }

        private static long MeasureBitmap(Bitmap bitmap)
        {
            var size = bitmap.PixelSize;
            return (long)size.Width * size.Height * 4;
        }

        /// <summary>
        /// Decodes a JPEG2000 texture straight into an Avalonia bitmap, discarding resolution levels for
        /// <paramref name="maximumDimension"/> (0 = full). The decoder's RGBA pixels are handed to the
        /// bitmap constructor (which copies them) without a PNG encode/decode round trip. Creating an
        /// immutable bitmap does not require the UI thread.
        /// </summary>
        internal static Bitmap? DecodeTextureToBitmap(byte[] texture, int maximumDimension)
        {
            if (texture.Length == 0)
            {
                return null;
            }

            var decoded = LocalImageDecoder.IsJpeg2000(texture)
                ? DecodeWithOpenJpegPort(texture, maximumDimension)
                : LocalImageDecoder.Decode(texture);
            if (decoded is null)
            {
                return null;
            }

            var handle = GCHandle.Alloc(decoded.Rgba, GCHandleType.Pinned);
            try
            {
                return CreateBitmap(handle.AddrOfPinnedObject(), decoded.Width, decoded.Height, decoded.Width * 4);
            }
            finally
            {
                handle.Free();
            }
        }

        private static Bitmap CreateBitmap(IntPtr pixels, int width, int height, int rowBytes)
        {
            return new Bitmap(
                AvaloniaPixelFormat.Rgba8888,
                AvaloniaAlphaFormat.Unpremul,
                pixels,
                new AvaloniaPixelSize(width, height),
                new AvaloniaVector(96, 96),
                rowBytes);
        }

        /// <summary>
        /// Threads one large texture's tier-1/DWT work may use. Many textures already decode concurrently under
        /// the world work budget, so this only shortens the latency of big decodes and stays small for mobile.
        /// </summary>
        public static int DecodeThreads { get; set; } = Math.Clamp(Environment.ProcessorCount / 4, 1, 4);

        // Decoded size from which a texture splits its work across DecodeThreads.
        private const long ParallelDecodePixels = 512L * 512;

        /// <summary>
        /// Decodes with the OpenJPEG port at the reduction level for <paramref name="maximumDimension"/>, mapping
        /// channels like LLImageJ2COJ (1 = luminance, 2 = luminance-alpha, 3 = RGB, 4+ = first four as RGBA).
        /// </summary>
        /// <exception cref="Jpeg2000Exception">The codestream (or prefix) is not decodable.</exception>
        internal static DecodedTexture DecodeWithOpenJpegPort(ReadOnlySpan<byte> texture, int maximumDimension, bool pooledOutput = false)
        {
            if (Jpeg2000Decoder.TryReadInfo(texture, out var info) == false)
            {
                throw new Jpeg2000Exception("Unreadable JPEG2000 main header.");
            }

            var reduce = Jpeg2000Decoder.SelectReduction(info, maximumDimension);
            var decodedPixels = ((long)info.Width >> reduce) * (info.Height >> reduce);
            // The decoder's helpers run on the thread pool outside the world work budget. When every budget slot is
            // taken (a streaming backlog), other decodes already fill the cores and the helpers only add spinning and
            // oversubscription: a saturated 6-worker corpus run spent 22-39% more CPU with two threads per large
            // image for the same wall time. They only shorten an isolated large decode.
            var threads = decodedPixels >= ParallelDecodePixels && World.WorldWorkBudget.HasIdleSlot ? DecodeThreads : 1;
            var image = Jpeg2000Decoder.DecodeRgba(texture, reduce, 0, threads, pooledOutput ? s_rentDecodeBuffer : null);

            // Alpha >= 254 counts as opaque (the rule material routing was tuned with); the library's own flag
            // (any alpha < 255) skips the scan for opaque images.
            var hasAlpha = image.HasAlpha && World.WorldPixelAlpha.HasAlphaBelow(image.Rgba, 254);
            return new DecodedTexture(image.Width, image.Height, image.Rgba, hasAlpha);
        }

        // Decoded RGBA for upload-only textures lives only until the BC chain, the alpha verdict, the pick mask and
        // the disk-cache entry are built, then goes back here. It was the largest allocation while a region
        // streamed in (~700 MB in 21 s, all on the large-object heap). Power-of-two byte lengths only, so a rented
        // array is exactly the image's size; at most four per size are kept (<= ~32 MB with 1024 px textures).
        private const int MaximumPooledDecodeBytes = 4 * 1024 * 1024;
        private static System.Buffers.ArrayPool<byte> s_decodePool = NewDecodePool();
        private static volatile bool s_keepsDecodeBuffers = true;
        private static readonly Func<int, byte[]> s_rentDecodeBuffer = RentDecodeBuffer;

        /// <summary>
        /// Whether the buffers are kept for the next decode. This pool never gives back what it holds (24 MB on a phone that
        /// had shown the 3D world), and without a view there is no stream of textures to decode: off, the pool is let go
        /// of and a decode gets memory of its own.
        /// </summary>
        internal static bool KeepsDecodeBuffers
        {
            get => s_keepsDecodeBuffers;
            set
            {
                s_keepsDecodeBuffers = value;
                if (value == false)
                {
                    Volatile.Write(ref s_decodePool, NewDecodePool());
                }
            }
        }

        private static System.Buffers.ArrayPool<byte> NewDecodePool() =>
            System.Buffers.ArrayPool<byte>.Create(MaximumPooledDecodeBytes, maxArraysPerBucket: 4);

        private static long s_lastDecodeRentTicks;
        private static long s_decodeRentsSinceTrim;

        /// <summary>
        /// Lets go of the pooled buffers when no decode has taken one for <paramref name="idleMilliseconds"/>: a region
        /// that has finished loading kept 22 MB of them on a phone for as long as the view stayed open. Returns true when
        /// it did.
        /// </summary>
        internal static bool TrimDecodeBuffersIfIdle(long idleMilliseconds)
        {
            if (Interlocked.Read(ref s_decodeRentsSinceTrim) == 0
                || Environment.TickCount64 - Interlocked.Read(ref s_lastDecodeRentTicks) < idleMilliseconds)
            {
                return false;
            }

            Interlocked.Exchange(ref s_decodeRentsSinceTrim, 0);
            Volatile.Write(ref s_decodePool, NewDecodePool());
            return true;
        }

        internal static byte[] RentDecodeBuffer(int length)
        {
            if (IsPoolableDecodeLength(length) == false || s_keepsDecodeBuffers == false)
            {
                return GC.AllocateUninitializedArray<byte>(length);
            }

            // ConfigurableArrayPool.Rent falls back to the next larger buckets when this size's bucket is empty, so a
            // 1 MB request can come back as 2 or 4 MB. The decoder needs the exact length (it rejected those with
            // "The output allocator returned an array of the wrong length": 272 failed decodes, each refetched later,
            // in 150 s of London City), so hand a larger array back to its own bucket and allocate this size.
            var pool = Volatile.Read(ref s_decodePool);
            Interlocked.Exchange(ref s_lastDecodeRentTicks, Environment.TickCount64);
            Interlocked.Exchange(ref s_decodeRentsSinceTrim, 1);
            var rented = pool.Rent(length);
            if (rented.Length == length)
            {
                return rented;
            }

            pool.Return(rented);
            return GC.AllocateUninitializedArray<byte>(length);
        }

        private static bool IsPoolableDecodeLength(int length)
        {
            return length >= 4096 && length <= MaximumPooledDecodeBytes && System.Numerics.BitOperations.IsPow2(length);
        }

        /// <summary>
        /// Returns a buffer from a <c>pooledOutput</c> decode once nothing references it. Other arrays (not
        /// poolable sizes) are left to the GC.
        /// </summary>
        internal static void ReturnDecodeBuffer(byte[] rgba)
        {
            if (IsPoolableDecodeLength(rgba.Length) == true && s_keepsDecodeBuffers == true)
            {
                Volatile.Read(ref s_decodePool).Return(rgba);
            }
        }

        /// <summary>Decodes Second Life's JPEG2000 texture format to PNG bytes. Public for decoder tests.</summary>
        public static byte[]? DecodeTextureToPng(byte[] texture)
        {
            if (texture.Length == 0)
            {
                return null;
            }

            var decoded = DecodeWithOpenJpegPort(texture, 0);
            var info = new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            using var bitmap = new SKBitmap(info);
            Marshal.Copy(decoded.Rgba, 0, bitmap.GetPixels(), decoded.Rgba.Length);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 95);
            return data?.ToArray();
        }

        /// <summary>
        /// Decodes a world texture to RGBA. When <paramref name="maximumDimension"/> is positive the
        /// JPEG2000 decoder discards resolution levels up front, so a 1024/512 cap does not pay for a full
        /// 2048/4096 decode. The caller still downsamples for non-power-of-two ratios.
        /// </summary>
        public static DecodedTexture? DecodeTextureToRgba(byte[] texture, int maximumDimension = 0, bool pooledOutput = false)
        {
            if (texture.Length == 0)
            {
                return null;
            }

            // Grid textures are always JPEG2000 codestreams; anything else is a local texture's image file (LT1).
            if (LocalImageDecoder.IsJpeg2000(texture) == false)
            {
                return LocalImageDecoder.Decode(texture);
            }

            return DecodeWithOpenJpegPort(texture, maximumDimension, pooledOutput);
        }

        /// <summary>
        /// Decodes a JPEG2000 prefix the way progressive fetching needs: a truncated codestream is decoded at the
        /// requested reduction level exactly like OpenJPEG's non-strict mode (the official viewer's setting: missing
        /// packets are absent), and a missing/garbled header returns null so the caller knows to grow the prefix.
        /// </summary>
        public static DecodedTexture? DecodeTextureToRgbaPrefix(byte[] prefix, int maximumDimension = 0, bool pooledOutput = false)
        {
            if (prefix.Length == 0)
            {
                return null;
            }

            try
            {
                return DecodeWithOpenJpegPort(prefix, maximumDimension, pooledOutput);
            }
            catch (Jpeg2000Exception exception)
            {
                Debug.WriteLine($"JPEG2000 prefix decode failed for {prefix.Length} bytes: {exception.Message}");
                return null;
            }
        }

        public sealed record DecodedTexture(int Width, int Height, byte[] Rgba, bool HasAlpha);

        private static async Task<TextureDownload?> DownloadAsync(SecondLifeClient client, Guid assetId)
        {
            if (LocalTextureRegistry.Shared.IsRemoved(assetId))
            {
                assetId = LocalTextureRegistry.DefaultTexture;
            }

            try
            {
                if (LocalTextureRegistry.Shared.TryGetPath(assetId, out var localPath))
                {
                    var local = await File.ReadAllBytesAsync(localPath).ConfigureAwait(false);
                    return local.Length == 0 ? null : new TextureDownload(local, null);
                }

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var texture = await client.Inventory.GetTextureAsync(assetId, timeout.Token).ConfigureAwait(false);
                if (texture.Length == 0)
                {
                    return null;
                }

                var comment = TextureCommentParser.Parse(texture);
                return new TextureDownload(texture, comment);
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Texture {assetId} could not be loaded: {exception}");
                return null;
            }
        }

        /// <summary>The compressed codestream (kept so other display sizes can decode it) and its comment.</summary>
        private sealed record TextureDownload(byte[] Texture, TextureComment? Comment);
    }

    /// <summary>
    /// Bounds concurrent CPU decoding of UI pictures (profile images, insignia, map tiles) so a burst of
    /// roster or map requests cannot occupy every pool thread while world textures are decoding. Work
    /// always runs on a pool thread, never on the caller's (UI) thread.
    /// </summary>
    internal sealed class UiImageDecodeGate
    {
        public const int DefaultConcurrency = 2;

        private readonly SemaphoreSlim _semaphore;
        private int _active;

        public UiImageDecodeGate(int concurrency)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(concurrency, 1);
            Concurrency = concurrency;
            _semaphore = new SemaphoreSlim(concurrency, concurrency);
        }

        /// <summary>Process-wide gate shared by the UI picture services.</summary>
        public static UiImageDecodeGate Shared { get; } = new(DefaultConcurrency);

        public int Concurrency { get; }

        /// <summary>Decode jobs currently running (diagnostics / tests).</summary>
        public int Active => Volatile.Read(ref _active);

        public async Task<T> RunAsync<T>(Func<T> work, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(work);
            await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await Task.Run(
                    () =>
                    {
                        Interlocked.Increment(ref _active);
                        try
                        {
                            return work();
                        }
                        finally
                        {
                            Interlocked.Decrement(ref _active);
                        }
                    },
                    CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _semaphore.Release();
            }
        }
    }

    /// <summary>
    /// Bounded LRU cache of shared asynchronous results keyed per asset. Concurrent requests for one key
    /// share a single factory run; completed entries past the count or byte cap are evicted oldest-access
    /// first, while in-flight entries are never evicted (that would duplicate the work). Evicted values are
    /// only dropped, not disposed, because callers may still be displaying them. Faulted results are
    /// forgotten so a later request retries; null results are cached like values.
    /// </summary>
    internal sealed class UiImageCache<TKey, TValue> : ITrimmableCache
        where TKey : notnull
        where TValue : class
    {
        private readonly object _gate = new();
        private readonly Dictionary<TKey, Entry> _entries = [];
        private readonly Func<TValue, long> _measure;
        private readonly TimeProvider _time;
        private long _accessSequence;
        private long _retainedBytes;

        /// <summary>
        /// How long a key whose factory returned nothing keeps that answer: a stalled connection or a teleport must not
        /// leave a picture blank for the session, and a redraw must not ask again on every frame.
        /// </summary>
        internal static readonly TimeSpan FailureRetryDelay = TimeSpan.FromSeconds(15);

        public UiImageCache(
            int maximumCount,
            long maximumBytes,
            Func<TValue, long> measure,
            string name = "uiImages",
            TimeProvider? time = null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maximumCount, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(maximumBytes, 0L);
            ArgumentNullException.ThrowIfNull(measure);
            MaximumCount = maximumCount;
            MaximumBytes = maximumBytes;
            _measure = measure;
            Name = name;
            _time = time ?? TrueTime.Provider;
        }

        public string Name { get; }

        // UI pictures and map tiles are re-fetched/re-decoded on demand and are rarely on screen
        // while the world view is busy, so they go first.
        public int TrimPriority => 0;

        long ITrimmableCache.EstimatedBytes => RetainedBytes;

        /// <summary>Elevated: down to a quarter of the byte cap. Critical: drop every completed entry.</summary>
        long ITrimmableCache.Trim(MemoryPressure level)
        {
            return level switch
            {
                MemoryPressure.Critical => TrimTo(0),
                MemoryPressure.Elevated => TrimTo(MaximumBytes / 4),
                _ => 0,
            };
        }

        /// <summary>
        /// Evicts least-recently-used completed entries until the retained bytes are at or below
        /// <paramref name="targetBytes"/>. In-flight entries stay. Returns the bytes released.
        /// </summary>
        public long TrimTo(long targetBytes)
        {
            lock (_gate)
            {
                if (_retainedBytes <= targetBytes)
                {
                    return 0;
                }

                var before = _retainedBytes;
                var candidates = new List<KeyValuePair<TKey, Entry>>(_entries.Count);
                foreach (var pair in _entries)
                {
                    if (pair.Value.Measured == true)
                    {
                        candidates.Add(pair);
                    }
                }

                candidates.Sort(static (left, right) => left.Value.LastAccess.CompareTo(right.Value.LastAccess));
                foreach (var pair in candidates)
                {
                    if (_retainedBytes <= targetBytes)
                    {
                        break;
                    }

                    _entries.Remove(pair.Key);
                    _retainedBytes -= pair.Value.Bytes;
                }

                return before - _retainedBytes;
            }
        }

        public int MaximumCount { get; }

        public long MaximumBytes { get; }

        /// <summary>Entries (completed and in flight) currently held.</summary>
        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _entries.Count;
                }
            }
        }

        /// <summary>Measured bytes of the completed entries currently held.</summary>
        public long RetainedBytes
        {
            get
            {
                lock (_gate)
                {
                    return _retainedBytes;
                }
            }
        }

        /// <summary>
        /// Returns the shared task for <paramref name="key"/>, starting <paramref name="factory"/> on a pool
        /// thread when no entry exists. The entry is measured and the cache trimmed before the returned
        /// task completes, so awaiting callers observe the updated cache state.
        /// </summary>
        public Task<TValue?> GetOrAdd(TKey key, Func<TKey, Task<TValue?>> factory)
        {
            ArgumentNullException.ThrowIfNull(factory);
            Entry entry;
            var created = false;
            lock (_gate)
            {
                if (_entries.TryGetValue(key, out var existing) == true
                    && existing.RetryAt is { } retryAt
                    && _time.GetUtcNow() >= retryAt)
                {
                    // Nothing came the last time: ask again.
                    _entries.Remove(key);
                    _retainedBytes -= existing.Bytes;
                    existing = null;
                }

                if (existing is null)
                {
                    existing = new Entry();
                    _entries[key] = existing;
                    created = true;
                }

                existing.LastAccess = ++_accessSequence;
                entry = existing;
            }

            if (created == true)
            {
                _ = Task.Run(() => RunFactoryAsync(key, entry, factory));
            }
            else
            {
                Trim();
            }

            return entry.Completion.Task;
        }

        private async Task RunFactoryAsync(TKey key, Entry entry, Func<TKey, Task<TValue?>> factory)
        {
            TValue? value;
            try
            {
                value = await factory(key).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                lock (_gate)
                {
                    if (_entries.TryGetValue(key, out var current) == true && ReferenceEquals(current, entry) == true)
                    {
                        _entries.Remove(key);
                    }
                }

                entry.Completion.TrySetException(exception);
                return;
            }

            long bytes = 0;
            if (value is not null)
            {
                try
                {
                    bytes = Math.Max(0L, _measure(value));
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"UI image cache could not measure an entry: {exception.Message}");
                }
            }

            lock (_gate)
            {
                if (_entries.TryGetValue(key, out var current) == true && ReferenceEquals(current, entry) == true)
                {
                    entry.Bytes = bytes;
                    entry.Measured = true;
                    entry.RetryAt = value is null ? _time.GetUtcNow() + FailureRetryDelay : null;
                    _retainedBytes += bytes;
                }
            }

            Trim();
            entry.Completion.TrySetResult(value);
        }

        private void Trim()
        {
            lock (_gate)
            {
                if (_entries.Count <= MaximumCount && _retainedBytes <= MaximumBytes)
                {
                    return;
                }

                var candidates = new List<KeyValuePair<TKey, Entry>>(_entries.Count);
                foreach (var pair in _entries)
                {
                    if (pair.Value.Measured == true)
                    {
                        candidates.Add(pair);
                    }
                }

                candidates.Sort(static (left, right) => left.Value.LastAccess.CompareTo(right.Value.LastAccess));
                foreach (var pair in candidates)
                {
                    if (_entries.Count <= MaximumCount && _retainedBytes <= MaximumBytes)
                    {
                        break;
                    }

                    _entries.Remove(pair.Key);
                    _retainedBytes -= pair.Value.Bytes;
                }
            }
        }

        private sealed class Entry
        {
            public TaskCompletionSource<TValue?> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public long LastAccess { get; set; }

            public long Bytes { get; set; }

            public bool Measured { get; set; }

            /// <summary>When a key whose factory returned nothing may be asked for again; null for a value.</summary>
            public DateTimeOffset? RetryAt { get; set; }
        }
    }
}
