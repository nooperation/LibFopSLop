using LibFopSLop.Jpeg2000;
using LibFopSLop.Avalonia.Services;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ProfileImageEncodingTests
{
    [Fact]
    public void EncodesAnImageIntoDecodableJpeg2000()
    {
        using var bitmap = new SKBitmap(24, 24);
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                bitmap.SetPixel(x, y, x < 12 ? SKColors.CornflowerBlue : SKColors.Goldenrod);
            }
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 90);
        var jpeg2000 = ProfileImageEncoding.EncodeToJpeg2000(png.ToArray());

        Assert.NotEmpty(jpeg2000);
        Assert.Equal(new byte[] { 0xFF, 0x4F, 0xFF, 0x51 }, jpeg2000[..4]);
        var decoded = Jpeg2000Decoder.DecodeRgba(jpeg2000);
        Assert.Equal(32, decoded.Width);
        Assert.Equal(32, decoded.Height);
    }

    [Fact]
    public void OversizedJpeg2000InputIsResizedWithItsAspectRatio()
    {
        using var bitmap = new SKBitmap(1024, 768);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.CornflowerBlue);
        }

        var sourceJpeg2000 = TestJpeg2000.Encode(bitmap);
        var resized = ProfileImageEncoding.EncodeToJpeg2000(sourceJpeg2000);

        var decoded = Jpeg2000Decoder.DecodeRgba(resized);
        Assert.Equal(256, decoded.Width);
        Assert.Equal(256, decoded.Height);
    }
}
