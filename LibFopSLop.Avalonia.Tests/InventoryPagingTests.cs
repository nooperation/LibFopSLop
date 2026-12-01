using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryPagingTests
{
    [Theory]
    [InlineData(0, 0, 200, 0)]
    [InlineData(0, 1, 200, 1)]
    [InlineData(0, 199, 200, 199)]
    [InlineData(0, 200, 200, 200)]
    [InlineData(0, 258, 200, 200)]
    [InlineData(200, 258, 200, 258)]
    [InlineData(200, 100_000, 200, 400)]
    public void AddsOnePageWithoutExceedingTheFolderTotal(int visible, int total, int pageSize, int expected)
    {
        Assert.Equal(expected, InventoryPaging.NextVisibleCount(visible, total, pageSize));
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(0, 1, true)]
    [InlineData(200, 258, true)]
    [InlineData(258, 258, false)]
    [InlineData(400, 258, false)]
    public void ReportsWhetherAnotherPageExists(int visible, int total, bool expected)
    {
        Assert.Equal(expected, InventoryPaging.HasMore(total, visible));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(200, 258, 58)]
    [InlineData(258, 258, 0)]
    [InlineData(400, 258, 0)]
    public void ReportsRemainingItems(int visible, int total, int expected)
    {
        Assert.Equal(expected, InventoryPaging.Remaining(total, visible));
    }

    [Fact]
    public void PagingCoversHugeInventoriesWithoutOverflow()
    {
        var visible = 0;
        const int total = 1_000_000;
        for (var page = 0; page < 5_000; page++)
        {
            visible = InventoryPaging.NextVisibleCount(visible, total, 200);
        }

        Assert.Equal(total, visible);
        Assert.False(InventoryPaging.HasMore(total, visible));
    }
}
