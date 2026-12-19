using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryFavoriteTests
{
    private static (InventoryTreeNodeViewModel Root, InventoryTreeNodeViewModel Folder, InventoryTreeNodeViewModel Trash) CreateTree()
    {
        var root = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), Guid.Empty, "My Inventory", InventorySource.Personal, preferredType: 8);
        var folder = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Notecards", InventorySource.Personal, preferredType: 7, root);
        var trash = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Trash", InventorySource.Personal, preferredType: 14, root);
        root.AddSubfolder(folder);
        root.AddSubfolder(trash);
        return (root, folder, trash);
    }

    private static InventoryItem Item(Guid parentId, bool favorite) =>
        new(Guid.NewGuid(), parentId, "Note", string.Empty, 7, 7, 0, Favorite: favorite);

    [Fact]
    public void FavoriteItemMarksItsFolderButNeverTheRoot()
    {
        var (root, folder, _) = CreateTree();

        folder.AddItems([Item(folder.Id, favorite: true)], [], pageSize: 50, reset: true);

        Assert.True(folder.HasFavorites);
        Assert.False(root.HasFavorites);
        Assert.True(Assert.Single(folder.ItemNodes).IsFavorite);
    }

    [Fact]
    public void ClearingTheLastFavoriteClearsTheFolderMark()
    {
        var (_, folder, _) = CreateTree();
        folder.AddItems([Item(folder.Id, favorite: true)], [], pageSize: 50, reset: true);
        var node = Assert.Single(folder.ItemNodes);

        node.SetFavorite(false);

        Assert.False(node.IsFavorite);
        Assert.False(folder.HasFavorites);
        Assert.False(Assert.Single(folder.AllItems).Favorite);
    }

    [Fact]
    public void FavoriteSubfolderMarksItsParent()
    {
        var (root, folder, _) = CreateTree();
        var nested = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), folder.Id, "Nested", InventorySource.Personal, preferredType: -1, folder, favorite: true);

        folder.AddSubfolder(nested);

        Assert.True(nested.IsFavorite);
        Assert.True(folder.HasFavorites);
        Assert.False(root.HasFavorites);
    }

    [Fact]
    public void TrashContentsAreNotFavorites()
    {
        var (_, _, trash) = CreateTree();

        trash.AddItems([Item(trash.Id, favorite: true)], [], pageSize: 50, reset: true);

        var node = Assert.Single(trash.ItemNodes);
        Assert.False(node.IsFavorite);
        Assert.False(trash.HasFavorites);
        Assert.False(InventoryViewModel.CanSetFavorite(node, true));
    }

    [Fact]
    public void AddAndRemoveFollowTheOfficialMenuRules()
    {
        var (root, folder, _) = CreateTree();
        folder.AddItems([Item(folder.Id, favorite: false), Item(folder.Id, favorite: true)], [], pageSize: 50, reset: true);
        var plain = folder.ItemNodes.Single(node => node.IsFavorite == false);
        var favorite = folder.ItemNodes.Single(node => node.IsFavorite);

        Assert.True(InventoryViewModel.CanSetFavorite(plain, true));
        Assert.False(InventoryViewModel.CanSetFavorite(plain, false));
        Assert.False(InventoryViewModel.CanSetFavorite(favorite, true));
        Assert.True(InventoryViewModel.CanSetFavorite(favorite, false));
        Assert.True(InventoryViewModel.CanSetFavorite(folder, true));
        Assert.False(InventoryViewModel.CanSetFavorite(root, true));

        var library = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), Guid.NewGuid(), "Library folder", InventorySource.Library, preferredType: -1);
        Assert.False(InventoryViewModel.CanSetFavorite(library, true));
    }
}
