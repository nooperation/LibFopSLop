using LibFopSLop.Client;

namespace LibFopSLop.Tests;

public sealed class DiskRoomTests
{
    private const long Gigabyte = 1024L * 1024 * 1024;

    [Theory]
    [InlineData(5, 1, 100, 5)] // plenty of room
    [InlineData(5, 1, 8, 5)] // exactly enough
    [InlineData(5, 1, 6, 3)] // may grow by what is free above the reserve
    [InlineData(5, 4, 3, 3)] // gives back what the reserve lacks
    [InlineData(2, 4, 100, 2)] // the choice of the user is never exceeded
    public void SomeSpaceStaysFree(long chosen, long used, long free, long expected)
    {
        Assert.Equal(expected * Gigabyte, DiskRoom.LimitFor(chosen * Gigabyte, used * Gigabyte, free * Gigabyte, 4 * Gigabyte));
    }

    [Fact]
    public void AFullDiskLeavesASmallCache_UnlessLessWasChosen()
    {
        Assert.Equal(DiskRoom.SmallestCacheBytes, DiskRoom.LimitFor(5 * Gigabyte, Gigabyte, 0, 4 * Gigabyte));
        Assert.Equal(1000, DiskRoom.LimitFor(1000, 0, 0, 4 * Gigabyte));
    }

    [Fact]
    public void AnUnknownDiskChangesNothing()
    {
        Assert.Equal(5 * Gigabyte, DiskRoom.LimitFor(5 * Gigabyte, Gigabyte, null, 4 * Gigabyte));
    }

    [Fact]
    public void WhatTheCacheWritesDoesNotChangeItsLimit()
    {
        var before = DiskRoom.LimitFor(9 * Gigabyte, 1 * Gigabyte, 6 * Gigabyte, 4 * Gigabyte);
        var after = DiskRoom.LimitFor(9 * Gigabyte, 2 * Gigabyte, 5 * Gigabyte, 4 * Gigabyte);
        Assert.Equal(before, after);
    }
}
