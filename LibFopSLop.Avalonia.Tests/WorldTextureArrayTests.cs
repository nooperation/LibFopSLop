using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldTextureArrayTests
{
    private const int Bc1 = 0x83F1;

    [Theory]
    [InlineData(128, 128, true)]
    [InlineData(1024, 1024, true)]
    [InlineData(64, 64, true)]
    [InlineData(512, 256, true)]
    [InlineData(64, 128, true)]
    [InlineData(4, 4, true)]
    [InlineData(2, 2, false)]
    [InlineData(2048, 2048, false)]
    [InlineData(1024, 2048, false)]
    [InlineData(384, 384, false)]
    [InlineData(512, 384, false)]
    public void PowerOfTwoShapesUpTo1024UseArrays(int width, int height, bool eligible)
    {
        Assert.Equal(eligible, WorldTextureArrayAllocator.IsEligibleShape(width, height, 8));
    }

    [Fact]
    public void RareShapesStartWithSmallPagesAndGrow()
    {
        var allocator = new WorldTextureArrayAllocator { MaximumLayers = WorldTextureArrayAllocator.LayerCeiling };
        Assert.True(WorldTextureArrayAllocator.IsCommonShape(256, 256));
        Assert.False(WorldTextureArrayAllocator.IsCommonShape(256, 128));
        Assert.False(WorldTextureArrayAllocator.IsCommonShape(64, 64));

        // A 32x32 BC1 chain is ~700 bytes: 32 layers, then 64, 128...
        var tiny = new WorldTextureArrayClass(Bc1, 32, 32, 6);
        var capacities = new List<int>();
        for (var index = 0; index < 4; index++)
        {
            capacities.Add(allocator.AddPage(tiny, 700).Capacity);
        }

        Assert.Equal([32, 64, 128, 256], capacities);

        // A large rare shape is bounded by the 1 MB first page, never below the four-layer minimum.
        var wide = new WorldTextureArrayClass(Bc1, 1024, 512, 10);
        Assert.Equal(WorldTextureArrayAllocator.MinimumLayers, allocator.NextPageCapacity(wide, 350_000));
        var narrow = new WorldTextureArrayClass(Bc1, 128, 64, 8);
        Assert.Equal(WorldTextureArrayAllocator.RareFirstPageLayers, allocator.NextPageCapacity(narrow, 5_500));
    }

    [Fact]
    public void PagesGrowFromSmallToTheMaximumAndRespectTheLayerLimits()
    {
        var allocator = new WorldTextureArrayAllocator();
        var shape = new WorldTextureArrayClass(Bc1, 512, 512, 8);
        const long LayerBytes = 175_000;

        // 4 MB first page, then doubling up to 64 MB, within the default 256-layer limit.
        Assert.Equal((int)(WorldTextureArrayAllocator.FirstPageBytes / LayerBytes), allocator.NextPageCapacity(shape, LayerBytes));
        var capacities = new List<int>();
        for (var index = 0; index < 5; index++)
        {
            capacities.Add(allocator.AddPage(shape, LayerBytes).Capacity);
        }

        Assert.Equal([23, 47, 95, 191, 256], capacities);
        Assert.Equal(capacities.Sum(capacity => capacity * LayerBytes), allocator.PageBytes);

        // Tiny layers stop at the GL guarantee; huge ones still get a few layers.
        var small = new WorldTextureArrayClass(Bc1, 128, 128, 6);
        Assert.Equal(allocator.MaximumLayers, allocator.NextPageCapacity(small, 10_000));

        // A context with D3D11's 2048 layers lets a 64 MB page hold far more of them.
        allocator.MaximumLayers = WorldTextureArrayAllocator.LayerCeiling;
        Assert.Equal(383, allocator.AddPage(shape, LayerBytes).Capacity);
        var huge = new WorldTextureArrayClass(Bc1, 1024, 1024, 9);
        Assert.Equal(WorldTextureArrayAllocator.MinimumLayers, allocator.NextPageCapacity(huge, 8_000_000));
    }

    [Fact]
    public void LitePagesStopGrowingSooner()
    {
        var allocator = new WorldTextureArrayAllocator
        {
            MaximumLayers = WorldTextureArrayAllocator.LayerCeiling,
            PageByteLimit = WorldTextureArrayAllocator.LitePageBytes,
        };
        var shape = new WorldTextureArrayClass(Bc1, 512, 512, 8);
        var capacities = new List<int>();
        for (var index = 0; index < 5; index++)
        {
            capacities.Add(allocator.AddPage(shape, 175_000).Capacity);
        }

        Assert.Equal([23, 47, 95, 95, 95], capacities);
    }

    [Fact]
    public void SmallPagesGrowByHalfOfWhatThereIs()
    {
        var allocator = new WorldTextureArrayAllocator { SmallPages = true, PageByteLimit = WorldTextureArrayAllocator.LitePageBytes };
        var common = new WorldTextureArrayClass(Bc1, 256, 256, 7);
        var capacities = new List<int>();
        for (var index = 0; index < 10; index++)
        {
            capacities.Add(allocator.AddPage(common, 65_536).Capacity);
        }

        Assert.Equal([16, 16, 16, 24, 36, 54, 81, 121, 182, 256], capacities);

        // A few textures of a rare shape, and two of the largest
        Assert.Equal(8, allocator.AddPage(new WorldTextureArrayClass(Bc1, 16, 16, 3), 700).Capacity);
        Assert.Equal(2, allocator.AddPage(new WorldTextureArrayClass(Bc1, 1024, 1024, 9), 1_400_000).Capacity);
        Assert.Equal(2, allocator.AddPage(new WorldTextureArrayClass(Bc1, 1024, 512, 9), 700_000).Capacity);
    }

    [Fact]
    public void FreedLayersAreReusedOldestFirstAndAnEmptyPageIsReported()
    {
        var allocator = new WorldTextureArrayAllocator();
        var shape = new WorldTextureArrayClass(Bc1, 1024, 1024, 9);
        var page = allocator.AddPage(shape, 1_400_000);
        Assert.Equal(4, page.Capacity);
        for (var expected = 0; expected < 4; expected++)
        {
            Assert.True(page.TryTake(out var layer));
            Assert.Equal(expected, layer);
        }

        Assert.False(page.HasFree);
        Assert.Null(allocator.FindFree(shape));
        Assert.False(WorldTextureArrayAllocator.Release(page, 2));
        Assert.False(WorldTextureArrayAllocator.Release(page, 0));
        Assert.Same(page, allocator.FindFree(shape));
        Assert.True(page.TryTake(out var reused));
        Assert.Equal(2, reused);

        // Layer 0 is still free; the page empties when the last of 1, 3 and 2 goes.
        Assert.False(WorldTextureArrayAllocator.Release(page, 1));
        Assert.False(WorldTextureArrayAllocator.Release(page, 3));
        Assert.True(WorldTextureArrayAllocator.Release(page, 2));
        allocator.RemovePage(page);
        Assert.Equal(0, allocator.PageCount);
        Assert.Equal(0, allocator.PageBytes);
        Assert.Equal(1, allocator.PagesDeleted);
        Assert.Throws<ArgumentOutOfRangeException>(() => page.Return(0));
    }

    [Fact]
    public void NewLayersGoToTheFullestPageWithRoom()
    {
        var allocator = new WorldTextureArrayAllocator();
        var shape = new WorldTextureArrayClass(Bc1, 1024, 1024, 9);
        var first = allocator.AddPage(shape, 1_400_000);
        var second = allocator.AddPage(shape, 1_400_000);
        for (var index = 0; index < first.Capacity; index++)
        {
            first.TryTake(out _);
        }

        second.TryTake(out _);
        WorldTextureArrayAllocator.Release(first, 1);

        // The emptier second page may be deleted once its layer goes; keep filling the first.
        Assert.Same(first, allocator.FindFree(shape));
        Assert.Null(allocator.FindFree(shape with { Levels = 8 }));
    }
    [Fact]
    public void SparsestPageDrainsWhenOtherPagesCanAbsorbItsLayers()
    {
        var allocator = new WorldTextureArrayAllocator { MaximumLayers = WorldTextureArrayAllocator.LayerCeiling };
        var shape = new WorldTextureArrayClass(Bc1, 1024, 1024, 11);
        const long layerBytes = 699_064;
        var first = allocator.AddPage(shape, layerBytes);
        var second = allocator.AddPage(shape, layerBytes);
        var layersFirst = TakeAll(first);
        var layersSecond = TakeAll(second);

        // Both pages full: nothing to drain.
        Assert.Null(allocator.SelectDrainCandidate(0));

        // The second page keeps 3 of its 11 layers, but the full first page has no room for them.
        for (var index = 3; index < layersSecond.Count; index++)
        {
            second.Return(layersSecond[index]);
        }

        Assert.Null(allocator.SelectDrainCandidate(0));

        // The first page drops to 2 used. Either page could now move into the other's free layers; draining the
        // larger second page frees more bytes.
        first.Return(layersFirst[0]);
        first.Return(layersFirst[1]);
        first.Return(layersFirst[2]);
        Assert.Same(second, allocator.SelectDrainCandidate(0));
        // Pages below the minimum size are never worth a drain.
        Assert.Null(allocator.SelectDrainCandidate(second.Bytes + 1));

        // A draining page takes no new layers, and its shape is not offered again until the drain ends.
        second.Draining = true;
        Assert.Same(first, allocator.FindFree(shape));
        Assert.Null(allocator.SelectDrainCandidate(0));
    }

    [Fact]
    public void SingleOrUnrelatedPagesAreNeverDrained()
    {
        var allocator = new WorldTextureArrayAllocator { MaximumLayers = WorldTextureArrayAllocator.LayerCeiling };
        var large = new WorldTextureArrayClass(Bc1, 1024, 1024, 11);
        var small = new WorldTextureArrayClass(Bc1, 512, 512, 10);
        var largePage = allocator.AddPage(large, 699_064);
        var smallPage = allocator.AddPage(small, 174_776);
        largePage.TryTake(out _);
        smallPage.TryTake(out _);

        // Free layers of another shape cannot take a page's textures.
        Assert.Null(allocator.SelectDrainCandidate(0));
    }

    [Fact]
    public void NeverWrittenLayersAreTakenBeforeFreedOnes()
    {
        var allocator = new WorldTextureArrayAllocator();
        var shape = new WorldTextureArrayClass(Bc1, 1024, 1024, 9);
        var page = allocator.AddPage(shape, 1_400_000);
        Assert.True(page.TryTake(out var first, out var firstFresh));
        Assert.True(page.TryTake(out _, out _));
        WorldTextureArrayAllocator.Release(page, first);

        // Layer 0 is free again, but layers 2 and 3 were never written: they go first.
        Assert.True(page.TryTake(out var layer, out var fresh));
        Assert.Equal((2, true), (layer, fresh));
        Assert.True(page.TryTake(out layer, out fresh));
        Assert.Equal((3, true), (layer, fresh));
        Assert.Same(page, allocator.FindFree(shape));
        Assert.Null(allocator.FindFresh(shape));
        Assert.True(page.TryTake(out layer, out fresh));
        Assert.Equal((0, false), (layer, fresh));
        Assert.True(firstFresh);

        // A newer page with never-written layers is preferred over freed layers in a fuller one.
        WorldTextureArrayAllocator.Release(page, 3);
        var second = allocator.AddPage(shape, 1_400_000);
        Assert.Same(second, allocator.FindFresh(shape));
        Assert.Same(page, allocator.FindFree(shape));
    }

    [Fact]
    public void ALayerWrittenThreeTimesIsTakenBeforeNeverWrittenOnes()
    {
        var allocator = new WorldTextureArrayAllocator();
        var shape = new WorldTextureArrayClass(Bc1, 256, 256, 6);
        var page = allocator.AddPage(shape, 40_000);
        Assert.True(page.Capacity >= 4);

        // Layer 0 is written and freed twice: still not seasoned, so never-written layers go first.
        Assert.True(page.TryTakeForWrite(out var layer, out var earlier));
        Assert.Equal((0, 0), (layer, earlier));
        Assert.True(page.TryTakeForWrite(out var held, out _));
        Assert.Equal(1, held);
        while (page.HasFresh == true)
        {
            Assert.True(page.TryTake(out _));
        }

        WorldTextureArrayAllocator.Release(page, 0);
        Assert.Null(allocator.FindSeasoned(shape));
        Assert.True(page.TryTakeForWrite(out layer, out earlier));
        Assert.Equal((0, 1), (layer, earlier));
        WorldTextureArrayAllocator.Release(page, 0);
        Assert.True(page.TryTakeForWrite(out layer, out earlier));
        Assert.Equal((0, 2), (layer, earlier));
        Assert.Equal(1, page.SeasonedLayers);

        // Its third write is done: freed now, it is the cheapest layer of the shape, ahead of a new page's fresh
        // layers and ahead of a layer freed after one write.
        WorldTextureArrayAllocator.Release(page, 0);
        WorldTextureArrayAllocator.Release(page, held);
        var second = allocator.AddPage(shape, 40_000);
        Assert.Same(page, allocator.FindSeasoned(shape));
        Assert.Same(second, allocator.FindFresh(shape));
        Assert.True(page.TryTakeForWrite(out layer, out earlier));
        Assert.Equal((0, WorldTextureArrayPage.SeasonedWrites), (layer, earlier));
        Assert.Null(allocator.FindSeasoned(shape));
        Assert.True(page.TryTakeForWrite(out layer, out earlier));
        Assert.Equal((held, 1), (layer, earlier));
        Assert.Equal(1, page.SeasonedLayers);

        // Seasoned stays seasoned however often it is written.
        WorldTextureArrayAllocator.Release(page, 0);
        Assert.True(page.TryTake(out layer, out var fresh));
        Assert.Equal((0, false), (layer, fresh));
        Assert.Equal(1, page.SeasonedLayers);
    }

    [Theory]
    [InlineData(128, 128, 8, 8, 5)]     // 128, 64, 32, 16, 8
    [InlineData(1024, 1024, 11, 8, 8)]
    [InlineData(512, 64, 10, 8, 7)]     // the longer side decides: 512 ... 8
    [InlineData(8, 8, 4, 8, 1)]
    [InlineData(4, 4, 3, 8, 1)]
    [InlineData(256, 256, 3, 8, 3)]     // a chain already shorter stays as it is
    [InlineData(128, 128, 8, 0, 8)]     // 0: the whole chain
    [InlineData(128, 128, 8, 32, 3)]
    public void LiteArrayPagesEndTheMipChainAtTheTailSide(int width, int height, int levels, int tailSide, int expected)
    {
        Assert.Equal(expected, WorldViewport.LimitMipTail(width, height, levels, tailSide));
    }

    [Fact]
    public void SeasoningPassesTakeFreeLayersToTheSeasonedList()
    {
        var allocator = new WorldTextureArrayAllocator();
        var shape = new WorldTextureArrayClass(Bc1, 128, 128, 5);
        var page = allocator.AddPage(shape, 10_000);
        Assert.True(page.TryTake(out var used));
        Assert.True(page.HasUnseasonedFree);
        Assert.Equal(0, page.ReadySeasoned);

        // A never-written layer needs three passes; it is out of circulation during each.
        Assert.True(page.TryBeginSeasoning(out var layer, out var earlier));
        Assert.Equal((1, 0), (layer, earlier));
        page.EndSeasoning(layer, completed: true);
        Assert.True(page.TryBeginSeasoning(out layer, out earlier));
        Assert.Equal((1, 1), (layer, earlier));

        // A pass that was cut short does not count.
        page.EndSeasoning(layer, completed: false);
        Assert.True(page.TryBeginSeasoning(out layer, out earlier));
        Assert.Equal((1, 1), (layer, earlier));
        page.EndSeasoning(layer, completed: true);
        Assert.Null(allocator.FindSeasoned(shape));
        Assert.True(page.TryBeginSeasoning(out layer, out earlier));
        Assert.Equal((1, 2), (layer, earlier));
        page.EndSeasoning(layer, completed: true);
        Assert.Equal(1, page.ReadySeasoned);
        Assert.Equal(1, page.SeasonedLayers);
        Assert.Same(page, allocator.FindSeasoned(shape));

        // The next upload takes the seasoned layer, not the fresh ones after it.
        Assert.True(page.TryTakeForWrite(out layer, out earlier));
        Assert.Equal((1, WorldTextureArrayPage.SeasonedWrites), (layer, earlier));
        Assert.Equal(0, page.ReadySeasoned);

        // A layer freed after one write is seasoned before never-written ones, in two passes.
        WorldTextureArrayAllocator.Release(page, used);
        Assert.True(page.TryBeginSeasoning(out layer, out earlier));
        Assert.Equal((used, 1), (layer, earlier));
        page.EndSeasoning(layer, completed: true);
        Assert.True(page.TryBeginSeasoning(out layer, out earlier));
        Assert.Equal((used, 2), (layer, earlier));
        page.EndSeasoning(layer, completed: true);
        Assert.Equal(1, page.ReadySeasoned);
        Assert.Equal(2, page.SeasonedLayers);

        // With every layer taken there is nothing left to season.
        while (page.TryTake(out _) == true)
        {
        }

        Assert.False(page.HasUnseasonedFree);
        Assert.False(page.TryBeginSeasoning(out _, out _));
    }

    [Theory]
    // The two nearest buckets keep the cap (as does a call without a bucket; the viewport passes one).
    [InlineData(512, 0, 0, 512)]
    [InlineData(512, 1, 0, 512)]
    [InlineData(512, null, 0, 512)]
    [InlineData(512, WorldViewport.LiteUnknownDemandBucket, 0, 256)]
    // Medium, small and off-screen surfaces upload at 256 px.
    [InlineData(512, 2, 0, 256)]
    [InlineData(512, 4, 0, 256)]
    [InlineData(1024, 4, 0, 256)]
    // A resident copy is not shrunk because its surface moved away, but a budget cap below it still applies.
    [InlineData(512, 4, 512, 512)]
    [InlineData(512, 3, 128, 256)]
    [InlineData(256, 4, 512, 256)]
    [InlineData(128, 2, 512, 128)]
    public void ALiteUploadIsHeldTo256UnlessItsSurfaceIsNear(int cap, int? bucket, int resident, int expected)
    {
        Assert.Equal(expected, WorldViewport.SelectLiteUploadCap(cap, bucket, resident));
    }

    [Fact]
    public void ALayerInUseIsSeasonedByWritingItsOwnFirstBlocksAgain()
    {
        var allocator = new WorldTextureArrayAllocator();
        var shape = new WorldTextureArrayClass(Bc1, 128, 128, 5);
        var page = allocator.AddPage(shape, 10_000);

        // Nothing to find before a texture was written and its first blocks kept.
        Assert.False(page.TryFindInUseUnseasoned(out _));
        Assert.True(page.TryTakeForWrite(out var first, out _));
        Assert.True(page.TryTakeForWrite(out var second, out _));
        Assert.Equal(2, page.UnseasonedInUse);
        Assert.False(page.TryFindInUseUnseasoned(out _));
        for (var level = 0; level < shape.Levels; level++)
        {
            page.StoreFirstBlock(first, level, [(byte)(10 + level), 1, 2, 3, 4, 5, 6, 7, 99]);
            page.StoreFirstBlock(second, level, [(byte)(20 + level), 1, 2, 3]);
        }

        // One block per level and layer, the stored bytes first and zero after them.
        var blocks = page.FirstBlocks!;
        Assert.Equal(page.Capacity * shape.Levels * WorldTextureArrayPage.FirstBlockBytes, blocks.Length);
        Assert.Equal(12, blocks[page.FirstBlockOffset(first, 2)]);
        Assert.Equal(99, blocks[page.FirstBlockOffset(first, 2) + 8]);
        Assert.Equal(23, blocks[page.FirstBlockOffset(second, 3)]);
        Assert.Equal(0, blocks[page.FirstBlockOffset(second, 3) + 4]);

        // The layers take turns; two more writes each and they are seasoned where they are.
        Assert.True(page.TryFindInUseUnseasoned(out var layer));
        Assert.Equal(first, layer);
        page.CountInUseWrite(layer);
        Assert.True(page.TryFindInUseUnseasoned(out layer));
        Assert.Equal(second, layer);
        page.CountInUseWrite(layer);
        Assert.Equal(0, page.SeasonedLayers);
        page.CountInUseWrite(first);
        Assert.Equal(1, page.SeasonedLayers);
        Assert.Equal(1, page.UnseasonedInUse);
        Assert.True(page.TryFindInUseUnseasoned(out layer));
        Assert.Equal(second, layer);

        // A further count on a seasoned layer, or on a free one, changes nothing.
        page.CountInUseWrite(first);
        Assert.Equal(1, page.SeasonedLayers);

        // Freed, the seasoned layer is the shape's cheapest; the other one goes back as written twice.
        var occupant = page.Occupant(first);
        Assert.True(page.IsOccupant(first, occupant));
        WorldTextureArrayAllocator.Release(page, first);
        Assert.False(page.IsOccupant(first, occupant));
        Assert.Equal(1, page.ReadySeasoned);
        Assert.Equal(1, page.UnseasonedInUse);
        WorldTextureArrayAllocator.Release(page, second);
        page.CountInUseWrite(second);
        Assert.Equal(1, page.SeasonedLayers);
        Assert.Equal(0, page.UnseasonedInUse);
        Assert.False(page.TryFindInUseUnseasoned(out _));
        Assert.True(page.TryTakeForWrite(out layer, out var earlier));
        Assert.Equal((first, WorldTextureArrayPage.SeasonedWrites), (layer, earlier));
        Assert.Equal(0, page.UnseasonedInUse);

        // Another texture is in the layer now: a pass begun for the one before must not go on.
        Assert.False(page.IsOccupant(first, occupant));
        Assert.True(page.IsOccupant(first, page.Occupant(first)));
    }

    [Theory]
    [InlineData(0, WorldViewport.LayerSeasoningMinimumReady)]
    [InlineData(200, 200)]
    [InlineData(5_000, WorldViewport.LayerSeasoningMaximumReady)]
    public void TheSeasonedReserveFollowsAShapesUploads(int uploads, int expected)
    {
        Assert.Equal(expected, WorldViewport.SelectSeasoningReadyTarget(uploads));
    }

    [Theory]
    [InlineData(11.0, 2.4)]    // an 11 ms callback leaves 4 ms up to 15: 60% of it
    [InlineData(9.0, WorldViewport.LayerSeasoningFrameMilliseconds)]
    [InlineData(14.5, 0.3)]
    [InlineData(15.0, 0.0)]
    [InlineData(22.0, 0.0)]
    [InlineData(2.0, WorldViewport.LayerSeasoningFrameMilliseconds)]
    public void SeasoningUsesAShareOfTheFramesSlack(double renderMilliseconds, double expected)
    {
        Assert.Equal(expected, WorldViewport.SelectSeasoningBudgetMilliseconds(renderMilliseconds), 3);
    }

    [Theory]
    [InlineData(0x83F0, 8)]    // DXT1
    [InlineData(0x83F3, 16)]   // DXT5
    [InlineData(0x9274, 8)]    // RGB8 ETC2
    [InlineData(0x9278, 16)]   // RGBA8 ETC2 EAC
    public void ASeasoningWriteIsOneBlockOfThePageFormat(int internalFormat, int expected)
    {
        Assert.Equal(expected, WorldViewport.SeasoningBlockBytes(internalFormat));
    }

    private static List<int> TakeAll(WorldTextureArrayPage page)
    {
        var layers = new List<int>();
        while (page.TryTake(out var layer))
        {
            layers.Add(layer);
        }

        return layers;
    }
}
