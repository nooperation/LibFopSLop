using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldAlphaCutoutTests
{
    private static byte[] Pixels(int size, Func<int, int, byte> alpha)
    {
        var rgba = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                rgba[(((y * size) + x) * 4) + 3] = alpha(x, y);
            }
        }

        return rgba;
    }

    // Leaves: a solid half, a clear half and two soft columns between them
    private static byte[] Leaf() => Pixels(16, static (x, _) => x < 7 ? (byte)255 : x < 9 ? (byte)128 : (byte)0);

    [Fact]
    public void ALeafIsNearlyAMaskThoughTheOfficialRuleSaysNo()
    {
        var texture = new WorldTextureAsset(Guid.NewGuid(), 16, 16, Leaf(), true);

        Assert.False(texture.IsAlphaMask);
        Assert.True(texture.IsNearlyAlphaMask);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(20)]
    public void APaneStaysSeeThrough(byte alpha)
    {
        Assert.False(new WorldTextureAsset(Guid.NewGuid(), 16, 16, Pixels(16, (_, _) => alpha), true).IsNearlyAlphaMask);
    }

    [Fact]
    public void AGradientStaysSeeThrough()
    {
        Assert.False(new WorldTextureAsset(Guid.NewGuid(), 16, 16, Pixels(16, static (x, _) => (byte)(x * 17)), true).IsNearlyAlphaMask);
    }

    [Theory]
    [InlineData(WorldTextureCompressionFamily.Bc)]
    [InlineData(WorldTextureCompressionFamily.Etc2)]
    public void TheBlocksSayTheSameAsThePixels(WorldTextureCompressionFamily family)
    {
        // Every level of alpha is well inside its part, as compression moves it a little
        var rgba = Pixels(16, static (x, y) => (((x / 4) + (y / 4)) % 3) switch { 0 => (byte)250, 1 => (byte)5, _ => (byte)128 });
        var compressed = WorldTextureCompressor.Compress(16, 16, rgba, hasAlpha: true, mipLevels: null, family)!;

        var fromPixels = WorldAlphaCutout.Measure(rgba)!.Value;
        var fromBlocks = WorldAlphaCutout.Measure(compressed.Format, compressed.Levels[0])!.Value;

        Assert.Equal(fromPixels, fromBlocks);
    }

    [Fact]
    public void TheVerdictOutlivesThePixels()
    {
        var texture = new WorldTextureAsset(Guid.NewGuid(), 16, 16, Leaf(), true);
        Assert.True(texture.IsNearlyAlphaMask);

        Assert.True((texture with { Rgba = [] }).IsNearlyAlphaMask);
    }
}
