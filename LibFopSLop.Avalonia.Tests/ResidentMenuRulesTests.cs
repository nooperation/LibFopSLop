using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ResidentMenuRulesTests
{
    private static ResidentAction[] Actions(ResidentMenuState state) =>
        [.. ResidentMenuRules.Plan(state).Select(static entry => entry.Action)];

    private static bool IsEnabled(ResidentMenuState state, ResidentAction action) =>
        ResidentMenuRules.Plan(state).Single(entry => entry.Action == action).IsEnabled;

    [Fact]
    public void AStrangerCanBecomeAFriendAndAFriendCanBeRemoved()
    {
        var stranger = Actions(new ResidentMenuState());
        Assert.Contains(ResidentAction.AddFriend, stranger);
        Assert.DoesNotContain(ResidentAction.RemoveFriend, stranger);

        var friend = Actions(new ResidentMenuState(IsFriend: true));
        Assert.Contains(ResidentAction.RemoveFriend, friend);
        Assert.DoesNotContain(ResidentAction.AddFriend, friend);
    }

    [Fact]
    public void ABlockedPersonCanOnlyBeUnblocked()
    {
        var open = Actions(new ResidentMenuState());
        Assert.Contains(ResidentAction.Block, open);
        Assert.Contains(ResidentAction.BlockFor, open);
        Assert.DoesNotContain(ResidentAction.Unblock, open);

        var blocked = Actions(new ResidentMenuState(IsBlocked: true));
        Assert.Contains(ResidentAction.Unblock, blocked);
        Assert.DoesNotContain(ResidentAction.Block, blocked);
        Assert.DoesNotContain(ResidentAction.BlockFor, blocked);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void OnlyAFriendWhoIsOfflineCannotBeTeleportedToOrAsked(bool isFriend, bool isOnline, bool expected)
    {
        var state = new ResidentMenuState(IsFriend: isFriend, IsOnline: isOnline);

        Assert.Equal(expected, IsEnabled(state, ResidentAction.TeleportTo));
        Assert.Equal(expected, IsEnabled(state, ResidentAction.OfferTeleport));
        Assert.Equal(expected, IsEnabled(state, ResidentAction.RequestTeleport));
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, true, false)]
    public void TheMapShowsAFriendWhoIsOnlineAndSharesTheirPlace(bool isFriend, bool isOnline, bool sharesMap, bool expected)
    {
        var state = new ResidentMenuState(IsFriend: isFriend, IsOnline: isOnline, SharesMap: sharesMap);

        Assert.Equal(expected, Actions(state).Contains(ResidentAction.ShowOnMap));
    }

    [Fact]
    public void TheOwnRowHasNothingToDoWithOthers()
    {
        ResidentAction[] expected =
        [
            ResidentAction.Profile,
            ResidentAction.ZoomIn,
            ResidentAction.Separator,
            ResidentAction.CopyName,
            ResidentAction.CopyUrl,
            ResidentAction.CopyId,
            ResidentAction.CopyMention,
        ];

        Assert.Equal(expected, Actions(new ResidentMenuState(IsSelf: true, IsInView: true, CanModerate: true, HasInviteGroups: true, CanCall: true)));
    }

    [Fact]
    public void WhatDoesNotApplyIsLeftOut()
    {
        ResidentAction[] optional =
        [
            ResidentAction.VoiceCall,
            ResidentAction.ZoomIn,
            ResidentAction.InviteToGroup,
            ResidentAction.Freeze,
            ResidentAction.Eject,
        ];

        Assert.Empty(Actions(new ResidentMenuState()).Intersect(optional));
        var all = Actions(new ResidentMenuState(CanCall: true, IsInView: true, HasInviteGroups: true, CanModerate: true));
        Assert.Equal(optional.Length, all.Intersect(optional).Count());
    }

    [Fact]
    public void RestrictionsGreyOrHideEntries()
    {
        var state = new ResidentMenuState(CanMessage: false, CanGive: false, CanPay: false, CanReadHistory: false);

        Assert.False(IsEnabled(state, ResidentAction.Message));
        Assert.False(IsEnabled(state, ResidentAction.Give));
        Assert.False(IsEnabled(state, ResidentAction.Pay));
        Assert.DoesNotContain(ResidentAction.History, Actions(state));
    }

    [Fact]
    public void EveryEntryHasItsOwnLabelAndNoSeparatorsMeet()
    {
        var labels = Enum.GetValues<ResidentAction>().Where(static action => action != ResidentAction.Separator).Select(ResidentMenuRules.Label).ToArray();
        Assert.DoesNotContain(string.Empty, labels);
        Assert.Equal(labels.Length, labels.Distinct(StringComparer.Ordinal).Count());

        foreach (var state in new[] { new ResidentMenuState(), new ResidentMenuState(IsSelf: true), new ResidentMenuState(CanReadHistory: false) })
        {
            var actions = Actions(state);
            Assert.NotEqual(ResidentAction.Separator, actions[^1]);
            Assert.DoesNotContain(actions.Zip(actions.Skip(1)), static pair => pair.First == ResidentAction.Separator && pair.Second == ResidentAction.Separator);
        }
    }
}
