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
