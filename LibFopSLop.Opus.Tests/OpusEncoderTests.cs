using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LibFopSLop.Opus;
using Xunit;

namespace LibFopSLop.Opus.Tests;

/// <summary>
/// Encoder checks. The port is bit-exact with libopus 1.6.1 (float build, FLOAT_APPROX); the golden digests below came from
/// the reference opus_encode() on <see cref="OpusTestSignal"/>, so any arithmetic drift in SILK, hybrid, CELT or the tonality
/// analysis changes them. Round trips through our decoder check every packet's range-coder final state, the TOC and quality.
/// </summary>
public sealed class OpusEncoderTests
{
    /// <summary>Configurations: fs, channels, application, bitrate, complexity, frame ms, force mode (0 = auto), FEC loss %, DTX, VBR.</summary>
    public static TheoryData<int, int, int, int, int, int, int, int, bool, bool> RoundTripConfigs() => new()
    {
        { 16000, 1, 2048, 16000, 5, 20, OpusEncoder.ModeSilkOnly, 0, false, true },
        { 8000, 1, 2048, 10000, 2, 40, OpusEncoder.ModeSilkOnly, 0, false, true },
        { 48000, 1, 2048, 32000, 6, 20, OpusEncoder.ModeHybrid, 0, false, true },
        { 48000, 2, 2048, 40000, 9, 20, 0, 0, false, true },
        { 48000, 2, 2049, 96000, 10, 20, 0, 0, false, true },
        { 48000, 1, 2048, 20000, 9, 20, 0, 10, false, true },
        { 48000, 1, 2048, 16000, 9, 20, 0, 0, true, true },
        { 48000, 1, 2048, 24000, 5, 60, OpusEncoder.ModeSilkOnly, 0, false, false },
        { 24000, 2, 2048, 28000, 7, 10, 0, 0, false, true },
        { 48000, 2, 2048, 64000, 0, 20, OpusEncoder.ModeCeltOnly, 0, false, false },
        { 48000, 1, 2048, 20000, 9, 120, 0, 0, false, true },
    };

    [Theory]
    [MemberData(nameof(RoundTripConfigs))]
    public void EncodedPacketsDecodeInStep(int fs, int channels, int app, int bitrate, int complexity, int frameMs, int force, int loss, bool dtx, bool vbr)
    {
        var pcm = OpusTestSignal.Generate(fs, channels, 4);
        var encoder = CreateEncoder(fs, channels, app, bitrate, complexity, force, loss, dtx, vbr);
        var decoder = new OpusDecoder(fs, channels);
        var frame = fs * frameMs / 1000;
        var packet = new byte[1500];
        var decoded = new short[5760 * channels];
        var output = new List<short>(pcm.Length);
        var packets = 0;
        for (var pos = 0; (pos + frame) * channels <= pcm.Length; pos += frame)
        {
            var len = encoder.Encode(pcm.AsSpan(pos * channels, frame * channels), frame, packet);
            Assert.True(len > 0, $"encode returned {len} at packet {packets}");
            if (force != 0 && len > 2)
            {
                var mode = OpusDecoder.GetMode(packet[0]);
                // Forced SILK above wideband is coded as hybrid, exactly as libopus does.
                Assert.True(mode == force || (force == OpusEncoder.ModeSilkOnly && mode == OpusEncoder.ModeHybrid), $"packet {packets} mode {mode}");
            }

            var samples = decoder.Decode(packet.AsSpan(0, len), decoded, 5760);
            Assert.Equal(frame, samples);
            if (len > 2)
            {
                Assert.Equal(encoder.FinalRange, decoder.FinalRange);
            }

            output.AddRange(decoded.AsSpan(0, samples * channels));
            packets++;
        }

        Assert.True(packets > 10);
        if (!dtx)
        {
            var snr = OpusTestSignal.SegmentalSnr(pcm, output.ToArray(), channels, encoder.Lookahead, fs);
            Assert.True(snr > 3, $"segmental SNR {snr:F1} dB");
        }
    }

