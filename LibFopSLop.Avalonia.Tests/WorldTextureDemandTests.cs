using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldTextureDemandTests
{
    [Theory]
    [InlineData(128, 512, true, 256)]
    [InlineData(256, 512, true, 256)]
    [InlineData(512, 512, true, 512)]
    [InlineData(1024, 512, true, 512)]
    [InlineData(128, 128, true, 128)]
    [InlineData(128, 1024, false, 1024)]
    public void LiteModeLooksUpWhatItUploads(int wanted, int largest, bool fitting, int expected)
    {
        Assert.Equal(expected, WorldTextureAssetService.SelectWarmDimension(wanted, largest, fitting));
    }

    [Theory]
    [InlineData(0f, 5000, 5000, 1.0, true)]
    [InlineData(0f, 5000, 5000, 3.0, false)]
    [InlineData(0.5f, 5000, 5000, 1.0, false)]
    [InlineData(0f, 5100, 5000, 1.0, true)]
    [InlineData(0f, 5200, 5000, 1.0, false)]
    [InlineData(0f, 40, 0, 1.0, false)]
    public void TheDetailScanWaitsOnlyForAStandingCameraInASettledScene(float moved, int objects, int objectsThen, double seconds, bool waits)
    {
        Assert.Equal(waits, LibFopSLop.Avalonia.ViewModels.MainViewModel.CanDelayLodScan(moved, objects, objectsThen, seconds));
    }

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
    [InlineData(true, false, false, 1024)]
    [InlineData(false, true, false, 1024)]
    [InlineData(false, false, false, 512)]
    [InlineData(true, false, true, 512)]
    [InlineData(false, true, true, 512)]
    [InlineData(false, false, true, 256)]
    public void SkinsAreHalfAsLargeInLiteMode(bool isSelf, bool isNear, bool lite, int expected) =>
        Assert.Equal(expected, WorldTextureAssetService.SelectBakeDimension(isSelf, isNear, lite));

    [Theory]
    [InlineData(256, 64 * 1024)]
    [InlineData(512, 256 * 1024)]
    public void TheStartOfASkinGrowsWithItsPixels(int dimension, int expected) =>
        Assert.Equal(expected, WorldTextureAssetService.SelectBakeStart(dimension));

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
    [InlineData(-1, 512, 512)]
    [InlineData(0, 512, 512)]
    [InlineData(1, 1024, 512)]
    [InlineData(2, 512, 256)]
    [InlineData(3, 512, 128)]
    [InlineData(4, 512, 256)]
    [InlineData(9, 512, 256)]
    public void LiteFirstDecodeFollowsTheDemandBucketAndKeepsOffScreenTexturesUsable(int bucket, int maximum, int expected)
    {
        // Bucket 4 is "referenced by a built mesh but off screen": it starts as a medium surface, not the
        // smallest, so turning the camera shows something usable before the upgrade arrives.
        var priority = LibFopSLop.Avalonia.ViewModels.MainViewModel.LiteFirstDecodePriority(bucket);
        Assert.InRange(priority, 0, 4);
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

    [Fact]
    public void AHeldReloadIsOnlyDroppedWhenItsPayloadIsBack()
    {
        // First load of a deferred texture: anything the scene holds by now arrived through another request.
        Assert.False(LibFopSLop.Avalonia.ViewModels.MainViewModel.ShouldSkipHeldTextureLoad(present: false, payloadReleased: false, heldAsReload: false));
        Assert.True(LibFopSLop.Avalonia.ViewModels.MainViewModel.ShouldSkipHeldTextureLoad(present: true, payloadReleased: false, heldAsReload: false));
        Assert.True(LibFopSLop.Avalonia.ViewModels.MainViewModel.ShouldSkipHeldTextureLoad(present: true, payloadReleased: true, heldAsReload: false));

        // A reload after GPU eviction: the record was there all along with its payload released, and dropping
        // the load on that account left the surface untextured until the renderer asked again.
        Assert.False(LibFopSLop.Avalonia.ViewModels.MainViewModel.ShouldSkipHeldTextureLoad(present: true, payloadReleased: true, heldAsReload: true));
        Assert.True(LibFopSLop.Avalonia.ViewModels.MainViewModel.ShouldSkipHeldTextureLoad(present: true, payloadReleased: false, heldAsReload: true));
        Assert.False(LibFopSLop.Avalonia.ViewModels.MainViewModel.ShouldSkipHeldTextureLoad(present: false, payloadReleased: false, heldAsReload: true));
    }

    [Fact]
    public void DecodedFaceMaterialsAreSharedByTheBytesTheyCameFrom()
    {
        var color = new System.Numerics.Vector4(0.62f, 0.58f, 0.52f, 1f);
        byte[] entry = [1, 2, 3, 4, 5, 6, 7, 8, 9];
        var animation = new byte[16];
        animation[0] = 1;
        var key = new LibFopSLop.Avalonia.ViewModels.MainViewModel.FaceMaterialContentKey(entry, null, 0, color);

        // Another array with the same bytes (a cached row restored again, or a copied prim) is the same key.
        var same = new LibFopSLop.Avalonia.ViewModels.MainViewModel.FaceMaterialContentKey((byte[])entry.Clone(), null, 0, color);
        Assert.Equal(key, same);
        Assert.Equal(key.GetHashCode(), same.GetHashCode());
        // A block that is not a 16-byte animation decodes like none.
        Assert.Equal(key, new LibFopSLop.Avalonia.ViewModels.MainViewModel.FaceMaterialContentKey(entry, new byte[3], 0, color));

        byte[] changed = [1, 2, 3, 4, 5, 6, 7, 8, 10];
        Assert.NotEqual(key, new LibFopSLop.Avalonia.ViewModels.MainViewModel.FaceMaterialContentKey(changed, null, 0, color));
        Assert.NotEqual(key, new LibFopSLop.Avalonia.ViewModels.MainViewModel.FaceMaterialContentKey(entry, animation, 0, color));
        Assert.NotEqual(key, new LibFopSLop.Avalonia.ViewModels.MainViewModel.FaceMaterialContentKey(entry, null, 6, color));
        Assert.NotEqual(key, new LibFopSLop.Avalonia.ViewModels.MainViewModel.FaceMaterialContentKey(entry, null, 0, color with { X = 0.5f }));
        Assert.Equal(
            new LibFopSLop.Avalonia.ViewModels.MainViewModel.FaceMaterialContentKey(entry, animation, 0, color),
            new LibFopSLop.Avalonia.ViewModels.MainViewModel.FaceMaterialContentKey(entry, (byte[])animation.Clone(), 0, color));
    }

    [Theory]
    // 64 m draw distance plus the 32 m margin: an object's nearest point decides.
    [InlineData(90f, 0f, 64f, false)]
    [InlineData(96f, 0f, 64f, false)]
    [InlineData(97f, 0f, 64f, true)]
    [InlineData(120f, 30f, 64f, false)]
    [InlineData(140f, 30f, 64f, true)]
    [InlineData(200f, 0f, 256f, false)]
    // A position that is not known is never out of range, and a bad radius or distance does not widen it.
    [InlineData(float.NaN, 0f, 64f, false)]
    [InlineData(float.PositiveInfinity, 0f, 64f, false)]
    [InlineData(97f, -5f, 64f, true)]
    [InlineData(40f, 0f, -1f, true)]
    public void LiteGeometryLoadsWithinTheDrawDistancePlusAMargin(float distance, float radius, float drawDistance, bool beyond)
    {
        Assert.Equal(beyond, LibFopSLop.Avalonia.ViewModels.MainViewModel.IsBeyondLiteGeometryRange(distance, radius, drawDistance));
    }

    [Fact]
    public void DemandScalesAreOneOutsideLiteMode()
    {
        Assert.Equal((1f, 1f), LibFopSLop.Avalonia.ViewModels.MainViewModel.SelectTextureDemandScales(false, 0.5f, 0.4f));
    }

    [Theory]
    [InlineData(0.5f, 1f, 0.5f, 0.5f)]
    [InlineData(0.5f, 0.5f, 0.25f, 0.5f)]
    [InlineData(1f, 2f, 2f, 1f)]
    [InlineData(0.5f, 100f, 2f, 0.5f)]
    [InlineData(0.5f, 0f, 0.5f, 0.5f)]
    [InlineData(0.5f, float.NaN, 0.5f, 0.5f)]
    public void LiteDemandScalesPutTheObjectEstimateInRenderedPixels(float liteScale, float focalScale, float expectedObject, float expectedDrawn)
    {
        // The drawn size already carries the focal length; only the object-level estimate needs it.
        var (objectScale, drawnScale) = LibFopSLop.Avalonia.ViewModels.MainViewModel.SelectTextureDemandScales(true, liteScale, focalScale);
        Assert.Equal(expectedObject, objectScale, 4);
        Assert.Equal(expectedDrawn, drawnScale, 4);
    }

    [Theory]
    [InlineData(null, 0.5f)]
    [InlineData("", 0.5f)]
    [InlineData("1", 1f)]
    [InlineData("0.35", 0.35f)]
    [InlineData("0", 0.125f)]
    [InlineData("7", 1f)]
    [InlineData("half", 0.5f)]
    public void LiteTextureScaleOverrideIsClampedAndDefaultsToHalf(string? value, float expected)
    {
        Assert.Equal(expected, LibFopSLop.Avalonia.ViewModels.MainViewModel.ParseLiteTextureDemandScale(value), 4);
    }

    [Fact]
    public void HalvingTheProjectedSizeMovesASurfaceOneBucketDownAtMost()
    {
        // 0.25 / 0.08 / 0.02 are more than a factor of two apart, so a 0.5 demand scale never skips a bucket.
        foreach (var projected in new[] { 1f, 0.3f, 0.25f, 0.1f, 0.08f, 0.03f, 0.02f, 0.005f })
        {
            var full = WorldTextureAssetService.DemandPriority(projected, offScreen: false);
            var half = WorldTextureAssetService.DemandPriority(projected * 0.5f, offScreen: false);
            Assert.InRange(half - full, 0, 1);
        }
    }
}
