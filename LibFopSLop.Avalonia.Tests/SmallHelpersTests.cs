using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SmallHelpersTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ASongIsNotedOnceWhileItPlays()
    {
        var history = new SongHistory();

        Assert.True(history.Add("One", Now));
        Assert.False(history.Add(" One ", Now));
        Assert.False(history.Add(" ", Now));
        Assert.True(history.Add("Two", Now));
        Assert.True(history.Add("One", Now));

        Assert.Equal(["One", "Two", "One"], history.Songs.Select(song => song.Title));
    }

    [Fact]
    public void TheOldestSongsGo()
    {
        var history = new SongHistory();
        for (var index = 0; index <= SongHistory.Largest; index++)
        {
            history.Add($"Song {index}", Now);
        }

        Assert.Equal(SongHistory.Largest, history.Songs.Count);
        Assert.Equal("Song 1", history.Songs[^1].Title);
    }

    [Fact]
    public void OpenChatsAreKeptByAccount()
    {
        var (first, second, friend) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var chats = new List<PinnedChat>();

        Assert.True(OpenChatList.Add(chats, new PinnedChat(first, false, friend, "Alex"), 2));
        Assert.False(OpenChatList.Add(chats, new PinnedChat(first, false, friend, "Alex"), 2));
        Assert.True(OpenChatList.Add(chats, new PinnedChat(first, false, friend, "Alexis"), 2));
        Assert.True(OpenChatList.Add(chats, new PinnedChat(second, false, friend, "Alex"), 2));
        Assert.True(OpenChatList.Add(chats, new PinnedChat(first, true, friend, "Builders"), 2));
        Assert.True(OpenChatList.Add(chats, new PinnedChat(first, false, Guid.NewGuid(), "Kim"), 2));

        Assert.Equal(["Alex", "Builders", "Kim"], chats.Select(chat => chat.Title));
    }

    [Fact]
    public void NewObjectsStartLikeTheOfficialOnes()
    {
        var defaults = new NewObjectDefaults();

        Assert.Equal(new ObjectCreation(Vector3.Zero).Scale, defaults.Size);
        Assert.Equal(new ObjectCreation(Vector3.Zero).Material, defaults.Material);
        Assert.Null(defaults.Behavior);
        Assert.False(defaults.IsBlank);
    }

    [Fact]
    public void OnlyChosenFlagsAreSet()
    {
        Assert.Equal(new ObjectBehavior(Phantom: true), new NewObjectDefaults { IsPhantom = true }.Behavior);
    }

    [Fact]
    public void ValuesTheGridRefusesAreCorrected()
    {
        var defaults = new NewObjectDefaults { SizeX = 0, SizeY = 100, SizeZ = double.NaN, Material = ObjectMaterial.Light }.Checked();

        Assert.Equal(new Vector3(0.01f, 64f, 0.5f), defaults.Size);
        Assert.Equal(ObjectMaterial.Wood, defaults.Material);
    }

    [Fact]
    public void TheDistanceStandsBehindAway()
    {
        Assert.Equal("12 m", new WorldAvatarNameTag("Alex", string.Empty).WithDistance(12.4f).StatusLine);
        Assert.Equal("Away, 3 m", new WorldAvatarNameTag("Alex", string.Empty, "Away").WithDistance(2.6f).StatusLine);
    }
}
