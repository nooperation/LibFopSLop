using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AcceptedInventoryOfferTests
{
    private static readonly Guid s_notecards = Guid.NewGuid();
    private static readonly DateTimeOffset s_now = DateTimeOffset.UtcNow;

    [Fact]
    public void AnArrivalIsMatchedByFolderTypeAndName()
    {
        var rules = Expected("'Rules'  ( http://slurl.com/secondlife/X/1/2/3 )");
        var help = Expected("'Help'  ( http://slurl.com/secondlife/X/1/2/3 )");

        Assert.Same(help, MainViewModel.MatchExpected([rules, help], Arrived("Help"), s_now));
        Assert.Null(MainViewModel.MatchExpected([rules, help], Arrived("Something else"), s_now));

        // Only one is waited for: a name the text does not carry is no reason to miss it
        Assert.Same(rules, MainViewModel.MatchExpected([rules], Arrived("Rules (copy)"), s_now));
        Assert.Null(MainViewModel.MatchExpected([rules], Arrived("Rules") with { AssetType = 0 }, s_now));
        Assert.Null(MainViewModel.MatchExpected([rules], Arrived("Rules") with { FolderId = Guid.NewGuid() }, s_now));
        Assert.Null(MainViewModel.MatchExpected([rules], Arrived("Rules"), s_now.AddMinutes(1)));
    }

    [Theory]
    [InlineData(7, true)]
    [InlineData(0, true)]
    [InlineData(6, false)]
    [InlineData(8, false)]
    public void OnlyThingsToLookAtCanBeOpened(int assetType, bool expected)
    {
        Assert.Equal(expected, MainViewModel.CanOpenOffered(assetType));
    }

    [Fact]
    public void AtMostFiveItemsOpenByThemselvesInTenSeconds()
    {
        var limit = new MainViewModel.OpenedItemLimit();

        Assert.All(Enumerable.Range(0, 5), second => Assert.True(limit.TryTake(s_now.AddSeconds(second))));
        Assert.False(limit.TryTake(s_now.AddSeconds(9)));
        Assert.True(limit.TryTake(s_now.AddSeconds(10)));
    }

    private static MainViewModel.ExpectedItem Expected(string text) =>
        new(new InventoryOfferEvent(Guid.NewGuid(), "Box", Guid.NewGuid(), InventoryOfferSource.Object, 7, null, text), s_notecards, Open: true, s_now.AddSeconds(30));

    private static InventoryItemNotifiedEvent Arrived(string name) =>
        new(Guid.NewGuid(), s_notecards, Guid.NewGuid(), 0, Guid.Empty, Bulk: true) { AssetType = 7, Name = name };
}
