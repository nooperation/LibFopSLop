using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CoreJ2K;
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
        private readonly ConcurrentDictionary<Guid, Task<TextureDownload?>> _downloads = new();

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
            try
            {
                return await task.WaitAsync(cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return null;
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
            if (source is null || source.Width <= 0 || source.Height <= 0)
            {
                return null;
            }

            var info = new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            using var converted = new SKBitmap(info);
            if (source.CopyTo(converted, SKColorType.Rgba8888) == false)
            {
                return null;
            }

            var pixels = converted.Bytes;
            var hasAlpha = false;
            for (var index = 3; index < pixels.Length; index += 4)
            {
                if (pixels[index] != byte.MaxValue)
                {
                    hasAlpha = true;
                    break;
                }
            }

            return new DecodedTexture(converted.Width, converted.Height, pixels, hasAlpha);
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
            using var input = new MemoryStream(texture, writable: false);
            if (reductionLevel <= 0)
            {
                return J2kImage.DecodeToImage<SKBitmap>(input);
            }

            try
            {
                var configuration = new CoreJ2K.Configuration.J2KDecoderConfiguration
                {
                    ResolutionLevel = reductionLevel,
                };
                using var image = J2kImage.FromBytes(texture, configuration);
                return image.As<SKBitmap>();
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Reduced-resolution JPEG2000 decode failed ({exception.Message}); decoding full size.");
                input.Position = 0;
                return J2kImage.DecodeToImage<SKBitmap>(input);
            }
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
