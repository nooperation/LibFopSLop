using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryFolderIndexTests
{
    [Fact]
    public void FindsNestedFoldersInEveryRoot()
    {
        var personal = Folder("My Inventory", parent: null);
        var clothing = Add(personal, "Clothing");
        var formal = Add(clothing, "Formal");
        var library = Folder("Library", parent: null, InventorySource.Library);
        var objects = Add(library, "Objects");
        var index = new InventoryFolderIndex();
        var roots = new List<InventoryTreeNodeViewModel> { personal, library };

        Assert.Same(formal, index.Find(formal.Id, roots));
        Assert.Same(objects, index.Find(objects.Id, roots));
        Assert.Same(personal, index.Find(personal.Id, roots));
        Assert.Equal(5, index.Count);
        Assert.Null(index.Find(Guid.NewGuid(), roots));
    }

    [Fact]
    public void AddedSubtreesAreFoundWithoutARebuild()
    {
        var root = Folder("My Inventory", parent: null);
        var roots = new List<InventoryTreeNodeViewModel> { root };
        var index = new InventoryFolderIndex();
        index.Rebuild(roots);

        var created = Folder("New Folder", root);
        var nested = Add(created, "Nested");
        root.AddSubfolder(created);
        index.AddTree(created);

        Assert.Same(created, index.Find(created.Id, roots));
        Assert.Same(nested, index.Find(nested.Id, roots));
    }

    [Fact]
    public void ARebuiltTreeReplacesStaleNodesWithTheSameIds()
    {
        var oldRoot = Folder("My Inventory", parent: null);
        var oldChild = Add(oldRoot, "Clothing");
        var roots = new List<InventoryTreeNodeViewModel> { oldRoot };
        var index = new InventoryFolderIndex();
        Assert.Same(oldChild, index.Find(oldChild.Id, roots));

        // A refresh or move reload builds new nodes for the same folder ids under a new root.
        var newRoot = InventoryTreeNodeViewModel.Folder(null!, oldRoot.Id, Guid.Empty, "My Inventory", InventorySource.Personal, 8);
        var movedParent = Add(newRoot, "Outfits");
        var movedChild = InventoryTreeNodeViewModel.Folder(null!, oldChild.Id, movedParent.Id, "Clothing", InventorySource.Personal, 8, movedParent);
        movedParent.AddSubfolder(movedChild);
        roots[0] = newRoot;

        var found = index.Find(oldChild.Id, roots);
        Assert.Same(movedChild, found);
        Assert.Same(movedParent, found!.ParentFolder);
        Assert.Same(newRoot, index.Find(oldRoot.Id, roots));
    }

    [Fact]
    public void AfterClearAFolderAddedOutsideTheIndexIsFoundByRebuilding()
    {
        var root = Folder("My Inventory", parent: null);
        var roots = new List<InventoryTreeNodeViewModel> { root };
        var index = new InventoryFolderIndex();
        index.Rebuild(roots);

        var unindexed = Add(root, "Unindexed");
        index.Clear();

        Assert.Same(unindexed, index.Find(unindexed.Id, roots));
    }

    [Fact]
    public void DuplicateIdsResolveToTheFirstFolderInTreeOrder()
    {
        var sharedId = Guid.NewGuid();
        var first = Folder("My Inventory", parent: null);
        var firstDuplicate = InventoryTreeNodeViewModel.Folder(null!, sharedId, first.Id, "A", InventorySource.Personal, 8, first);
        first.AddSubfolder(firstDuplicate);
        var second = Folder("Library", parent: null, InventorySource.Library);
        var secondDuplicate = InventoryTreeNodeViewModel.Folder(null!, sharedId, second.Id, "B", InventorySource.Library, 8, second);
        second.AddSubfolder(secondDuplicate);
        var index = new InventoryFolderIndex();

        Assert.Same(firstDuplicate, index.Find(sharedId, [first, second]));
    }

    private static InventoryTreeNodeViewModel Folder(
        string name,
        InventoryTreeNodeViewModel? parent,
        InventorySource source = InventorySource.Personal)
    {
        return InventoryTreeNodeViewModel.Folder(
            null!,
            Guid.NewGuid(),
            parent?.Id ?? Guid.Empty,
            name,
            source,
            preferredType: 8,
            parent);
    }

    private static InventoryTreeNodeViewModel Add(InventoryTreeNodeViewModel parent, string name)
    {
        var child = Folder(name, parent, parent.Source);
        parent.AddSubfolder(child);
        return child;
    }
}
