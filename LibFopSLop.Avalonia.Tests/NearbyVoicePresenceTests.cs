using LibFopSLop.Avalonia.Audio.Voice;

namespace LibFopSLop.Avalonia.Tests;

public sealed class NearbyVoicePresenceTests
{
    private readonly NearbyVoicePresence _presence = new();

    [Fact]
    public void TextOnlyListensToNobodyByItself()
    {
        Assert.False(_presence.IsWanted(joinsInWorld: true, 0));
        _presence.Join();
        Assert.True(_presence.IsWanted(joinsInWorld: false, 0));
        _presence.Leave();
        Assert.False(_presence.IsWanted(joinsInWorld: true, 0));
    }

    [Fact]
    public void TheOpenWorldIsHeardUnlessTheSettingIsOff()
    {
        _presence.SetWorldOpen(true);
        Assert.True(_presence.IsWanted(joinsInWorld: true, 0));
        Assert.False(_presence.IsWanted(joinsInWorld: false, 0));
        _presence.SetWorldOpen(false);
        Assert.False(_presence.IsWanted(joinsInWorld: true, 0));
    }

    [Fact]
    public void WhoLeftIsNotBroughtBackUntilTheWorldIsOpenedAgain()
    {
        _presence.SetWorldOpen(true);
        _presence.Leave();
        _presence.SetWorldOpen(true);
        Assert.False(_presence.IsWanted(joinsInWorld: true, 0));
        _presence.SetWorldOpen(false);
        _presence.SetWorldOpen(true);
        Assert.True(_presence.IsWanted(joinsInWorld: true, 0));
    }

    [Fact]
    public void WhoJoinedStaysWhenTheWorldIsClosed()
    {
        _presence.SetWorldOpen(true);
        _presence.Join();
        _presence.SetWorldOpen(false);
        Assert.True(_presence.IsWanted(joinsInWorld: true, 0));
    }

    [Fact]
    public void BehindOtherAppsOnlyWhoJoinedGoesOn()
    {
        var kept = (long)NearbyVoicePresence.KeptBehind.TotalMilliseconds;
        _presence.SetWorldOpen(true);
        _presence.SetInFront(false, 1000);
        // Told twice it does not start anew
        _presence.SetInFront(false, 1000 + kept - 1);
        Assert.True(_presence.IsWanted(joinsInWorld: true, 1000 + kept - 1));
        Assert.False(_presence.IsWanted(joinsInWorld: true, 1000 + kept));
        _presence.SetInFront(true, 1000 + kept);
        Assert.True(_presence.IsWanted(joinsInWorld: true, 1000 + kept));
        _presence.Join();
        _presence.SetInFront(false, 0);
        Assert.True(_presence.IsWanted(joinsInWorld: true, 10 * kept));
    }

    [Fact]
    public void TheNextToSignInHasNotJoined()
    {
        _presence.Join();
        _presence.Forget();
        Assert.False(_presence.IsWanted(joinsInWorld: true, 0));
    }
}
