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

        var comps = Jpeg2000Decoder.DecodeComponents(bytes, reduce, layers, out var w, out var h, out var prec, out var signed, dropCutBlocks: true);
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
        var comps = Jpeg2000Decoder.DecodeComponents(bytes, reduce, layers, out var w, out var h, out var prec, out var signed, maxThreads: 4, dropCutBlocks: true);
        Assert.Equal(expected, Convert.ToHexStringLower(SHA256.HashData(ToOpjRaw(comps, w, h, prec, signed))));
    }

    /// <summary>
    /// The RGBA output (which fuses the DC level shift into its interleave for 8-bit single-tile images) equals the
    /// per-channel conversion of the oracle-checked components.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void RgbaMatchesTheComponentConversion(string file, int reduce, int layers, int truncate, string expected)
    {
        var bytes = File.ReadAllBytes(Path.Combine(DataDir, file));
        if (truncate > 0)
        {
            bytes = bytes.AsSpan(0, truncate).ToArray();
        }
        if (expected == "FAIL")
        {
            Assert.Throws<Jpeg2000Exception>(() => Jpeg2000Decoder.DecodeRgba(bytes, reduce, layers));
            return;
        }
        var comps = Jpeg2000Decoder.DecodeComponents(bytes, reduce, layers, out var w, out var h, out var prec, out var signed);
        var image = Jpeg2000Decoder.DecodeRgba(bytes, reduce, layers);
        Assert.Equal(w[0], image.Width);
        Assert.Equal(h[0], image.Height);
        var reference = new byte[image.Width * image.Height * 4];
        var count = comps.Length;
        for (var channel = 0; channel < 4; channel++)
        {
            var source = count >= 3 ? (channel < 3 ? channel : count >= 4 ? 3 : -1)
                : (channel < 3 ? 0 : count == 2 ? 1 : -1);
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    var o = (y * image.Width + x) * 4 + channel;
                    if (source < 0)
                    {
                        reference[o] = 255;
                        continue;
                    }
                    var cw = w[source];
                    var ch = h[source];
                    var sy = ch == image.Height ? y : Math.Min(ch - 1, (int)((long)y * ch / image.Height));
                    var sx = cw == image.Width ? x : Math.Min(cw - 1, (int)((long)x * cw / image.Width));
                    var p = prec[source];
                    var v = comps[source][sy * cw + sx] + (signed[source] ? 1 << (p - 1) : 0);
                    if (p == 8 && !signed[source] && cw == image.Width && ch == image.Height)
                    {
                        reference[o] = (byte)v;
                        continue;
                    }
                    if (p > 8)
                    {
                        v >>= p - 8;
                    }
                    else if (p < 8)
                    {
                        v = (v << (8 - p)) | (v >> Math.Max(0, 2 * p - 8));
                    }
                    reference[o] = (byte)Math.Clamp(v, 0, 255);
                }
            }
        }
        Assert.Equal(reference, image.Rgba);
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
