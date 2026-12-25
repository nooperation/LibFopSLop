using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryPickerRulesTests
{
    [Fact]
    public void TexturePickerAcceptsTextureAssetAndInventoryTypes()
    {
        Assert.True(InventoryPickerRules.IsPickable(
            InventoryPickKind.Texture,
            Item(assetType: InventoryPickerRules.TextureAssetType, inventoryType: 0)));
        Assert.True(InventoryPickerRules.IsPickable(
            InventoryPickKind.Texture,
            Item(assetType: null, inventoryType: InventoryPickerRules.TextureAssetType)));
        Assert.False(InventoryPickerRules.IsPickable(
            InventoryPickKind.Texture,
            Item(assetType: InventoryPickerRules.MaterialAssetType, inventoryType: InventoryPickerRules.MaterialInventoryType)));
    }

    [Fact]
    public void MaterialPickerAcceptsMaterialAssetAndInventoryTypes()
    {
        Assert.True(InventoryPickerRules.IsPickable(
            InventoryPickKind.Material,
            Item(assetType: InventoryPickerRules.MaterialAssetType, inventoryType: InventoryPickerRules.MaterialInventoryType)));
        Assert.True(InventoryPickerRules.IsPickable(
            InventoryPickKind.Material,
            Item(assetType: null, inventoryType: InventoryPickerRules.MaterialInventoryType)));
        Assert.False(InventoryPickerRules.IsPickable(
            InventoryPickKind.Material,
            Item(assetType: InventoryPickerRules.TextureAssetType, inventoryType: InventoryPickerRules.TextureAssetType)));
    }

    [Fact]
    public void ItemsWithoutAnAssetIdAreNotPickable()
    {
        Assert.False(InventoryPickerRules.IsPickable(
            InventoryPickKind.Texture,
            Item(assetType: 0, inventoryType: 0, withAssetId: false)));
    }

    [Fact]
    public void APickerForAnyItemTakesItemsOfUnknownAsset()
    {
        Assert.True(InventoryPickerRules.IsPickable(InventoryPickKind.Any, Item(assetType: 6, inventoryType: 6, withAssetId: false)));
        Assert.Equal("item", InventoryPickerRules.Label(InventoryPickKind.Any));
    }

    [Theory]
    [InlineData(0xA000u, true, 7, false, true)]
    [InlineData(0x8000u, true, 7, false, false)]
    [InlineData(0x2000u, true, 7, false, false)]
    [InlineData(0xA000u, false, 7, false, false)]
    [InlineData(0xA000u, true, 6, true, false)]
    [InlineData(0xA000u, true, 6, false, true)]
    [InlineData(null, true, 7, false, true)]
    public void AnItemForANoticeMustBeOnesOwnToCopyAndToGive(uint? ownerMask, bool isOwn, int assetType, bool isAttached, bool isAllowed)
    {
        var self = Guid.NewGuid();
        var item = Item(assetType, assetType) with { OwnerMask = ownerMask, OwnerId = isOwn ? self : Guid.NewGuid() };

        Assert.Equal(isAllowed, NoticeItemRules.Refusal(item, self, isAttached) is null);
    }

    [Fact]
    public void FoldersThrownIntoTheTrashCountAsTrash()
    {
        var root = Guid.NewGuid();
        InventoryFolder Folder(Guid parent, int type) => new(Guid.NewGuid(), parent, "folder", type, 1);
        var trash = Folder(root, 14);
        var thrown = Folder(trash.Id, -1);
        var inside = Folder(thrown.Id, -1);
        var kept = Folder(root, 7);

        Assert.Equal(new[] { trash.Id, thrown.Id, inside.Id }.Order(), InventoryPickerRules.FoldersInTrash([inside, kept, thrown, trash]).Order());
        Assert.Empty(InventoryPickerRules.FoldersInTrash([kept]));
    }

    [Fact]
    public void TheSystemFolderTypesMatchTheViewer()
    {
        Assert.Equal(0, InventoryPickerRules.FolderType(InventoryPickKind.Texture));
        Assert.Equal(57, InventoryPickerRules.FolderType(InventoryPickKind.Material));
    }

    private static InventoryItem Item(int? assetType, int? inventoryType, bool withAssetId = true)
    {
        return new InventoryItem(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "item",
            string.Empty,
            assetType,
            inventoryType,
            0)
        {
            AssetId = withAssetId ? Guid.NewGuid() : null,
        };
    }
}
