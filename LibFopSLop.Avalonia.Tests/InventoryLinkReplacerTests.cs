using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class InventoryLinkReplacerTests
    {
        private static InventoryItem Item(int assetType, int wearableType = 0) =>
            new(Guid.NewGuid(), Guid.Empty, "item", string.Empty, assetType, 18, wearableType);

        [Fact]
        public void BodyPartNeedsConfirmationUnlessSameWearableType()
        {
            var shape = Item(InventoryLinkReplacer.BodyPartAssetType, 0);
            Assert.False(InventoryLinkReplacer.NeedsConfirmation(shape, Item(InventoryLinkReplacer.BodyPartAssetType, 0)));
            Assert.True(InventoryLinkReplacer.NeedsConfirmation(shape, Item(InventoryLinkReplacer.BodyPartAssetType, 1)));
            Assert.True(InventoryLinkReplacer.NeedsConfirmation(shape, Item(InventoryLinkReplacer.ObjectAssetType)));
            Assert.True(InventoryLinkReplacer.NeedsConfirmation(shape, null));
            Assert.False(InventoryLinkReplacer.NeedsConfirmation(Item(InventoryLinkReplacer.ObjectAssetType), Item(InventoryLinkReplacer.GestureAssetType)));
        }

        [Fact]
        public void SameTypeClothingKeepsOrderingDescription()
        {
            var shirt = Item(InventoryLinkReplacer.ClothingAssetType, 4);
            var otherShirt = Item(InventoryLinkReplacer.ClothingAssetType, 4);
            var pants = Item(InventoryLinkReplacer.ClothingAssetType, 5);
            Assert.Equal("@1", InventoryLinkReplacer.OutfitLinkDescription(shirt, "@1", otherShirt, "new"));
            Assert.Null(InventoryLinkReplacer.OutfitLinkDescription(shirt, "@1", otherShirt, "@1"));
            Assert.Null(InventoryLinkReplacer.OutfitLinkDescription(shirt, "@1", pants, "new"));
        }

        [Fact]
        public void BodyPartObjectGestureLinksGetEmptyDescription()
        {
            var old = Item(InventoryLinkReplacer.ObjectAssetType);
            Assert.Equal(string.Empty, InventoryLinkReplacer.OutfitLinkDescription(old, "x", Item(InventoryLinkReplacer.BodyPartAssetType), "desc"));
            Assert.Equal(string.Empty, InventoryLinkReplacer.OutfitLinkDescription(old, "x", Item(InventoryLinkReplacer.ObjectAssetType), "desc"));
            Assert.Equal(string.Empty, InventoryLinkReplacer.OutfitLinkDescription(old, "x", Item(InventoryLinkReplacer.GestureAssetType), "desc"));
            Assert.Null(InventoryLinkReplacer.OutfitLinkDescription(old, "x", Item(InventoryLinkReplacer.ObjectAssetType), string.Empty));
            Assert.Null(InventoryLinkReplacer.OutfitLinkDescription(old, "x", Item(7), "desc"));
        }

        [Fact]
        public void IsInsideWalksParents()
        {
            var root = Guid.NewGuid();
            var outfits = Guid.NewGuid();
            var outfit = Guid.NewGuid();
            var other = Guid.NewGuid();
            var folders = new Dictionary<Guid, InventoryFolder>
            {
                [root] = new(root, Guid.Empty, "root", 8, 1),
                [outfits] = new(outfits, root, "My Outfits", 48, 1),
                [outfit] = new(outfit, outfits, "Outfit", -1, 1),
                [other] = new(other, root, "Other", -1, 1),
            };
            Assert.True(InventoryLinkReplacer.IsInside(folders, outfit, outfits));
            Assert.True(InventoryLinkReplacer.IsInside(folders, outfits, outfits));
            Assert.False(InventoryLinkReplacer.IsInside(folders, other, outfits));
            Assert.False(InventoryLinkReplacer.IsInside(folders, Guid.NewGuid(), outfits));
        }
    }
}
