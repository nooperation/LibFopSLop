using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Tests;

[Collection(TextureCompressionSupportCollection.Name)]
public sealed class TextureImageTests
{
    [Fact]
    public void RefusalsAreRecognisedFromBothExceptionTypes()
    {
        Assert.True(WorldTextureAssetService.IsRefusal(new System.Net.Http.HttpRequestException("x", null, System.Net.HttpStatusCode.Forbidden)));
        Assert.True(WorldTextureAssetService.IsRefusal(new System.Net.Http.HttpRequestException("x", null, System.Net.HttpStatusCode.NotFound)));
        Assert.False(WorldTextureAssetService.IsRefusal(new System.Net.Http.HttpRequestException("x", null, System.Net.HttpStatusCode.ServiceUnavailable)));
        Assert.False(WorldTextureAssetService.IsRefusal(new System.Net.Http.HttpRequestException("network down")));
        Assert.False(WorldTextureAssetService.IsRefusal(new InvalidOperationException()));
    }

    [Fact]
    public void DecodeBufferRentsAreAlwaysTheExactLength()
    {
        // ArrayPool.Create pools fall back to a larger bucket when the requested one is empty; the decoder
        // rejects any array that is not exactly width * height * 4 bytes.
        TextureImageService.ReturnDecodeBuffer(new byte[1 << 20]);
        TextureImageService.ReturnDecodeBuffer(new byte[1 << 21]);
        for (var attempt = 0; attempt < 8; attempt++)
        {
            Assert.Equal(1 << 19, TextureImageService.RentDecodeBuffer(1 << 19).Length);
        }

        Assert.Equal(12345, TextureImageService.RentDecodeBuffer(12345).Length);
    }

    [Fact]
    public void WithoutAViewDecodeBuffersAreNotKept()
    {
        try
        {
            // Starts from an empty pool, whatever other tests left in it. The pool takes back only what it handed out.
            TextureImageService.KeepsDecodeBuffers = false;
            TextureImageService.KeepsDecodeBuffers = true;
            var kept = TextureImageService.RentDecodeBuffer(1 << 14);
            TextureImageService.ReturnDecodeBuffer(kept);
            Assert.Same(kept, TextureImageService.RentDecodeBuffer(1 << 14));

            // Text only: what the pool holds goes, and nothing new is put into it
            TextureImageService.ReturnDecodeBuffer(kept);
            TextureImageService.KeepsDecodeBuffers = false;
            Assert.NotSame(kept, TextureImageService.RentDecodeBuffer(1 << 14));
            TextureImageService.ReturnDecodeBuffer(kept);

            TextureImageService.KeepsDecodeBuffers = true;
            Assert.NotSame(kept, TextureImageService.RentDecodeBuffer(1 << 14));
        }
        finally
        {
            TextureImageService.KeepsDecodeBuffers = true;
        }
    }

    [Fact]
    public void DecodeBuffersGoWhenDecodingHasStopped()
    {
        var kept = TextureImageService.RentDecodeBuffer(1 << 14);
        TextureImageService.ReturnDecodeBuffer(kept);

        // Still decoding: nothing is given up
        Assert.False(TextureImageService.TrimDecodeBuffersIfIdle(60_000));
        Assert.True(TextureImageService.TrimDecodeBuffersIfIdle(0));
        Assert.NotSame(kept, TextureImageService.RentDecodeBuffer(1 << 14));

        // An empty pool is not replaced again
        Assert.True(TextureImageService.TrimDecodeBuffersIfIdle(0));
        Assert.False(TextureImageService.TrimDecodeBuffersIfIdle(0));
    }

    [Fact]
    public async Task UploadOnlyDecodesMatchPixelDecodesAndReuseTheirBuffers()
    {
        var previous = LibFopSLop.Avalonia.World.WorldTextureCompressionSupport.BcAvailable;
        LibFopSLop.Avalonia.World.WorldTextureCompressionSupport.BcAvailable = true;
        try
        {
            var service = new WorldTextureAssetService();
            using var first = Pattern(64, seed: 1);
            using var second = Pattern(64, seed: 2);
            var firstBytes = TestJpeg2000.Encode(first, includeAlpha: true);
            var secondBytes = TestJpeg2000.Encode(second, includeAlpha: true);

            var withPixels = await service.DecodeForTestAsync(firstBytes, 1024, pixelsRequired: true);
            var uploadOnly = await service.DecodeForTestAsync(firstBytes, 1024, pixelsRequired: false);
            Assert.NotNull(withPixels);
            Assert.NotNull(uploadOnly);
            Assert.Equal(64 * 64 * 4, withPixels.Rgba.Length);
            Assert.Empty(uploadOnly.Rgba);
            Assert.Null(uploadOnly.MipLevels);
            Assert.Equal(withPixels.HasAlpha, uploadOnly.HasAlpha);
            Assert.True(uploadOnly.HasAlpha);
            Assert.Equal(withPixels.IsAlphaMask, uploadOnly.IsAlphaMask);
            Assert.Equal(withPixels.PickAlphaMaskOrBuild(), uploadOnly.PickAlphaMask);
            var levels = uploadOnly.Compressed!.Levels.Select(level => level.ToArray()).ToArray();
            Assert.Equal(withPixels.Compressed!.Levels, levels);

            // The next upload-only decode reuses the returned buffer; the first result must not change.
            var next = await service.DecodeForTestAsync(secondBytes, 1024, pixelsRequired: false);
            Assert.NotNull(next);
            Assert.Equal(levels, uploadOnly.Compressed.Levels);
            Assert.Equal(withPixels.PickAlphaMaskOrBuild(), uploadOnly.PickAlphaMask);
        }
        finally
        {
            LibFopSLop.Avalonia.World.WorldTextureCompressionSupport.BcAvailable = previous;
        }

        static SKBitmap Pattern(int size, int seed)
        {
            var bitmap = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            var random = new Random(seed);
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    bitmap.SetPixel(x, y, new SKColor((byte)random.Next(256), (byte)(x * 4), (byte)(y * 4), (byte)((x / 8 + y / 8) % 2 == 0 ? 255 : 0)));
                }
            }

