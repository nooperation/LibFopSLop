using System.Numerics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.Tests;

public sealed class TextureFitTests
{
    [Fact]
    public void StretchingChangesOnlyPlanarFacesAndKeepingTheSizeOnlyTheOthers()
    {
        var before = new Vector3(1, 1, 1);
        var after = new Vector3(2, 4, 8);
        Assert.Null(TextureFit.Ratio(0, 0, before, after, stretch: true));
        Assert.Null(TextureFit.Ratio(0, 1, before, after, stretch: false));
        Assert.Equal(new Vector2(0.5f, 0.25f), TextureFit.Ratio(0, 1, before, after, stretch: true));
        Assert.Equal(new Vector2(2, 4), TextureFit.Ratio(0, 0, before, after, stretch: false));
    }

    [Theory]
    [InlineData(0, 2, 4)]
    [InlineData(1, 2, 8)]
    [InlineData(2, 4, 8)]
    [InlineData(3, 2, 8)]
    [InlineData(4, 4, 8)]
    [InlineData(5, 2, 4)]
    public void AFaceFollowsTheSidesItLiesAlong(int face, float s, float t)
    {
        Assert.Equal(new Vector2(s, t), TextureFit.Ratio(face, 0, Vector3.One, new Vector3(2, 4, 8), stretch: false));
    }

    [Fact]
    public void AFaceWhoseSidesDidNotChangeStays()
    {
        Assert.Null(TextureFit.Ratio(0, 0, Vector3.One, new Vector3(1, 1, 3), stretch: false));
        Assert.Null(TextureFit.Ratio(0, 0, Vector3.Zero, Vector3.One, stretch: false));
    }

    [Fact]
    public void TheMiddleOfAMaterialStaysWhereItIs()
    {
        var before = new PbrTextureTransform(new Vector2(0.1f, 0.2f), new Vector2(1, 2), 0);
        var after = TextureFit.Fit(before, new Vector2(3, 0.5f));
        Assert.Equal(new Vector2(3, 1), after.Scale);
        var middle = new Vector2(0.5f, 0.5f);
        var moved = middle * after.Scale + after.Offset - (middle * before.Scale + before.Offset);
        Assert.Equal(0, moved.X - MathF.Round(moved.X), 4);
        Assert.Equal(0, moved.Y - MathF.Round(moved.Y), 4);
    }
}
