using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldObjectFramingTests
{
    [Fact]
    public void DistanceFollowsTheOfficialZoomFormula()
    {
        // LLToolPie CLICK_ACTION_ZOOM: extent.magVec() * PADDING_FACTOR / atan(angle_of_view), with
        // angle_of_view = fov * aspect when the aspect exceeds 1 (lltoolpie.cpp:364-386).
        const float fov = MathF.PI / 3f;
        const float aspect = 1.6f;
        var extent = new Vector3(2f);
        var expected = extent.Length() * 2f / MathF.Atan(fov * aspect);

        var distance = WorldObjectFraming.Distance(extent, aspect, fov);

        Assert.Equal(expected, distance, 3);
        Assert.InRange(distance, 6.6f, 7.0f);
    }

    [Fact]
    public void WiderAspectsFrameCloserAndSquareAspectsUseTheVerticalFov()
    {
        const float fov = MathF.PI / 3f;
        var extent = new Vector3(1f);

        var tall = WorldObjectFraming.Distance(extent, 0.75f, fov);
        var square = WorldObjectFraming.Distance(extent, 1f, fov);
        var wide = WorldObjectFraming.Distance(extent, 1.6f, fov);

        Assert.Equal(square, tall, 5);
        Assert.True(wide < square);
    }

    [Fact]
    public void WorldAxisExtentAppliesTheRotationToTheScale()
    {
        AssertVector(new Vector3(1f, 2f, 3f), WorldObjectFraming.WorldAxisExtent(new Vector3(1f, 2f, 3f), Quaternion.Identity));

        var quarterTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);
        AssertVector(new Vector3(2f, 1f, 3f), WorldObjectFraming.WorldAxisExtent(new Vector3(1f, 2f, 3f), quarterTurn));

        var diagonal = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4f);
        var rotated = WorldObjectFraming.WorldAxisExtent(new Vector3(2f), diagonal);
        Assert.Equal(2f * MathF.Sqrt(2f), rotated.X, 3);
        Assert.Equal(2f * MathF.Sqrt(2f), rotated.Y, 3);
        Assert.Equal(2f, rotated.Z, 3);
    }

    private static void AssertVector(Vector3 expected, Vector3 actual)
    {
        Assert.Equal(expected.X, actual.X, 3);
        Assert.Equal(expected.Y, actual.Y, 3);
        Assert.Equal(expected.Z, actual.Z, 3);
    }
}
