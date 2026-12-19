using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldFocusOffsetTests
{
    private static readonly Vector3 BenchScale = new(4f, 1f, 1f);

    [Fact]
    public void AFarCameraProjectsTheClickOntoTheCentrePlaneInsideThePrim()
    {
        // The facing plane is local Y: a front-face click lands on the centre plane behind the hit.
        var offset = WorldFocusOffset.Calculate(Vector3.Zero, Quaternion.Identity, BenchScale,
            new Vector3(0f, -100f, 0f), Vector3.UnitY, new Vector3(1.5f, -0.5f, 0.2f));

        AssertClose(new Vector3(1.5075f, 0f, 0.201f), offset);
    }

    [Fact]
    public void ACentrePlanePointOutsideThePrimIsPulledBackToItsSurface()
    {
        // A top-edge click projects above the box and is pulled back along the ray onto the edge.
        var offset = WorldFocusOffset.Calculate(Vector3.Zero, Quaternion.Identity, BenchScale,
            new Vector3(0f, -100f, 0f), Vector3.UnitY, new Vector3(1.5f, -0.5f, 0.5f));

        AssertClose(new Vector3(1.5f, -0.5f, 0.5f), offset);
    }

    [Fact]
    public void ACameraInsideThePrimSendsTheUnscaledHitOffset()
    {
        var hit = new Vector3(3f, 2f, 1f);
        var offset = WorldFocusOffset.Calculate(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.7f),
            new Vector3(10f), new Vector3(0.5f, 0.5f, 0.5f), Vector3.UnitX, hit);

        AssertClose(hit, offset);
    }

    [Fact]
    public void TheOffsetIsInRegionAxesForARotatedPrim()
    {
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);
        var position = new Vector3(10f, 10f, 20f);
        var offset = WorldFocusOffset.Calculate(position, rotation, BenchScale,
            position + Vector3.Transform(new Vector3(0f, -100f, 0f), rotation),
            Vector3.Transform(Vector3.UnitY, rotation),
            position + Vector3.Transform(new Vector3(1.5f, -0.5f, 0.2f), rotation));

        AssertClose(Vector3.Transform(new Vector3(1.5075f, 0f, 0.201f), rotation), offset);
    }

    private static void AssertClose(Vector3 expected, Vector3 actual)
    {
        Assert.True(Vector3.Distance(expected, actual) < 0.002f, $"expected {expected}, got {actual}");
    }
}
