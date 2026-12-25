using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryFollowTests : IDisposable
{
    private static readonly Guid Objects = Guid.NewGuid();
    private static readonly Guid Trash = Guid.NewGuid();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "fopslop-follow-" + Guid.NewGuid().ToString("N"));
    private readonly InventoryCacheService _cache;
    private readonly InventoryItem _box = new(Guid.NewGuid(), Objects, "Box", "", 6, 6, 0, Guid.NewGuid(), true);

    public InventoryFollowTests()
    {
        _cache = new InventoryCacheService(_directory);
        _cache.Store(new InventoryContents(new InventoryFolder(Objects, Guid.NewGuid(), "Objects", 6, 7), [], [_box], []), InventorySource.Personal);
    }

    public void Dispose()
    {
        _cache.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void AnItemPutElsewhereConcernsBothFoldersAndKeepsItsPictureAndFavourite()
    {
        var folders = InventoryChanges.Apply(new InventoryItemNotifiedEvent(_box.Id, Trash, Guid.NewGuid(), 0, Guid.Empty, false) { Name = "Box 2", AssetType = 6, InventoryType = 6 }, _cache);
        Assert.Equal(new[] { Objects, Trash }.Order(), folders.Order());
        Assert.True(_cache.TryGetItem(_box.Id, out var item));
        Assert.Equal(("Box 2", Trash, _box.ThumbnailId, true), (item.Name, item.ParentId, item.ThumbnailId, item.Favorite));
    }

    [Fact]
    public void AnArrivalIsFoundInItsFolderBeforeTheFolderIsReadAgain()
    {
        var arrived = Guid.NewGuid();
        InventoryChanges.Apply(new InventoryItemNotifiedEvent(arrived, Objects, Guid.NewGuid(), 0, Guid.Empty, true) { Name = "Chair", AssetType = 6, InventoryType = 6 }, _cache);
        Assert.Equal("Chair", Assert.Single(_cache.FindFolderItems(Objects, InventorySource.Personal, item => item.Id == arrived)!).Name);
        Assert.Equal(2, _cache.FindFolderItems(Objects, InventorySource.Personal, static _ => true)!.Count);
    }

    [Fact]
    public void AnItemThatWentOrMovedLeavesTheListOfItsOldFolder()
    {
        // Search reads these lists for folders the window has not opened, and nothing reads such a folder again
        _cache.Store(new InventoryContents(new InventoryFolder(Trash, Guid.NewGuid(), "Trash", 14, 3), [], [], []), InventorySource.Personal);
        var item = new InventoryItem(Guid.NewGuid(), Objects, "Gift", "", 7, 7, 0);
        _cache.RememberItemInFolder(Objects, item, InventorySource.Personal);
        _cache.RememberItemInFolder(Trash, item with { ParentId = Trash }, InventorySource.Personal);
        Assert.Empty(_cache.FindFolderItems(Objects, InventorySource.Personal, row => row.Id == item.Id)!);
        Assert.Single(_cache.FindFolderItems(Trash, InventorySource.Personal, row => row.Id == item.Id)!);

        Assert.Equal([Trash], InventoryChanges.Apply(new InventoryItemRemovedEvent(item.Id), _cache));
        Assert.Empty(_cache.FindFolderItems(Trash, InventorySource.Personal, row => row.Id == item.Id)!);
    }

    [Fact]
    public void AnItemReadAgainCountsOnlyWhenItIsDifferent()
    {
        static InventoryItemRefreshedEvent Read(InventoryItem item, uint owner) => new(new InventoryItemDetails(
            item, Guid.Empty, null, null, null, null, null, owner, null, null, null, null, null, null, null, null, null, null));
        var given = new InventoryItem(Guid.NewGuid(), Objects, "Gift", "", 7, 7, 0);
        Assert.Equal([Objects], InventoryChanges.Apply(Read(given, 0x2000), _cache));
        Assert.Equal(0x2000u, Assert.Single(_cache.FindFolderItems(Objects, InventorySource.Personal, item => item.Id == given.Id)!).OwnerMask);
        Assert.Empty(InventoryChanges.Apply(Read(given, 0x2000), _cache));
        Assert.Equal(new[] { Objects, Trash }.Order(), InventoryChanges.Apply(Read(given with { ParentId = Trash }, 0x2000), _cache).Order());
    }

    [Fact]
    public void ARemovedItemNamesTheFolderItWasIn()
    {
        Assert.Equal([Objects], InventoryChanges.Apply(new InventoryItemRemovedEvent(_box.Id), _cache));
        Assert.False(_cache.TryGetItem(_box.Id, out _));
        Assert.Empty(InventoryChanges.Apply(new InventoryItemRemovedEvent(_box.Id), _cache));
    }

    [Fact]
    public void AFolderIsOutdatedUntilItIsReadAndAfterItChanged()
    {
        Assert.False(_cache.IsOutdated(Objects, InventorySource.Personal));
        Assert.True(_cache.IsOutdated(Trash, InventorySource.Personal));
        _cache.MarkOutdated([Objects]);
        Assert.True(_cache.IsOutdated(Objects, InventorySource.Personal));
    }

    [Fact]
    public void AVersionAlreadyReadIsNoChange()
    {
        InventoryAisDeltaEvent Delta(int version) => new(new InventoryAisDelta([], [], [], new Dictionary<Guid, int> { [Objects] = version }));
        Assert.Empty(InventoryChanges.Apply(Delta(7), _cache));
        Assert.Equal([Objects], InventoryChanges.Apply(Delta(8), _cache));
    }

    [Fact]
    public void AnOutdatedFolderIsReadAgain()
    {
        Assert.True(_cache.TryGetCachedFolder(Objects, InventorySource.Personal, 7, out _, out _));
        _cache.MarkOutdated([Objects, Trash]);
        Assert.False(_cache.TryGetCachedFolder(Objects, InventorySource.Personal, 7, out _, out _));
        Assert.True(_cache.TryGetItem(_box.Id, out _));
    }

    [Theory]
    [InlineData("abc", "abc", 0)]
    [InlineData("abc", "axbc", 1)]
    [InlineData("abc", "ac", 1)]
    [InlineData("abcd", "dabc", 1)]
    [InlineData("abc", "", 1)]
    [InlineData("abcdef", "fxca", 6)]
    public void AShownListIsChangedAsLittleAsPossible(string before, string after, int mostChanges)
    {
        var rows = (before + after).Distinct().ToDictionary(letter => letter, letter => letter.ToString());
        var shown = new ObservableCollection<string>(before.Select(letter => rows[letter]));
        var changes = 0;
        shown.CollectionChanged += (_, _) => changes++;
        CollectionSync.Apply(shown, after.Select(letter => rows[letter]).ToList());
        Assert.Equal(after, string.Concat(shown));
        Assert.InRange(changes, 0, mostChanges);
    }
}
