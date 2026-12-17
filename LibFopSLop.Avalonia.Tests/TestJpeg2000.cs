using LibFopSLop.Jpeg2000;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>Builds JPEG 2000 test codestreams with the in-tree lossless encoder.</summary>
internal static class TestJpeg2000
{
    /// <summary>Encodes a bitmap as RGB, or RGBA when <paramref name="includeAlpha"/> is set.</summary>
    public static byte[] Encode(SKBitmap bitmap, bool includeAlpha = false)
    {
        var components = includeAlpha ? 4 : 3;
        var pixels = new byte[bitmap.Width * bitmap.Height * components];
        var index = 0;
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var color = bitmap.GetPixel(x, y);
                pixels[index++] = color.Red;
                pixels[index++] = color.Green;
                pixels[index++] = color.Blue;
                if (includeAlpha)
                {
                    pixels[index++] = color.Alpha;
                }
            }
        }

        return Jpeg2000Encoder.EncodeLossless(pixels, bitmap.Width, bitmap.Height, components);
    }
}
