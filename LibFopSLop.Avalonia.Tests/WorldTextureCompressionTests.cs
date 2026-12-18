using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldTextureCompressionTests
{
    [Fact]
    public void Bc1BlockKeepsColorsClose()
    {
        const int size = 4;
        var rgba = new byte[size * size * 4];
        for (var pixel = 0; pixel < size * size; pixel++)
        {
            var offset = pixel * 4;
            rgba[offset] = (byte)(40 + pixel * 10);
            rgba[offset + 1] = (byte)(160 - pixel * 5);
            rgba[offset + 2] = (byte)(90 + pixel * 3);
            rgba[offset + 3] = 255;
        }

        var compressed = WorldTextureCompressor.Compress(size, size, rgba, hasAlpha: false, mipLevels: null);

        Assert.NotNull(compressed);
        Assert.Equal(WorldTextureCompression.Bc1, compressed.Format);
        Assert.Single(compressed.Levels);
        Assert.Equal(8, compressed.Levels[0].Length);

        var colors = DecodeBc1(compressed.Levels[0]);
        for (var pixel = 0; pixel < size * size; pixel++)
        {
            Assert.InRange(Math.Abs(colors[pixel * 3] - rgba[pixel * 4]), 0, 24);
            Assert.InRange(Math.Abs(colors[pixel * 3 + 1] - rgba[pixel * 4 + 1]), 0, 24);
            Assert.InRange(Math.Abs(colors[pixel * 3 + 2] - rgba[pixel * 4 + 2]), 0, 24);
        }
    }

    [Fact]
    public void Bc3BlockPreservesAlpha()
    {
        const int size = 4;
        var rgba = new byte[size * size * 4];
        for (var pixel = 0; pixel < size * size; pixel++)
        {
            var offset = pixel * 4;
            rgba[offset] = 120;
            rgba[offset + 1] = 80;
            rgba[offset + 2] = 200;
            rgba[offset + 3] = (byte)(pixel * 16);
        }

        var compressed = WorldTextureCompressor.Compress(size, size, rgba, hasAlpha: true, mipLevels: null);

        Assert.NotNull(compressed);
        Assert.Equal(WorldTextureCompression.Bc3, compressed.Format);
        Assert.Equal(16, compressed.Levels[0].Length);

        var alpha = DecodeBc3Alpha(compressed.Levels[0]);
        for (var pixel = 0; pixel < size * size; pixel++)
        {
            Assert.InRange(Math.Abs(alpha[pixel] - rgba[pixel * 4 + 3]), 0, 20);
        }
    }

    [Fact]
    public void CompressionIncludesTheWholeMipChain()
    {
        const int size = 8;
        var rgba = new byte[size * size * 4];
        rgba.AsSpan().Fill(200);
        var levelOne = new byte[4 * 4 * 4];
        levelOne.AsSpan().Fill(100);
        var levelTwo = new byte[2 * 2 * 4];
        levelTwo.AsSpan().Fill(50);

        var compressed = WorldTextureCompressor.Compress(
            size,
            size,
            rgba,
            hasAlpha: false,
            mipLevels: [levelOne, levelTwo]);

        Assert.NotNull(compressed);
        Assert.Equal(3, compressed.LevelCount);
        // 8x8 is four 4x4 blocks at 8 bytes, 4x4 is one, 2x2 is one.
        Assert.Equal(new[] { 32, 8, 8 }, compressed.Levels.Select(level => level.Length));
        Assert.Equal(48, compressed.ByteCount);
    }

    [Theory]
    [InlineData(256, 256, false)]
    [InlineData(512, 128, true)]
    [InlineData(4, 64, true)]
    [InlineData(48, 48, false)]
    public void FusedMipChainMatchesSeparateMipsThenCompression(int width, int height, bool hasAlpha)
    {
        var rgba = new byte[width * height * 4];
        new Random(width * 31 + height).NextBytes(rgba);
        var format = WorldTextureCompressor.SelectFormat(hasAlpha, WorldTextureCompressionFamily.Bc);

        var separate = WorldTextureCompressor.Compress(
            width,
            height,
            rgba,
            hasAlpha,
            WorldTextureAssetService.BuildMipLevels(width, height, rgba));
        var fused = WorldTextureAssetService.CompressWithMipChain(width, height, rgba, format);

        Assert.NotNull(separate);
        Assert.Equal(separate.Format, fused.Format);
        Assert.Equal(separate.LevelCount, fused.LevelCount);
        for (var level = 0; level < separate.LevelCount; level++)
        {
            Assert.Equal(separate.Levels[level], fused.Levels[level]);
        }
    }

    [Fact]
    public void ResolutionCapKeepsOnlyTheFittingMipSuffix()
    {
        var compressed = new WorldCompressedTexture(WorldTextureCompression.Bc3, 1024, 256,
            [new byte[262144], new byte[65536], new byte[16384], new byte[4096]]);

        Assert.Equal(0, compressed.SelectFirstLevel(1024));
        Assert.Equal(2, compressed.SelectFirstLevel(256));
        Assert.Equal(20480, compressed.GetByteCount(compressed.SelectFirstLevel(256)));
        Assert.Equal(3, compressed.SelectFirstLevel(64)); // A partial chain can only discard up to its last mip.
        Assert.Equal(4096, compressed.GetByteCount(compressed.SelectFirstLevel(64)));
    }

    [Fact]
    public void CompressionRejectsMismatchedPixelBuffers()
    {
        Assert.Null(WorldTextureCompressor.Compress(4, 4, new byte[4 * 4 * 2], hasAlpha: false, mipLevels: null));
        Assert.Null(WorldTextureCompressor.Compress(0, 4, [], hasAlpha: false, mipLevels: null));
    }

    [Theory]
    [InlineData(1, 1, false)]
    [InlineData(1, 1, true)]
    [InlineData(3, 3, true)]
    [InlineData(4, 4, false)]
    [InlineData(4, 4, true)]
    [InlineData(7, 5, false)]
    [InlineData(7, 5, true)]
    [InlineData(16, 16, false)]
    [InlineData(16, 16, true)]
    [InlineData(37, 19, true)]
    [InlineData(64, 64, false)]
    [InlineData(64, 64, true)]
    public void SimdCompressionMatchesScalarOutput(int width, int height, bool hasAlpha)
    {
        var random = new Random(width * 1009 + height * 31 + (hasAlpha ? 7 : 0));
        var rgba = new byte[width * height * 4];
        random.NextBytes(rgba);

        var simd = WorldTextureCompressor.Compress(width, height, rgba, hasAlpha, mipLevels: null);
        var scalar = WorldTextureCompressor.CompressScalar(width, height, rgba, hasAlpha, mipLevels: null);

        Assert.NotNull(simd);
        Assert.NotNull(scalar);
        Assert.Equal(scalar.Format, simd.Format);
        Assert.Equal(scalar.LevelCount, simd.LevelCount);
        for (var level = 0; level < scalar.LevelCount; level++)
        {
            Assert.Equal(scalar.Levels[level], simd.Levels[level]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpaqueWhiteDetectionMatchesTheDecodedTexels(bool hasAlpha)
    {
        const int size = 32;
        var white = Enumerable.Repeat((byte)255, size * size * 4).ToArray();
        var compressed = WorldTextureCompressor.Compress(size, size, white, hasAlpha, mipLevels: null)!;
        for (var level = 0; level < compressed.LevelCount; level++)
        {
            Assert.True(WorldTextureCompressor.IsOpaqueWhite(compressed, level, 256 * 256));
        }

        // One slightly grey texel, or one texel of alpha 254, is no longer white.
        var grey = (byte[])white.Clone();
        grey[(5 * size + 9) * 4 + 1] = 200;
        Assert.False(WorldTextureCompressor.IsOpaqueWhite(WorldTextureCompressor.Compress(size, size, grey, hasAlpha, mipLevels: null)!, 0, 256 * 256));
        if (hasAlpha)
        {
            var translucent = (byte[])white.Clone();
            translucent[(17 * size + 3) * 4 + 3] = 254;
            Assert.False(WorldTextureCompressor.IsOpaqueWhite(WorldTextureCompressor.Compress(size, size, translucent, hasAlpha, mipLevels: null)!, 0, 256 * 256));
        }

        // Over the pixel limit, or after the payload is released, the check declines.
        Assert.False(WorldTextureCompressor.IsOpaqueWhite(compressed, 0, (size * size) - 1));
        Assert.False(WorldTextureCompressor.IsOpaqueWhite(compressed, compressed.LevelCount, 256 * 256));
    }

    [Fact]
    public void OpaqueWhiteDetectionRejectsTheTransparentBc1Entry()
    {
        // Three-colour mode (color0 <= color1) with both endpoints white: entries 0-2 are white, entry 3 is transparent.
        byte[] whiteBlock = [0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00];
        byte[] transparentTexel = [0xFF, 0xFF, 0xFF, 0xFF, 0x03, 0x00, 0x00, 0x00];
        Assert.True(WorldTextureCompressor.IsOpaqueWhite(new WorldCompressedTexture(WorldTextureCompression.Bc1, 4, 4, [whiteBlock]), 0, 16));
        Assert.False(WorldTextureCompressor.IsOpaqueWhite(new WorldCompressedTexture(WorldTextureCompression.Bc1, 4, 4, [transparentTexel]), 0, 16));
    }

    [Fact]
    public void SimdCompressionMatchesScalarOnFlatAndGradientBlocks()
    {
        const int size = 32;
        var rgba = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var offset = (y * size + x) * 4;
                rgba[offset] = (byte)(x * 8);
                rgba[offset + 1] = (byte)(y * 8);
                rgba[offset + 2] = (byte)((x + y) * 4);
                rgba[offset + 3] = x < 16 ? (byte)0 : (byte)(y < 16 ? 255 : 128);
            }
        }

        foreach (var hasAlpha in new[] { false, true })
        {
            var simd = WorldTextureCompressor.Compress(size, size, rgba, hasAlpha, mipLevels: null);
            var scalar = WorldTextureCompressor.CompressScalar(size, size, rgba, hasAlpha, mipLevels: null);
            Assert.NotNull(simd);
            Assert.NotNull(scalar);
            Assert.Equal(scalar.Levels[0], simd.Levels[0]);
        }
    }

    [Fact]
    public void ParallelLargeLevelCompressionMatchesScalarOutput()
    {
        const int width = 517;
        const int height = 513;
        var random = new Random(4242);
        var rgba = new byte[width * height * 4];
        random.NextBytes(rgba);
        for (var offset = 3; offset < rgba.Length; offset += 4)
        {
            rgba[offset] = (byte)(offset / 4 % 256);
        }

        var simd = WorldTextureCompressor.Compress(width, height, rgba, hasAlpha: true, mipLevels: null);
        var scalar = WorldTextureCompressor.CompressScalar(width, height, rgba, hasAlpha: true, mipLevels: null);

        Assert.NotNull(simd);
        Assert.NotNull(scalar);
        Assert.Equal(scalar.Levels[0], simd.Levels[0]);
    }

    private static int[] DecodeBc1(byte[] block)
    {
        var color0 = (ushort)(block[0] | (block[1] << 8));
        var color1 = (ushort)(block[2] | (block[3] << 8));
        var indices = block[4] | (block[5] << 8) | (block[6] << 16) | (block[7] << 24);
        Span<int> palette = stackalloc int[16];
        Decode565(color0, palette, 0);
        Decode565(color1, palette, 4);
        for (var channel = 0; channel < 3; channel++)
        {
            palette[8 + channel] = (2 * palette[channel] + palette[4 + channel] + 1) / 3;
            palette[12 + channel] = (palette[channel] + 2 * palette[4 + channel] + 1) / 3;
        }

        var colors = new int[16 * 3];
        for (var pixel = 0; pixel < 16; pixel++)
        {
            var entry = (indices >> (pixel * 2)) & 0x3;
            colors[pixel * 3] = palette[entry * 4];
            colors[pixel * 3 + 1] = palette[entry * 4 + 1];
            colors[pixel * 3 + 2] = palette[entry * 4 + 2];
        }

        return colors;
    }

    private static int[] DecodeBc3Alpha(byte[] block)
    {
        int alpha0 = block[0];
        int alpha1 = block[1];
        ulong indices = 0;
        for (var index = 0; index < 6; index++)
        {
            indices |= (ulong)block[2 + index] << (index * 8);
        }

        Span<int> palette = stackalloc int[8];
        palette[0] = alpha0;
        palette[1] = alpha1;
        if (alpha0 > alpha1)
        {
            for (var entry = 2; entry < 8; entry++)
            {
                palette[entry] = ((8 - entry) * alpha0 + (entry - 1) * alpha1 + 3) / 7;
            }
        }
        else
        {
            for (var entry = 2; entry < 6; entry++)
            {
                palette[entry] = ((6 - entry) * alpha0 + (entry - 1) * alpha1 + 2) / 5;
            }
            palette[6] = 0;
            palette[7] = 255;
        }

        var alpha = new int[16];
        for (var pixel = 0; pixel < 16; pixel++)
        {
            alpha[pixel] = palette[(int)((indices >> (pixel * 3)) & 0x7)];
        }

        return alpha;
    }

    private static void Decode565(ushort color, Span<int> destination, int offset)
    {
        var red = (color >> 11) & 0x1F;
        var green = (color >> 5) & 0x3F;
        var blue = color & 0x1F;
        destination[offset] = (red << 3) | (red >> 2);
        destination[offset + 1] = (green << 2) | (green >> 4);
        destination[offset + 2] = (blue << 3) | (blue >> 2);
    }
}
