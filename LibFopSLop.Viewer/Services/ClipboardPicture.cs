using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A picture, or a copied file, from the clipboard as a file, so that it goes the way of a chosen file.</summary>
    internal sealed class ClipboardPicture : IDisposable
    {
        private const string FileName = "Pasted picture.png";
        private string? _folder;

        /// <summary>The path of the file, or null when the clipboard has neither. A pasted picture is kept until the next one or the end.</summary>
        public async Task<string?> TakeAsync(IClipboard clipboard)
        {
            ArgumentNullException.ThrowIfNull(clipboard);
            if (await clipboard.TryGetFileAsync().ConfigureAwait(true) is { } file)
            {
                return file.TryGetLocalPath();
            }

            using var bitmap = await clipboard.TryGetBitmapAsync().ConfigureAwait(true);
            if (bitmap is null)
            {
                return null;
            }

            using var stream = new MemoryStream();
            bitmap.Save(stream, global::Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            var bytes = stream.ToArray();
            DeleteFolder();
            _folder = Directory.CreateTempSubdirectory("libfopslop-paste-").FullName;
            var path = Path.Combine(_folder, FileName);
            await Task.Run(() => File.WriteAllBytes(path, WithVisiblePixels(bytes))).ConfigureAwait(true);
            return path;
        }

        /// <summary>Some programs copy a picture with alpha 0 everywhere and mean opaque.</summary>
        internal static byte[] WithVisiblePixels(byte[] png)
        {
            using var picture = SKBitmap.Decode(png);
            if (picture is null || picture.Pixels.Any(static pixel => pixel.Alpha != 0))
            {
                return png;
            }

            using var opaque = new SKBitmap(new SKImageInfo(picture.Width, picture.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            using var raw = SKBitmap.Decode(png, new SKImageInfo(picture.Width, picture.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            opaque.Pixels = [.. raw.Pixels.Select(static pixel => pixel.WithAlpha(255))];
            using var data = opaque.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        public void Dispose() => DeleteFolder();

        private void DeleteFolder()
        {
            var folder = _folder;
            _folder = null;
            try
            {
                if (folder is not null)
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Left for the system's clean-up of temporary files
            }
        }
    }
}
