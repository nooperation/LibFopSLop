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
    public void FolderCountsIncludeEveryLoadedDescendant()
    {
        var root = InventoryTreeNodeViewModel.Folder(
            null!,
            Guid.NewGuid(),
            Guid.Empty,
            "My Inventory",
            InventorySource.Personal,
            preferredType: 8);
        var child = InventoryTreeNodeViewModel.Folder(
            null!,
            Guid.NewGuid(),
            root.Id,
            "Objects",
            InventorySource.Personal,
            preferredType: 6,
            root);
        var grandchild = InventoryTreeNodeViewModel.Folder(
            null!,
            Guid.NewGuid(),
            child.Id,
            "Gadgets",
            InventorySource.Personal,
            preferredType: 6,
            child);
        root.AddSubfolder(child);
        child.AddSubfolder(grandchild);

        root.AddItems([CreateItem(root.Id, "Root item")], [], pageSize: 50, reset: true);
        child.AddItems(
            [CreateItem(child.Id, "Child one"), CreateItem(child.Id, "Child two")],
            [],
            pageSize: 50,
            reset: true);

        Assert.Equal(3, root.RecursiveItemCount);
        Assert.Equal(2, root.RecursiveFolderCount);
        Assert.Contains("2 folders, 3 items", root.SecondaryText);
        Assert.Contains("2 subfolders, 3 items", root.AccessibleName);
    }

    [Fact]
    public void ALaterPageKeepsTheRowsAlreadyShownAndTheirWornMarks()
    {
        var folder = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), Guid.NewGuid(), "Objects", InventorySource.Personal, preferredType: 6);
        var items = Enumerable.Range(0, 266).Select(index => CreateItem(folder.Id, $"Object {index:D3}")).ToArray();
        folder.AddItems(items, [], pageSize: 200, reset: true);
        Assert.Equal(200, folder.ItemNodes.Count);
        var firstPage = folder.ItemNodes.ToArray();
        firstPage[5].SetWorn(true, "attached to Chest");

        folder.AppendItemPage(200);

        Assert.Equal(266, folder.ItemNodes.Count);
        Assert.Equal(firstPage, folder.ItemNodes.Take(200));
        Assert.True(folder.ItemNodes[5].IsWorn);
        Assert.Equal("Object 265", folder.ItemNodes[^1].Name);
    }

    private static InventoryItem CreateItem(Guid parentId, string name)
    {
        return new InventoryItem(
            Guid.NewGuid(),
            parentId,
            name,
            string.Empty,
            AssetType: 6,
            InventoryType: 6,
            Flags: 0);
    }

    [Fact]
    public void WornAttachmentMarksTheInventoryItemRow()
    {
        var item = CreateItem(Guid.NewGuid(), "Senra Jamie - anthro - fox - tail - red");
        var node = InventoryTreeNodeViewModel.ItemNode(
            null!,
            item,
            InventorySource.Personal,
            isLink: false,
            Guid.Empty);

        node.RefreshWornState(
            new HashSet<Guid> { item.Id },
            new Dictionary<Guid, string> { [item.Id] = "attached to Tail Base" });

        Assert.True(node.IsWorn);
        Assert.Contains("attached to Tail Base", node.WornText);
        Assert.Contains("attached to Tail Base", node.AccessibleName);
    }

    [Theory]
    [InlineData(InventorySource.Personal, false, true)]
    [InlineData(InventorySource.Personal, true, true)]
    [InlineData(InventorySource.Library, false, false)]
    [InlineData(InventorySource.Library, true, false)]
    public void OnlyPersonalObjectRowsToggleWornStateOnDoubleClick(InventorySource source, bool isLink, bool expected)
    {
        var item = CreateItem(Guid.NewGuid(), isLink ? "Object link" : "Object");
        var node = InventoryTreeNodeViewModel.ItemNode(
            null!,
            item,
            source,
            isLink,
            isLink ? Guid.NewGuid() : Guid.Empty);

        Assert.Equal(expected, InventoryViewModel.IsWearToggleTarget(node));
    }

    [Fact]
    public void FoldersAndNotecardsDoNotToggleWornState()
    {
        var folder = InventoryTreeNodeViewModel.Folder(
            null!,
            Guid.NewGuid(),
            Guid.Empty,
            "Objects",
            InventorySource.Personal,
            preferredType: 6);
        var notecard = new InventoryItem(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Notes",
            string.Empty,
            AssetType: 7,
            InventoryType: 7,
            Flags: 0);
        var notecardNode = InventoryTreeNodeViewModel.ItemNode(
            null!,
            notecard,
            InventorySource.Personal,
            isLink: false,
            Guid.Empty);

        Assert.False(InventoryViewModel.IsWearToggleTarget(folder));
        Assert.False(InventoryViewModel.IsWearToggleTarget(notecardNode));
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
    public void ItemLinkRowIsVisuallyAndAccessiblyMarkedAsALink()
    {
        var target = CreateItem(Guid.NewGuid(), "Tail");
        var node = InventoryTreeNodeViewModel.ItemNode(
            null!,
            target,
            InventorySource.Personal,
            isLink: true,
            Guid.NewGuid(),
            isFolderLink: false);

        Assert.True(node.IsLink);
        Assert.False(node.IsFolderLink);
        Assert.Equal("Link to Object", node.KindText);
        Assert.Contains("Link to Object", node.AccessibleName);
        Assert.Equal("O", node.Glyph);
    }

    [Fact]
    public void FolderLinkRowIsMarkedAsAFolderLink()
    {
        var node = InventoryTreeNodeViewModel.ItemNode(
            null!,
            new InventoryItem(Guid.NewGuid(), Guid.NewGuid(), "Linked folder", string.Empty, null, null, null),
            InventorySource.Personal,
            isLink: true,
            Guid.NewGuid(),
            isFolderLink: true);

        Assert.True(node.IsLink);
        Assert.True(node.IsFolderLink);
        Assert.Equal("Folder link", node.KindText);
        Assert.Equal("▣", node.Glyph);
    }

    [Theory]
    [InlineData(-1, "▣")]
    [InlineData(5, "C")]
    [InlineData(13, "B")]
    [InlineData(14, "X")]
    [InlineData(20, "▶")]
    [InlineData(21, "G")]
    [InlineData(46, "W")]
    [InlineData(47, "◈")]
    public void SystemFoldersUseDistinctGlyphs(int preferredType, string glyph)
    {
        var folder = InventoryTreeNodeViewModel.Folder(
            null!,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Folder",
            InventorySource.Personal,
            preferredType);

        Assert.Equal(glyph, folder.Glyph);
    }

    [Fact]
    public void TrashFolderUsesTheAisTrashFolderType()
    {
        var folder = InventoryTreeNodeViewModel.Folder(
            null!,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Trash",
            InventorySource.Personal,
            14);

        Assert.True(folder.IsTrash);
        Assert.Equal("X", folder.Glyph);
    }

    [Fact]
    public void RootFoldersPutSystemFoldersFirstThenSortEachGroupAlphabetically()
    {
        var root = InventoryTreeNodeViewModel.Folder(
            null!,
            Guid.NewGuid(),
            Guid.Empty,
            "My Inventory",
            InventorySource.Personal,
            preferredType: 8);
        root.AddSubfolder(InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Zebra", InventorySource.Personal, -1, root));
        root.AddSubfolder(InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Objects", InventorySource.Personal, 6, root));
        root.AddSubfolder(InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Alpha", InventorySource.Personal, -1, root));
        root.AddSubfolder(InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Body Parts", InventorySource.Personal, 13, root));

        Assert.Equal(
            ["Body Parts", "Objects", "Alpha", "Zebra"],
            root.Children.Select(child => child.Name).ToArray());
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
