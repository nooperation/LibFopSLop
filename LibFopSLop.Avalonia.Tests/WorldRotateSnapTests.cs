using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldRotateSnapTests
{
    private const float Degrees = MathF.PI / 180f;

    [Fact]
    public void TickTiersFollowTheOfficialRadii()
    {
        Assert.Equal(0.8f, WorldRotateSnap.TickLengthFactor(0), 4);
        Assert.Equal(0.4f, WorldRotateSnap.TickLengthFactor(8), 4);
        Assert.Equal(0.2f, WorldRotateSnap.TickLengthFactor(4), 4);
        Assert.Equal(0.1f, WorldRotateSnap.TickLengthFactor(2), 4);
        Assert.Equal(0.05f, WorldRotateSnap.TickLengthFactor(1), 4);
        Assert.Equal(0.8f, WorldRotateSnap.TickLengthFactor(48), 4);
    }

    [Fact]
    public void SnapAxisIsTheNextWorldAxisOrTheGridAxisWhenGridRelative()
    {
        Assert.Equal(Vector3.UnitY, WorldRotateSnap.SnapAxis(Vector3.UnitX, Quaternion.Identity, false, out var x));
        Assert.Equal(1, x);
        Assert.Equal(Vector3.UnitZ, WorldRotateSnap.SnapAxis(Vector3.UnitY, Quaternion.Identity, false, out _));
        Assert.Equal(Vector3.UnitX, WorldRotateSnap.SnapAxis(Vector3.UnitZ, Quaternion.Identity, false, out var z));
        Assert.Equal(0, z);

        // A reference grid turned 30 degrees about Z: rotating about its Z snaps from its own X.
        var grid = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 30f * Degrees);
        var gridX = Vector3.Transform(Vector3.UnitX, grid);
        var snap = WorldRotateSnap.SnapAxis(Vector3.UnitZ, grid, true, out _);
        Assert.True(Vector3.Distance(gridX, snap) < 1e-5f);
    }

    [Fact]
    public void ObjectAxisIsTheSignedLocalAxisNearestThePress()
    {
        var saved = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 90f * Degrees);
        // Local +X points along world +Y; a press toward world -Y picks local -X.
        var axis = WorldRotateSnap.ObjectAxisClosestTo(-Vector3.UnitY, saved);
        Assert.True(Vector3.Distance(-Vector3.UnitY, axis) < 1e-5f);
    }

    [Theory]
    [InlineData(30f, 28.125f)]
    [InlineData(-44f, -45f)]
    [InlineData(2f, 0f)]
    [InlineData(93f, 95.625f)]
    public void SnappedRotationLandsTheObjectAxisOnTheNearestStep(float cursorDegrees, float expectedDegrees)
    {
        var constraint = Vector3.UnitZ;
        var snapAxis = WorldRotateSnap.SnapAxis(constraint, Quaternion.Identity, false, out _);
        var cursor = Vector3.Transform(snapAxis, Quaternion.CreateFromAxisAngle(constraint, cursorDegrees * Degrees)) * 5f;

        var rotation = WorldRotateSnap.SnappedRotation(cursor, constraint, snapAxis, snapAxis);

        Assert.Equal(expectedDegrees, rotation / Degrees, 3);
    }

    [Fact]
    public void SnappedRotationIsAbsoluteNotRelativeToTheStart()
    {
        // An object already turned 10 degrees snaps to the same absolute step as an unturned one.
        var constraint = Vector3.UnitZ;
        var snapAxis = Vector3.UnitX;
        var cursor = Vector3.Transform(snapAxis, Quaternion.CreateFromAxisAngle(constraint, 45f * Degrees));
        var turned = Vector3.Transform(snapAxis, Quaternion.CreateFromAxisAngle(constraint, 10f * Degrees));

        var rotation = WorldRotateSnap.SnappedRotation(cursor, constraint, snapAxis, turned);

        Assert.Equal(35f, rotation / Degrees, 3);
    }

    [Fact]
    public void RegimeStartsOutsideTheGuideRing()
    {
        Assert.False(WorldRotateSnap.InSnapRegime(new Vector3(1.9f, 0f, 0f), 1f));
        Assert.True(WorldRotateSnap.InSnapRegime(new Vector3(2.1f, 0f, 0f), 1f));
        Assert.True(WorldRotateSnap.IsEdgeOn(Vector3.UnitZ, Vector3.Normalize(new Vector3(1f, 0f, 0.1f))));
        Assert.False(WorldRotateSnap.IsEdgeOn(Vector3.UnitZ, Vector3.Normalize(new Vector3(1f, 0f, 0.5f))));
    }

    [Fact]
    public void CompassLabelsFollowTheOfficialTable()
    {
        Assert.Equal("East", WorldRotateSnap.TickLabel(0, 0, Vector3.UnitZ, false));
        Assert.Equal("North", WorldRotateSnap.TickLabel(16, 0, Vector3.UnitZ, false));
        Assert.Equal("South", WorldRotateSnap.TickLabel(16, 0, -Vector3.UnitZ, false));
        Assert.Equal("Back", WorldRotateSnap.TickLabel(32, 0, Vector3.UnitZ, true));
        Assert.Equal("Up", WorldRotateSnap.TickLabel(16, 1, Vector3.UnitX, false));
        Assert.Equal("West", WorldRotateSnap.TickLabel(48, 2, Vector3.UnitY, false));
        Assert.Null(WorldRotateSnap.TickLabel(8, 0, Vector3.UnitZ, false));
    }

    [Fact]
    public void EdgeOnPressIsPushedOntoTheGuideSphere()
    {
        // Camera on +X looking at a Z ring edge-on: "up from axis" is X x Z = -Y.
        var press = WorldRotateSnap.EdgeOnPressVector(new Vector3(0f, -1f, 0f), Vector3.UnitX, Vector3.UnitZ, 1f, out var pressUp);
        Assert.Equal(1f, pressUp, 5);
        Assert.Equal(MathF.Sqrt(3f), press.X, 4);
        Assert.Equal(-1f, press.Y, 5);
        Assert.Equal(0f, press.Z, 5);
    }

    [Fact]
    public void EdgeOnFreeDragTurnsAQuarterPerGuideRadius()
    {
        var angle = WorldRotateSnap.EdgeOnFreeAngle(new Vector3(0f, -3f, 0f), Vector3.UnitX, Vector3.UnitZ, 1f, 1f);
        Assert.Equal(-MathF.PI * 0.5f, angle, 4);
    }

    [Fact]
    public void EdgeOnSnapPicksThePlaneTheCursorIsBeyond()
    {
        var eye = new Vector3(10f, 0f, 0f);
        Assert.True(WorldRotateSnap.TryEdgeOnSnapCursor(eye, new Vector3(-10f, 0f, 3f), eye, Vector3.Zero, Vector3.UnitZ, 1f, out var cursor, out var plane));
        Assert.Equal(1, plane);
        Assert.Equal(0f, cursor.Z, 4);

        Assert.True(WorldRotateSnap.TryEdgeOnSnapCursor(eye, new Vector3(-10f, 0f, -3f), eye, Vector3.Zero, Vector3.UnitZ, 1f, out _, out plane));
        Assert.Equal(2, plane);

        // Aiming at the centre (between the planes) stays free.
        Assert.False(WorldRotateSnap.TryEdgeOnSnapCursor(eye, new Vector3(-1f, 0f, 0f), eye, Vector3.Zero, Vector3.UnitZ, 1f, out _, out _));
    }

    [Theory]
    [InlineData(0.27f, 0.2f)]
    [InlineData(-0.27f, -0.2f)]
    public void FreeStepTruncatesTowardZero(float angle, float expected)
    {
        Assert.Equal(expected, WorldRotateSnap.TruncateToStep(angle, 0.1f), 4);
    }
}
