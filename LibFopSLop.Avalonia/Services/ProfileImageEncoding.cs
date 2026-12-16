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
                    source = DecodeJpeg2000(imageBytes);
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
                        source = DecodeJpeg2000(imageBytes);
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

        /// <summary>Decodes a JPEG2000 codestream (or JP2 file) to an RGBA bitmap with the OpenJPEG port.</summary>
        private static SKBitmap? DecodeJpeg2000(byte[] bytes)
        {
            var image = LibFopSLop.Jpeg2000.Jpeg2000Decoder.DecodeRgba(bytes);
            var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            System.Runtime.InteropServices.Marshal.Copy(image.Rgba, 0, bitmap.GetPixels(), image.Rgba.Length);
            return bitmap;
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
