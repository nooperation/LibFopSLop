using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldDebugBeaconTests
{
    [Fact]
    public void FaintPassMatchesTheOfficialLongCross()
    {
        var segments = new List<WorldDebugBeaconSegment>();
        WorldDebugBeaconGeometry.AppendSegments(Vector3.Zero, faint: true, segments);

        // Three cross lines plus the twelve edges of draw_line_cube.
        Assert.Equal(15, segments.Count);
        Assert.Equal(-2f, segments[0].Start.X);
        Assert.Equal(2f, segments[0].End.X);
        Assert.Equal(-2f, segments[1].Start.Y);
        Assert.Equal(2f, segments[1].End.Y);
        Assert.Equal(-50f, segments[2].Start.Z);
        Assert.Equal(50f, segments[2].End.Z);
        foreach (var edge in segments.Skip(3))
        {
            Assert.InRange(edge.Start.X, -0.05f, 0.05f);
            Assert.InRange(edge.Start.Y, -0.05f, 0.05f);
            Assert.InRange(edge.Start.Z, -0.05f, 0.05f);
        }
    }

    [Fact]
    public void CrispPassUsesTheHalfMetreCross()
    {
        var segments = new List<WorldDebugBeaconSegment>();
        WorldDebugBeaconGeometry.AppendSegments(new Vector3(10, 20, 30), faint: false, segments);

        Assert.Equal(15, segments.Count);
        Assert.Equal(new Vector3(9.5f, 20, 30), segments[0].Start);
        Assert.Equal(new Vector3(10.5f, 20, 30), segments[0].End);
        Assert.Equal(new Vector3(10, 19.5f, 30), segments[1].Start);
        Assert.Equal(new Vector3(10, 20, 29.5f), segments[2].Start);
        Assert.Equal(new Vector3(10, 20, 30.5f), segments[2].End);
    }

    [Fact]
    public void RibbonIsCameraFacingAndSizedInPixels()
    {
        var vertices = new List<float>();
        var appended = WorldDebugBeaconGeometry.AppendRibbon(
            vertices,
            new Vector3(-1, 0, 0),
            new Vector3(1, 0, 0),
            new Vector3(0, 0, -10),
            fieldOfViewRadians: MathF.PI / 3f,
            pixelHeight: 800,
            widthPixels: 6);

        Assert.True(appended);
        Assert.Equal(36, vertices.Count);
        // 2 * 10 m * tan(30 degrees) / 800 px * 6 px / 2 = 0.0433 m half-width.
        var expectedHalfWidth = 2f * 10f * MathF.Tan(MathF.PI / 6f) / 800f * 6f * 0.5f;
        for (var vertex = 0; vertex < 6; vertex++)
        {
            var offset = vertex * 6;
            Assert.InRange(vertices[offset], -1f, 1f);
            Assert.InRange(MathF.Abs(vertices[offset + 1]), expectedHalfWidth - 0.0001f, expectedHalfWidth + 0.0001f);
            Assert.Equal(0f, vertices[offset + 2]);
            Assert.Equal(0f, vertices[offset + 3]);
            Assert.Equal(0f, vertices[offset + 4]);
            Assert.Equal(0f, vertices[offset + 5]);
        }
    }

    [Fact]
    public void DegenerateSegmentsDoNotEmitGeometry()
    {
        var vertices = new List<float>();
        Assert.False(WorldDebugBeaconGeometry.AppendRibbon(
            vertices,
            Vector3.Zero,
            Vector3.Zero,
            new Vector3(0, 0, -10),
            MathF.PI / 3f,
            800,
            6));
        Assert.Empty(vertices);
    }

    [Fact]
    public void BeaconsDefaultToThePathfindingRedAndSixPixels()
    {
        var beacon = new WorldDebugBeacon { Position = Vector3.Zero };
        Assert.Equal(new Vector4(1f, 0.2f, 0.2f, 1f), beacon.Color);
        Assert.Equal(6f, beacon.WidthPixels);
        Assert.Equal(string.Empty, beacon.Label);
    }
}
