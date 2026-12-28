using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class NearDepthSearchTests
{
    [Theory]
    [InlineData(0f, 4)]
    [InlineData(0.01f, 4)]
    [InlineData(0.05f, 2)]
    [InlineData(0.2f, 1)]
    public void APictureTakesFewerFramesWhenTheCameraIsFast(float metresPerFrame, int expected)
    {
        Assert.Equal(expected, WorldLayerMath.SlicesFor(metresPerFrame, 0.12f, 4));
    }

    [Fact]
    public void AnOpenViewLetsTheCameraGoFar()
    {
        var tiles = new int[256];
        tiles[0] = 1000;
        Assert.Equal(WorldLayerMath.MostMetres, WorldLayerMath.MetresFor(tiles, 1000));
    }

    [Fact]
    public void AFewTilesWithWideGapsDoNotCount()
    {
        var tiles = new int[256];
        tiles[0] = 990;
        tiles[255] = 10;
        Assert.Equal(WorldLayerMath.MostMetres, WorldLayerMath.MetresFor(tiles, 1000));
    }

    [Fact]
    public void ThingsCloseByKeepTheCameraShort()
    {
        var near = new int[256];
        near[0] = 800;
        near[255] = 200;
        var further = new int[256];
        further[0] = 800;
        further[40] = 200;

        Assert.Equal(WorldLayerMath.FewestMetres, WorldLayerMath.MetresFor(near, 1000));
        Assert.InRange(WorldLayerMath.MetresFor(further, 1000), 0.1f, 0.2f);
    }

    [Theory]
    [InlineData(GlProfileType.OpenGLES)]
    [InlineData(GlProfileType.OpenGL)]
    public void BothWarpsSearchAndFilterTheSameWay(GlProfileType profile)
    {
        var sources = WorldViewport.GetBetweenShaderSources(profile).Concat(WorldViewport.GetWorldLayerShaderSources(profile)).ToArray();

        Assert.NotEmpty(sources);
        Assert.All(sources, static source =>
        {
            Assert.Contains("vec3 sharpAt(", source.FragmentShader, StringComparison.Ordinal);
            Assert.Contains("= search(uWarp, uBack, ", source.FragmentShader, StringComparison.Ordinal);
            Assert.Contains("colourAt(found)", source.FragmentShader, StringComparison.Ordinal);
        });
        Assert.NotEmpty(WorldViewport.GetNearDepthShaderSources(profile));
    }

    [Theory]
    [InlineData(true, 3.0, 4.0, true, true)]
    [InlineData(false, 3.0, 4.0, true, false)]
    [InlineData(true, 9.0, 4.0, true, false)]
    [InlineData(true, 3.0, 9.0, true, false)]
    [InlineData(true, 3.0, 4.0, false, false)]
    public void OnlyACheapViewRecoversAtRest(bool isMeasured, double gpu, double cpu, bool isReduced, bool expected)
    {
        Assert.Equal(expected, WorldViewport.MayRecoverAtRest(isMeasured, gpu, cpu, 1000.0 / 60.0, isReduced));
    }

    [Fact]
    public void ADropGoesStraightThereAndNeverRaises()
    {
        var detail = new LiteDetailController();
        detail.DropTo(1.0, 0.25);
        Assert.Equal(0.25, detail.Detail);
        detail.DropTo(2.0, 0.75);
        Assert.Equal(0.25, detail.Detail);

        var scale = new DynamicResolutionController();
        Assert.True(scale.DropTo(1.0, 0.6));
        var dropped = scale.Scale;
        Assert.InRange(dropped, 0.5, 0.65);
        Assert.False(scale.DropTo(2.0, 1.0));
        Assert.Equal(dropped, scale.Scale);
    }
}
