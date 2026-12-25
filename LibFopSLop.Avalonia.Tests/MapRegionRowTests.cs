using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MapRegionRowTests
{
    [Theory]
    [InlineData(0, "", "Ahern, grid 997, 1002, PG")]
    [InlineData(1, "1 person", "Ahern, grid 997, 1002, PG, 1 person")]
    [InlineData(42, "42 people", "Ahern, grid 997, 1002, PG, 42 people")]
    public void ARegionThatToldNothingIsNotCalledEmpty(int people, string shown, string spoken)
    {
        var row = new MapRegionRow(new MapRegion(997, 1002, "Ahern", 13, 0, 20, 0, Guid.Empty)) { People = people };
        Assert.Equal((shown, spoken), (row.Agents, row.AccessibleName));
    }
}
