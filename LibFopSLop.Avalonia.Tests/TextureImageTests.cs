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

    [Fact]
    public void PrefixDecodeHonorsTheDimensionCap()
    {
        using var source = new SKBitmap(512, 512);
        using (var canvas = new SKCanvas(source))
        {
            canvas.Clear(SKColors.SteelBlue);
        }

        var encoded = J2kImage.ToBytes(source);
        var prefix = encoded[..Math.Min(64 * 1024, encoded.Length)];
        Assert.True(
            Jpeg2000Image.TryReadCodestreamInfo(prefix, out _, out _, out var levels),
            $"Prefix header parse failed (prefix {prefix.Length}, encoded {encoded.Length}).");

        var preview = TextureImageService.DecodeTextureToRgbaPrefix(prefix, 128);
        Assert.NotNull(preview);

        // The reduced decode limits the output dimensions, but CoreJ2K still allocates near-full-size
        // working buffers (measured 4.9 MB here versus 4.6 MB for a capped full decode), which is why
        // the service skips preview decodes for assets small enough to download whole.
        Assert.True(
            preview.Width <= 128,
            $"Preview decoded {preview.Width}px instead of <=128 (prefix {prefix.Length}, encoded {encoded.Length}, levels {levels}).");
    }

    [Fact]
    public void PrefixDecodeReturnsNullBelowTheCodestreamHeader()
    {
        using var source = new SKBitmap(64, 64);
        using (var canvas = new SKCanvas(source))
        {
            canvas.Clear(SKColors.SteelBlue);
        }

        var encoded = J2kImage.ToBytes(source);
        Assert.True(encoded.Length > 64);

        var decoded = TextureImageService.DecodeTextureToRgbaPrefix(encoded[..32]);
        Assert.Null(decoded);
    }

    [Fact]
    public void PrefixDecodeNeverThrowsAndFullDecodeIsExact()
    {
        using var source = new SKBitmap(128, 128);
        using (var canvas = new SKCanvas(source))
        {
            canvas.Clear(SKColors.SteelBlue);
        }

        var encoded = J2kImage.ToBytes(source);
        Assert.True(encoded.Length > 256);

        // CoreJ2K's own encoder does not guarantee a front-loaded progressive codestream, so a half
        // codestream may decode to a reduced image or be rejected as incomplete. The strict prefix API must
        // report the latter as null rather than retrying full size or throwing; the caller grows the prefix.
        var partial = TextureImageService.DecodeTextureToRgbaPrefix(encoded[..(encoded.Length / 2)]);
        if (partial is not null)
        {
            Assert.True(partial.Width > 0);
            Assert.True(partial.Height > 0);
            Assert.Equal(partial.Width * partial.Height * 4, partial.Rgba.Length);
        }

        var full = TextureImageService.DecodeTextureToRgbaPrefix(encoded);
        Assert.NotNull(full);
        Assert.Equal(128, full.Width);
        Assert.Equal(128, full.Height);
    }
}
