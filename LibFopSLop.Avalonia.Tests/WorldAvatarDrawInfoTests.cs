using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldAvatarDrawInfoTests
{
    [Fact]
    public void LimitColourIsGreyWithoutALimitAndRunsGreenToRed()
    {
        Assert.Equal(new Vector4(0.5f, 0.5f, 0.5f, 1f), WorldAvatarDrawInfoText.LimitColor(80_000, 0));
        // Half the limit: red 0.5, green 1 (llvoavatar.cpp:11352-11353).
        Assert.Equal(new Vector4(0.5f, 1f, 0f, 1f), WorldAvatarDrawInfoText.LimitColor(50_000, 100_000));
        // 1.5x the limit: red 1, green 0.5; 2x and beyond is pure red.
        Assert.Equal(new Vector4(1f, 0.5f, 0f, 1f), WorldAvatarDrawInfoText.LimitColor(150_000, 100_000));
        Assert.Equal(new Vector4(1f, 0f, 0f, 1f), WorldAvatarDrawInfoText.LimitColor(300_000, 100_000));
    }

    [Theory]
    [InlineData(999, "999.00")]
    [InlineData(1500, "1.50K")]
    [InlineData(2_340_000, "2.34M")]
    [InlineData(3_000_000_000, "3.00B")]
    public void ReadableNumberMatchesLLStringOps(double value, string expected)
    {
        Assert.Equal(expected, WorldAvatarDrawInfoText.ReadableNumber(value));
    }

    [Fact]
    public void TextFadesFromTwentyMetresOverFive()
    {
        Assert.Equal(1f, WorldAvatarDrawInfoText.Alpha(10f));
        Assert.Equal(1f, WorldAvatarDrawInfoText.Alpha(20f));
        Assert.Equal(0.5f, WorldAvatarDrawInfoText.Alpha(22.5f), 4);
        Assert.Equal(0f, WorldAvatarDrawInfoText.Alpha(30f));
    }

    [Fact]
    public void LinesFollowTheOfficialOrderAndColours()
    {
        var lines = new List<(string Text, Vector4 Color)>();
        WorldAvatarDrawInfoText.Lines(new WorldAvatarDrawInfo(120_000, 45_600, 1500f), 3, impostor: true, 100_000, 1000f, lines);

        Assert.Equal(["120000 Complexity", "3 rank", "VisTris 45.60K", "1500 m^2"], lines.Select(line => line.Text));
        Assert.Equal(1f, lines[0].Color.X);
        Assert.Equal(new Vector4(0.5f, 0.5f, 0.5f, 1f), lines[1].Color);
        Assert.Equal(new Vector4(1f, 0.5f, 0f, 1f), lines[3].Color);

        // No complexity limit: complexity and area are both grey; a full-detail avatar's rank is white.
        WorldAvatarDrawInfoText.Lines(new WorldAvatarDrawInfo(5000, 10, 2f), -1, impostor: false, 0, 1000f, lines);
        Assert.Equal("- rank", lines[1].Text);
        Assert.Equal(Vector4.One, lines[1].Color);
        Assert.Equal(new Vector4(0.5f, 0.5f, 0.5f, 1f), lines[3].Color);
    }
}
