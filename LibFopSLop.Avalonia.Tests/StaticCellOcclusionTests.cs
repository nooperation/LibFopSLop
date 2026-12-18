using System.Numerics;
using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class StaticCellOcclusionTests
{
    [Fact]
    public void CameraInsideTheProxyCubeOrItsMarginIsNeverOccluded()
    {
        var center = new Vector3(16, 20, -16);
        const float radius = 24f;

        // Inside the cube, including its corners (outside the bounding sphere but inside the tested box).
        Assert.True(WorldViewport.CameraInsideOcclusionProxy(center, radius, center));
        Assert.True(WorldViewport.CameraInsideOcclusionProxy(center, radius, center + new Vector3(23f, -23f, 23f)));
        // Within the official 0.5 m fudge plus the 0.1 m near plane.
        Assert.True(WorldViewport.CameraInsideOcclusionProxy(center, radius, center + new Vector3(24.55f, 0, 0)));
        // Beyond it on any one axis.
        Assert.False(WorldViewport.CameraInsideOcclusionProxy(center, radius, center + new Vector3(24.65f, 0, 0)));
        Assert.False(WorldViewport.CameraInsideOcclusionProxy(center, radius, center + new Vector3(0, 0, -30f)));
    }
}
