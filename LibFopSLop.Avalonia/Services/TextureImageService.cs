using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using CoreJ2K;
using CoreJ2K.j2k.util;
using LibFopSLop.Client;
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

            using var source = DecodeJpeg2000(texture, SelectReductionLevel(texture, maximumDimension));
            if (source is null || source.Width <= 0 || source.Height <= 0)
            {
                return null;
            }

            if (source.ColorType == SKColorType.Rgba8888
                && source.AlphaType == SKAlphaType.Unpremul
                && source.GetPixels() is var sourcePixels
                && sourcePixels != IntPtr.Zero)
            {
                return CreateBitmap(sourcePixels, source.Width, source.Height, source.RowBytes);
            }

            var info = new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            using var converted = new SKBitmap(info);
            if (source.CopyTo(converted, SKColorType.Rgba8888) == false)
            {
                return null;
            }

            var convertedPixels = converted.GetPixels();
            return convertedPixels == IntPtr.Zero
                ? null
                : CreateBitmap(convertedPixels, converted.Width, converted.Height, converted.RowBytes);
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

        /// <summary>Decodes Second Life's JPEG2000 texture format to PNG bytes. Public for decoder tests.</summary>
        public static byte[]? DecodeTextureToPng(byte[] texture)
        {
            if (texture.Length == 0)
            {
                return null;
            }

            using var input = new MemoryStream(texture, writable: false);
            using var skBitmap = J2kImage.DecodeToImage<SKBitmap>(input);
            if (skBitmap is null)
            {
                return null;
            }

            using var image = SKImage.FromBitmap(skBitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 95);
            return data?.ToArray();
        }

        /// <summary>
        /// Decodes a world texture to RGBA. When <paramref name="maximumDimension"/> is positive the
        /// JPEG2000 decoder discards resolution levels up front, so a 1024/512 cap does not pay for a full
        /// 2048/4096 decode. The caller still downsamples for non-power-of-two ratios.
        /// </summary>
        public static DecodedTexture? DecodeTextureToRgba(byte[] texture, int maximumDimension = 0)
        {
            if (texture.Length == 0)
            {
                return null;
            }

            using var source = DecodeJpeg2000(texture, SelectReductionLevel(texture, maximumDimension));
            return source is null || source.Width <= 0 || source.Height <= 0 ? null : CopyToDecodedTexture(source);
        }

        /// <summary>
        /// Decodes a JPEG2000 prefix the way progressive fetching needs: a truncated codestream is decoded at the
        /// requested reduction level and a missing/garbled header returns null instead of retrying at full
        /// resolution, so the caller knows to grow the prefix. CoreJ2K has no completeness flag and treats missing
        /// packets as absent, which is what makes prefix display work at all.
        /// </summary>
        public static DecodedTexture? DecodeTextureToRgbaPrefix(byte[] prefix, int maximumDimension = 0)
        {
            if (prefix.Length == 0)
            {
                return null;
            }

            try
            {
                using var source = DecodeJpeg2000Prefix(prefix, SelectReductionLevel(prefix, maximumDimension));
                return source is null || source.Width <= 0 || source.Height <= 0
                    ? null
                    : CopyToDecodedTexture(source);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Debug.WriteLine($"JPEG2000 prefix decode failed for {prefix.Length} bytes: {exception.Message}");
                return null;
            }
        }

        private static DecodedTexture CopyToDecodedTexture(SKBitmap source)
        {
            // CoreJ2K's fast decoder already produces tightly packed Rgba8888/Unpremul bitmaps. Copying
            // straight out of its pixel memory into the managed RGBA array avoids allocating a second
            // converted SKBitmap and a second full-size pixel copy per decode (4 MB each at 1024 px).
            byte[] pixels;
            if (source.ColorType == SKColorType.Rgba8888
                && source.AlphaType == SKAlphaType.Unpremul
                && source.GetPixels() is var sourcePixels
                && sourcePixels != IntPtr.Zero)
            {
                var length = checked(source.Width * source.Height * 4);
                pixels = GC.AllocateUninitializedArray<byte>(length);
                var rowBytes = source.RowBytes;
                if (rowBytes == source.Width * 4)
                {
                    Marshal.Copy(sourcePixels, pixels, 0, length);
                }
                else
                {
                    var rowLength = source.Width * 4;
                    for (var y = 0; y < source.Height; y++)
                    {
                        Marshal.Copy(sourcePixels + (y * rowBytes), pixels, y * rowLength, rowLength);
                    }
                }
            }
            else
            {
                var info = new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
                using var converted = new SKBitmap(info);
                if (source.CopyTo(converted, SKColorType.Rgba8888) == false)
                {
                    throw new InvalidOperationException("The decoded JPEG2000 image could not be converted to RGBA.");
                }

                pixels = converted.Bytes;
            }

            // CoreJ2K's own encoder/decoder round-trips an opaque alpha 255 as 254, so treat 254
            // as opaque. Real transparency has values far below 254; the old !=255 test marked
            // every texture as alpha-bearing and routed all materials through the blend path.
            var hasAlpha = World.WorldPixelAlpha.HasAlphaBelow(pixels, 254);

            return new DecodedTexture(source.Width, source.Height, pixels, hasAlpha);
        }

        /// <summary>
        /// Converts the dimension cap into CoreJ2K's decoder resolution level. That level counts the
        /// codestream's decomposition levels, so the full-resolution level is the COD value; each step
        /// down halves the decoded image. A 700 px source capped at 600 stays at full resolution and is
        /// downsampled afterwards, while 2048 capped at 1024 decodes at half.
        /// </summary>
        private static int SelectReductionLevel(byte[] texture, int maximumDimension)
        {
            if (Jpeg2000Image.TryReadCodestreamInfo(texture, out var width, out var height, out var levels) == false)
            {
                // Unknown header: a high level lets the decoder clamp to full resolution.
                return 31;
            }

            levels = Math.Max(0, levels);
            if (maximumDimension <= 0)
            {
                return levels;
            }

            var longest = Math.Max(width, height);
            var reduction = 0;
            while (reduction < levels && (longest >> (reduction + 1)) >= maximumDimension)
            {
                reduction++;
            }

            return Math.Max(0, levels - reduction);
        }

        private static SKBitmap? DecodeJpeg2000(byte[] texture, int reductionLevel)
        {
            if (reductionLevel <= 0)
            {
                return J2kImage.DecodeToImage<SKBitmap>(texture);
            }

            try
            {
                // CoreJ2K's DecodeToImage fast path writes 8-bit samples straight into the SKBitmap,
                // skipping the full-size int[] sample buffer the legacy FromBytes().As<SKBitmap>()
                // path allocates (~4 extra bytes per sample). The legacy `res` parameter carries the
                // same codestream resolution level as J2KDecoderConfiguration.ResolutionLevel.
                var parameters = new ParameterList();
                parameters["res"] = reductionLevel.ToString(CultureInfo.InvariantCulture);
                return J2kImage.DecodeToImage<SKBitmap>(texture, parameters);
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Reduced-resolution JPEG2000 decode failed ({exception.Message}); decoding full size.");
                return J2kImage.DecodeToImage<SKBitmap>(texture);
            }
        }

        /// <summary>
        /// Strict decoder for a codestream prefix: no full-resolution retry, so a missing/garbled header throws
        /// and the progressive caller grows the prefix instead of paying for (and publishing) a failed decode.
        /// </summary>
        private static SKBitmap? DecodeJpeg2000Prefix(byte[] texture, int reductionLevel)
        {
            if (reductionLevel <= 0)
            {
                return J2kImage.DecodeToImage<SKBitmap>(texture);
            }

            var parameters = new ParameterList();
            parameters["res"] = reductionLevel.ToString(CultureInfo.InvariantCulture);
            return J2kImage.DecodeToImage<SKBitmap>(texture, parameters);
        }

        public sealed record DecodedTexture(int Width, int Height, byte[] Rgba, bool HasAlpha);

        private static async Task<TextureDownload?> DownloadAsync(SecondLifeClient client, Guid assetId)
        {
            try
            {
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
        private long _accessSequence;
        private long _retainedBytes;

        public UiImageCache(int maximumCount, long maximumBytes, Func<TValue, long> measure, string name = "uiImages")
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maximumCount, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(maximumBytes, 0L);
            ArgumentNullException.ThrowIfNull(measure);
            MaximumCount = maximumCount;
            MaximumBytes = maximumBytes;
            _measure = measure;
            Name = name;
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
                if (_entries.TryGetValue(key, out var existing) == false)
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
        }
    }
}
