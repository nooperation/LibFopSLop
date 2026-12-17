using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class QualityPresetTests
{
    [Theory]
    [InlineData(0, 64f)]
    [InlineData(1, 96f)]
    [InlineData(2, 160f)]
    [InlineData(3, 256f)]
    public void DrawDistanceFollowsTheQualityPresets(int qualityLevel, float expected)
    {
        Assert.Equal(expected, WorldViewport.SelectQualityDrawDistance(qualityLevel));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void MinimumBatchPixelRadiusMatchesTheOfficialCullArea(int qualityLevel)
    {
        // FORCE_CULL_AREA: faces whose pixel circle covers 8 px or less are not built (R32).
        var radius = WorldViewport.SelectQualityMinimumPixelRadius(qualityLevel);
        Assert.Equal(8f, MathF.PI * radius * radius, 3);
    }

    [Fact]
    public void UltraKeepsSmallerDetailsThanTheOfficialCull()
    {
        Assert.Equal(0.25f, WorldViewport.SelectQualityMinimumPixelRadius(3));
    }

    [Theory]
    [InlineData(0, 512)]
    [InlineData(1, 1024)]
    [InlineData(2, 1024)]
    [InlineData(3, 2048)]
    public void TextureDecodeDimensionFollowsTheQualityPresets(int qualityLevel, int expected)
    {
        Assert.Equal(expected, WorldTextureAssetService.SelectDecodeDimension(qualityLevel));
    }

    [Theory]
    [InlineData(0, 1024)]
    [InlineData(1, 1024)]
    [InlineData(2, 1024)]
    [InlineData(3, 2048)]
    public void DirectionalShadowResolutionDoublesForUltra(int qualityLevel, int expected)
    {
        Assert.Equal(expected, WorldViewport.SelectQualityShadowMapSize(qualityLevel));
    }

    [Theory]
    [InlineData(0, 512)]
    [InlineData(1, 512)]
    [InlineData(2, 512)]
    [InlineData(3, 1024)]
    public void SpotShadowResolutionDoublesForUltra(int qualityLevel, int expected)
    {
        Assert.Equal(expected, WorldViewport.SelectQualitySpotShadowMapSize(qualityLevel));
    }

    [Theory]
    [InlineData(0, 128)]
    [InlineData(1, 128)]
    [InlineData(2, 128)]
    [InlineData(3, 256)]
    public void ProbeCaptureResolutionDoublesForUltra(int qualityLevel, int expected)
    {
        Assert.Equal(expected, WorldViewport.SelectQualityProbeCaptureSize(qualityLevel));
    }
}