    /// <summary>
    /// SHA-256 of the libopus 1.6.1 opus_encode() stream (per packet: int32 length, uint32 final range, bytes). Spec fields:
    /// fs, channels, application, bitrate, complexity, frame ms, force mode (0 = auto), FEC loss %, DTX, VBR.
    /// </summary>
    public static TheoryData<string, string> GoldenConfigs() => new()
    {
        { "16000 1 2048 16000 5 20 1000 0 0 1", "94E5836550C1CA866975500331686454A934008DDCF34E4DBCE8389D859BB663" },
        { "48000 1 2048 32000 6 20 1001 0 0 1", "7E742DCAE6328E3D76B989F52DC3F5E2702467CC5BC50026084D323A81BF89EF" },
        { "48000 2 2048 40000 9 20 0 0 0 1", "99CED7C00177260C12865D501259E4B2F03D1D9F39DAE86B0A33EEAF016CD44E" },
        { "48000 1 2048 20000 9 20 0 10 0 1", "42346EE66465FA85421AE7637F73667FA1CDF09DCDC0E346E1A78D9144061278" },
        { "48000 1 2048 16000 9 20 0 0 1 1", "7283DA69385AC1A2529BE8680A5828A389672BC50BD3DE7FAF8E6CDCFCBE8B55" },
        { "48000 2 2049 96000 10 20 0 0 0 1", "C03577EF1C3497B71DC9513636B0A365DC6F4F596ECE8AF3ACB5263FAFB58A11" },
        { "24000 2 2048 28000 7 60 0 0 0 0", "4E503E72C3A8828B3552D39B2094A11016CEC0132AB24CFF51CE6FBB571CF291" },
    };

    [Theory]
    [MemberData(nameof(GoldenConfigs))]
    public void EncoderMatchesReferenceDigest(string spec, string expected)
    {
        // The digests pin x64 libm results (log/pow/exp); other architectures may legitimately round differently.
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            return;
        }

