using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class FriendRightsTests
{
    [Theory]
    [InlineData(0u, FriendRights.SeeOnline, true, 1u)]
    [InlineData(1u, FriendRights.SeeOnMap, true, 3u)]
    [InlineData(3u, FriendRights.EditObjects, true, 7u)]
    [InlineData(7u, FriendRights.EditObjects, false, 3u)]
    [InlineData(7u, FriendRights.SeeOnMap, false, 5u)]
    public void OneRightChangesAlone(uint before, uint right, bool grant, uint after)
    {
        Assert.Equal(after, FriendRights.Change(before, right, grant));
    }

    [Fact]
    public void WhoMayNotSeeOnlineMayNotSeeOnTheMapEither()
    {
        Assert.Equal(FriendRights.EditObjects, FriendRights.Change(7, FriendRights.SeeOnline, grant: false));
    }
}
