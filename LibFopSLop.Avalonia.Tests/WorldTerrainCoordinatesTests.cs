using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldTerrainCoordinatesTests
{
    private const ulong Current = (256000UL << 32) | 256256UL;

    [Fact]
    public void ScenePositionsInsideTheCurrentRegionStayThere()
    {
        Assert.True(WorldTerrainCoordinates.TrySceneToRegion(Current, new Vector3(10f, 250f, 22f), out var handle, out var local));
        Assert.Equal(Current, handle);
        Assert.Equal(new Vector3(10f, 250f, 22f), local);
    }

    [Theory]
    [InlineData(-3f, 5f, -1, 0, 253f, 5f)]
    [InlineData(260f, 5f, 1, 0, 4f, 5f)]
    [InlineData(5f, -0.5f, 0, -1, 5f, 255.5f)]
    [InlineData(300f, 600f, 1, 2, 44f, 88f)]
    public void ScenePositionsMapIntoNeighbourRegions(float x, float y, int stepX, int stepY, float localX, float localY)
    {
        Assert.True(WorldTerrainCoordinates.TrySceneToRegion(Current, new Vector3(x, y, 1f), out var handle, out var local));
        var expected = ((ulong)(256000 + stepX * 256) << 32) | (ulong)(256256 + stepY * 256);
        Assert.Equal(expected, handle);
        Assert.Equal(localX, local.X, 4);
        Assert.Equal(localY, local.Y, 4);

        // Round trip through the forward offset.
        if (Math.Abs(stepX) <= 1 && Math.Abs(stepY) <= 1)
        {
            Assert.True(WorldTerrainCoordinates.TryGetSceneOffset(Current, handle, out var offset));
            Assert.Equal(new Vector3(x, y, 1f), local + offset);
        }
    }

    [Fact]
    public void PositionsOffTheGridAreRejected()
    {
        Assert.False(WorldTerrainCoordinates.TrySceneToRegion(0UL, Vector3.Zero, out _, out _));
        Assert.False(WorldTerrainCoordinates.TrySceneToRegion(256UL << 32 | 256UL, new Vector3(-600f, 5f, 0f), out _, out _));
        Assert.False(WorldTerrainCoordinates.TrySceneToRegion(Current, new Vector3(float.NaN, 5f, 0f), out _, out _));
    }
}