        var v = spec.Split(' ').Select(int.Parse).ToArray();
        Assert.Equal(expected, Digest(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8] != 0, v[9] != 0));
    }

    [Fact]
    public void SteadyStateEncodingDoesNotAllocate()
    {
        foreach (var (fs, channels, force, complexity) in new[] { (48000, 2, 0, 9), (16000, 1, OpusEncoder.ModeSilkOnly, 5), (48000, 1, OpusEncoder.ModeHybrid, 10) })
        {
            var pcm = OpusTestSignal.Generate(fs, channels, 2);
            var encoder = CreateEncoder(fs, channels, 2048, 32000, complexity, force, 0, false, true);
            var frame = fs / 50;
            var packet = new byte[1500];
            var frames = pcm.Length / channels / frame;
            for (var i = 0; i < frames / 2; i++)
            {
                encoder.Encode(pcm.AsSpan(i * frame * channels, frame * channels), frame, packet);
            }

            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = frames / 2; i < frames; i++)
            {
                encoder.Encode(pcm.AsSpan(i * frame * channels, frame * channels), frame, packet);
            }

            var perFrame = (GC.GetAllocatedBytesForCurrentThread() - before) / (frames - (frames / 2));
            Assert.True(perFrame < 64, $"{fs} Hz {channels} ch force {force}: {perFrame} bytes per frame");
        }
    }

    [Fact]
    public void RejectsInvalidFrameSizes()
    {
        var encoder = new OpusEncoder(48000, 1, OpusApplication.Voip);
        var packet = new byte[1500];
        Assert.Equal(OpusError.BadArg, encoder.Encode(new short[1000], 1000, packet));
        Assert.Equal(OpusError.BadArg, encoder.Encode(new short[100], 960, packet));
    }

    internal static OpusEncoder CreateEncoder(int fs, int channels, int app, int bitrate, int complexity, int force, int loss, bool dtx, bool vbr)
    {
        var encoder = new OpusEncoder(fs, channels, (OpusApplication)app)
        {
            Bitrate = bitrate,
            Complexity = complexity,
            Vbr = vbr,
            Dtx = dtx,
        };
        if (force != 0)
        {
            encoder.ForceMode = force;
        }

        if (loss > 0)
        {
            encoder.InbandFec = 1;
            encoder.PacketLossPercentage = loss;
        }

        return encoder;
    }

    internal static string Digest(int fs, int channels, int app, int bitrate, int complexity, int frameMs, int force, int loss, bool dtx, bool vbr)
    {
        var pcm = OpusTestSignal.Generate(fs, channels, 4);
        var encoder = CreateEncoder(fs, channels, app, bitrate, complexity, force, loss, dtx, vbr);
        var frame = fs * frameMs / 1000;
        var packet = new byte[1500];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> header = stackalloc byte[8];
        for (var pos = 0; (pos + frame) * channels <= pcm.Length; pos += frame)
        {
            var len = encoder.Encode(pcm.AsSpan(pos * channels, frame * channels), frame, packet);
            Assert.True(len > 0);
            BitConverter.TryWriteBytes(header, len);
            BitConverter.TryWriteBytes(header[4..], encoder.FinalRange);
            hash.AppendData(header);
            hash.AppendData(packet.AsSpan(0, len));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

/// <summary>
/// Deterministic integer-only test signal: voiced harmonic segments with vibrato, silence, noise bursts, a chord and
/// low-level noise, cycling every two seconds. Integer arithmetic keeps it identical on every platform.
/// </summary>
internal static class OpusTestSignal
{
    public static short[] Generate(int fs, int channels, int seconds)
    {
        var frames = fs * seconds;
        var pcm = new short[frames * channels];
        uint seed = 12345;
        var phase = new uint[6];
        int lp = 0, lp2 = 0;
        var segmentLength = fs / 4;
        for (var n = 0; n < frames; n++)
        {
            var segment = n / segmentLength % 8;
            var inSegment = n % segmentLength;
            seed = (seed * 1664525) + 1013904223;
            var noise = (int)(seed >> 16) - 32768;
            int value;
            switch (segment)
            {
                case 0:
                case 1:
                case 2:
                case 6:
                {
                    // Voiced: f0 sweeps per segment with a 5 Hz vibrato, five harmonics with falling amplitude.
                    var vibrato = Sine((uint)((long)n * 5 * 65536 / fs) & 0xFFFF) / 4096;
                    var f0 = 100 + (segment * 35) + vibrato;
                    value = 0;
                    for (var h = 1; h <= 5; h++)
                    {
                        phase[h] += (uint)(f0 * h * 65536 / fs);
                        value += Sine(phase[h] & 0xFFFF) / (h + 1);
                    }

                    value = value * Envelope(inSegment, segmentLength) >> 15;
                    if (segment == 6)
                    {
                        value += noise >> 4;
                    }

                    break;
                }

                case 3:
                    value = 0;
                    break;
                case 4:
                    lp += (noise - lp) >> 2;
                    value = lp * Envelope(inSegment, segmentLength) >> 16;
                    break;
                case 5:
                {
                    value = 0;
                    foreach (var (slot, freq) in new[] { (0, 440), (4, 554) })
                    {
                        phase[slot] += (uint)(freq * 65536 / fs);
                        value += Sine(phase[slot] & 0xFFFF) / 3;
                    }

                    phase[5] += (uint)(659 * 65536 / fs);
                    value += Sine(phase[5] & 0xFFFF) / 3;
                    break;
                }

                default:
                    lp2 += (noise - lp2) >> 5;
                    value = lp2 >> 8;
                    break;
            }

            value = Math.Clamp(value, -32767, 32767);
            pcm[n * channels] = (short)value;
            if (channels == 2)
            {
                // A different but correlated right channel: delayed-ish mix plus a little independent noise.
                var right = (value * 3 >> 2) + (noise >> 7);
                pcm[(n * channels) + 1] = (short)Math.Clamp(right, -32767, 32767);
            }
        }

        return pcm;
    }

    /// <summary>Integer parabolic sine of a 16-bit phase, amplitude about ±24000.</summary>
    private static int Sine(uint p)
    {
        var x = (int)p - 32768; // -32768..32767, one full period
        var y = (x * (32768 - Math.Abs(x))) >> 15; // parabola, ±8192
        return -y * 3;
    }

    private static int Envelope(int i, int length)
    {
        var ramp = Math.Max(1, length / 8);
        var e = Math.Min(Math.Min(i, length - 1 - i), ramp);
        return e * 32767 / ramp;
    }

    /// <summary>Mean per-10 ms SNR over segments with signal, after removing the codec delay.</summary>
    public static double SegmentalSnr(short[] reference, short[] decoded, int channels, int delay, int fs)
    {
        var seg = fs / 100;
        double total = 0;
        var count = 0;
        for (var start = 0; (start + seg + delay) * channels <= Math.Min(reference.Length, decoded.Length); start += seg)
        {
            double sig = 0, err = 0;
            for (var i = start * channels; i < (start + seg) * channels; i++)
            {
                double r = reference[i];
                var d = decoded[i + (delay * channels)];
                sig += r * r;
                err += (r - d) * (r - d);
            }

            if (sig < seg * channels * 1e5)
            {
                continue;
            }

            total += Math.Clamp(10 * Math.Log10(sig / Math.Max(err, 1)), -10, 40);
            count++;
        }

        return count == 0 ? 0 : total / count;
    }
}
