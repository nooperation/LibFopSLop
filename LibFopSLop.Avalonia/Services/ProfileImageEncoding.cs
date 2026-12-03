using CoreJ2K;
using CoreJ2K.j2k.util;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Converts a local image chosen by the user into the JPEG 2000 bytes the grid accepts.</summary>
    public static class ProfileImageEncoding
    {
        // The profile-image uploader rejects larger dimensions even though older viewer skins
        // displayed 512 px copies; 256 px is the size every grid profile accepts.
        private const int MaximumDimension = 256;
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
                    && IsPowerOfTwo(source.Width)
                    && IsPowerOfTwo(source.Height)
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
                // The uploader requires power-of-two dimensions. Pad to a square power-of-two
                // canvas so the image keeps its aspect ratio instead of being stretched.
                var canvasSide = NextPowerOfTwo(Math.Max(width, height));
                using var opaque = new SKBitmap(new SKImageInfo(canvasSide, canvasSide, SKColorType.Bgra8888, SKAlphaType.Opaque));
                using (var canvas = new SKCanvas(opaque))
                {
                    canvas.Clear(SKColors.Black);
                    var left = (canvasSide - width) / 2f;
                    var top = (canvasSide - height) / 2f;
                    canvas.DrawBitmap(
                        source,
                        new SKRect(left, top, left + width, top + height),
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

        private static int NextPowerOfTwo(int value)
        {
            var size = 1;
            while (size < value && size < MaximumDimension)
            {
                size <<= 1;
            }

            return Math.Min(size, MaximumDimension);
        }

        private static bool IsPowerOfTwo(int value)
        {
            return value > 0 && (value & (value - 1)) == 0;
        }
    }
}
