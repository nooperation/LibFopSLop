using System.Numerics;
using LibFopSLop.Avalonia.Audio;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WindNoiseTests
{
    [Fact]
    public void TargetsFollowTheOfficialMapping()
    {
        // 10 m/s from the agent's left (Linden +Y) is OpenAL -X: half gain, pan fully left (theta = pi), no pitch lift.
        var (gain, frequency, pan) = WindNoise.TargetsFor(new Vector3(0f, 10f, 0f), 1f);
        Assert.Equal(0.5f, gain, 4);
        Assert.Equal(1f, pan, 4);
        Assert.Equal(80f, frequency, 3);

        // Head-on wind (Linden +X forward) is OpenAL -Z: pan centred, pitch 1.5, so 80 * 1.5^(2.5 * 1.5).
        var (_, headOn, centre) = WindNoise.TargetsFor(new Vector3(10f, 0f, 0f), 1f);
        Assert.Equal(0.5f, centre, 4);
        Assert.Equal(80f * MathF.Pow(1.5f, 3.75f), headOn, 2);

        // Speed clamps at 20 m/s and the fade scales the gain.
        Assert.Equal(0.25f, WindNoise.TargetsFor(new Vector3(0f, 0f, 50f), 0.25f).Gain, 4);
        Assert.Equal(0.5f, WindNoise.PanFor(Vector3.Zero), 4);
    }

    [Fact]
    public void SilentWindAddsNothing()
    {
        var wind = new WindNoise();
        var buffer = new float[2048];
        wind.MixInto(buffer, 0, 1024, 1f);
        Assert.All(buffer, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void WindGlidesInPannedAndBounded()
    {
        var wind = new WindNoise();
        wind.SetTargets(1f, 200f, 1f);
        var buffer = new float[2 * 44100];
        wind.MixInto(buffer, 0, 44100, 1f);

        var left = 0d;
        var right = 0d;
        for (var index = 0; index < buffer.Length; index += 2)
        {
            Assert.True(float.IsFinite(buffer[index]) && float.IsFinite(buffer[index + 1]));
            left += Math.Abs(buffer[index]);
            right += Math.Abs(buffer[index + 1]);
        }

        // The gain glides toward 1 (0.1% per synthesized sample), and a pan of 1 moves the energy right.
        Assert.True(wind.CurrentGain > 0.99f);
        Assert.True(right > 0);
        Assert.True(right > left * 3, $"left {left} right {right}");

        // Fading the target out returns it to silence and the fast path.
        wind.SetTargets(0f, 200f, 1f);
        for (var block = 0; block < 20; block++)
        {
            Array.Clear(buffer);
            wind.MixInto(buffer, 0, 44100, 1f);
        }

        Array.Clear(buffer);
        wind.MixInto(buffer, 0, 1024, 1f);
        Assert.All(buffer.AsSpan(0, 2048).ToArray(), sample => Assert.Equal(0f, sample));
    }
}
