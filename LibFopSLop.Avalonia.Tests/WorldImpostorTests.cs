using LibFopSLop.Avalonia.Controls;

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
        Assert.Contains("color.a < 0.02", shaders[0].FragmentShader, StringComparison.Ordinal);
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
}
