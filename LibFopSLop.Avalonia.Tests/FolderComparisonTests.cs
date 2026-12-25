using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class FolderComparisonTests
{
    private static readonly Guid Maker = Guid.NewGuid();

    private static ComparedItem Item(string name, Guid? asset, int type = 5, string path = "") =>
        new(new InventoryItem(Guid.NewGuid(), Guid.NewGuid(), name, string.Empty, type, type, 0) { AssetId = asset, CreatorId = Maker }, path);

    private static (FolderDifference, string)[] Shown(IReadOnlyList<FolderComparisonRow> rows) => [.. rows.Select(static row => (row.Kind, row.Item.Item.Name))];

    [Fact]
    public void TellsWhatOnlyOneHasAndWhatBothHave()
    {
        var shared = Guid.NewGuid();
        var rows = FolderComparison.Compare(
            [Item("Shoes", shared), Item("Hat", Guid.NewGuid()), Item("Coat", Guid.NewGuid())],
            [Item("Coat", Guid.NewGuid(), path: "Old"), Item("Renamed shoes", shared), Item("Belt", Guid.NewGuid())]);
        Assert.Equal(
            [(FolderDifference.OnlyFirst, "Hat"), (FolderDifference.OnlySecond, "Belt"), (FolderDifference.OtherContent, "Coat"), (FolderDifference.Both, "Shoes")],
            Shown(rows));
        Assert.Equal("Old", rows[2].Other?.Path);
        Assert.True(rows[3].IsCertain);
    }

    [Fact]
    public void ObjectsOnlyLookTheSameUnlessTheyAreTheSameItem()
    {
        var worn = Item("Hair", null, 6);
        var rows = FolderComparison.Compare([worn, Item("Chair", Guid.Empty, 6)], [Item("Chair", null, 6), worn with { Path = "Outfit" }]);
        Assert.Equal([(FolderDifference.Both, "Chair"), (FolderDifference.Both, "Hair")], Shown(rows));
        Assert.False(rows[0].IsCertain);
        Assert.True(rows[1].IsCertain);
    }

    [Fact]
    public void ASecondCopyIsNotADifference()
    {
        var shared = Guid.NewGuid();
        Assert.All(
            FolderComparison.Compare([Item("Shirt", shared)], [Item("Shirt", shared), Item("Shirt", shared, path: "Copies")]),
            static row => Assert.Equal(FolderDifference.Both, row.Kind));
    }

    [Fact]
    public void AnotherVersionBesideTheSameOneIsOnlyInItsFolder()
    {
        var shared = Guid.NewGuid();
        var rows = FolderComparison.Compare([Item("Note", shared, 7)], [Item("Note", shared, 7), Item("Note", Guid.NewGuid(), 7)]);
        Assert.Equal([(FolderDifference.OnlySecond, "Note"), (FolderDifference.Both, "Note")], Shown(rows));
    }

    [Fact]
    public void EmptyFoldersHaveNoRows()
    {
        Assert.Empty(FolderComparison.Compare([], []));
    }
}
