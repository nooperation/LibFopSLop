using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CoreJ2K;
using LibFopSLop.Client;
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
