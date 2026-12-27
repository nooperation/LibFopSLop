using LibFopSLop.Jpeg2000;

namespace LibFopSLop.Jpeg2000.Tests;

public sealed class EncoderTests
{
    public static TheoryData<int, int, int, int> Shapes => new()
    {
        { 1, 1, 1, 0 },
        { 3, 5, 3, 1 },
        { 8, 8, 4, 3 },
        { 64, 64, 3, 5 },
        { 65, 130, 3, 5 },
        { 127, 33, 1, 4 },
        { 256, 256, 4, 5 },
        { 200, 75, 3, 0 },
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void NoiseRoundTripsLosslessly(int width, int height, int components, int levels)
    {
        var random = new Random((width * 7919) + (height * 31) + components);
        var pixels = new byte[width * height * components];
        random.NextBytes(pixels);
        AssertRoundTrip(pixels, width, height, components, levels);
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void SmoothImageRoundTripsLosslessly(int width, int height, int components, int levels)
    {
        var pixels = new byte[width * height * components];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                for (var c = 0; c < components; c++)
                {
                    var value = 128 + (100 * Math.Sin((x * 0.11) + (c * 1.3)) * Math.Cos(y * 0.07));
                    pixels[(((y * width) + x) * components) + c] = (byte)Math.Clamp((int)value, 0, 255);
                }
            }
        }

        AssertRoundTrip(pixels, width, height, components, levels);
    }

    [Fact]
    public void ExtremeValuesRoundTrip()
    {
        // Alternating black/white checks and saturated colours stress the RCT range and the guard bits.
        const int size = 64;
        var pixels = new byte[size * size * 3];
        for (var i = 0; i < size * size; i++)
        {
            var x = i % size;
            var y = i / size;
            var on = ((x ^ y) & 1) != 0;
            pixels[(i * 3) + 0] = on ? (byte)255 : (byte)0;
            pixels[(i * 3) + 1] = on ? (byte)0 : (byte)255;
            pixels[(i * 3) + 2] = on ? (byte)255 : (byte)0;
        }

        AssertRoundTrip(pixels, size, size, 3, 5);
    }

    [Fact]
    public void ConstantImageRoundTrips()
    {
        var pixels = new byte[32 * 32 * 3];
        pixels.AsSpan().Fill(77);
        AssertRoundTrip(pixels, 32, 32, 3, 4);
        pixels.AsSpan().Fill(128); // all-zero coefficients after the DC shift
        AssertRoundTrip(pixels, 32, 32, 3, 4);
    }

    [Fact]
    public void HeaderDescribesTheImage()
    {
        var pixels = new byte[40 * 24 * 4];
        new Random(3).NextBytes(pixels);
        var bytes = Jpeg2000Encoder.EncodeLossless(pixels, 40, 24, 4);
        Assert.True(Jpeg2000Decoder.TryReadInfo(bytes, out var info));
        Assert.Equal(40, info.Width);
        Assert.Equal(24, info.Height);
        Assert.Equal(4, info.Components);
        Assert.Equal(1, info.Layers);
        Assert.Equal(new byte[] { 0xFF, 0x4F }, bytes[..2]);
        Assert.Equal(new byte[] { 0xFF, 0xD9 }, bytes[^2..]);
    }

    [Fact]
    public void RgbaDecodeMatchesInput()
    {
        const int width = 48;
        const int height = 20;
        var pixels = new byte[width * height * 4];
        new Random(11).NextBytes(pixels);
        var image = Jpeg2000Decoder.DecodeRgba(Jpeg2000Encoder.EncodeLossless(pixels, width, height, 4));
        Assert.True(image.HasAlpha);
        Assert.Equal(pixels, image.Rgba.AsSpan(0, pixels.Length).ToArray());
    }

    [Fact]
    public void ReducedResolutionDecodes()
    {
        var pixels = new byte[128 * 128 * 3];
        new Random(5).NextBytes(pixels);
        var bytes = Jpeg2000Encoder.EncodeLossless(pixels, 128, 128, 3);
        var reduced = Jpeg2000Decoder.DecodeRgba(bytes, reduce: 2);
        Assert.Equal(32, reduced.Width);
        Assert.Equal(32, reduced.Height);
    }

