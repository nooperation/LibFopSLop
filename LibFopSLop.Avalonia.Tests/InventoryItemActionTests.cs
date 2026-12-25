using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryItemActionTests
{
    private const uint Modify = (uint)ObjectPermissionBits.Modify;
    private const uint Copy = (uint)ObjectPermissionBits.Copy;
    private const uint Transfer = (uint)ObjectPermissionBits.Transfer;

    private static InventoryTreeNodeViewModel ItemNode(int assetType, int inventoryType, uint? ownerMask)
    {
        var folder = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), Guid.Empty, "Stuff", InventorySource.Personal, preferredType: -1);
        folder.AddItems([new InventoryItem(Guid.NewGuid(), folder.Id, "Thing", string.Empty, assetType, inventoryType, 0) { OwnerMask = ownerMask }], [], pageSize: 50, reset: true);
        return Assert.Single(folder.ItemNodes);
    }

    [Fact]
    public void LandmarkSlurlEscapesTheRegionAndRoundsThePosition()
    {
        var target = new LandmarkTarget("Home", "Dore Island", 0, 1000, 1000, 127.6f, 3.2f, 24.5f);
        Assert.Equal("https://maps.secondlife.com/secondlife/Dore%20Island/128/3/24", InventoryViewModel.LandmarkSlurl(target));
        Assert.Throws<InvalidOperationException>(() => InventoryViewModel.RequireLandmarkSlurl(target));
        Assert.Equal(InventoryViewModel.LandmarkSlurl(target), InventoryViewModel.RequireLandmarkSlurl(target with { IsRegionKnown = true }));
    }

    [Fact]
    public void SaveSelectedNamesNumberRepeatsAndScrubIllegalCharacters()
    {
        var names = InventoryViewModel.TextureSaveNames(["Wood", "Wood", "a/b:c?", "Wood", "  "]);
        Assert.Equal(["Wood.png", "Wood_001.png", "a_b_c_.png", "Wood_002.png", "texture.png"], names);
    }

    [Theory]
    [InlineData(Modify | Copy | Transfer, true)]
    [InlineData(Copy | Transfer, false)]
    [InlineData(Modify | Copy, false)]
    public void TextureSaveNeedsFullPermissions(uint ownerMask, bool expected)
    {
        Assert.Equal(expected, InventoryViewModel.CanSaveTexture(ItemNode(0, 0, ownerMask)));
    }

    [Fact]
    public void SaveIsOnlyForTextures()
    {
        Assert.False(InventoryViewModel.CanSaveTexture(ItemNode(7, 7, Modify | Copy | Transfer)));
    }

    [Theory]
    [InlineData(Modify, true)]
    [InlineData(Copy | Transfer, false)]
    public void EditNeedsModifyRights(uint ownerMask, bool expected)
    {
        Assert.Equal(expected, InventoryViewModel.CanModifyItem(ItemNode(5, 18, ownerMask)));
    }
}
