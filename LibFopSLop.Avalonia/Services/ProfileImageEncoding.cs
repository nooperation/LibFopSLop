using CoreJ2K;
using CoreJ2K.j2k.util;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Converts a local image chosen by the user into the JPEG 2000 bytes the grid accepts.</summary>
    public static class ProfileImageEncoding
    {
        private const int MaximumDimension = 512;
        private const int MaximumUploadBytes = 1024 * 1024;

        public static byte[] EncodeToJpeg2000(byte[] imageBytes)
        {
            ArgumentNullException.ThrowIfNull(imageBytes);
            SKBitmap? source = null;
            if (IsJpeg2000Codestream(imageBytes) == true)
            {
                try
                {
                    using var j2kStream = new MemoryStream(imageBytes, writable: false);
                    source = J2kImage.DecodeToImage<SKBitmap>(j2kStream);
                }
                catch (Exception)
                {
                    source = null;
                }

                // Keep an already-valid codestream untouched; only oversized or undecodable input
                // goes through the resize/encode path below.
                if (source is not null
                    && source.Width <= MaximumDimension
                    && source.Height <= MaximumDimension
                    && imageBytes.Length <= MaximumUploadBytes)
                {
                    source.Dispose();
                    return imageBytes;
                }
            }

            source ??= SKBitmap.Decode(imageBytes);
            try
            {
                if (source is null)
                {
                    try
                    {
                        using var stream = new MemoryStream(imageBytes, writable: false);
                        source = J2kImage.DecodeToImage<SKBitmap>(stream);
                    }
                    catch (Exception)
                    {
                        source = null;
                    }
                }

                if (source is null)
                {
                    throw new InvalidOperationException("The selected file is not an image this viewer can read.");
                }

                var scale = Math.Min(1.0, MaximumDimension / (double)Math.Max(source.Width, source.Height));
                var width = Math.Max(1, (int)Math.Round(source.Width * scale));
                var height = Math.Max(1, (int)Math.Round(source.Height * scale));
                using var opaque = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
                using (var canvas = new SKCanvas(opaque))
                {
                    canvas.Clear(SKColors.Black);
                    canvas.DrawBitmap(
                        source,
                        new SKRect(0, 0, width, height),
                        new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                }

                var parameters = new ParameterList
                {
                    ["rate"] = "2.0",
                    ["file_format"] = "off",
                    ["Mct"] = "on",
                };
                return J2kImage.ToBytes(opaque, parameters);
            }
            finally
            {
                source?.Dispose();
            }
        }

        private static bool IsJpeg2000Codestream(byte[] bytes)
        {
            return bytes.Length >= 4
                && bytes[0] == 0xFF && bytes[1] == 0x4F && bytes[2] == 0xFF && bytes[3] == 0x51;
        }
    }
}
