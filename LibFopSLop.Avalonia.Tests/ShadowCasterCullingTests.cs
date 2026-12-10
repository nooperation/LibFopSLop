using System.Numerics;
using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ShadowCasterCullingTests
{
    [Fact]
    public void UnboundedPassesKeepEveryCaster()
    {
        Assert.True(WorldViewport.IsShadowCasterVisible(
            new Vector3(100, 0, 0),
            boundingRadius: 2,
            center: null,
            radius: 10,
            coneDirection: null,
            coneCosine: -2));
    }

    [Fact]
    public void DistanceAndConeCullOutsideCasters()
    {
        var center = Vector3.Zero;
        Assert.True(WorldViewport.IsShadowCasterVisible(
            new Vector3(5, 0, 0), 0.5f, center, 10, Vector3.UnitX, 0.5f));
        Assert.False(WorldViewport.IsShadowCasterVisible(
            new Vector3(12, 0, 0), 0.5f, center, 10, Vector3.UnitX, 0.5f));
        Assert.False(WorldViewport.IsShadowCasterVisible(
            new Vector3(-5, 0, 0), 0.5f, center, 10, Vector3.UnitX, 0.5f));
    }

    [Fact]
    public void BoundingRadiusKeepsPartiallyVisibleCasters()
    {
        var offAxis = new Vector3(10, 10, 0);
        Assert.True(WorldViewport.IsShadowCasterVisible(
            offAxis, 1.5f, Vector3.Zero, 20, Vector3.UnitX, 0.8f));
        Assert.False(WorldViewport.IsShadowCasterVisible(
            offAxis, 0.1f, Vector3.Zero, 20, Vector3.UnitX, 0.8f));
    }
}
