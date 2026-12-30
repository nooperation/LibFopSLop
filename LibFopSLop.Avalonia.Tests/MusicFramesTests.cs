using LibFopSLop.Avalonia.Audio;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MusicFramesTests
{
    private static byte[] Mp3(byte fill, int bits = 9, int length = 417)
    {
        // 128 kbit/s, 44100 Hz, stereo
        var frame = new byte[length];
        Array.Fill(frame, fill);
        (frame[0], frame[1], frame[2], frame[3]) = (0xFF, 0xFB, (byte)(bits << 4), 0x00);
        return frame;
    }

    private static byte[] Aac(byte fill, int length)
    {
        // Low complexity, 44100 Hz, stereo
        var frame = new byte[length];
        Array.Fill(frame, fill);
        (frame[0], frame[1], frame[2], frame[3]) = (0xFF, 0xF1, 0x50, (byte)(0x80 | (length >> 11)));
        (frame[4], frame[5], frame[6]) = ((byte)(length >> 3), (byte)(((length & 7) << 5) | 0x1F), 0xFC);
        return frame;
    }

    private static List<byte[]> CutAll(bool isAac, byte[] sound, int piece, out MusicFrames.Format format)
    {
        var frames = new MusicFrames(isAac);
        var taken = new List<byte[]>();
        for (var at = 0; at < sound.Length; at += piece)
        {
            frames.Add(sound.AsSpan(at, Math.Min(piece, sound.Length - at)));
            while (frames.TryTake(out var frame))
            {
                taken.Add(frame.ToArray());
            }
        }

        format = frames.Current;
        return taken;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(300)]
    [InlineData(100_000)]
    public void AStationIsJoinedInTheMiddleOfAFrame(int piece)
    {
        byte[] sound = [.. Mp3(1).AsSpan(200), .. Mp3(2), .. Mp3(3), .. Mp3(4)];
        var taken = CutAll(isAac: false, sound, piece, out var format);
        // The last one waits for the header after it
        Assert.Equal([Mp3(2), Mp3(3)], taken);
        Assert.Equal(new MusicFrames.Format(44100, 2, 0), format);
    }

    [Fact]
    public void AHeaderInTheMiddleOfSoundIsNoFrame()
    {
        var misleading = Mp3(5);
        (misleading[100], misleading[101], misleading[102]) = (0xFF, 0xFB, 0x90);
        byte[] sound = [.. misleading.AsSpan(50), .. Mp3(6), .. Mp3(7)];
        Assert.Equal([Mp3(6)], CutAll(isAac: false, sound, sound.Length, out _));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(777)]
    public void AacFramesHaveLengthsOfTheirOwn(int piece)
    {
        byte[] sound = [0xFF, 0x00, 0x12, .. Aac(1, 200), .. Aac(2, 371), .. Aac(3, 90)];
        var taken = CutAll(isAac: true, sound, piece, out var format);
        Assert.Equal([Aac(1, 200), Aac(2, 371)], taken);
        // AudioSpecificConfig of AAC-LC, 44100 Hz, stereo
        Assert.Equal(new MusicFrames.Format(44100, 2, 0x1210), format);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xFB, 0x92, 0x00 }, 418, 44100, 2)]
    [InlineData(new byte[] { 0xFF, 0xF3, 0x40, 0xC0 }, 104, 22050, 1)]
    [InlineData(new byte[] { 0xFF, 0xE3, 0x40, 0xC0 }, 208, 11025, 1)]
    [InlineData(new byte[] { 0xFF, 0xFD, 0x90, 0x00 }, 0, 0, 0)]
    [InlineData(new byte[] { 0xFF, 0xFB, 0xF0, 0x00 }, 0, 0, 0)]
    public void Mp3LengthsFollowFromTheHeader(byte[] header, int length, int rate, int channels)
    {
        Assert.Equal(length, MusicFrames.LengthOf(header, isAac: false, out var format));
        Assert.Equal(new MusicFrames.Format(rate, channels, 0), format);
    }
}
