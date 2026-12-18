using System.Numerics;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldImpostorTests
{
    [Fact]
    public void BillboardShaderSourcesProvideCompatibilityVariants()
    {
        var shaders = WorldViewport.GetImpostorBillboardShaderSources();

        Assert.Equal(4, shaders.Count);
        Assert.StartsWith("#version 300 es", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("uViewProjection", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("aPosition", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("aTextureCoordinate", shaders[0].VertexShader, StringComparison.Ordinal);
        Assert.Contains("uImpostorTexture", shaders[0].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("discard", shaders[0].FragmentShader, StringComparison.Ordinal);
        // The official impostor is alpha-tested at 0.01 (lldrawpoolavatar.cpp:498).
        Assert.Contains("color.a < 0.01", shaders[0].FragmentShader, StringComparison.Ordinal);
    }

    [Fact]
    public void BillboardCompatibilityShadersUseGlslEs100Names()
    {
        var shaders = WorldViewport.GetImpostorBillboardShaderSources();

        Assert.Equal("GLSL ES 1.00", shaders[1].Name);
        Assert.Contains("attribute vec3 aPosition", shaders[1].VertexShader, StringComparison.Ordinal);
        Assert.Contains("texture2D", shaders[1].FragmentShader, StringComparison.Ordinal);
        Assert.Contains("gl_FragColor", shaders[1].FragmentShader, StringComparison.Ordinal);
        Assert.Equal("GLSL 1.20", shaders[3].Name);
        Assert.Contains("attribute vec3 aPosition", shaders[3].VertexShader, StringComparison.Ordinal);
    }

    [Fact]
    public void BillboardShadersSampleRatherThanLightTheCard()
    {
        var shaders = WorldViewport.GetImpostorBillboardShaderSources();

        // The bake already contains scene lighting and fog; the card must not run the world
        // material path (no normals, no material uniforms) or avatars would be lit twice.
        foreach (var (_, vertex, fragment) in shaders)
        {
            Assert.DoesNotContain("uSunDirection", vertex, StringComparison.Ordinal);
            Assert.DoesNotContain("uNormal", vertex, StringComparison.Ordinal);
            Assert.DoesNotContain("uSunDirection", fragment, StringComparison.Ordinal);
            Assert.DoesNotContain("uNormal", fragment, StringComparison.Ordinal);
            Assert.DoesNotContain("fog", fragment, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData(0, 4, false, true)]
    [InlineData(3, 4, false, true)]
    [InlineData(4, 4, false, false)]
    [InlineData(4, 4, true, true)]
    [InlineData(5, 4, true, true)]
    [InlineData(6, 4, true, false)]
    [InlineData(7, 4, true, false)]
    public void ImpostorRankHysteresisRetainsExistingCardsWithinTheWindow(
        int rank,
        int limit,
        bool wasActive,
        bool expected)
    {
        // The nearest `limit` ranks enter immediately; an already-active avatar survives while it stays
        // within `limit + ImpostorRankHysteresis` (2) ranks, so small distance changes do not flap LOD.
        Assert.Equal(expected, WorldViewport.ShouldKeepImpostorActive(rank, limit, wasActive, 2));
    }

    [Theory]
    [InlineData(11, false, false)]
    [InlineData(12, false, true)]
    [InlineData(20, false, true)]
    [InlineData(11, true, true)]
    [InlineData(10, true, true)]
    [InlineData(9, true, false)]
    public void AvatarsPastTheFullDetailRankAreForcedCardsWithHysteresis(int rank, bool wasForced, bool expected)
    {
        // V5: every built avatar past RenderAvatarMaxNonImpostors (12) is a card; a card stays one until
        // it is two ranks inside the full set.
        Assert.Equal(expected, WorldViewport.ShouldForceImpostor(rank, 12, wasForced, 2));
    }

    [Fact]
    public void CardAvatarsAreBuiltPastTheFullDetailLimitAndFitThePool()
    {
        Assert.Equal(
            WorldAvatarOverlayBuilder.DefaultMaximumRemoteAvatars + WorldAvatarOverlayBuilder.DefaultMaximumCardAvatars,
            WorldAvatarOverlayBuilder.DefaultMaximumBuiltRemoteAvatars);
        Assert.True(WorldViewport.ForcedImpostorMinimumDistance < WorldViewport.DefaultImpostorMinimumDistance);
    }

    [Fact]
    public void FullDetailRankPutsVisibleAvatarsFirstThenLargerOnScreen()
    {
        var eye = Vector3.Zero;
        var forward = Vector3.UnitZ;
        var halfDiagonal = 0.7f;
        var cosHalfDiagonal = MathF.Cos(halfDiagonal);

        // Behind the camera at 3 m, ahead at 20 m, a giant ahead at 30 m, a small avatar ahead at 10 m.
        var behind = WorldViewport.RankImpostorView(eye, forward, cosHalfDiagonal, halfDiagonal, new Vector3(0, 0, -3), 1f);
        var ahead = WorldViewport.RankImpostorView(eye, forward, cosHalfDiagonal, halfDiagonal, new Vector3(0, 0, 20), 1f);
        var giant = WorldViewport.RankImpostorView(eye, forward, cosHalfDiagonal, halfDiagonal, new Vector3(0, 0, 30), 3f);
        var near = WorldViewport.RankImpostorView(eye, forward, cosHalfDiagonal, halfDiagonal, new Vector3(0, 0, 10), 1f);
        Assert.False(behind.Visible);
        Assert.True(ahead.Visible);
        Assert.True(giant.Visible);

        // Just outside the cone, but the bounding sphere reaches into it.
        var edge = WorldViewport.RankImpostorView(eye, forward, cosHalfDiagonal, halfDiagonal, new Vector3(MathF.Sin(0.75f) * 5, 0, MathF.Cos(0.75f) * 5), 1f);
        Assert.True(edge.Visible);

        var ranks = new List<WorldViewport.ImpostorRank>
        {
            new(Guid.NewGuid(), 3f, behind.Visible, behind.PixelArea),
            new(Guid.NewGuid(), 20f, ahead.Visible, ahead.PixelArea),
            new(Guid.NewGuid(), 30f, giant.Visible, giant.PixelArea),
            new(Guid.NewGuid(), 10f, near.Visible, near.PixelArea),
        };
        ranks.Sort(WorldViewport.CompareImpostorRank);

        Assert.Equal([10f, 30f, 20f, 3f], ranks.Select(rank => rank.Distance));
    }
}
