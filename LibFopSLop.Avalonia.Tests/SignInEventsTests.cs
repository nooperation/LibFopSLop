using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SignInEventsTests
{
    [Fact]
    public void WhatOthersSendWaitsForTheSignIn()
    {
        var invitation = new GroupInvitationEvent(Guid.NewGuid(), Guid.Empty, Guid.Empty, "Bob", "Join us", 0);
        var offer = new FriendshipOfferEvent(Guid.NewGuid(), "Bob", Guid.NewGuid(), "Hello");

        Assert.True(MainViewModel.WaitsForSignIn(invitation));
        Assert.True(MainViewModel.WaitsForSignIn(offer));
    }

    [Fact]
    public void TheStateOfTheWorldDoesNotWait()
    {
        Assert.False(MainViewModel.WaitsForSignIn(new MuteListClearedEvent()));
        Assert.False(MainViewModel.WaitsForSignIn(new SceneClearedEvent(1)));
    }
}