    /// <summary>A picture with soft, sharp and noisy parts.</summary>
    private static byte[] Photo(int width, int height, int components)
    {
        var random = new Random(9);
        var pixels = new byte[width * height * components];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var value = 128 + (70 * Math.Sin(x * 0.05) * Math.Cos(y * 0.03)) + ((x / 23 + (y / 17)) % 2 * 30) + (x > width / 2 ? random.Next(-12, 12) : 0);
                for (var c = 0; c < components; c++)
                {
                    pixels[(((y * width) + x) * components) + c] = (byte)Math.Clamp(value + (c * 9), 0, 255);
                }
            }
        }

        return pixels;
    }

    private static double SignalToNoise(byte[] expected, byte[] actual)
    {
        var sum = 0.0;
        for (var index = 0; index < expected.Length; index++)
        {
            sum += (expected[index] - actual[index]) * (double)(expected[index] - actual[index]);
        }

        return sum == 0 ? double.PositiveInfinity : 10 * Math.Log10(255 * 255 / (sum / expected.Length));
    }

    [Theory]
    [InlineData(256, 256, 4, 34)]
    [InlineData(512, 256, 4, 34)]
    [InlineData(300, 77, 4, 30)]
    [InlineData(5, 3, 4, 5)]
    public void LossyKeepsToItsSizeAndLooksAlike(int width, int height, int components, double atLeast)
    {
        var pixels = Photo(width, height, components);
        var bytes = Jpeg2000Encoder.Encode(pixels, width, height, components);
        Assert.InRange(bytes.Length, 1, (width * height * components / 8) + 300);
        var image = Jpeg2000Decoder.DecodeRgba(bytes);
        Assert.Equal((width, height), (image.Width, image.Height));
        Assert.True(SignalToNoise(pixels, image.Rgba.AsSpan(0, pixels.Length).ToArray()) >= atLeast);
    }

    [Fact]
    public void LossyWithMoreRoomIsBetterAndAFlatPictureIsFine()
    {
        var pixels = Photo(256, 256, 4);
        double At(float ratio) => SignalToNoise(pixels, Jpeg2000Decoder.DecodeRgba(Jpeg2000Encoder.Encode(pixels, 256, 256, 4, ratio)).Rgba.AsSpan(0, pixels.Length).ToArray());
        Assert.True(At(4) > At(8));
        Assert.True(At(8) > At(32));
        foreach (var level in new byte[] { 0, 77, 128, 255 })
        {
            var flat = new byte[64 * 64 * 4];
            Array.Fill(flat, level);
            Assert.All(Jpeg2000Decoder.DecodeRgba(Jpeg2000Encoder.Encode(flat, 64, 64, 4)).Rgba.AsSpan(0, flat.Length).ToArray(), value => Assert.InRange(value, level - 1, level + 1));
        }
    }

    [Fact]
    public void TheStartOfALossyPictureIsAlreadyAPicture()
    {
        var bytes = Jpeg2000Encoder.Encode(Photo(512, 512, 4), 512, 512, 4);
        Assert.True(Jpeg2000Decoder.TryReadInfo(bytes, out var info));
        Assert.Equal(4, info.Layers);
        var whole = Jpeg2000Decoder.DecodeRgba(bytes, reduce: 2);
        var start = Jpeg2000Decoder.DecodeRgba(bytes[..(bytes.Length / 2)], reduce: 2);
        Assert.Equal((128, 128), (start.Width, start.Height));
        Assert.True(SignalToNoise(whole.Rgba, start.Rgba) > 30);
    }

    [ReferenceDecoderFact]
    public void OfficialDecoderAgrees()
    {
        const string tool = ReferenceDecoderFactAttribute.Tool;
        const int width = 97;
        const int height = 61;
        var pixels = new byte[width * height * 3];
        new Random(17).NextBytes(pixels);
        var directory = Path.Combine(Path.GetTempPath(), "lfsl-j2k-encoder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var input = Path.Combine(directory, "in.j2k");
            var output = Path.Combine(directory, "out.pgx");
            File.WriteAllBytes(input, Jpeg2000Encoder.EncodeLossless(pixels, width, height, 3));
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tool, $"-i \"{input}\" -o \"{output}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            process.StandardOutput.ReadToEnd();
            var errors = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, errors);
            for (var component = 0; component < 3; component++)
            {
                var file = File.ReadAllBytes(Path.Combine(directory, $"out_{component}.pgx"));
                var data = file.AsSpan(file.Length - (width * height));
                for (var i = 0; i < width * height; i++)
                {
                    Assert.Equal(pixels[(i * 3) + component], data[i]);
                }
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void AssertRoundTrip(byte[] pixels, int width, int height, int components, int levels)
    {
        var bytes = Jpeg2000Encoder.EncodeLossless(pixels, width, height, components, levels);
        var decoded = Jpeg2000Decoder.DecodeComponents(bytes, 0, 0, out var widths, out var heights, out _, out _);
        Assert.Equal(components, decoded.Length);
        for (var c = 0; c < components; c++)
        {
            Assert.Equal(width, widths[c]);
            Assert.Equal(height, heights[c]);
            for (var i = 0; i < width * height; i++)
            {
                var expected = pixels[(i * components) + c];
                if (decoded[c][i] != expected)
                {
                    Assert.Fail($"component {c} sample {i} ({i % width},{i / width}): expected {expected}, got {decoded[c][i]}");
                }
            }
        }
    }
}
