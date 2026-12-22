using System.Numerics;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>AR5/AR6: avatar culling sizes and the finer-cascade caster skip.</summary>
public sealed class AvatarRenderCostTests
{
    /// <summary>The same light-aligned box the directional capture builds (CaptureShadowCascadeCore).</summary>
    private static Matrix4x4 CascadeMatrix(Vector3 center, float extent)
    {
        var light = Vector3.Normalize(new Vector3(0.3f, 1f, 0.2f));
        var view = Matrix4x4.CreateLookAt(center + light * extent * 2.5f, center, Vector3.UnitY);
        var projection = Matrix4x4.CreateOrthographic(extent * 2f, extent * 2f, 0.5f, extent * 4f);
        var bias = Matrix4x4.CreateScale(0.5f, 0.5f, 0.5f) * Matrix4x4.CreateTranslation(0.5f, 0.5f, 0.5f);
        return view * projection * bias;
    }

    [Fact]
    public void CasterNearTheCentreIsCoveredByTheFinerCascade()
    {
        var matrix = CascadeMatrix(Vector3.Zero, 16f);
        Assert.True(WorldViewport.IsInsideCascadeSingleSampleZone(matrix, 16f, 1f, new Vector3(2f, 0f, 3f), 1.25f));
    }

    [Fact]
    public void CasterReachingTheBlendBandIsNotCovered()
    {
        var matrix = CascadeMatrix(Vector3.Zero, 16f);
        // The blend band starts at 0.8 of the 16 m half-extent in light-view axes (Chebyshev). 20 m along world X is at
        // least 19.2 m across the light, so at least 13.6 m on one light-view axis, past 12.8 m.
        Assert.False(WorldViewport.IsInsideCascadeSingleSampleZone(matrix, 16f, 1f, new Vector3(20f, 0f, 0f), 1.25f));
        Assert.False(WorldViewport.IsInsideCascadeSingleSampleZone(matrix, 16f, 1f, new Vector3(40f, 0f, 0f), 1.25f));
    }

    [Fact]
    public void CasterBeyondTheFarPlaneIsNotCovered()
    {
        var matrix = CascadeMatrix(Vector3.Zero, 16f);
        var light = Vector3.Normalize(new Vector3(0.3f, 1f, 0.2f));
        Assert.False(WorldViewport.IsInsideCascadeSingleSampleZone(matrix, 16f, 1f, -light * 40f, 0.5f));
    }

    [Fact]
    public void SizeRadiusCoversTheBoxWithSkinMargin()
    {
        var radius = WorldAvatarOverlayBuilder.AttachmentSizeRadius(new Vector3(-0.01f), new Vector3(0.01f));
        Assert.InRange(radius, 0.03f, 0.04f);
        Assert.Equal(-1f, WorldAvatarOverlayBuilder.AttachmentSizeRadius(new Vector3(float.MaxValue), new Vector3(float.MinValue)));
    }

    [Fact]
    public void SizeSphereUnionHoldsBothAndUnknownStaysUnknown()
    {
        var (center, radius) = WorldAvatarOverlayBuilder.UnionSizeSpheres(new Vector3(-1f, 0f, 0f), 0.1f, new Vector3(1f, 0f, 0f), 0.1f);
        Assert.Equal(1.1f, radius, 3);
        Assert.Equal(0f, center.X, 3);
        var (_, inner) = WorldAvatarOverlayBuilder.UnionSizeSpheres(Vector3.Zero, 1f, new Vector3(0.2f, 0f, 0f), 0.1f);
        Assert.Equal(1f, inner);
        Assert.Equal(-1f, WorldAvatarOverlayBuilder.UnionSizeSpheres(Vector3.Zero, -1f, Vector3.One, 0.1f).Radius);
    }

    [Fact]
    public void CullSizeFallsBackToTheBoundingRadius()
    {
        var batch = new WorldDrawBatch(0, 3, new WorldSurfaceMaterial(), Vector3.Zero, false, []) { BoundingRadius = 1.25f };
        Assert.Equal(1.25f, batch.CullSizeRadius);
        Assert.Equal(0.04f, (batch with { SizeRadius = 0.04f }).CullSizeRadius);
    }

    [Fact]
    public void FullyTransparentBlendFacesCastNoShadow()
    {
        var hidden = new WorldSurfaceMaterial { AlphaMode = WorldAlphaMode.Blend, Color = new Vector4(1f, 1f, 1f, 0f) };
        Assert.True(WorldViewport.IsShadowExcludedMaterial(hidden));
        // A glowing alpha-0 face is still drawn, and so are opaque and partly transparent faces.
        Assert.False(WorldViewport.IsShadowExcludedMaterial(hidden with { Glow = 0.2f }));
        Assert.False(WorldViewport.IsShadowExcludedMaterial(hidden with { Color = new Vector4(1f, 1f, 1f, 0.5f) }));
        Assert.False(WorldViewport.IsShadowExcludedMaterial(new WorldSurfaceMaterial()));
    }
}
