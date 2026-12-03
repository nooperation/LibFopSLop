using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryTreeTests
{
    [Fact]
    public void UnloadedFolderHasAPlaceholderChildSoTheTreeShowsAnExpander()
    {
        var folder = InventoryTreeNodeViewModel.Folder(
            null!,
            Guid.NewGuid(),
            Guid.Empty,
            "Outfits",
            InventorySource.Personal,
            preferredType: 8);

        var placeholder = Assert.Single(folder.Children);
        Assert.True(placeholder.IsPlaceholder);
        Assert.False(placeholder.IsItem);
        Assert.False(placeholder.IsFolder);
    }

    [Fact]
    public void AddingASubfolderReplacesThePlaceholder()
    {
        var folder = InventoryTreeNodeViewModel.Folder(
            null!,
            Guid.NewGuid(),
            Guid.Empty,
            "Outfits",
            InventorySource.Personal,
            preferredType: 8);
        var child = InventoryTreeNodeViewModel.Folder(
            null!,
            Guid.NewGuid(),
            folder.Id,
            "Formal",
            InventorySource.Personal,
            preferredType: 8,
            folder);

        folder.AddSubfolder(child);

        var visibleChild = Assert.Single(folder.Children);
        Assert.Same(child, visibleChild);
        Assert.False(visibleChild.IsPlaceholder);
    }

    [Fact]
    public void ItemPermissionTagsReportMissingCopyTransferAndModify()
    {
        var item = new InventoryItem(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Restricted",
            string.Empty,
            7,
            7,
            0)
        {
            OwnerMask = (uint)(ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer | ObjectPermissionBits.Modify),
        };
        var node = InventoryTreeNodeViewModel.ItemNode(
            null!,
            item,
            InventorySource.Personal,
            isLink: false,
            Guid.Empty);

        Assert.Empty(node.PermissionTagsText);

        var noCopy = node;
        Assert.True(noCopy.IsItem);
        var restrictedItem = item with
        {
            OwnerMask = (uint)(ObjectPermissionBits.Transfer | ObjectPermissionBits.Modify),
        };
        var restricted = InventoryTreeNodeViewModel.ItemNode(
            null!,
            restrictedItem,
            InventorySource.Personal,
            isLink: false,
            Guid.Empty);
        Assert.Equal("(No Copy)", restricted.PermissionTagsText);

        var noTransfer = InventoryTreeNodeViewModel.ItemNode(
            null!,
            item with { OwnerMask = (uint)(ObjectPermissionBits.Copy | ObjectPermissionBits.Modify) },
            InventorySource.Personal,
            isLink: false,
            Guid.Empty);
        Assert.Equal("(No Transfer)", noTransfer.PermissionTagsText);

        var noModify = InventoryTreeNodeViewModel.ItemNode(
            null!,
            item with { OwnerMask = (uint)(ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer) },
            InventorySource.Personal,
            isLink: false,
            Guid.Empty);
        Assert.Equal("(No Modify)", noModify.PermissionTagsText);
    }

    [Fact]
    public void LoadedEmptyFolderDropsThePlaceholder()
    {
        var folder = InventoryTreeNodeViewModel.Folder(
            null!,
            Guid.NewGuid(),
            Guid.Empty,
            "Empty",
            InventorySource.Personal,
            preferredType: 8);

        folder.AddItems(Array.Empty<InventoryItem>(), Array.Empty<InventoryLink>(), pageSize: 200, reset: true);

        Assert.True(folder.IsLoaded);
        Assert.Empty(folder.Children);
    }
}
