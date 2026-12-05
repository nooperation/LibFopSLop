using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class RegionDistanceTests
{
    private static readonly ulong s_homeHandle = Handle(1000, 1000);
    private static readonly ulong s_eastHandle = Handle(1001, 1000);

    [Fact]
    public void GridFromHandleReturnsTheRegionGridCell()
    {
        Assert.Equal((1000, 1000), RegionDistance.GridFromHandle(s_homeHandle));
        Assert.Equal((1001, 1000), RegionDistance.GridFromHandle(s_eastHandle));
    }

    [Fact]
    public void DistanceCrossesTheRegionBorderInGridGlobalMetres()
    {
        var self = new AvatarLocation(s_homeHandle, new Vector3(250, 10, 20));

        var distance = RegionDistance.Between(self, s_eastHandle, new Vector3(5, 10, 20));

        Assert.NotNull(distance);
        Assert.Equal(11, distance.Value, 3);
    }

    [Fact]
    public void DistanceIncludesHeightInTheNeighbouringRegion()
    {
        var self = new AvatarLocation(s_homeHandle, new Vector3(250, 10, 20));

        var distance = RegionDistance.Between(self, s_eastHandle, new Vector3(5, 10, 24));

        Assert.NotNull(distance);
        Assert.Equal(Math.Sqrt(121 + 16), distance.Value, 3);
    }

    [Fact]
    public void UnknownRegionFallsBackToTheAgentRegion()
    {
        var self = new AvatarLocation(s_homeHandle, new Vector3(100, 100, 20));

        var distance = RegionDistance.Between(self, 0, new Vector3(103, 104, 20));

        Assert.NotNull(distance);
        Assert.Equal(5, distance.Value, 3);
    }

    [Fact]
    public void MissingPositionHasNoDistance()
    {
        var self = new AvatarLocation(s_homeHandle, new Vector3(100, 100, 20));

        Assert.Null(RegionDistance.Between(null, s_homeHandle, Vector3.Zero));
        Assert.Null(RegionDistance.Between(self, s_homeHandle, null));
    }

    private static ulong Handle(int gridX, int gridY)
    {
        return ((ulong)(uint)(gridX * 256) << 32) | (uint)(gridY * 256);
    }
}
