using CoreJ2K;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol;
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

    [Fact]
    public void ReducedResolutionDecodeDiscardsLevelsForTheCap()
    {
        using var source = new SKBitmap(64, 64);
        using (var canvas = new SKCanvas(source))
        {
            canvas.Clear(SKColors.SteelBlue);
        }

        var encoded = J2kImage.ToBytes(source);
        Assert.NotEmpty(encoded);
        Assert.True(Jpeg2000Image.TryReadCodestreamInfo(encoded, out var width, out var height, out var levels));
        Assert.Equal(64, width);
        Assert.Equal(64, height);
        Assert.True(levels > 0);

        var full = TextureImageService.DecodeTextureToRgba(encoded);
        Assert.NotNull(full);
        Assert.Equal(64, full.Width);

        var half = TextureImageService.DecodeTextureToRgba(encoded, 32);
        Assert.NotNull(half);
        Assert.Equal(32, half.Width);
        Assert.Equal(32, half.Height);
    }
}
