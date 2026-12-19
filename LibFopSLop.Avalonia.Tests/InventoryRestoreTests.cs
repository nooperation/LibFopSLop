using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryRestoreTests
{
    private static (InventoryTreeNodeViewModel Root, InventoryTreeNodeViewModel Trash) CreateTree()
    {
        var root = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), Guid.Empty, "My Inventory", InventorySource.Personal, preferredType: 8);
        var trash = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Trash", InventorySource.Personal, preferredType: 14, root);
        root.AddSubfolder(trash);
        return (root, trash);
    }

    private static InventoryTreeNodeViewModel TrashedItem(InventoryTreeNodeViewModel trash, int assetType, int inventoryType)
    {
        trash.AddItems([new InventoryItem(Guid.NewGuid(), trash.Id, "Thing", string.Empty, assetType, inventoryType, 0)], [], pageSize: 50, reset: true);
        return Assert.Single(trash.ItemNodes);
    }

    [Theory]
    [InlineData(7, 7, 7)]     // notecard -> Notecards
    [InlineData(0, 0, 0)]     // texture -> Textures
    [InlineData(0, 15, 15)]   // snapshot -> Photo Album (LLItemBridge::restoreItem)
    [InlineData(10, 10, 10)]  // script -> Scripts
    [InlineData(20, 19, 20)]  // animation -> Animations
    [InlineData(56, 25, 56)]  // settings -> Settings
    public void ItemsRestoreToTheFolderForTheirAssetType(int assetType, int inventoryType, int expectedFolder)
    {
        var (_, trash) = CreateTree();

        var node = TrashedItem(trash, assetType, inventoryType);

        Assert.True(InventoryViewModel.IsPurgeTarget(node));
        Assert.Equal(expectedFolder, InventoryViewModel.RestoreFolderType(node));
    }

    [Fact]
    public void FoldersRestoreToTheRoot()
    {
        var (_, trash) = CreateTree();
        var folder = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), trash.Id, "Old stuff", InventorySource.Personal, preferredType: -1, trash);
        trash.AddSubfolder(folder);

        Assert.True(InventoryViewModel.IsPurgeTarget(folder));
        Assert.Equal(8, InventoryViewModel.RestoreFolderType(folder));
    }

    [Fact]
    public void OutfitFolderActionsFollowTheFolderType()
    {
        var root = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), Guid.Empty, "My Inventory", InventorySource.Personal, preferredType: 8);
        var plain = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Clothes", InventorySource.Personal, preferredType: -1, root);
        var outfit = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Party", InventorySource.Personal, preferredType: 47, root);
        var clothing = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Clothing", InventorySource.Personal, preferredType: 5, root);
        var cof = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Current Outfit", InventorySource.Personal, preferredType: 46, root);

        Assert.True(InventoryViewModel.IsOutfitSource(plain));
        Assert.True(InventoryViewModel.IsOutfitSource(outfit));
        Assert.False(InventoryViewModel.IsOutfitSource(clothing));
        Assert.False(InventoryViewModel.IsOutfitSource(root));
        Assert.True(InventoryViewModel.CanTakeOffFolder(clothing));
        Assert.False(InventoryViewModel.CanTakeOffFolder(cof));
        Assert.False(InventoryViewModel.CanTakeOffFolder(root));
    }

    [Fact]
    public void LostAndFoundIsRecognised()
    {
        var root = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), Guid.Empty, "My Inventory", InventorySource.Personal, preferredType: 8);
        var lost = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Lost And Found", InventorySource.Personal, preferredType: 16, root);

        Assert.True(lost.IsLostAndFound);
        Assert.False(root.IsLostAndFound);
    }
}
