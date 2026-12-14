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
