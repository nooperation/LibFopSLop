using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CoreJ2K;
using CoreJ2K.j2k.util;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Downloads profile and object textures through the ViewerAsset capability and decodes Second Life
    /// JPEG2000 textures into Avalonia bitmaps. Results are cached per asset for the session.
    /// </summary>
    public sealed class TextureImageService
    {
        // Every profile, group, texture preview and pick snapshot decodes into a PNG kept for the
        // session. Bound the cache: browsing a large inventory or many groups otherwise retains every
        // decoded asset until logout.
        private const int MaximumCachedDownloads = 128;
        private readonly ConcurrentDictionary<Guid, Task<TextureDownload?>> _downloads = new();
        private readonly ConcurrentDictionary<Guid, long> _downloadAccess = new();
        private long _accessSequence;

        /// <summary>Decoded downloads currently retained by the session cache.</summary>
        public int CachedDownloadCount => _downloads.Count;

        public async Task<Bitmap?> GetTextureAsync(SecondLifeClient client, Guid assetId, CancellationToken cancellationToken)
        {
            var download = await GetDownloadAsync(client, assetId, cancellationToken).ConfigureAwait(true);
            if (download?.Png is not { Length: > 0 } png)
            {
                return null;
            }

            return await Dispatcher.UIThread.InvokeAsync(() =>
            {
                using var stream = new MemoryStream(png, writable: false);
                return new Bitmap(stream);
            });
        }

        /// <summary>Returns the uploader information embedded in a texture's JPEG2000 comment, if present.</summary>
        public async Task<TextureComment?> GetCommentAsync(SecondLifeClient client, Guid assetId, CancellationToken cancellationToken)
        {
            var download = await GetDownloadAsync(client, assetId, cancellationToken).ConfigureAwait(true);
            return download?.Comment;
        }

        private async Task<TextureDownload?> GetDownloadAsync(
            SecondLifeClient client,
            Guid assetId,
            CancellationToken cancellationToken)
        {
            if (assetId == Guid.Empty)
            {
                return null;
            }

            var task = _downloads.GetOrAdd(assetId, id => DownloadAndDecodeAsync(client, id));
            _downloadAccess[assetId] = Interlocked.Increment(ref _accessSequence);
            TrimCompletedDownloads();
            try
            {
                return await task.WaitAsync(cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        /// <summary>
        /// Evicts the oldest completed downloads past the cap. In-flight tasks stay (a caller is
        /// awaiting them and holds its own reference); removing a completed entry only frees the cached
        /// PNG bytes after the current Bitmap consumers drop their copies.
        /// </summary>
        private void TrimCompletedDownloads()
        {
            if (_downloads.Count <= MaximumCachedDownloads)
            {
                return;
            }

            foreach (var pair in _downloadAccess.OrderBy(pair => pair.Value))
            {
                if (_downloads.Count <= MaximumCachedDownloads)
                {
                    break;
                }

                if (_downloads.TryGetValue(pair.Key, out var task) == true && task.IsCompleted == true)
                {
                    _downloads.TryRemove(pair.Key, out _);
                    _downloadAccess.TryRemove(pair.Key, out _);
                }
            }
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

            var hasAlpha = false;
            for (var index = 3; index < pixels.Length; index += 4)
            {
                // CoreJ2K's own encoder/decoder round-trips an opaque alpha 255 as 254, so treat 254
                // as opaque. Real transparency has values far below 254; the old !=255 test marked
                // every texture as alpha-bearing and routed all materials through the blend path.
                if (pixels[index] < 254)
                {
                    hasAlpha = true;
                    break;
                }
            }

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

        private static async Task<TextureDownload?> DownloadAndDecodeAsync(SecondLifeClient client, Guid assetId)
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
                var png = await Task.Run(() => DecodeTextureToPng(texture)).ConfigureAwait(false);
                return new TextureDownload(png, comment);
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Texture {assetId} could not be loaded: {exception}");
                return null;
            }
        }

        private sealed record TextureDownload(byte[]? Png, TextureComment? Comment);
    }
}
