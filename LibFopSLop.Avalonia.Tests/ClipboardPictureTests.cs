using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.Services;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ClipboardPictureTests
{
    [Theory]
    [InlineData(0, 0, 255, 255)]
    [InlineData(0, 40, 0, 40)]
    [InlineData(255, 255, 255, 255)]
    public void OnlyAPictureWithoutAnyVisiblePixelBecomesOpaque(byte first, byte second, byte expectedFirst, byte expectedSecond)
    {
        byte[] pixels = [200, 100, 50, first, 10, 20, 30, second];
        var decoded = LocalImageDecoder.DecodeOriginal(ClipboardPicture.WithVisiblePixels(Png(pixels, 2, 1)))!.Value.Rgba;

        Assert.Equal([200, 100, 50], decoded[..3]);
        Assert.Equal((expectedFirst, expectedSecond), (decoded[3], decoded[7]));
    }

    /// <summary>Colours under alpha 0 are seen at soft edges in the world, where black would leave a dark line.</summary>
    [Fact]
    public void ScalingKeepsColoursThatCannotBeSeen()
    {
        var pixels = new byte[12 * 12 * 4];
        for (var index = 0; index < pixels.Length; index += 4)
        {
            (pixels[index], pixels[index + 1], pixels[index + 2], pixels[index + 3]) = (200, 100, 50, index / 4 % 12 < 6 ? (byte)0 : (byte)255);
        }

        foreach (var size in new[] { 8, 16 })
        {
            var scaled = LocalImageDecoder.Scale(pixels, 12, 12, size, size);
            for (var index = 0; index < scaled.Length; index += 4)
            {
                Assert.InRange(scaled[index], 198, 202);
                Assert.InRange(scaled[index + 2], 48, 52);
            }

            Assert.Equal((0, 255), (scaled[3], scaled[^1]));
        }
    }

    private static byte[] Png(byte[] rgba, int width, int height)
    {
        var handle = GCHandle.Alloc(rgba, GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul), handle.AddrOfPinnedObject());
            using var data = pixmap.Encode(SKPngEncoderOptions.Default);
            return data.ToArray();
        }
        finally
        {
            handle.Free();
        }
    }
}
