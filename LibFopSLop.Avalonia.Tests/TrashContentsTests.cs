using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class TrashContentsTests
{
    private static readonly Guid Root = Guid.NewGuid();
    private static readonly InventoryFolder Trash = new(Guid.NewGuid(), Root, "Trash", 14, 1);

    private static InventoryFolder Folder(Guid parent) => new(Guid.NewGuid(), parent, "Folder", -1, 1);

    [Fact]
    public void CountsWhatLiesInTrashAndInItsFolders()
    {
        var outside = Folder(Root);
        var inner = Folder(Trash.Id);
        var innermost = Folder(inner.Id);
        var items = new Dictionary<Guid, int> { [Trash.Id] = 3, [inner.Id] = 10, [innermost.Id] = 1200, [outside.Id] = 9000 };

        var trash = TrashContents.Count(new InventorySkeleton(Root, [Trash, outside, innermost, inner]), id => items[id]);

        Assert.Equal(new TrashContents(1213, 2, true), trash);
        Assert.False(trash.IsOverfull);
        Assert.Equal($"{1213:N0} items and 2 folders", trash.Describe());
    }

    [Fact]
    public void AFolderThatWasNotReadMakesItAtLeast()
    {
        var trash = TrashContents.Count(new InventorySkeleton(Root, [Trash, Folder(Trash.Id)]), static id => id == Trash.Id ? 1 : null);

        Assert.Equal("at least 1 item and 1 folder", trash.Describe());
    }

    [Fact]
    public void ACircleOfFoldersEnds()
    {
        var first = Guid.NewGuid();
        var second = new InventoryFolder(Guid.NewGuid(), first, "Second", -1, 1);
        var skeleton = new InventorySkeleton(Root, [Trash, new InventoryFolder(first, Trash.Id, "First", -1, 1), second, new InventoryFolder(first, second.Id, "First", -1, 1)]);

        Assert.Equal(2, TrashContents.Count(skeleton, static _ => 0).Folders);
    }

    [Theory]
    [InlineData(4999, 0, false)]
    [InlineData(4999, 1, true)]
    public void FromFiveThousandOnItIsOverfull(int items, int folders, bool isOverfull) =>
        Assert.Equal(isOverfull, new TrashContents(items, folders, true).IsOverfull);

    [Fact]
    public void AnEmptyOrMissingTrashHasNothingToTell()
    {
        Assert.Null(TrashContents.Count(new InventorySkeleton(Root, [Trash]), static _ => 0).Describe());
        Assert.Null(TrashContents.Count(new InventorySkeleton(Root, []), static _ => null).Describe());
    }
}
