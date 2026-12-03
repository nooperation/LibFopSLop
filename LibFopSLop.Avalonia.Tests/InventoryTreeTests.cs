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
    public void GestureAndAnimationInventoryTypesUseTheAssetTypeKind()
    {
        var gesture = InventoryTreeNodeViewModel.ItemNode(
            null!,
            new InventoryItem(Guid.NewGuid(), Guid.NewGuid(), "Wave", string.Empty, 21, 20, 0),
            InventorySource.Personal,
            isLink: false,
            Guid.Empty);
        var animation = InventoryTreeNodeViewModel.ItemNode(
            null!,
            new InventoryItem(Guid.NewGuid(), Guid.NewGuid(), "Dance", string.Empty, 20, 19, 0),
            InventorySource.Personal,
            isLink: false,
            Guid.Empty);

        Assert.Equal("Gesture", gesture.KindText);
        Assert.True(gesture.IsGesture);
        Assert.False(gesture.IsAnimation);
        Assert.Equal("G", gesture.Glyph);
        Assert.Equal("Animation", animation.KindText);
        Assert.True(animation.IsAnimation);
        Assert.False(animation.IsGesture);
        Assert.Equal("A", animation.Glyph);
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
