using System.Security.Cryptography;
using LibFopSLop.Jpeg2000;

namespace LibFopSLop.Jpeg2000.Tests;

/// <summary>
/// Byte-exact comparison with OpenJPEG's opj_decompress (hashes recorded by TestData/generate.py).
/// </summary>
public sealed class ConformanceTests
{
    private static readonly string DataDir = Path.Combine(AppContext.BaseDirectory, "TestData");

    public static TheoryData<string, int, int, int, string> Cases()
    {
        var data = new TheoryData<string, int, int, int, string>();
        foreach (var line in File.ReadAllLines(Path.Combine(DataDir, "manifest.txt")))
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }
            var parts = line.Split(' ');
            data.Add(parts[0], int.Parse(parts[1]), int.Parse(parts[2]), int.Parse(parts[3]), parts[4]);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesOpenJpeg(string file, int reduce, int layers, int truncate, string expected)
    {
        var bytes = File.ReadAllBytes(Path.Combine(DataDir, file));
        if (truncate > 0)
        {
            bytes = bytes.AsSpan(0, truncate).ToArray();
        }

        if (expected == "FAIL")
        {
            Assert.Throws<Jpeg2000Exception>(() => Jpeg2000Decoder.DecodeComponents(bytes, reduce, layers, out _, out _, out _, out _));
            return;
        }

        var comps = Jpeg2000Decoder.DecodeComponents(bytes, reduce, layers, out var w, out var h, out var prec, out var signed);
        Assert.Equal(expected, Convert.ToHexStringLower(SHA256.HashData(ToOpjRaw(comps, w, h, prec, signed))));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ParallelTier1MatchesOpenJpeg(string file, int reduce, int layers, int truncate, string expected)
    {
        var bytes = File.ReadAllBytes(Path.Combine(DataDir, file));
        if (truncate > 0)
        {
            bytes = bytes.AsSpan(0, truncate).ToArray();
        }
        if (expected == "FAIL")
        {
            Assert.Throws<Jpeg2000Exception>(() => Jpeg2000Decoder.DecodeComponents(bytes, reduce, layers, out _, out _, out _, out _, maxThreads: 4));
            return;
        }
        var comps = Jpeg2000Decoder.DecodeComponents(bytes, reduce, layers, out var w, out var h, out var prec, out var signed, maxThreads: 4);
        Assert.Equal(expected, Convert.ToHexStringLower(SHA256.HashData(ToOpjRaw(comps, w, h, prec, signed))));
    }

    /// <summary>The layout of opj_decompress' .raw output: planar, 1 byte up to 8 bits, else 2 bytes little-endian, clamped.</summary>
    internal static byte[] ToOpjRaw(int[][] comps, int[] w, int[] h, int[] prec, bool[] signed)
    {
        using var stream = new MemoryStream();
        for (var c = 0; c < comps.Length; c++)
        {
            var count = w[c] * h[c];
            for (var i = 0; i < count; i++)
            {
                var v = comps[c][i];
                if (prec[c] <= 8)
                {
                    stream.WriteByte(signed[c] ? (byte)(sbyte)Math.Clamp(v, -128, 127) : (byte)Math.Clamp(v, 0, 255));
                }
                else
                {
                    v = signed[c] ? Math.Clamp(v, -32768, 32767) : Math.Clamp(v, 0, 65535);
                    stream.WriteByte((byte)v);
                    stream.WriteByte((byte)(v >> 8));
                }
            }
        }
        return stream.ToArray();
    }
}
