using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class HiddenAvatarSetTests
{
    private static readonly Guid s_self = Guid.NewGuid();
    private static readonly Guid s_friend = Guid.NewGuid();
    private static readonly Guid s_blockedFriend = Guid.NewGuid();
    private static readonly Guid s_stranger = Guid.NewGuid();

    [Theory]
    [InlineData(ShownPeople.Everybody, false, false)]
    [InlineData(ShownPeople.Friends, false, true)]
    [InlineData(ShownPeople.Nobody, true, true)]
    public void HidesWhoIsNotAskedFor(ShownPeople shown, bool hidesFriends, bool hidesStrangers)
    {
        var hidden = Create(shown);
        Assert.Equal(hidesFriends, hidden.Contains(s_friend));
        Assert.Equal(hidesStrangers, hidden.Contains(s_stranger));
        Assert.True(hidden.Contains(s_blockedFriend));
        Assert.False(hidden.Contains(s_self));
        Assert.True(hidden.Count > 0);
    }

    [Fact]
    public void EqualityFollowsWhatIsHidden()
    {
        Assert.Equal(Create(ShownPeople.Friends), Create(ShownPeople.Friends));
        Assert.NotEqual(Create(ShownPeople.Friends), Create(ShownPeople.Nobody));
        Assert.NotEqual(Create(ShownPeople.Friends), new HiddenAvatarSet([s_blockedFriend], ShownPeople.Friends, [s_friend, s_stranger], s_self));
        // Friends make no difference while everybody is drawn
        Assert.Equal(new HiddenAvatarSet([], ShownPeople.Everybody, [s_friend], s_self), HiddenAvatarSet.Empty);
        Assert.Equal(0, HiddenAvatarSet.Empty.Count);
        Assert.True(new HiddenAvatarSet([], ShownPeople.Nobody, [], s_self).Count > 0);
    }

    [Fact]
    public void TheTagSaysWhoIsTyping()
    {
        Assert.Equal("Away, Typing", WorldAvatarNameTag.Create(null, null, "Some One", away: true, typing: true)!.StatusLine);
        Assert.Equal(string.Empty, WorldAvatarNameTag.Create(null, null, "Some One")!.StatusLine);
    }

    private static HiddenAvatarSet Create(ShownPeople shown) => new([s_blockedFriend], shown, [s_friend, s_blockedFriend], s_self);
}
