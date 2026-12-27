using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldRangeAllocatorTests
{
    [Fact]
    public void AllocatesFirstFitAndReusesCoalescedSpace()
    {
        var allocator = new WorldRangeAllocator(100);

        Assert.True(allocator.TryAllocate(30, out var first));
        Assert.True(allocator.TryAllocate(30, out var second));
        Assert.True(allocator.TryAllocate(30, out var third));
        Assert.Equal((0L, 30L, 60L), (first, second, third));
        Assert.Equal(90, allocator.Used);
        Assert.False(allocator.TryAllocate(20, out _));

        // Freeing the two neighbours merges them into one 60-unit hole the next request fits into.
        allocator.Free(first, 30);
        allocator.Free(second, 30);
        Assert.Equal(2, allocator.FreeRangeCount);
        Assert.Equal(60, allocator.LargestFree);
        Assert.True(allocator.TryAllocate(50, out var reused));
        Assert.Equal(0, reused);

        // Freeing everything collapses back to a single range covering the capacity.
        allocator.Free(reused, 50);
        allocator.Free(third, 30);
        Assert.Equal(1, allocator.FreeRangeCount);
        Assert.Equal(100, allocator.LargestFree);
        Assert.Equal(0, allocator.Used);
    }

    [Fact]
    public void GrowthExtendsTheTrailingFreeRangeAndKeepsLiveOffsets()
    {
        var allocator = new WorldRangeAllocator(64);
        Assert.True(allocator.TryAllocate(40, out var live));
        Assert.False(allocator.TryAllocate(40, out _));

        var target = allocator.GrowthTarget(40);
        Assert.True(target >= 40 + 40);
        Assert.True(target >= 96);
        allocator.Grow(target);

        Assert.True(allocator.TryAllocate(40, out var grown));
        Assert.Equal(40, grown);
        Assert.Equal(0, live);
        Assert.Equal(1, allocator.FreeRangeCount);
    }

    [Fact]
    public void DoubleFreeAndOutOfRangeFreeAreRejected()
    {
        var allocator = new WorldRangeAllocator(32);
        Assert.True(allocator.TryAllocate(8, out var start));
        allocator.Free(start, 8);

        Assert.Throws<InvalidOperationException>(() => allocator.Free(start, 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => allocator.Free(30, 8));
    }

    [Fact]
    public void RandomChurnNeverOverlapsAllocations()
    {
        var random = new Random(7);
        var allocator = new WorldRangeAllocator(4096);
        var live = new List<(long Start, long Length)>();
        for (var step = 0; step < 4000; step++)
        {
            if (live.Count > 0 && random.Next(3) == 0)
            {
                var index = random.Next(live.Count);
                allocator.Free(live[index].Start, live[index].Length);
                live.RemoveAt(index);
                continue;
            }

            var length = random.Next(1, 200);
            if (allocator.TryAllocate(length, out var start) == false)
            {
                allocator.Grow(allocator.GrowthTarget(length));
                Assert.True(allocator.TryAllocate(length, out start));
            }

            Assert.InRange(start + length, length, allocator.Capacity);
            Assert.DoesNotContain(live, range => start < range.Start + range.Length && range.Start < start + length);
            live.Add((start, length));
        }

        Assert.Equal(live.Sum(range => range.Length), allocator.Used);
    }

    [Fact]
    public void ShrinkingGivesOnlyTheFreeEndBackAndMovesNothing()
    {
        var allocator = new WorldRangeAllocator(1000);
        Assert.True(allocator.TryAllocate(100, out var first));
        Assert.True(allocator.TryAllocate(300, out var second));
        allocator.Free(first, 100);
        Assert.Equal(400, allocator.End);

        allocator.Shrink(450);
        Assert.Equal(450, allocator.Capacity);
        Assert.Equal(300, allocator.Used);
        Assert.True(allocator.TryAllocate(50, out var hole));
        Assert.Equal(first, hole);

        // Never into what is in use
        allocator.Shrink(10);
        Assert.Equal(400, allocator.Capacity);
        Assert.False(allocator.TryAllocate(60, out _));

        allocator.Grow(500);
        Assert.True(allocator.TryAllocate(100, out var last));
        Assert.Equal(400, last);
        Assert.Equal(500, allocator.End);
        allocator.Free(second, 300);
        Assert.Equal(500, allocator.End);
    }
}
