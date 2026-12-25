using System.Buffers.Binary;
using LibFopSLop.Avalonia.Audio;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client.Sounds;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>The Vorbis encoder is checked with the decoder package that plays the sounds of the grid, which shares nothing with it.</summary>
public sealed class SoundFileTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(50)]
    [InlineData(1024)]
    [InlineData(44_100)]
    [InlineData(100_003)]
    public void ASoundKeepsItsLength(int length)
    {
        Assert.Equal(length, Decode(Tone(440, length)).Length);
    }

    /// <summary>With blocks of both sizes at the end, where the decoder package alone leaves too much.</summary>
    [Fact]
    public void SoundsWithSuddenChangesKeepTheirLength()
    {
        for (var seed = 0; seed < 60; seed++)
        {
            var random = new Random(seed);
            var samples = new float[random.Next(1, 30_000)];
            var part = random.Next(500, 6000);
            for (var index = 0; index < samples.Length; index++)
            {
                samples[index] = (float)((random.NextDouble() * 2) - 1) * (index / part % 3 == 0 ? 1 : 0.02f);
            }

            Assert.Equal(samples.Length, Decode(samples).Length);
        }
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1000)]
    [InlineData(7000)]
    public void ATonePassesNearlyUnchanged(double hertz)
    {
        Assert.InRange(SignalToNoise(Tone(hertz, 44_100)), 24, 200);
    }

    [Fact]
    public void SeveralTonesPassNearlyUnchanged()
    {
        var chord = new float[60_000];
        foreach (var hertz in new[] { 220, 277.2, 329.6, 440, 554.4 })
        {
            var tone = Tone(hertz, chord.Length, 0.12);
            for (var index = 0; index < chord.Length; index++)
            {
                chord[index] += tone[index];
            }
        }

        Assert.InRange(SignalToNoise(chord), 18, 200);
    }

    [Fact]
    public void SilenceStaysSilentAndSmall()
    {
        var ogg = VorbisEncoder.Encode(new float[44_100]);

        Assert.All(AudioClip.Decode(Guid.Empty, ogg).Samples, static sample => Assert.Equal(0, sample));
        Assert.InRange(ogg.Length, 1, 2000);
    }

    /// <summary>With long blocks only, the rounding noise of the bang would be spread over 20 ms before it.</summary>
    [Fact]
    public void NothingIsHeardBeforeABang()
    {
        const int Bang = 30_000;
        var random = new Random(5);
        var samples = new float[60_000];
        for (var index = 0; index < 6000; index++)
        {
            samples[Bang + index] = (float)((random.NextDouble() - 0.5) * 1.6 * Math.Exp(-index / 1500.0));
        }

        var decoded = Decode(samples);

        Assert.InRange(decoded[..(Bang - 256)].Max(Math.Abs), 0, 0.005f);
        Assert.InRange(decoded[Bang..(Bang + 1000)].Max(Math.Abs), 0.5f, 1f);
    }

    /// <summary>
    /// Quiet parts next to loud ones get some of their rounding noise. libvorbis at the official quality reaches 1.8 to 2.2 on
    /// such sounds; without short blocks where the loud part stops it was 4.8 here.
    /// </summary>
    [Fact]
    public void LoudNoiseWithManyStartsAndStopsHasNoGaps()
    {
        var random = new Random(3);
        var samples = new float[150_000];
        for (var index = 0; index < samples.Length; index++)
        {
            samples[index] = (float)((random.NextDouble() * 2) - 1) * (index / 3700 % 3 == 0 ? 1 : 0.02f);
        }

        var decoded = Decode(samples);

        Assert.Equal(samples.Length, decoded.Length);
        for (var start = 0; start + 3700 <= samples.Length; start += 3700)
        {
            var ratio = Loudness(decoded.AsSpan(start, 3700)) / Loudness(samples.AsSpan(start, 3700));
            Assert.InRange(ratio, 0.6, 2.2);
        }
    }

    [Theory]
    [InlineData(1, 8, 1, 44_100)]
    [InlineData(1, 16, 1, 44_100)]
    [InlineData(1, 16, 2, 44_100)]
    [InlineData(1, 24, 2, 48_000)]
    [InlineData(1, 32, 1, 22_050)]
    [InlineData(3, 32, 2, 96_000)]
    [InlineData(3, 64, 1, 8000)]
    public void UsualWaveFormsAreRead(int kind, int bits, int channels, int rate)
    {
        var sound = WaveSound.Read(Wave(kind, bits, channels, rate, Tone(440, rate / 2, rate: rate)));

        Assert.Equal((rate, bits, channels), (sound.SourceRate, sound.SourceBits, sound.SourceChannels));
        Assert.Equal(22_050, sound.Samples.Length);
        var wished = Tone(440, 22_050);
        for (var index = 500; index < 21_500; index++)
        {
            Assert.InRange(sound.Samples[index] - wished[index], -0.01, 0.01);
        }
    }

    [Fact]
    public void TonesTooHighForTheNewRateDoNotFoldBack()
    {
        var sound = WaveSound.Read(Wave(3, 32, 1, 96_000, Tone(30_000, 48_000, rate: 96_000)));

        Assert.InRange(sound.Samples[500..^500].Max(Math.Abs), 0, 0.001f);
    }

    [Fact]
    public void ChannelsAreAveraged()
    {
        var file = Wave(1, 16, 2, 44_100, new float[4]);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(44), 16_384);

        Assert.Equal(0.25f, WaveSound.Read(file).Samples[0]);
    }

    [Fact]
    public void UnusableFilesSayWhy()
    {
        Assert.Contains("not a .wav", Problem([1, 2, 3]));
        Assert.Contains("30.5 seconds", Problem(Wave(1, 16, 1, 44_100, new float[44_100 * 61 / 2])));
        Assert.Contains("empty", Problem(Wave(1, 16, 1, 44_100, [])));
        Assert.Contains("compressed", Problem(Wave(85, 16, 1, 44_100, new float[10])));
        Assert.Contains("0 channels", Problem(Wave(1, 16, 0, 44_100, new float[10])));
        Assert.Contains("damaged", Problem(Wave(1, 16, 1, 44_100, new float[10])[..40]));
    }

    [Fact]
    public void OtherChunksAndAWrongLengthDoNotMatter()
    {
        var plain = Wave(1, 16, 1, 44_100, Tone(440, 1000));
        byte[] withNote = [.. plain[..12], .. "LIST"u8, 3, 0, 0, 0, 65, 66, 67, 0, .. plain[12..]];
        BinaryPrimitives.WriteUInt32LittleEndian(withNote.AsSpan(52), uint.MaxValue);

        Assert.Equal(1000, WaveSound.Read(withNote).Samples.Length);
    }

    [Fact]
    public void VorbisIsUploadedAsItIsAndWaveIsConverted()
    {
        var ogg = SoundFiles.Prepare(Wave(1, 16, 1, 44_100, Tone(440, 1000)));

        Assert.Equal(1000, AudioClip.Decode(Guid.Empty, ogg).Frames);
        Assert.Same(ogg, SoundFiles.Prepare(ogg));
        Assert.Throws<SoundFileException>(() => SoundFiles.Prepare([.. "ID3"u8, .. new byte[100]]));
    }

    private static string Problem(byte[] file) => Assert.Throws<SoundFileException>(() => WaveSound.Read(file)).Message;

    private static float[] Decode(float[] samples)
    {
        var clip = AudioClip.Decode(Guid.Empty, VorbisEncoder.Encode(samples));
        Assert.Equal((1, VorbisEncoder.SampleRate), (clip.Channels, clip.SampleRate));
        return [.. clip.Samples.Select(static sample => sample / 32767f)];
    }

    private static double SignalToNoise(float[] samples)
    {
        var decoded = Decode(samples);
        var difference = samples.Zip(decoded, static (before, after) => before - after).ToArray();
        return 20 * Math.Log10(Loudness(samples) / Loudness(difference));
    }

    private static double Loudness(ReadOnlySpan<float> samples)
    {
        var sum = 0.0;
        foreach (var sample in samples)
        {
            sum += sample * sample;
        }

        return Math.Sqrt(sum / samples.Length);
    }

    private static float[] Tone(double hertz, int length, double loudness = 0.5, int rate = VorbisEncoder.SampleRate) =>
        [.. Enumerable.Range(0, length).Select(index => (float)(loudness * Math.Sin(2 * Math.PI * hertz * index / rate)))];

    private static byte[] Wave(int kind, int bits, int channels, int rate, float[] samples)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var frame = channels * bits / 8;
        writer.Write("RIFF"u8);
        writer.Write(36 + (samples.Length * frame));
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)kind);
        writer.Write((short)channels);
        writer.Write(rate);
        writer.Write(rate * frame);
        writer.Write((short)frame);
        writer.Write((short)bits);
        writer.Write("data"u8);
        writer.Write(samples.Length * frame);
        foreach (var sample in samples)
        {
            for (var channel = 0; channel < channels; channel++)
            {
                switch (kind, bits)
                {
                    case (3, 32):
                        writer.Write(sample);
                        break;
                    case (3, _):
                        writer.Write((double)sample);
                        break;
                    case (_, 8):
                        writer.Write((byte)Math.Round(128 + (sample * 127)));
                        break;
                    case (_, 24):
                        writer.Write(BitConverter.GetBytes((int)(sample * 8_388_607)).AsSpan(0, 3));
                        break;
                    case (_, 32):
                        writer.Write((int)(sample * 2_147_483_000.0));
                        break;
                    default:
                        writer.Write((short)(sample * 32_767));
                        break;
                }
            }
        }

        return stream.ToArray();
    }
}
