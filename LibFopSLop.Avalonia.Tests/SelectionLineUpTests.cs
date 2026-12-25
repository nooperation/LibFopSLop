using System.Numerics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client.Blueprints;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SelectionLineUpTests
{
    private static UprightBox Box(float low, float high) => new(new Vector3(low, 0, 0), new Vector3(high, 1, 1));

    [Theory]
    [InlineData(LineUpMode.LowSides, new float[] { 0, -4, -9 })]
    [InlineData(LineUpMode.Centres, new float[] { 4.5f, 0.5f, -4.5f })]
    [InlineData(LineUpMode.HighSides, new float[] { 9, 5, 0 })]
    [InlineData(LineUpMode.EvenGaps, new float[] { 0, 0.5f, 0 })]
    [InlineData(LineUpMode.SideBySide, new float[] { 0, -3, -7 })]
    public void MovesEachObjectAlongTheAxis(LineUpMode mode, float[] expected)
    {
        // Sizes 1, 1 and 1 at 0, 4 and 9, but the middle one given first; side by side they end at 3
        var moves = SelectionLineUp.Distances([Box(4, 5), Box(9, 10), Box(0, 1)], 0, mode);
        Assert.Equal([expected[1], expected[2], expected[0]], moves, (a, b) => MathF.Abs(a - b) < 1e-5f);
    }

    [Fact]
    public void EvenGapsOverlapWhenThereIsTooLittleRoom()
    {
        var moves = SelectionLineUp.Distances([Box(0, 4), Box(1, 5), Box(4, 8)], 0, LineUpMode.EvenGaps);
        Assert.Equal([0f, 1f, 0f], moves);
        Assert.Equal([0f], SelectionLineUp.Distances([Box(3, 4)], 0, LineUpMode.Centres));
    }

    [Fact]
    public void ABoxAroundATurnedPrimReachesItsCorners()
    {
        var box = UprightBox.Around(new Vector3(10, 10, 10), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2), new Vector3(4, 2, 1));
        Assert.Equal(9, box.Low.X, 4);
        Assert.Equal(12, box.High.Y, 4);
        Assert.Equal(10.5, box.High.Z, 4);
    }

    [Fact]
    public void SnapsToTheNearestGridPointAndKeepsTheHeight()
    {
        Assert.Equal(new Vector3(10.5f, 11, 22.13f), SelectionLineUp.SnapToGrid(new Vector3(10.25f, 11.2f, 22.13f), 0.5f));
    }
}
