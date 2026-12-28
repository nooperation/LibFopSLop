using LibFopSLop.Jpeg2000;

namespace LibFopSLop.Jpeg2000.Tests;

/// <summary>Corrupted and truncated input must only ever produce an image or a Jpeg2000Exception.</summary>
public sealed class RobustnessTests
{
    private static readonly string DataDir = Path.Combine(AppContext.BaseDirectory, "TestData");

    public static TheoryData<string> Files()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(DataDir, "*.j2k").Order())
        {
            data.Add(Path.GetFileName(file));
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void SurvivesTruncationAtEveryRegion(string file)
    {
        var bytes = File.ReadAllBytes(Path.Combine(DataDir, file));
        var step = Math.Max(1, bytes.Length / 97);
        for (var length = 0; length < bytes.Length; length += step)
        {
            TryDecode(bytes.AsSpan(0, length));
        }
    }

    /// <summary>
    /// A file cut anywhere shows what its layers have brought so far. OpenJPEG drops the block a cut falls into, all
    /// layers of it, so a longer file could be much worse than a shorter one.
    /// </summary>
    [Fact]
    public void ALongerStartNeverLosesWhatAShorterOneHad()
    {
        var layered = 0;
        var gained = 0;
        foreach (var path in Directory.EnumerateFiles(DataDir, "*.j2k").Order())
        {
            var bytes = File.ReadAllBytes(path);
            var style = bytes.AsSpan().IndexOf(new byte[] { 0xff, 0x52 });
            // Layer by layer, with several of them
            if (style < 0 || bytes[style + 5] != 0 || (bytes[style + 6] << 8 | bytes[style + 7]) < 3)
            {
                continue;
            }

            layered++;
            int[][] full;
            try
            {
                full = Jpeg2000Decoder.DecodeComponents(bytes, 0, 0, out _, out _, out _, out _);
            }
            catch (Jpeg2000Exception)
            {
                continue;
            }

            var best = double.MaxValue;
            for (var step = 1; step <= 60; step++)
            {
                var start = bytes.AsSpan(0, (int)((long)bytes.Length * step / 60));
                if (Error(start, full, dropCutBlocks: false) is not { } error)
                {
                    continue;
                }

                // One more layer of one block may be a little further off by itself
                Assert.True(error <= (best * 1.25) + 1, $"{Path.GetFileName(path)}, {start.Length} of {bytes.Length} bytes: {error:F2} after {best:F2}");
                best = Math.Min(best, error);
                if (Error(start, full, dropCutBlocks: true) > error + 1)
                {
                    gained++;
                }
            }
        }

        Assert.True(layered > 0);
        Assert.True(gained > 0);
    }

    private static double? Error(ReadOnlySpan<byte> codestream, int[][] full, bool dropCutBlocks)
    {
        try
        {
            var decoded = Jpeg2000Decoder.DecodeComponents(codestream, 0, 0, out _, out _, out _, out _, dropCutBlocks: dropCutBlocks);
            double sum = 0;
            long count = 0;
            for (var component = 0; component < full.Length; component++)
            {
                for (var index = 0; index < full[component].Length; index++)
                {
                    sum += Math.Abs((double)full[component][index] - decoded[component][index]);
                }

                count += full[component].Length;
            }

            return sum / count;
        }
        catch (Jpeg2000Exception)
        {
            return null;
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void SurvivesRandomCorruption(string file)
    {
        var original = File.ReadAllBytes(Path.Combine(DataDir, file));
        var seed = 0;
        foreach (var c in file)
        {
            seed = seed * 31 + c; // deterministic per file (string.GetHashCode is randomised per process)
        }
        var random = new Random(seed);
        var buffer = new byte[original.Length];
        for (var iteration = 0; iteration < 300; iteration++)
        {
            original.CopyTo(buffer, 0);
            var flips = 1 + random.Next(8);
            for (var i = 0; i < flips; i++)
            {
                // Bias towards the headers, where structural fields live.
                var position = random.Next(2) == 0 ? random.Next(Math.Min(buffer.Length, 256)) : random.Next(buffer.Length);
                buffer[position] = random.Next(3) switch
                {
                    0 => (byte)random.Next(256),
                    1 => (byte)(buffer[position] ^ (1 << random.Next(8))),
                    _ => 0xff,
                };
            }
            TryDecode(buffer);
        }
    }

    [Fact]
    public void RejectsNonCodestreams()
    {
        Assert.Throws<Jpeg2000Exception>(() => Jpeg2000Decoder.DecodeRgba([]));
        Assert.Throws<Jpeg2000Exception>(() => Jpeg2000Decoder.DecodeRgba([0x89, 0x50, 0x4e, 0x47, 0, 0, 0, 0]));
        Assert.False(Jpeg2000Decoder.TryReadInfo([0xff, 0x4f], out _));
    }

    private static void TryDecode(ReadOnlySpan<byte> data)
    {
        try
        {
            Jpeg2000Decoder.DecodeRgba(data);
        }
        catch (Jpeg2000Exception)
        {
        }
        try
        {
            Jpeg2000Decoder.DecodeRgba(data, reduce: 1, layers: 1);
        }
        catch (Jpeg2000Exception)
        {
        }
    }
}
