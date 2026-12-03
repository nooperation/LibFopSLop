using CoreJ2K;
using CoreJ2K.j2k.util;
using CoreJ2K.Skia;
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
        using var decoded = J2kImage.DecodeToImage<SKBitmap>(new MemoryStream(jpeg2000));
        Assert.Equal(24, decoded.Width);
        Assert.Equal(24, decoded.Height);
    }

    [Fact]
    public void OversizedJpeg2000InputIsResizedWithItsAspectRatio()
    {
        using var bitmap = new SKBitmap(1024, 768);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.CornflowerBlue);
        }

        var parameters = new ParameterList
        {
            ["rate"] = "2.0",
            ["file_format"] = "off",
            ["Mct"] = "on",
        };
        var sourceJpeg2000 = J2kImage.ToBytes(bitmap, parameters);
        var resized = ProfileImageEncoding.EncodeToJpeg2000(sourceJpeg2000);

        using var decoded = J2kImage.DecodeToImage<SKBitmap>(new MemoryStream(resized));
        Assert.Equal(512, decoded.Width);
        Assert.Equal(384, decoded.Height);
    }
}
