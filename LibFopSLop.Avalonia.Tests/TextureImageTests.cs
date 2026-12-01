using CoreJ2K;
using LibFopSLop.Avalonia.Services;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Tests;

public sealed class TextureImageTests
{
    [Fact]
    public void DecodesJpeg2000ToPng()
    {
        using var source = new SKBitmap(8, 8);
        using (var canvas = new SKCanvas(source))
        {
            canvas.Clear(SKColors.SteelBlue);
        }

        var encoded = J2kImage.ToBytes(source);
        Assert.NotEmpty(encoded);

        var png = TextureImageService.DecodeTextureToPng(encoded);
        Assert.NotNull(png);
        Assert.NotEmpty(png);

        using var decoded = SKBitmap.Decode(png);
        Assert.NotNull(decoded);
        Assert.Equal(8, decoded.Width);
        Assert.Equal(8, decoded.Height);
    }
}
