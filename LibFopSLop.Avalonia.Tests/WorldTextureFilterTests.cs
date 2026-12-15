using System.Runtime.Intrinsics;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldTextureFilterTests
{
    [Theory]
    [InlineData(2, 2)]
    [InlineData(4, 4)]
    [InlineData(8, 8)]
    [InlineData(16, 8)]
    [InlineData(8, 16)]
    [InlineData(2, 16)]
    [InlineData(16, 2)]
    [InlineData(4, 1)]
    [InlineData(1, 8)]
    public void MipChainSimdMatchesScalar(int width, int height)
    {
        var random = new Random(width * 131 + height);
        var rgba = new byte[width * height * 4];
        random.NextBytes(rgba);

        var simd = WorldTextureAssetService.BuildMipLevels(width, height, rgba, useSimd: true);
        var scalar = WorldTextureAssetService.BuildMipLevels(width, height, rgba, useSimd: false);

        Assert.NotNull(simd);
        Assert.NotNull(scalar);
        Assert.Equal(scalar.Count, simd.Count);
        for (var level = 0; level < scalar.Count; level++)
        {
            Assert.Equal(scalar[level], simd[level]);
        }
    }

    [Fact]
    public void LargeMipChainSimdMatchesScalar()
    {
        const int size = 512;
        var random = new Random(77);
        var rgba = new byte[size * size * 4];
        random.NextBytes(rgba);

        var simd = WorldTextureAssetService.BuildMipLevels(size, size, rgba, useSimd: true);
        var scalar = WorldTextureAssetService.BuildMipLevels(size, size, rgba, useSimd: false);

        Assert.NotNull(simd);
        Assert.NotNull(scalar);
        Assert.Equal(scalar.Count, simd.Count);
        for (var level = 0; level < scalar.Count; level++)
        {
            Assert.Equal(scalar[level], simd[level]);
        }
    }

    [Fact]
    public void ParallelMipLevelMatchesScalar()
    {
        // 1024x2048 -> first level 1024x512 = 524,288 output pixels, exercising the row split.
        const int width = 1024;
        const int height = 2048;
        var random = new Random(91);
        var rgba = new byte[width * height * 4];
        random.NextBytes(rgba);

        var simd = WorldTextureAssetService.BuildMipLevels(width, height, rgba, useSimd: true);
        var scalar = WorldTextureAssetService.BuildMipLevels(width, height, rgba, useSimd: false);

        Assert.NotNull(simd);
        Assert.NotNull(scalar);
        Assert.Equal(scalar.Count, simd.Count);
        for (var level = 0; level < scalar.Count; level++)
        {
            Assert.Equal(scalar[level], simd[level]);
        }
    }

    [Fact]
    public void MipChainRejectsNonPowerOfTwoTextures()
    {
        Assert.Null(WorldTextureAssetService.BuildMipLevels(12, 12, new byte[12 * 12 * 4]));
        Assert.Null(WorldTextureAssetService.BuildMipLevels(1, 1, new byte[4]));
    }

    [Theory]
    [InlineData(32, 32, 16)]
    [InlineData(66, 34, 33)]
    [InlineData(150, 90, 64)]
    [InlineData(100, 75, 32)]
    [InlineData(63, 31, 20)]
    [InlineData(1024, 1024, 512)]
    [InlineData(2048, 1024, 1024)]
    [InlineData(1448, 1448, 1024)]
    public void DownsampleSimdMatchesScalar(int width, int height, int maximumDimension)
    {
        var random = new Random(width * 977 + height);
        var rgba = new byte[width * height * 4];
        random.NextBytes(rgba);
        var source = new TextureImageService.DecodedTexture(width, height, rgba, HasAlpha: true);

        var simd = WorldTextureAssetService.Downsample(source, maximumDimension, useSimd: true);
        var scalar = WorldTextureAssetService.Downsample(source, maximumDimension, useSimd: false);

        Assert.Equal(scalar.Width, simd.Width);
        Assert.Equal(scalar.Height, simd.Height);
        Assert.Equal(scalar.HasAlpha, simd.HasAlpha);
        if (Vector128.IsHardwareAccelerated)
        {
            Assert.Equal(scalar.Rgba, simd.Rgba);
        }
    }

    [Fact]
    public void DownsampleReturnsSourceWhenNoResizeIsNeeded()
    {
        var source = new TextureImageService.DecodedTexture(8, 8, new byte[8 * 8 * 4], HasAlpha: false);
        Assert.Same(source, WorldTextureAssetService.Downsample(source, 8));
        var mismatched = new TextureImageService.DecodedTexture(8, 8, new byte[4], HasAlpha: false);
        Assert.Same(mismatched, WorldTextureAssetService.Downsample(mismatched, 4));
    }
}
