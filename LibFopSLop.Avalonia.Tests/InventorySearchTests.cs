using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventorySearchTests
{
    private static readonly Guid Folder = Guid.NewGuid();

    [Theory]
    [InlineData("red hat", true)]
    [InlineData("HAT red", true)]
    [InlineData("wool", true)]
    [InlineData("red shoe", false)]
    public void EveryWordHasToBeInTheNameOrTheDescription(string text, bool matches)
    {
        Assert.Equal(matches, new InventorySearch(text, 0, null).Matches(Item("Big red hat", "made of wool")));
    }

    [Fact]
    public void TheOwnNoteIsLookedAtToo()
    {
        var item = Item("Big red hat");
        Func<Guid, string?> note = id => id == item.Id ? "goes with the harbour coat" : null;
        Assert.True(new InventorySearch("harbour hat", 0, null) { FindNote = note }.Matches(item));
        Assert.False(new InventorySearch("harbour shoe", 0, null) { FindNote = note }.Matches(item));
        Assert.False(new InventorySearch("harbour", 0, null) { FindNote = note }.Matches(Item("Big red hat")));
    }

    [Fact]
    public void AMakerIsFoundByNameAndAnIdByItsStart()
    {
        var maker = Guid.NewGuid();
        var item = Item("Big red hat") with { CreatorId = maker, AssetId = Guid.Parse("11112222-3333-4444-5555-666677778888") };
        var search = new InventorySearch("some maker", 0, null) { Field = InventorySearchField.Maker, FindMaker = id => id == maker ? "Maker Someone" : null };
        Assert.True(search.Matches(item));
        Assert.False(search.Matches(item with { CreatorId = Guid.NewGuid() }));
        Assert.False(search.Matches(item with { CreatorId = null }));
        Assert.False(new InventorySearch("hat", 0, null) { Field = InventorySearchField.Maker, FindMaker = _ => "x" }.Matches(item));
        Assert.True(new InventorySearch("11112222-3333", 0, null) { Field = InventorySearchField.Id }.Matches(item));
        Assert.True(new InventorySearch(item.Id.ToString(), 0, null) { Field = InventorySearchField.Id }.Matches(item));
    }

    [Theory]
    [InlineData(InventorySearchRights.Copy, 0x8000u, true)]
    [InlineData(InventorySearchRights.Copy, 0x6000u, false)]
    [InlineData(InventorySearchRights.NoCopy, 0x6000u, true)]
    [InlineData(InventorySearchRights.NoCopy, 0xE000u, false)]
    [InlineData(InventorySearchRights.Modify, 0x4000u, true)]
    [InlineData(InventorySearchRights.Transfer, 0xC000u, false)]
    [InlineData(InventorySearchRights.Full, 0xE000u, true)]
    [InlineData(InventorySearchRights.Full, 0xC000u, false)]
    public void PermissionsAreThoseOfTheOwner(InventorySearchRights rights, uint mask, bool matches)
    {
        var search = new InventorySearch(string.Empty, 0, null) { Rights = rights };
        Assert.False(search.IsEmpty);
        Assert.Equal(matches, search.Matches(Item("hat") with { OwnerMask = mask }));
        Assert.False(search.Matches(Item("not known")));
    }

    [Fact]
    public void OwnWorkCanBeToldFromThatOfOthers()
    {
        var self = Guid.NewGuid();
        var mine = new InventorySearch(string.Empty, 0, null) { Origin = InventorySearchOrigin.Me, Self = self };
        var others = mine with { Origin = InventorySearchOrigin.Others };
        Assert.False(mine.IsEmpty);
        Assert.True(mine.Matches(Item("hat") with { CreatorId = self }));
        Assert.False(mine.Matches(Item("hat") with { CreatorId = Guid.NewGuid() }));
        Assert.True(others.Matches(Item("hat") with { CreatorId = Guid.NewGuid() }));
        Assert.False(others.Matches(Item("hat") with { CreatorId = self }));
        Assert.False(others.Matches(Item("hat") with { CreatorId = null }));
    }

    [Fact]
    public void AnAgeLeavesOutOlderItemsAndThoseWithoutADate()
    {
        var search = new InventorySearch(string.Empty, 0, 1000);
        Assert.True(search.Matches(Item("new") with { CreatedAt = 1000 }));
        Assert.False(search.Matches(Item("old") with { CreatedAt = 999 }));
        Assert.False(search.Matches(Item("undated")));
    }

    [Fact]
    public void APhraseIsFoundInTheLinesOfAText()
    {
        const string text = "default\r\n{\r\n    state_entry() { llSay(0, \"hi\"); }\n    touch_start(integer n) { LLSAY(0, \"x\"); }\n}";
        Assert.Equal("Line 3: state_entry() { llSay(0, \"hi\"); } (2 lines)", TextMatch.Find(text, "llsay(")?.ToString());
        Assert.Null(TextMatch.Find(text, "llOwnerSay"));
        Assert.Null(TextMatch.Find(text, string.Empty));

        var longLine = TextMatch.Find(new string('a', 500) + "needle" + new string('b', 500), "needle")!;
        Assert.StartsWith("…a", longLine.Preview, StringComparison.Ordinal);
        Assert.Contains("needle", longLine.Preview, StringComparison.Ordinal);
        Assert.InRange(longLine.Preview.Length, 100, 142);
    }

    [Fact]
    public void ReadTextsAreKeptWhileThereIsRoomAndTheAssetIsTheSame()
    {
        var cache = new ItemTextCache(10);
        var (item, other, asset) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        cache.Remember(item, asset, "12345678");
        cache.Remember(other, Guid.Empty, "12345");
        Assert.Equal("12345678", cache.Find(item, asset));
        Assert.Null(cache.Find(item, Guid.NewGuid()));
        Assert.Null(cache.Find(other, Guid.Empty));

        cache.Forget(item);
        cache.Remember(other, Guid.Empty, "12345");
        Assert.Null(cache.Find(item, asset));
        Assert.Equal("12345", cache.Find(other, Guid.Empty));
    }

    [Theory]
    [InlineData(6, 2)]
    [InlineData(5, 3)]
    [InlineData(13, 3)]
    [InlineData(7, 4)]
    [InlineData(10, 5)]
    [InlineData(2, 11)]
    [InlineData(56, 13)]
    [InlineData(57, 12)]
    public void AnItemIsOfOneKind(int assetType, int kind)
    {
        var item = Item("x") with { AssetType = assetType };
        Assert.Equal([0, kind], Enumerable.Range(0, 14).Where(candidate => InventorySearch.IsOfKind(item, candidate)));
    }

    [Theory]
    [InlineData(56, null, "Settings")]
    [InlineData(null, 25, "Settings")]
    [InlineData(57, 26, "Material")]
    [InlineData(49, null, "Mesh")]
    [InlineData(99, null, "Item (99)")]
    public void KindsHaveTheirName(int? assetType, int? inventoryType, string expected)
    {
        Assert.Equal(expected, InventoryText.AssetKind(assetType, inventoryType));
    }

    [Fact]
    public async Task AFolderReadBeforeDatesWereKeptIsReadAgain()
    {
        var directory = Directory.CreateTempSubdirectory("libfopslop-inventory-").FullName;
        try
        {
            var agent = Guid.NewGuid();
            var item = Item("hat");
            await File.WriteAllTextAsync(Path.Combine(directory, $"inventory-cache-{agent:D}.json"),
                $$$"""{"schemaVersion":2,"agentId":"{{{agent}}}","folders":{"{{{Folder}}}":{"version":4,"items":[{"id":"{{{item.Id}}}","parentId":"{{{Folder}}}","name":"hat","description":""}],"links":[]}}""" + "}",
                CancellationToken.None);
            using var cache = new InventoryCacheService(directory);
            await cache.EnsureLoadedAsync(agent, CancellationToken.None);

            var folder = new InventoryFolder(Folder, Guid.Empty, "f", -1, 4);
            Assert.False(cache.IsCurrent(folder, InventorySource.Personal));
            Assert.Equal(["hat"], cache.FindFolderItems(Folder, InventorySource.Personal, _ => true)!.Select(found => found.Name));
            Assert.Null(cache.FindFolderItems(Guid.NewGuid(), InventorySource.Personal, _ => true));

            cache.Store(new InventoryContents(folder, [], [item with { CreatedAt = 7 }], []), InventorySource.Personal);
            Assert.True(cache.IsCurrent(folder, InventorySource.Personal));
            Assert.Equal([7u], cache.FindFolderItems(Folder, InventorySource.Personal, _ => true)!.Select(found => found.CreatedAt!.Value));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static InventoryItem Item(string name, string description = "") => new(Guid.NewGuid(), Folder, name, description, 6, 6, 0);
}
