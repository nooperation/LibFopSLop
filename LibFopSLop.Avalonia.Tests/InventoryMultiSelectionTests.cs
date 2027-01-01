using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryMultiSelectionTests
{
    private static (InventoryTreeNodeViewModel Root, InventoryTreeNodeViewModel Folder) CreateTree()
    {
        var root = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), Guid.Empty, "My Inventory", InventorySource.Personal, preferredType: 8);
        var folder = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Notecards", InventorySource.Personal, preferredType: 7, root);
        root.AddSubfolder(folder);
        folder.AddItems(
            [
                new InventoryItem(Guid.NewGuid(), folder.Id, "One", string.Empty, 7, 7, 0),
                new InventoryItem(Guid.NewGuid(), folder.Id, "Two", string.Empty, 7, 7, 0, Favorite: true),
                new InventoryItem(Guid.NewGuid(), folder.Id, "Three", string.Empty, 7, 7, 0),
            ],
            [],
            pageSize: 50,
            reset: true);
        return (root, folder);
    }

    [Fact]
    public void ASingleRowIsTheTargetWithoutAMultiSelection()
    {
        var (_, folder) = CreateTree();

        Assert.Same(folder.ItemNodes[0], Assert.Single(InventoryViewModel.ResolveTargets([], folder.ItemNodes[0])));
        Assert.Same(folder.ItemNodes[0], Assert.Single(InventoryViewModel.ResolveTargets([folder.ItemNodes[0]], folder.ItemNodes[0])));
    }

    [Fact]
    public void TheWholeSetIsTheTargetWhenTheFocusedRowBelongsToIt()
    {
        var (_, folder) = CreateTree();
        var set = folder.ItemNodes.ToList();

        Assert.Equal(3, InventoryViewModel.ResolveTargets(set, folder.ItemNodes[0]).Count);
        Assert.Equal(3, InventoryViewModel.ResolveTargets(set, null).Count);
    }

    [Fact]
    public void AFocusedRowOutsideTheSetActsAlone()
    {
        var (_, folder) = CreateTree();
        var set = new List<InventoryTreeNodeViewModel> { folder.ItemNodes[0], folder.ItemNodes[1] };

        Assert.Same(folder.ItemNodes[2], Assert.Single(InventoryViewModel.ResolveTargets(set, folder.ItemNodes[2])));
    }

    [Theory]
    [InlineData(0, "hair", "", "Nothing with \"hair\" in the folders opened so far. The Search tab looks in all of them.")]
    [InlineData(1, "hair", "Objects", "1 found with \"hair\" (Objects) in the folders opened so far. The Search tab looks in all of them.")]
    [InlineData(12, "", "Objects", "12 found of the kind Objects in the folders opened so far. The Search tab looks in all of them.")]
    public void TheFilterSaysHowMuchItFound(int found, string text, string type, string expected)
    {
        Assert.Equal(expected, InventoryViewModel.DescribeFilter(found, text, type));
    }

    [Fact]
    public void AfterARemovalTheNextRowIsChosen()
    {
        var (_, folder) = CreateTree();
        var rows = folder.Children;

        Assert.Same(rows[1], InventoryViewModel.RowAfter([rows[0]]));
        Assert.Same(rows[2], InventoryViewModel.RowAfter([rows[0], rows[1]]));
        Assert.Same(rows[1], InventoryViewModel.RowAfter([rows[2]]));
        Assert.Null(InventoryViewModel.RowAfter([.. rows]));
        Assert.Null(InventoryViewModel.RowAfter([]));
    }

    [Fact]
    public void TrashTakesItemsAndThumbnailsTakeNonRootFoldersToo()
    {
        var (root, folder) = CreateTree();

        Assert.All(folder.ItemNodes, node => Assert.True(InventoryViewModel.IsTrashTarget(node)));
        // Notecards is a protected system folder: it never goes to Trash.
        Assert.False(InventoryViewModel.IsTrashTarget(folder));
        Assert.True(InventoryViewModel.IsThumbnailTarget(folder));
        Assert.False(InventoryViewModel.IsThumbnailTarget(root));

        var library = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), Guid.NewGuid(), "Library", InventorySource.Library, preferredType: -1);
        Assert.False(InventoryViewModel.IsThumbnailTarget(library));
    }

    [Fact]
    public void FoldersTakeWhatFitsThemOutOfAnObject()
    {
        const int Notecard = 7;
        const int Landmark = 3;
        var (root, notecards) = CreateTree();
        InventoryTreeNodeViewModel Folder(int type, InventorySource source = InventorySource.Personal) =>
            InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Folder", source, type, root);

        Assert.True(InventoryViewModel.TakesFromObject([Notecard, Landmark], root));
        Assert.True(InventoryViewModel.TakesFromObject([Landmark], notecards));
        Assert.True(InventoryViewModel.TakesFromObject([Notecard, null], Folder(-1)));
        Assert.False(InventoryViewModel.TakesFromObject([], notecards));
        Assert.False(InventoryViewModel.TakesFromObject([Notecard], null));
        Assert.False(InventoryViewModel.TakesFromObject([Notecard], Folder(-1, InventorySource.Library)));

        // Outfits hold links, and the grid alone fills Received Items and Lost And Found
        foreach (var type in new[] { 46, 47, 48, 50, 16 })
        {
            Assert.False(InventoryViewModel.TakesFromObject([Notecard], Folder(type)));
        }

        foreach (var type in new[] { 3, 23 })
        {
            Assert.True(InventoryViewModel.TakesFromObject([Landmark, Landmark], Folder(type)));
            Assert.False(InventoryViewModel.TakesFromObject([Landmark, Notecard], Folder(type)));
        }
    }

    [Fact]
    public void DropRulesFollowTheOfficialFolderGates()
    {
        var (root, notecards) = CreateTree();
        var plain = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Stuff", InventorySource.Personal, preferredType: -1, root);
        var cof = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Current Outfit", InventorySource.Personal, preferredType: 46, root);
        root.AddSubfolder(plain);
        root.AddSubfolder(cof);
        var item = notecards.ItemNodes[0];

        Assert.False(InventoryViewModel.DropEffect([item], plain));
        Assert.Null(InventoryViewModel.DropEffect([item], notecards));
        Assert.Null(InventoryViewModel.DropEffect([item], cof));
        Assert.Same(notecards, InventoryViewModel.DropFolderFor(item));
        Assert.Same(plain, InventoryViewModel.DropFolderFor(plain));

        // A plain folder moves under another folder but never into itself; protected folders and the root never move.
        Assert.False(InventoryViewModel.DropEffect([plain], notecards));
        Assert.Null(InventoryViewModel.DropEffect([plain], plain));
        Assert.Null(InventoryViewModel.DropEffect([notecards], plain));
        Assert.Null(InventoryViewModel.DropEffect([root], plain));
        Assert.True(InventoryViewModel.IsTrashTarget(plain));
        Assert.True(InventoryViewModel.IsProtectedFolderType(7));
        Assert.False(InventoryViewModel.IsProtectedFolderType(47));

        // The grid alone fills these; items leave them freely.
        foreach (var type in new[] { 16, 50 })
        {
            var arrivals = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Arrivals", InventorySource.Personal, type, root);
            Assert.Null(InventoryViewModel.DropEffect([item], arrivals));
        }

        // A notecard is no landmark and cannot be worn; an outfit folder still moves into My Outfits.
        var outfit = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Outfit", InventorySource.Personal, preferredType: 47, root);
        var outfits = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "My Outfits", InventorySource.Personal, preferredType: 48, root);
        var favorites = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Favorites", InventorySource.Personal, preferredType: 23, root);
        Assert.Null(InventoryViewModel.DropEffect([item], outfit));
        Assert.Null(InventoryViewModel.DropEffect([item], outfits));
        Assert.Null(InventoryViewModel.DropEffect([item], favorites));
        Assert.False(InventoryViewModel.DropEffect([outfit], outfits));

        // An ordinary folder becomes an outfit of links and stays; one with folders in it, or one already there, moves.
        Assert.True(InventoryViewModel.DropEffect([plain], outfits));
        Assert.Null(InventoryViewModel.DropEffect([plain, outfit], outfits));
        var group = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), outfits.Id, "Summer", InventorySource.Personal, preferredType: -1, outfits);
        Assert.True(InventoryViewModel.DropEffect([plain], group));
        Assert.Null(InventoryViewModel.DropEffect([item], group));
        Assert.False(InventoryViewModel.DropEffect([outfit], group));
        var nested = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), group.Id, "Beach", InventorySource.Personal, preferredType: -1, group);
        Assert.False(InventoryViewModel.DropEffect([nested], outfits));
        plain.AddSubfolder(InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), plain.Id, "Inner", InventorySource.Personal, preferredType: -1, plain));
        Assert.False(InventoryViewModel.DropEffect([plain], outfits));

        // Library rows copy and Library folders are never a destination.
        var library = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), Guid.Empty, "Library", InventorySource.Library, preferredType: 8);
        var libraryFolder = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), library.Id, "Clothing", InventorySource.Library, preferredType: 5, library);
        Assert.True(InventoryViewModel.DropEffect([libraryFolder], plain));
        Assert.Null(InventoryViewModel.DropEffect([item], libraryFolder));
    }

    [Fact]
    public void DropsOnTheCurrentOutfitFolderWearWhatCanMoveToAnOutfit()
    {
        var (root, notecards) = CreateTree();
        var plain = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Stuff", InventorySource.Personal, preferredType: -1, root);
        var cof = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Current Outfit", InventorySource.Personal, preferredType: 46, root);
        root.AddSubfolder(plain);
        root.AddSubfolder(cof);
        plain.AddItems(
            [
                new InventoryItem(Guid.NewGuid(), plain.Id, "Shirt", string.Empty, 5, 18, 4),
                new InventoryItem(Guid.NewGuid(), plain.Id, "Hat", string.Empty, 6, 6, 0),
                new InventoryItem(Guid.NewGuid(), plain.Id, "Coalesced", string.Empty, 6, 6, 0x200000),
            ],
            [],
            pageSize: 50,
            reset: true);
        cof.AddItems([new InventoryItem(Guid.NewGuid(), cof.Id, "Worn shirt", string.Empty, 5, 18, 4)], [], pageSize: 50, reset: true);
        var shirt = plain.ItemNodes.Single(node => node.Name == "Shirt");
        var hat = plain.ItemNodes.Single(node => node.Name == "Hat");
        var coalesced = plain.ItemNodes.Single(node => node.Name == "Coalesced");

        // Wearables and single objects wear (a copy-style drop: nothing moves); plain folders add their contents.
        Assert.True(InventoryViewModel.DropEffect([shirt], cof));
        Assert.True(InventoryViewModel.DropEffect([shirt, hat], cof));
        Assert.True(InventoryViewModel.DropEffect([plain], cof));

        // can_move_to_outfit refusals: notecards, coalesced objects, protected folders, and rows already in the COF.
        Assert.Null(InventoryViewModel.DropEffect([notecards.ItemNodes[0]], cof));
        Assert.Null(InventoryViewModel.DropEffect([coalesced], cof));
        Assert.Null(InventoryViewModel.DropEffect([shirt, coalesced], cof));
        Assert.Null(InventoryViewModel.DropEffect([notecards], cof));
        Assert.Null(InventoryViewModel.DropEffect([cof.ItemNodes[0]], cof));
    }
}
