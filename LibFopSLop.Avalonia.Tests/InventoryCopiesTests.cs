using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryCopiesTests
{
    private static readonly Guid Maker = Guid.NewGuid();

    [Fact]
    public void TheSameContentCountsWhateverTheName()
    {
        var asset = Guid.NewGuid();
        var groups = InventoryCopies.Find([Item("Shoes", 5, asset), Item("Old shoes", 5, asset), Item("Shoes", 5, Guid.NewGuid()), Item("Shoes", 0, asset)]);
        var group = Assert.Single(groups);
        Assert.True(group.Same);
        Assert.Equal(["Shoes", "Old shoes"], group.Items.Select(static item => item.Name));
    }

    [Fact]
    public void TwoKindsOfClothingAreNotTheSame()
    {
        var asset = Guid.NewGuid();
        Assert.Empty(InventoryCopies.Find([Item("Shirt", 5, asset) with { Flags = 4 }, Item("Pants", 5, asset) with { Flags = 5 }]));
    }

    [Fact]
    public void WithoutKnownContentTheyOnlyLookAlike()
    {
        var groups = InventoryCopies.Find(
        [
            Item("Chair", 6, null),
            Item("Chair", 6, Guid.Empty),
            Item("Chair", 6, null) with { Description = "Version 2" },
            Item("Chair", 6, null) with { CreatorId = Guid.NewGuid() },
            Item("Chair", 10, null),
            Item("Ape", 0, Maker),
            Item("Ape", 0, Maker),
        ]);
        Assert.Equal([true, false], groups.Select(static group => group.Same));
        Assert.Equal(2, groups[1].Items.Count);
    }

    [Fact]
    public void ARowTellsWhereTheOthersAre()
    {
        Assert.Equal("One of 3 that are the same. Others in: A; B", InventoryCopies.Describe(true, 3, ["A", "B", "A"]));
        Assert.Equal("One of 6 that look alike. Others in: A; B; C; 2 more folders", InventoryCopies.Describe(false, 6, ["A", "B", "C", "D", "E"]));
    }

    private static InventoryItem Item(string name, int kind, Guid? asset)
        => new(Guid.NewGuid(), Guid.NewGuid(), name, string.Empty, kind, kind, 0) { AssetId = asset, CreatorId = Maker };
}
