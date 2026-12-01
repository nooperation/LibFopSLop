using System.Numerics;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SlLocationParserTests
{
    [Theory]
    [InlineData("Sandbox Island", "Sandbox Island", 128f, 128f, 25f)]
    [InlineData("Sandbox Island/10/20/30", "Sandbox Island", 10f, 20f, 30f)]
    [InlineData("Sandbox Island/10/20", "Sandbox Island", 10f, 20f, 25f)]
    [InlineData("Region With Spaces/0/255/0", "Region With Spaces", 0f, 255f, 0f)]
    [InlineData("  Sandbox Island/1.5/2.5/3.5  ", "Sandbox Island", 1.5f, 2.5f, 3.5f)]
    public void ParsesRegionAndCoordinates(string input, string region, float x, float y, float z)
    {
        Assert.True(SlLocationParser.TryParse(input, out var destination));
        Assert.Equal(region, destination.RegionName);
        Assert.Equal(new Vector3(x, y, z), destination.Position);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Region/300/10/10")]
    [InlineData("Region/10/300/10")]
    [InlineData("Region/10/10/-1")]
    [InlineData("Region/lots/10")]
    [InlineData("/10/20/30")]
    public void RejectsInvalidDestinations(string input)
    {
        Assert.False(SlLocationParser.TryParse(input, out _));
    }

    [Theory]
    [InlineData("1", "2", "3", 1f, 2f, 3f)]
    [InlineData("0", "255.5", "0", 0f, 255.5f, 0f)]
    public void ParsesVectors(string x, string y, string z, float ex, float ey, float ez)
    {
        Assert.True(SlLocationParser.TryParseVector(x, y, z, out var position));
        Assert.Equal(new Vector3(ex, ey, ez), position);
    }

    [Theory]
    [InlineData("256", "0", "0")]
    [InlineData("0", "-1", "0")]
    [InlineData("0", "0", "-5")]
    [InlineData("abc", "0", "0")]
    public void RejectsOutOfRangeVectors(string x, string y, string z)
    {
        Assert.False(SlLocationParser.TryParseVector(x, y, z, out _));
    }
}
