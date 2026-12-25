using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryProtectionTests
{
    private readonly Dictionary<Guid, InventoryTreeNodeViewModel> _folders = [];

    private InventoryTreeNodeViewModel Folder(string name, InventoryTreeNodeViewModel? parent, int type = -1)
    {
        var folder = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), parent?.Id ?? Guid.Empty, name, InventorySource.Personal, type, parent);
        parent?.AddSubfolder(folder);
        _folders[folder.Id] = folder;
        return folder;
    }

    private bool Touches(InventoryTreeNodeViewModel node, params Guid[] kept) =>
        InventoryViewModel.TouchesProtected(node, kept, id => _folders.GetValueOrDefault(id));

    [Fact]
    public void KeepsTheFolderItsContentsAndTheFoldersAboveIt()
    {
        var root = Folder("My Inventory", null, 8);
        var outer = Folder("Outer", root);
        var kept = Folder("Kept", outer);
        var inner = Folder("Inner", kept);
        var beside = Folder("Beside", outer);
        foreach (var folder in new[] { outer, inner, beside })
        {
            folder.AddItems([new InventoryItem(Guid.NewGuid(), folder.Id, "Thing", string.Empty, 7, 7, 0)], [], 100, true);
        }

        Assert.True(Touches(kept, kept.Id));
        Assert.True(Touches(inner, kept.Id));
        Assert.True(Touches(inner.ItemNodes[0], kept.Id));
        Assert.True(Touches(outer, kept.Id));
        Assert.False(Touches(outer.ItemNodes[0], kept.Id));
        Assert.False(Touches(beside, kept.Id));
        Assert.False(Touches(beside.ItemNodes[0], kept.Id));
        Assert.False(Touches(kept));
        Assert.False(Touches(outer, Guid.NewGuid()));
    }

    [Fact]
    public void EmptyFoldersAreFoundAtTheirTop()
    {
        var root = Folder("My Inventory", null, 8);
        var empty = Folder("Empty", root);
        Folder("Inside", Folder("Middle", empty));
        var full = Folder("Full", root);
        var beside = Folder("Beside", full);
        var system = Folder("Clothing", root, 5);
        var inSystem = Folder("In the system folder", system);
        var unread = Folder("Unread", root);
        Folder("Shoes", Folder("#RLV", root));
        Folder("In Trash", Folder("Trash", root, 14));
        var found = new List<InventoryTreeNodeViewModel>();
        var missing = 0;
        InventoryViewModel.CollectEmptyFolders(root, folder => folder == full ? 3 : folder == unread ? null : 0, found, ref missing);
        Assert.Equal(["Beside", "Empty", "In the system folder"], found.Select(static folder => folder.Name).Order());
        Assert.Equal(1, missing);
    }

    [Fact]
    public void TrashIsNotKept()
    {
        var root = Folder("My Inventory", null, 8);
        var trash = Folder("Trash", root, 14);
        var kept = Folder("Kept", trash);
        Assert.False(Touches(kept, kept.Id));
        Assert.False(Touches(root, kept.Id));
    }
}
