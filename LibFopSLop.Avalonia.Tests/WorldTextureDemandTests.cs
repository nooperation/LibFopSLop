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

    [Fact]
    public void BakesRedecodeOnlyWhenTheWantedSizeAddsOrDropsTexels()
    {
        // V11: nearby remote avatars ask for 1024 bakes; far ones drop back to 512.
        var clamped = new LibFopSLop.Avalonia.World.WorldTextureAsset(Guid.NewGuid(), 512, 512, [], HasAlpha: false);
        var small = clamped with { Width = 256, Height = 256 };
        var large = clamped with { Width = 1024, Height = 1024 };

        // Upgrade: clamped at 512 with a larger (or unknown) source.
        Assert.True(WorldTextureAssetService.ShouldRedecodeBake(512, clamped, 1024, sourceDimension: 2048));
        Assert.True(WorldTextureAssetService.ShouldRedecodeBake(512, clamped, 1024, sourceDimension: 0));
        // No gain: the source is 512, or the decode was already the whole (smaller) source.
        Assert.False(WorldTextureAssetService.ShouldRedecodeBake(512, clamped, 1024, sourceDimension: 512));
        Assert.False(WorldTextureAssetService.ShouldRedecodeBake(512, small, 1024, sourceDimension: 0));
        // Downgrade only when the cached decode is larger than the new cap.
        Assert.True(WorldTextureAssetService.ShouldRedecodeBake(1024, large, 512, sourceDimension: 2048));
        Assert.False(WorldTextureAssetService.ShouldRedecodeBake(1024, clamped, 512, sourceDimension: 512));
        Assert.False(WorldTextureAssetService.ShouldRedecodeBake(512, clamped, 512, sourceDimension: 2048));
        Assert.False(WorldTextureAssetService.ShouldRedecodeBake(null, clamped, 1024, sourceDimension: 2048));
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

    [Theory]
    [InlineData(0, true, false, true)]
    [InlineData(1, true, false, true)]
    [InlineData(2, true, false, false)]
    [InlineData(3, true, false, false)]
    [InlineData(0, false, false, false)]
    [InlineData(0, true, true, false)]
    public void OnlyDemandedUnrefinedPreviewsAreRefined(
        int priority,
        bool progressivePreview,
        bool alreadyRefined,
        bool expected)
    {
        // The background refine pulls the whole asset only for near/large buckets; distant and tiny
        // surfaces keep their compact preview, and a preview is refined at most once.
        Assert.Equal(
            expected,
            WorldTextureAssetService.ShouldRefinePreview(priority, progressivePreview, alreadyRefined));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("1", true)]
    [InlineData("2", true)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("off", false)]
    public void ProgressivePreviewsAreOnByDefaultWithAnOptOut(string? environmentValue, bool expected)
    {
        Assert.Equal(expected, WorldTextureAssetService.IsProgressiveTexturesEnabled(environmentValue));
    }

    [Theory]
    [InlineData(-1L, 8192, true, WorldTextureAssetService.ProgressiveRangeDecision.Preview)]
    [InlineData(40000L, 8192, true, WorldTextureAssetService.ProgressiveRangeDecision.DownloadWholeAsset)]
    [InlineData(40000L, 8192, false, WorldTextureAssetService.ProgressiveRangeDecision.Preview)]
    [InlineData(40000L, 40000, true, WorldTextureAssetService.ProgressiveRangeDecision.DecodeWholeAsset)]
    [InlineData(200000L, 8192, true, WorldTextureAssetService.ProgressiveRangeDecision.Preview)]
    public void ProgressiveRangeDecisionsSkipPreviewsForSmallOrCompleteAssets(
        long totalBytes,
        int receivedBytes,
        bool willRefine,
        WorldTextureAssetService.ProgressiveRangeDecision expected)
    {
        // A preview decode is thrown away once the full asset arrives. A small asset
        // that the demand pass will refine anyway (one preview decode plus one full decode) is cheaper
        // to download whole; a small non-refined asset keeps its preview because it saves the whole
        // download for the same single decode. A response that already holds the whole asset is
        // decoded once without a preview label.
        Assert.Equal(
            expected,
            WorldTextureAssetService.DecideProgressiveRange(
                totalBytes < 0 ? null : totalBytes,
                receivedBytes,
                willRefine));
    }
}
