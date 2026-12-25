using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class OutfitEntryTests
{
    [Theory]
    [InlineData(5, 5, true, false, false, false)]
    [InlineData(13, 13, false, true, false, false)]
    [InlineData(18, 18, false, true, false, false)]
    [InlineData(6, 6, false, false, true, false)]
    [InlineData(21, 21, false, false, false, true)]
    [InlineData(7, 7, false, false, false, false)]
    public void WornItemsExposeTheirOutfitCategory(
        int assetType,
        int inventoryType,
        bool clothing,
        bool bodyPart,
        bool attachment,
        bool gesture)
    {
        var item = new InventoryItem(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Worn item",
            string.Empty,
            assetType,
            inventoryType,
            Flags: 0);
        var entry = new OutfitEntryViewModel(item.Id, item.Id, item.Name, "Worn item", item);

        Assert.Equal(clothing, entry.IsClothing);
        Assert.Equal(bodyPart, entry.IsBodyPart);
        Assert.Equal(attachment, entry.IsAttachment);
        Assert.Equal(gesture, entry.IsGesture);
    }

    [Fact]
    public void ClothingIsListedFromTheOutsideIn()
    {
        const int Shirt = 4;
        InventoryLink Link(string name, int asset, int flags, string order) => new(
            Guid.NewGuid(), Guid.Empty, name, order, Guid.NewGuid(), false,
            new InventoryItem(Guid.NewGuid(), Guid.Empty, name, string.Empty, asset, asset, flags), null);
        var links = new[]
        {
            Link("Shape", 13, 0, string.Empty), Link("Under", 5, Shirt, "@400"), Link("Trousers", 5, 5, "@500"),
            Link("Over", 5, Shirt, "@402"), Link("Between", 5, Shirt, "@401"), Link("Hat", 6, 0, string.Empty),
        };
        var layers = OutfitLayers.Find(links);
        Assert.Equal(new OutfitLayer(Shirt, 2, 3), layers[links[3].Id]);
        Assert.Equal(new OutfitLayer(5, 0, 1), layers[links[2].Id]);
        Assert.Equal(4, layers.Count);

        var rows = links.Select(link => new OutfitEntryViewModel(
            link.Id, link.TargetId, link.Name, string.Empty, link.Item, layer: layers.TryGetValue(link.Id, out var layer) ? layer : null));
        Assert.Equal(["Hat", "Over", "Between", "Under", "Trousers", "Shape"], InventoryViewModel.ArrangeOutfit(rows).Select(row => row.Name));
    }

    [Fact]
    public void DetachOnlyAttachmentsCountAsAttachmentsEvenWithoutItemMetadata()
    {
        var entry = new OutfitEntryViewModel(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Unresolved attachment",
            "Attachment",
            item: null,
            attachmentObjectId: Guid.NewGuid());

        Assert.True(entry.IsAttachment);
        Assert.False(entry.IsClothing);
        Assert.False(entry.IsBodyPart);
        Assert.False(entry.IsGesture);
    }

    [Fact]
    public void UnresolvedFolderLinksBelongToNoTypedOutfitCategory()
    {
        var entry = new OutfitEntryViewModel(Guid.NewGuid(), Guid.NewGuid(), "Folder link", "Folder link", item: null);

        Assert.False(entry.IsClothing);
        Assert.False(entry.IsBodyPart);
        Assert.False(entry.IsAttachment);
        Assert.False(entry.IsGesture);
    }
}
