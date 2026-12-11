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

    [Fact]
    public void DirectionalShadowsFollowTheSunOrMoonWhileEitherIsUp()
    {
        // Render-space Y is up. The sun and the moon both cast; only a below-horizon light and the
        // straight-down fallback (neither body up) disable the cascades.
        Assert.True(WorldViewport.HasDirectionalShadowLight(new Vector3(0.4f, 0.8f, 0.7f)));
        Assert.True(WorldViewport.HasDirectionalShadowLight(new Vector3(-0.3f, 0.2f, 0.9f)));
        Assert.False(WorldViewport.HasDirectionalShadowLight(new Vector3(0.4f, -0.6f, 0.7f)));
        Assert.False(WorldViewport.HasDirectionalShadowLight(-Vector3.UnitY));
    }

    [Fact]
    public void SpotShadowCacheOnlyMatchesTheSameLightState()
    {
        var center = new Vector3(10, 20, 5);
        var direction = Vector3.Normalize(new Vector3(0.2f, 0.3f, -0.9f));
        Assert.True(WorldViewport.SpotShadowCaptureMatches(
            center, center + new Vector3(0.005f, 0, 0),
            direction, direction,
            12f, 12.02f,
            0.5f, 0.5005f));

        Assert.False(WorldViewport.SpotShadowCaptureMatches(
            center, center + new Vector3(0.05f, 0, 0),
            direction, direction, 12f, 12f, 0.5f, 0.5f));
        Assert.False(WorldViewport.SpotShadowCaptureMatches(
            center, center,
            direction, Vector3.Normalize(new Vector3(0.4f, 0.3f, -0.9f)), 12f, 12f, 0.5f, 0.5f));
        Assert.False(WorldViewport.SpotShadowCaptureMatches(
            center, center,
            direction, direction, 12f, 12.2f, 0.5f, 0.5f));
        Assert.False(WorldViewport.SpotShadowCaptureMatches(
            center, center,
            direction, direction, 12f, 12f, 0.5f, 0.52f));
    }
}
