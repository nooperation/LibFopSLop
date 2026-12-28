using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class FinerMeshLevelTests
{
    private static SecondLifeMeshLayout Layout(params (string Name, int Size)[] blocks)
    {
        return new SecondLifeMeshLayout(100, 100_000, blocks.ToDictionary(
            static block => block.Name, static block => new SecondLifeMeshBlock(block.Name, 0, block.Size), StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(3, 8192, 3)]
    [InlineData(2, 8192, 3)]
    [InlineData(2, 4096, 2)]
    [InlineData(1, 8192, 2)]
    [InlineData(0, 8192, 0)]
    [InlineData(2, 0, 2)]
    public void ASmallFinerLevelStandsIn(int requested, int most, int expected)
    {
        var layout = Layout(("lowest_lod", 200), ("low_lod", 400), ("medium_lod", 1500), ("high_lod", 6000));
        Assert.Equal(expected, SecondLifeAssetMeshDecoder.FinerLodWhereSmall(layout, requested, most));
    }

    [Fact]
    public void WornMeshKeepsItsLevel()
    {
        var layout = Layout(("medium_lod", 1500), ("high_lod", 2000), ("skin", 300));
        Assert.Equal(2, SecondLifeAssetMeshDecoder.FinerLodWhereSmall(layout, 2, 8192));
    }

    [Fact]
    public void AMissingLevelIsNotChosen()
    {
        var layout = Layout(("lowest_lod", 200), ("medium_lod", 1500));
        Assert.Equal(2, SecondLifeAssetMeshDecoder.FinerLodWhereSmall(layout, 2, 8192));
    }

    [Theory]
    [InlineData(3, 8192, new[] { 2 })]
    [InlineData(2, 8192, new[] { 3 })]
    [InlineData(1, 8192, new int[0])]
    [InlineData(0, 8192, new int[0])]
    [InlineData(3, 0, new int[0])]
    public void LevelsAnsweredWithTheSameBlockShareTheirMesh(int requested, int most, int[] expected)
    {
        var layout = Layout(("lowest_lod", 200), ("low_lod", 400), ("medium_lod", 1500), ("high_lod", 6000));
        Assert.Equal(expected, SecondLifeAssetMeshDecoder.LevelsWithSameBlock(layout, requested, most));
    }

    [Fact]
    public void LevelsAMeshDoesNotHaveShareTheOneThatStandsIn()
    {
        var layout = Layout(("high_lod", 60_000));
        Assert.Equal([0, 1, 2], SecondLifeAssetMeshDecoder.LevelsWithSameBlock(layout, 3, 0));
        Assert.Empty(SecondLifeAssetMeshDecoder.LevelsWithSameBlock(Layout(), 3, 0));
    }
}
