using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WornThingsTests
{
    private static InventoryLink Link(string name, int? assetType, bool isFolder = false) => new(
        Guid.NewGuid(), Guid.Empty, "link", string.Empty, Guid.NewGuid(), isFolder,
        assetType is { } type ? new InventoryItem(Guid.NewGuid(), Guid.Empty, name, string.Empty, type, type, null) : null, null);

    [Fact]
    public void AttachedThingsComeFirstAndTheBodyStays()
    {
        var folder = new InventoryFolder(Guid.NewGuid(), Guid.Empty, "Current Outfit", 46, 1);
        var worn = WornThings.Of(new InventoryContents(folder, [], [], [Link("Skin", 13), Link("Wave", 21), Link("Shirt", 5), Link("Tail", 6), Link("Boots", 6), Link("Saved", null, isFolder: true), Link("?", null)]));

        Assert.Equal(["Boots", "Tail", "Shirt", "Skin", "link"], worn.Select(static thing => thing.Name));
        Assert.Equal(["Skin"], worn.Where(static thing => thing.CanTakeOff == false).Select(static thing => thing.Name));
    }
}
