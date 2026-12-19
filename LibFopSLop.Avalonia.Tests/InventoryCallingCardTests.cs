using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryCallingCardTests
{
    private static readonly Guid Self = Guid.NewGuid();
    private static readonly Guid OnlineFriend = Guid.NewGuid();
    private static readonly Guid OfflineFriend = Guid.NewGuid();
    private static readonly Guid Stranger = Guid.NewGuid();

    private static bool IsFriendOnline(Guid id) => id == OnlineFriend;

    private static InventoryTreeNodeViewModel Folder(InventoryTreeNodeViewModel? parent, string name, int type)
    {
        var folder = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), parent?.Id ?? Guid.Empty, name, InventorySource.Personal, preferredType: type, parent);
        parent?.AddSubfolder(folder);
        return folder;
    }

    private static InventoryItem Card(Guid parent, Guid creator, string name = "Card")
    {
        return new InventoryItem(Guid.NewGuid(), parent, name, string.Empty, 2, 2, 0) { CreatorId = creator };
    }

    private static InventoryTreeNodeViewModel CardNode(Guid creator)
    {
        return InventoryTreeNodeViewModel.ItemNode(null!, Card(Guid.NewGuid(), creator), InventorySource.Personal, isLink: false, Guid.Empty);
    }

    [Fact]
    public void AGoodCardNamesAResidentOtherThanTheAgent()
    {
        Assert.Equal(OnlineFriend, InventoryCallingCards.Resident(CardNode(OnlineFriend), Self));
        Assert.Equal(Guid.Empty, InventoryCallingCards.Resident(CardNode(Self), Self));
        Assert.Equal(Guid.Empty, InventoryCallingCards.Resident(CardNode(Guid.Empty), Self));
        var notecard = InventoryTreeNodeViewModel.ItemNode(
            null!,
            new InventoryItem(Guid.NewGuid(), Guid.NewGuid(), "Note", string.Empty, 7, 7, 0) { CreatorId = OnlineFriend },
            InventorySource.Personal,
            isLink: false,
            Guid.Empty);
        Assert.Equal(Guid.Empty, InventoryCallingCards.Resident(notecard, Self));
    }

    [Fact]
    public void SelectedCardsConferenceOnlyWithOnlineFriendsOnce()
    {
        var members = InventoryCallingCards.ConferenceMembers(
            [CardNode(OnlineFriend), CardNode(OnlineFriend), CardNode(OfflineFriend), CardNode(Stranger), CardNode(Self)],
            Self,
            IsFriendOnline);

        Assert.Equal([OnlineFriend], members);
    }

    [Fact]
    public void AFolderCollectsCardsFromItsLoadedDescendants()
    {
        var root = Folder(null, "My Inventory", 8);
        var friends = Folder(root, "Pals", -1);
        var nested = Folder(friends, "Close", -1);
        nested.AllItems.Add(Card(nested.Id, OnlineFriend));
        friends.AllItems.Add(Card(friends.Id, OfflineFriend));
        friends.AllItems.Add(new InventoryItem(Guid.NewGuid(), friends.Id, "Note", string.Empty, 7, 7, 0) { CreatorId = Stranger });

        Assert.True(InventoryCallingCards.FolderOffersConference(friends));
        Assert.Equal([OnlineFriend], InventoryCallingCards.ConferenceMembers([friends], Self, IsFriendOnline));
    }

    [Fact]
    public void SystemFoldersAndFoldersWithoutCardsOfferNoConference()
    {
        var root = Folder(null, "My Inventory", 8);
        var callingCards = Folder(root, "Calling Cards", 2);
        callingCards.AllItems.Add(Card(callingCards.Id, OnlineFriend));
        var empty = Folder(root, "Stuff", -1);
        empty.AllItems.Add(new InventoryItem(Guid.NewGuid(), empty.Id, "Note", string.Empty, 7, 7, 0));
        var outfit = Folder(Folder(root, "My Outfits", 48), "Party", 47);
        outfit.AllItems.Add(Card(outfit.Id, OnlineFriend));

        Assert.False(InventoryCallingCards.FolderOffersConference(callingCards));
        Assert.False(InventoryCallingCards.FolderOffersConference(empty));
        Assert.True(InventoryCallingCards.FolderOffersConference(outfit));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(2, true)]
    [InlineData(8, true)]
    [InlineData(47, false)]
    [InlineData(30, false)]
    [InlineData(48, true)]
    public void ProtectedFolderTypesFollowTheFolderDictionary(int type, bool expected)
    {
        Assert.Equal(expected, InventoryCallingCards.IsProtectedFolderType(type));
    }
}
