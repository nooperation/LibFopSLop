using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class OutfitListTests
{
    private static readonly Guid Root = Guid.NewGuid();
    private static readonly Guid MyOutfits = Guid.NewGuid();

    private static InventoryFolder Folder(string name, Guid parent, int type = 47, bool favorite = false) => new(Guid.NewGuid(), parent, name, type, 1, null, favorite);

    [Fact]
    public void FindsWhatIsBelowMyOutfitsAtAnyDepthAndNothingElse()
    {
        var group = Folder("Winter", MyOutfits, -1);
        var folders = new[]
        {
            new InventoryFolder(MyOutfits, Root, "My Outfits", 48, 1),
            Folder("Beach", MyOutfits), group, Folder("Ski", group.Id), Folder("Old outfit", Guid.NewGuid()),
        };
        Assert.Equal(["Beach", "Ski", "Winter"], OutfitList.Find(folders).Select(outfit => outfit.Name).Order());
    }

    [Fact]
    public void FavouritesComeFirstAndEveryWordMustMatch()
    {
        var outfits = new[] { Folder("red dress", MyOutfits), Folder("Blue dress", MyOutfits), Folder("Work", MyOutfits, favorite: true) };
        Assert.Equal(["Work", "Blue dress", "red dress"], OutfitList.Arrange(outfits, "").Select(outfit => outfit.Name));
        Assert.Equal(["red dress"], OutfitList.Arrange(outfits, " DRESS  red").Select(outfit => outfit.Name));
        Assert.Empty(OutfitList.Arrange(outfits, "red work"));
    }

    [Fact]
    public void ByChanceNeitherTheWornOneNorAFolderOfOutfits()
    {
        var worn = Folder("Beach", MyOutfits);
        var group = Folder("Winter", MyOutfits, -1);
        var ski = Folder("Ski", group.Id);
        var party = Folder("Party", MyOutfits, favorite: true);
        InventoryFolder[] all = [worn, group, ski, party];
        var random = new Random(1);
        var picked = Enumerable.Range(0, 50).Select(_ => OutfitList.Pick(all, all, worn.Id, preferFavorites: false, random)?.Name).ToHashSet();
        Assert.Equal(["Party", "Ski"], picked.Order());
        Assert.Equal("Party", OutfitList.Pick(all, all, worn.Id, preferFavorites: true, random)?.Name);
        Assert.False(OutfitList.Pick(all, all, party.Id, preferFavorites: true, random)?.Favorite);
        Assert.Null(OutfitList.Pick([worn], all, worn.Id, preferFavorites: false, random));
    }

    [Fact]
    public void TheWornOutfitIsTheFolderLink()
    {
        var target = Guid.NewGuid();
        InventoryLink Link(bool isFolder, Guid id) => new(Guid.NewGuid(), Root, "", "", id, isFolder, null, null);
        var folder = new InventoryFolder(Root, Guid.Empty, "Current Outfit", 46, 1);
        Assert.Equal(target, OutfitList.WornOutfit(new InventoryContents(folder, [], [], [Link(false, Guid.NewGuid()), Link(true, target)])));
        Assert.Equal(Guid.Empty, OutfitList.WornOutfit(new InventoryContents(folder, [], [], [Link(false, Guid.NewGuid())])));
    }
}
