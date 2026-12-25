using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class BuyRulesTests
{
    [Theory]
    [InlineData(0xE000u, "copy, modify, transfer")]
    [InlineData(0x2000u, "no copy, no modify, transfer")]
    [InlineData(0u, "no copy, no modify, no transfer")]
    public void PermissionsAreThoseOfTheBuyer(uint mask, string expected)
    {
        Assert.Equal(expected, BuyRules.PermissionsText(mask));
    }

    [Fact]
    public void ItemsTheSellerMayNotGiveAwayAreNotListed()
    {
        var contents = BuyRules.Contents([Item("Hat", 6, 0xE000, 0x8000), Item("Secret", 10, 0xC000, 0xE000), Item("Odd", null, 0xE000, 0xE000)]);

        var hat = Assert.Single(contents);
        Assert.Equal("Hat", hat.Name);
        Assert.EndsWith("copy, no modify, no transfer", hat.Details, StringComparison.Ordinal);
    }

    private static ObjectInventoryItem Item(string name, int? assetType, uint ownerMask, uint nextOwnerMask)
    {
        var item = new InventoryItem(Guid.NewGuid(), Guid.NewGuid(), name, string.Empty, assetType, null, 0);
        var details = new InventoryItemDetails(item, null, null, null, null, null, ownerMask, ownerMask, 0, 0, nextOwnerMask, null, null, null, null, null, null, null);
        return new ObjectInventoryItem(details, null, null, null);
    }
}
