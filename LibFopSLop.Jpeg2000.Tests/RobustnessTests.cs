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
