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
    [InlineData(0, 1.5f)]
    [InlineData(1, 0.75f)]
    [InlineData(2, 0.5f)]
    [InlineData(3, 0.25f)]
    public void MinimumBatchPixelRadiusTightensWithQuality(int qualityLevel, float expected)
    {
        Assert.Equal(expected, WorldViewport.SelectQualityMinimumPixelRadius(qualityLevel));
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