            return bitmap;
        }
    }

    [Fact]
    public void DecodesJpeg2000ToPng()
    {
        using var source = new SKBitmap(8, 8);
        using (var canvas = new SKCanvas(source))
        {
            canvas.Clear(SKColors.SteelBlue);
        }

        var encoded = TestJpeg2000.Encode(source);
        Assert.NotEmpty(encoded);

        var png = TextureImageService.DecodeTextureToPng(encoded);
        Assert.NotNull(png);
        Assert.NotEmpty(png);

        using var decoded = SKBitmap.Decode(png);
        Assert.NotNull(decoded);
        Assert.Equal(8, decoded.Width);
        Assert.Equal(8, decoded.Height);
        var pixel = decoded.GetPixel(0, 0);
        Assert.True(pixel.Alpha >= 254, $"Diagnostic PNG alpha was {pixel.Alpha} for an opaque source.");
    }

    [Fact]
    public void OpaqueJpeg2000DecodesWithOpaqueAlpha()
    {
        using var source = new SKBitmap(8, 8);
        using (var canvas = new SKCanvas(source))
        {
            canvas.Clear(SKColors.SteelBlue);
        }

        var encoded = TestJpeg2000.Encode(source);
        var decoded = TextureImageService.DecodeTextureToRgba(encoded);
        Assert.NotNull(decoded);
        Assert.False(decoded.HasAlpha, "An opaque codestream must not report an alpha channel.");
        for (var texel = 0; texel < decoded.Width * decoded.Height; texel++)
        {
            Assert.True(decoded.Rgba[(texel * 4) + 3] >= 254);
        }

        // The color channels must survive as well: an InstallPixels conversion experiment in
        // 2026-12-13 returned a correctly-sized all-zero bitmap for real codestreams while still
        // reporting success, so alpha-only assertions missed it.
        Assert.InRange(decoded.Rgba[0], 66, 74);   // SteelBlue R = 70
        Assert.InRange(decoded.Rgba[1], 126, 134); // G = 130
        Assert.InRange(decoded.Rgba[2], 176, 184); // B = 180
    }

    [Fact]
    public void ReducedResolutionDecodeDiscardsLevelsForTheCap()
    {
        using var source = new SKBitmap(64, 64);
        using (var canvas = new SKCanvas(source))
        {
            canvas.Clear(SKColors.SteelBlue);
        }

        var encoded = TestJpeg2000.Encode(source);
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

        var encoded = TestJpeg2000.Encode(source);
        var prefix = encoded[..Math.Min(64 * 1024, encoded.Length)];
        Assert.True(
            Jpeg2000Image.TryReadCodestreamInfo(prefix, out _, out _, out var levels),
            $"Prefix header parse failed (prefix {prefix.Length}, encoded {encoded.Length}).");

        var preview = TextureImageService.DecodeTextureToRgbaPrefix(prefix, 128);
        Assert.NotNull(preview);

        // The reduced decode limits the output dimensions.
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

        var encoded = TestJpeg2000.Encode(source);
        Assert.True(encoded.Length > 64);

        var decoded = TextureImageService.DecodeTextureToRgbaPrefix(encoded[..32]);
        Assert.Null(decoded);
    }

    [Fact]
    public void PrefixDecodeNeverThrowsAndFullDecodeIsExact()
    {
        // Noise, so the lossless codestream is large enough to cut in half meaningfully.
        using var source = new SKBitmap(128, 128);
        var random = new Random(7);
        for (var y = 0; y < source.Height; y++)
        {
            for (var x = 0; x < source.Width; x++)
            {
                source.SetPixel(x, y, new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
            }
        }

        var encoded = TestJpeg2000.Encode(source);
        Assert.True(encoded.Length > 256);

        // A single-layer LRCP codestream is not front-loaded at full quality, so a half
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
