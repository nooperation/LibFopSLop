using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldTextureDemandTests
{
    [Fact]
    public void PriorityFollowsProjectedCoverageAndViewCone()
    {
        Assert.Equal(0, WorldTextureAssetService.DemandPriority(0.30f, offScreen: false));
        Assert.Equal(1, WorldTextureAssetService.DemandPriority(0.10f, offScreen: false));
        Assert.Equal(2, WorldTextureAssetService.DemandPriority(0.03f, offScreen: false));
        Assert.Equal(3, WorldTextureAssetService.DemandPriority(0.01f, offScreen: false));
        Assert.Equal(4, WorldTextureAssetService.DemandPriority(0.30f, offScreen: true));
    }

    [Theory]
    [InlineData(0, 2048, 2048)]
    [InlineData(0, 1024, 1024)]
    [InlineData(1, 2048, 512)]
    [InlineData(2, 2048, 256)]
    [InlineData(3, 2048, 128)]
    [InlineData(4, 2048, 128)]
    [InlineData(0, 512, 512)]
    [InlineData(3, 512, 128)]
    public void DecodeDimensionFollowsTheDemandBucket(int priority, int maximum, int expected)
    {
        Assert.Equal(expected, WorldTextureAssetService.SelectDemandDecodeDimension(priority, maximum));
    }
}
