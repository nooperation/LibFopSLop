using LibFopSLop.Opus;
using Xunit;

namespace LibFopSLop.Opus.Tests;

/// <summary>
/// RFC 6716/8251 conformance: decodes the official test vectors as tests/run_vectors.sh does (opus_demo -d RATE CH, 24-bit path then
/// 16-bit output) and scores them with a port of src/opus_compare.c. Every packet's range coder final state must also match the encoder's.
/// Vectors live outside the repo (D:\libs\opus-testvectors, or LIBFOPSLOP_OPUS_VECTORS); missing vectors skip.
/// </summary>
public sealed class OpusVectorTests
{
    private static string VectorDirectory =>
        Environment.GetEnvironmentVariable("LIBFOPSLOP_OPUS_VECTORS") ?? @"D:\libs\opus-testvectors\opus_newvectors";

    public static TheoryData<string, int> Vectors()
    {
        var data = new TheoryData<string, int>();
        foreach (var name in new[] { "01", "02", "03", "04", "05", "06", "07", "08", "09", "10", "11", "12" })
        {
            data.Add(name, 2);
            data.Add(name, 1);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public void TestVectorMatchesReference(string name, int channels)
    {
        var bitPath = Path.Combine(VectorDirectory, $"testvector{name}.bit");
        if (!File.Exists(bitPath))
        {
            return;
        }

        var output = DecodeVector(File.ReadAllBytes(bitPath), 48000, channels, out var rangeMismatches);
        Assert.Equal(0, rangeMismatches);
        var reference = File.ReadAllBytes(Path.Combine(VectorDirectory, $"testvector{name}.dec"));
        var quality = OpusCompare.Quality(reference, output, channels, 48000);
        if (channels == 1 && quality < 0)
        {
            var monoReference = File.ReadAllBytes(Path.Combine(VectorDirectory, $"testvector{name}m.dec"));
            quality = Math.Max(quality, OpusCompare.Quality(monoReference, output, 1, 48000));
        }

        Assert.True(quality >= 0, $"testvector{name} ({channels} ch) quality {quality:F1}");
    }

    /// <summary>
    /// Loss paths (CELT/SILK PLC and SILK LBRR FEC) have no reference output, so this checks that they keep the stream in step:
    /// every 4th packet is dropped and recovered from the next packet's FEC, every 9th is concealed, and every result must have
    /// the expected duration and finite, bounded samples.
    /// </summary>
    [Theory]
    [InlineData("02")]
    [InlineData("03")]
    [InlineData("05")]
    [InlineData("06")]
    [InlineData("11")]
    public void PacketLossConcealmentAndFecStayInStep(string name)
    {
        var bitPath = Path.Combine(VectorDirectory, $"testvector{name}.bit");
        if (!File.Exists(bitPath))
        {
            return;
        }

        var bitstream = File.ReadAllBytes(bitPath);
        var packets = new List<byte[]>();
        for (var position = 0; position + 8 <= bitstream.Length;)
        {
            var len = ReadBigEndian(bitstream, position);
            position += 8;
            packets.Add(bitstream.AsSpan(position, len).ToArray());
            position += len;
        }

        const int channels = 2;
        var decoder = new OpusDecoder(48000, channels);
        var pcm = new float[5760 * channels];
        for (var i = 0; i < packets.Count; i++)
        {
            int samples;
            int expected;
            if (packets[i].Length > 0 && i % 9 == 8)
            {
                expected = OpusDecoder.GetNbSamples(packets[i], 48000);
                samples = decoder.Decode(ReadOnlySpan<byte>.Empty, pcm, expected);
            }
            else if (packets[i].Length > 0 && i % 4 == 3 && i + 1 < packets.Count && packets[i + 1].Length > 0)
            {
                expected = OpusDecoder.GetNbSamples(packets[i], 48000);
                samples = decoder.Decode(packets[i + 1], pcm, expected, fec: true);
            }
            else
            {
                expected = packets[i].Length == 0 ? decoder.LastPacketDuration : OpusDecoder.GetNbSamples(packets[i], 48000);
                samples = decoder.Decode(packets[i], pcm, 5760);
            }

            Assert.Equal(expected, samples);
            for (var s = 0; s < samples * channels; s++)
            {
                Assert.True(float.IsFinite(pcm[s]) && Math.Abs(pcm[s]) <= 4f, $"packet {i} sample {s} = {pcm[s]}");
            }
        }
    }

    internal static byte[] DecodeVector(byte[] bitstream, int rate, int channels, out int rangeMismatches)
    {
        var decoder = new OpusDecoder(rate, channels);
        const int maxFrameSize = 48000 * 2;
        var pcm = new float[maxFrameSize * channels];
        using var output = new MemoryStream();
        rangeMismatches = 0;
        var position = 0;
        while (position + 8 <= bitstream.Length)
        {
            var len = ReadBigEndian(bitstream, position);
            var encFinalRange = (uint)ReadBigEndian(bitstream, position + 4);
            position += 8;
            if (len < 0 || position + len > bitstream.Length)
            {
                break;
            }

            var packet = bitstream.AsSpan(position, len);
            position += len;
            int samples;
            if (len == 0)
            {
                samples = decoder.Decode(ReadOnlySpan<byte>.Empty, pcm, decoder.LastPacketDuration);
            }
            else
            {
                samples = decoder.Decode(packet, pcm, maxFrameSize);
                if (decoder.FinalRange != encFinalRange)
                {
                    rangeMismatches++;
                }
            }

            Assert.True(samples >= 0, $"decode error {samples} at byte {position}");
            for (var i = 0; i < samples * channels; i++)
            {
                var s = MathOps.Float2Int(32768f * 256f * pcm[i]);
                s = Math.Clamp(s, -0x007fff00, 0x007fff00);
                s = (s + 128) >> 8;
                output.WriteByte((byte)(s & 0xFF));
                output.WriteByte((byte)((s >> 8) & 0xFF));
            }
        }

        return output.ToArray();
    }

    private static int ReadBigEndian(byte[] data, int offset) =>
        (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];
}

/// <summary>Port of libopus src/opus_compare.c: the pseudo-NMR quality metric used for conformance (Q &gt;= 0 passes).</summary>
internal static class OpusCompare
{
    private const int NBands = 21;
    private const int NFreqs = 240;
    private const int TestWinSize = 480;
    private const int TestWinStep = 120;
    private static readonly int[] BandEdges = [0, 2, 4, 6, 8, 10, 12, 14, 16, 20, 24, 28, 32, 40, 48, 56, 68, 80, 96, 120, 156, 200];

    private static float[] ReadPcm16(byte[] data, int channels)
    {
        var frames = data.Length / (2 * channels);
        var samples = new float[frames * channels];
        for (var i = 0; i < frames * channels; i++)
        {
            samples[i] = (short)(data[2 * i] | (data[(2 * i) + 1] << 8));
        }

        return samples;
    }

    private static void BandEnergy(float[]? output, float[] ps, int[] bands, int nbands, float[] input, int channels, int frames, int windowSize, int step,
        int downsample)
    {
        var window = new float[windowSize];
        var c = new float[windowSize];
        var s = new float[windowSize];
        var psSize = windowSize / 2;
        const float pi = 3.14159265f;
        for (var j = 0; j < windowSize; j++)
        {
            window[j] = 0.5f - (0.5f * (float)Math.Cos(2 * pi / (windowSize - 1) * j));
            c[j] = (float)Math.Cos(2 * pi / windowSize * j);
            s[j] = (float)Math.Sin(2 * pi / windowSize * j);
        }

        // Frames are independent, so they run in parallel; each frame's arithmetic order matches opus_compare.c.
        Parallel.For(0, frames, () => new float[channels * windowSize], (xi, _, x) =>
        {
            for (var ci = 0; ci < channels; ci++)
            {
                for (var k = 0; k < windowSize; k++)
                {
                    x[(ci * windowSize) + k] = window[k] * input[(((xi * step) + k) * channels) + ci];
                }
            }

            var xj = 0;
            for (var bi = 0; bi < nbands; bi++)
            {
                var p = new float[2];
                for (; xj < bands[bi + 1]; xj++)
                {
                    for (var ci = 0; ci < channels; ci++)
                    {
                        float re = 0, im = 0;
                        var ti = 0;
                        for (var k = 0; k < windowSize; k++)
                        {
                            re += c[ti] * x[(ci * windowSize) + k];
                            im -= s[ti] * x[(ci * windowSize) + k];
                            ti += xj;
                            if (ti >= windowSize)
                            {
                                ti -= windowSize;
                            }
                        }

                        re *= downsample;
                        im *= downsample;
                        ps[(((xi * psSize) + xj) * channels) + ci] = (re * re) + (im * im) + 100000;
                        p[ci] += ps[(((xi * psSize) + xj) * channels) + ci];
                    }
                }

                if (output != null)
                {
                    output[((xi * nbands) + bi) * channels] = p[0] / (bands[bi + 1] - bands[bi]);
                    if (channels == 2)
                    {
                        output[(((xi * nbands) + bi) * channels) + 1] = p[1] / (bands[bi + 1] - bands[bi]);
                    }
                }
            }

            return x;
        }, _ => { });
    }

    public static double Quality(byte[] referenceStereo, byte[] decoded, int channels, int rate)
    {
        var downsample = 48000 / rate;
        var ybands = rate switch { 8000 => 13, 12000 => 15, 16000 => 17, 24000 => 19, _ => NBands };
        var yfreqs = NFreqs / downsample;
        var x = ReadPcm16(referenceStereo, 2);
        var xlength = x.Length / 2;
        if (channels == 1)
        {
            for (var i = 0; i < xlength; i++)
            {
                x[i] = (float)(.5 * (x[2 * i] + x[(2 * i) + 1]));
            }
        }

        var y = ReadPcm16(decoded, channels);
        var ylength = y.Length / channels;
        if (xlength != ylength * downsample)
        {
            throw new InvalidOperationException($"Sample counts do not match ({xlength} != {ylength * downsample}).");
        }

        var frames = (xlength - TestWinSize + TestWinStep) / TestWinStep;
        var xb = new float[frames * NBands * channels];
        var bigX = new float[frames * NFreqs * channels];
        var bigY = new float[frames * yfreqs * channels];
        BandEnergy(xb, bigX, BandEdges, NBands, x, channels, frames, TestWinSize, TestWinStep, 1);
        BandEnergy(null, bigY, BandEdges, ybands, y, channels, frames, TestWinSize / downsample, TestWinStep / downsample, downsample);
        for (var xi = 0; xi < frames; xi++)
        {
            for (var bi = 1; bi < NBands; bi++)
            {
                for (var ci = 0; ci < channels; ci++)
                {
                    xb[(((xi * NBands) + bi) * channels) + ci] += 0.1f * xb[(((xi * NBands) + bi - 1) * channels) + ci];
                }
            }

            for (var bi = NBands - 1; bi-- > 0;)
            {
                for (var ci = 0; ci < channels; ci++)
                {
                    xb[(((xi * NBands) + bi) * channels) + ci] += 0.03f * xb[(((xi * NBands) + bi + 1) * channels) + ci];
                }
            }

            if (xi > 0)
            {
                for (var bi = 0; bi < NBands; bi++)
                {
                    for (var ci = 0; ci < channels; ci++)
                    {
                        xb[(((xi * NBands) + bi) * channels) + ci] += 0.5f * xb[((((xi - 1) * NBands) + bi) * channels) + ci];
                    }
                }
            }

            if (channels == 2)
            {
                for (var bi = 0; bi < NBands; bi++)
                {
                    var l = xb[(((xi * NBands) + bi) * channels) + 0];
                    var r = xb[(((xi * NBands) + bi) * channels) + 1];
                    xb[(((xi * NBands) + bi) * channels) + 0] += 0.01f * r;
                    xb[(((xi * NBands) + bi) * channels) + 1] += 0.01f * l;
                }
            }

            for (var bi = 0; bi < ybands; bi++)
            {
                for (var xj = BandEdges[bi]; xj < BandEdges[bi + 1]; xj++)
                {
                    for (var ci = 0; ci < channels; ci++)
                    {
                        bigX[(((xi * NFreqs) + xj) * channels) + ci] += 0.1f * xb[(((xi * NBands) + bi) * channels) + ci];
                        bigY[(((xi * yfreqs) + xj) * channels) + ci] += 0.1f * xb[(((xi * NBands) + bi) * channels) + ci];
                    }
                }
            }
        }

        for (var bi = 0; bi < ybands; bi++)
        {
            for (var xj = BandEdges[bi]; xj < BandEdges[bi + 1]; xj++)
            {
                for (var ci = 0; ci < channels; ci++)
                {
                    var xtmp = bigX[(xj * channels) + ci];
                    var ytmp = bigY[(xj * channels) + ci];
                    for (var xi = 1; xi < frames; xi++)
                    {
                        var xtmp2 = bigX[(((xi * NFreqs) + xj) * channels) + ci];
                        var ytmp2 = bigY[(((xi * yfreqs) + xj) * channels) + ci];
                        bigX[(((xi * NFreqs) + xj) * channels) + ci] += xtmp;
                        bigY[(((xi * yfreqs) + xj) * channels) + ci] += ytmp;
                        xtmp = xtmp2;
                        ytmp = ytmp2;
                    }
                }
            }
        }

        var maxCompare = rate == 48000 ? BandEdges[NBands] : rate == 12000 ? BandEdges[ybands] : BandEdges[ybands] - 3;
        double err = 0;
        for (var xi = 0; xi < frames; xi++)
        {
            double ef = 0;
            for (var bi = 0; bi < ybands; bi++)
            {
                double eb = 0;
                for (var xj = BandEdges[bi]; xj < BandEdges[bi + 1] && xj < maxCompare; xj++)
                {
                    for (var ci = 0; ci < channels; ci++)
                    {
                        var re = bigY[(((xi * yfreqs) + xj) * channels) + ci] / bigX[(((xi * NFreqs) + xj) * channels) + ci];
                        var im = (float)(re - Math.Log(re) - 1);
                        if (xj is >= 79 and <= 81)
                        {
                            im *= 0.1f;
                        }

                        if (xj == 80)
                        {
                            im *= 0.1f;
                        }

                        eb += im;
                    }
                }

                eb /= (BandEdges[bi + 1] - BandEdges[bi]) * channels;
                ef += eb * eb;
            }

            ef /= NBands;
            ef *= ef;
            err += ef * ef;
        }

        err = Math.Pow(err / frames, 1.0 / 16);
        return 100 * (1 - (0.5 * Math.Log(1 + err) / Math.Log(1.13)));
    }
}
