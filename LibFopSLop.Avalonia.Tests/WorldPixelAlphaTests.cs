using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldPixelAlphaTests
{
    private static byte[] AlphaImage(int width, int height, Func<int, int, int> alpha)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                rgba[(((y * width) + x) * 4) + 3] = (byte)alpha(x, y);
            }
        }

        return rgba;
    }

    [Theory]
    // Coherent cut-outs: 1-bit masks.
    [InlineData("halves", true)]
    [InlineData("blocks", true)]
    [InlineData("opaque", true)]
    [InlineData("clear", true)]
    // Soft or one-sided alpha is an intentional blend effect.
    [InlineData("ramp", false)]
    [InlineData("half", false)]
    [InlineData("faint", false)]
    // Single-pixel 0/255 alternation box-filters to mid-range and would alias as a mask.
    [InlineData("pixelChecker", false)]
    public void AlphaMaskAnalysisFollowsTheOfficialHistogramRules(string pattern, bool expected)
    {
        Func<int, int, int> alpha = pattern switch
        {
            "halves" => (x, _) => x < 8 ? 0 : 255,
            "blocks" => (x, y) => ((x / 4) + (y / 4)) % 2 == 0 ? 0 : 255,
            "opaque" => (_, _) => 255,
            "clear" => (_, _) => 0,
            "ramp" => (x, _) => x * 16,
            "half" => (_, _) => 128,
            "faint" => (_, _) => 20,
            "pixelChecker" => (x, y) => (x + y) % 2 == 0 ? 0 : 255,
            _ => throw new ArgumentOutOfRangeException(nameof(pattern)),
        };

        Assert.Equal(expected, WorldPixelAlpha.IsAlphaMask(AlphaImage(16, 16, alpha), 16, 16));
    }

    [Fact]
    public void AlphaMaskAnalysisHandlesOddSizesAndShortBuffers()
    {
        Assert.True(WorldPixelAlpha.IsAlphaMask(AlphaImage(3, 5, (x, _) => x == 0 ? 0 : 255), 3, 5));
        Assert.False(WorldPixelAlpha.IsAlphaMask(AlphaImage(3, 5, (x, _) => x * 60), 3, 5));
        Assert.False(WorldPixelAlpha.IsAlphaMask(new byte[8], 2, 2));
        Assert.False(WorldPixelAlpha.IsAlphaMask([], 0, 0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(35)]
    [InlineData(4099)]
    public void AlphaScanMatchesStridedByteLoopForEveryLowAlphaPosition(int length)
    {
        var random = new Random(length);
        var rgba = new byte[length];
        random.NextBytes(rgba);
        for (var index = 3; index < length; index += 4)
        {
            rgba[index] = (byte)(254 + random.Next(2));
        }

        foreach (var threshold in new byte[] { 0, 1, 254, 255 })
        {
            Assert.Equal(WorldPixelAlpha.HasAlphaBelowScalar(rgba, threshold), WorldPixelAlpha.HasAlphaBelow(rgba, threshold));
        }

        // A single translucent pixel anywhere (including the vector tail) is found; RGB bytes never count.
        for (var position = 0; position < Math.Min(length, 600); position++)
        {
            var copy = (byte[])rgba.Clone();
            var saved = copy[position];
            copy[position] = 10;
            var expected = WorldPixelAlpha.HasAlphaBelowScalar(copy, 254);
            Assert.Equal(expected, WorldPixelAlpha.HasAlphaBelow(copy, 254));
            Assert.Equal(position % 4 == 3, expected);
            copy[position] = saved;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(64)]
    [InlineData(1027)]
    public void AlphaFillsTouchOnlyAlphaBytes(int length)
    {
        var random = new Random(length);
        var bytes = new byte[length];
        random.NextBytes(bytes);
        var expected = (byte[])bytes.Clone();
        for (var index = 3; index < expected.Length; index += 4)
        {
            expected[index] = 77;
        }

        WorldPixelAlpha.FillAlpha(bytes.AsSpan(), (byte)77);
        Assert.Equal(expected, bytes);

        var floats = new float[length];
        for (var index = 0; index < floats.Length; index++)
        {
            floats[index] = random.NextSingle();
        }

        var expectedFloats = (float[])floats.Clone();
        for (var index = 3; index < expectedFloats.Length; index += 4)
        {
            expectedFloats[index] = 0.25f;
        }

        WorldPixelAlpha.FillAlpha(floats.AsSpan(), 0.25f);
        Assert.Equal(expectedFloats, floats);
    }
}
