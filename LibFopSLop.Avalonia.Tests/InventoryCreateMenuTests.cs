using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryCreateMenuTests
{
    private static InventoryTreeNodeViewModel Folder(InventoryTreeNodeViewModel? parent, string name, int type)
    {
        var folder = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), parent?.Id ?? Guid.Empty, name, InventorySource.Personal, preferredType: type, parent);
        parent?.AddSubfolder(folder);
        return folder;
    }

    [Fact]
    public void CreateEntriesFollowTheOfficialFolderRules()
    {
        var root = Folder(null, "My Inventory", 8);
        var plain = Folder(root, "Stuff", -1);
        var clothing = Folder(root, "Clothing", 5);
        var cof = Folder(root, "Current Outfit", 46);
        var myOutfits = Folder(root, "My Outfits", 48);
        var outfit = Folder(myOutfits, "Party", 47);
        var outfitSubfolder = Folder(myOutfits, "Summer", -1);
        var trash = Folder(root, "Trash", 14);
        var trashed = Folder(trash, "Old", -1);

        Assert.True(InventoryViewModel.IsCreateDestination(root));
        Assert.True(InventoryViewModel.IsCreateDestination(plain));
        Assert.True(InventoryViewModel.IsCreateDestination(clothing));
        Assert.False(InventoryViewModel.IsCreateDestination(cof));
        Assert.False(InventoryViewModel.IsCreateDestination(myOutfits));
        Assert.False(InventoryViewModel.IsCreateDestination(outfit));
        Assert.False(InventoryViewModel.IsCreateDestination(outfitSubfolder));
        Assert.False(InventoryViewModel.IsCreateDestination(trash));
        Assert.False(InventoryViewModel.IsCreateDestination(trashed));

        // New folder still works in My Outfits (New Outfit Folder), never in an outfit or the COF.
        Assert.True(InventoryViewModel.IsFolderCreateDestination(myOutfits));
        Assert.True(InventoryViewModel.IsFolderCreateDestination(outfitSubfolder));
        Assert.False(InventoryViewModel.IsFolderCreateDestination(outfit));
        Assert.False(InventoryViewModel.IsFolderCreateDestination(cof));
    }

    [Fact]
    public void UngroupSkipsSystemOutfitAndMyOutfitsFolders()
    {
        var root = Folder(null, "My Inventory", 8);
        var plain = Folder(root, "Stuff", -1);
        var clothing = Folder(root, "Clothing", 5);
        var myOutfits = Folder(root, "My Outfits", 48);
        var outfitSubfolder = Folder(myOutfits, "Summer", -1);
        var outfit = Folder(root, "Loose outfit", 47);

        Assert.True(InventoryViewModel.CanUngroupFolder(plain));
        Assert.False(InventoryViewModel.CanUngroupFolder(root));
        Assert.False(InventoryViewModel.CanUngroupFolder(clothing));
        Assert.False(InventoryViewModel.CanUngroupFolder(outfitSubfolder));
        Assert.False(InventoryViewModel.CanUngroupFolder(outfit));
    }

    [Theory]
    [InlineData(InventoryCreateKind.Gesture, -1, "New Gesture")]
    [InlineData(InventoryCreateKind.Material, -1, "New Material")]
    [InlineData(InventoryCreateKind.DayCycle, -1, "New Day Cycle")]
    [InlineData(InventoryCreateKind.Wearable, 4, "New Shirt")]
    [InlineData(InventoryCreateKind.Wearable, 0, "New Shape")]
    public void DefaultNamesMatchTheViewer(InventoryCreateKind kind, int wearableType, string expected)
    {
        Assert.Equal(expected, InventoryViewModel.DefaultCreateName(kind, wearableType));
    }
}
