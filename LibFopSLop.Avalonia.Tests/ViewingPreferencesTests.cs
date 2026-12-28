using Avalonia.Input;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ViewingPreferencesTests
{
    [Theory]
    [InlineData(299, 300, false)]
    [InlineData(300, 300, true)]
    [InlineData(100000, 0, false)]
    public void TheAvatarGoesAwayOnlyAfterTheChosenTime(int idle, int timeout, bool expected)
    {
        Assert.Equal(expected, IdleClock.ShouldGoAway(TimeSpan.FromSeconds(idle), TimeSpan.FromSeconds(timeout)));
    }

    [Theory]
    [InlineData(ConversationKind.Direct, ChatSenderKind.Agent, true, MessageSounds.FriendMessage)]
    [InlineData(ConversationKind.Direct, ChatSenderKind.Agent, false, MessageSounds.OtherMessage)]
    [InlineData(ConversationKind.Group, ChatSenderKind.Agent, true, MessageSounds.GroupChat)]
    [InlineData(ConversationKind.Conference, ChatSenderKind.Agent, false, MessageSounds.Conference)]
    [InlineData(ConversationKind.Nearby, ChatSenderKind.Agent, true, MessageSounds.NearbyChat)]
    [InlineData(ConversationKind.Nearby, ChatSenderKind.Object, false, MessageSounds.ObjectChat)]
    [InlineData(ConversationKind.Nearby, ChatSenderKind.System, false, MessageSounds.None)]
    public void EachKindOfLineHasItsOwnSoundSetting(ConversationKind conversation, ChatSenderKind sender, bool isFriend, MessageSounds expected)
    {
        Assert.Equal(expected, MessageSoundRules.For(conversation, sender, isFriend));
    }

    [Fact]
    public void AFriendsNameIsColouredUnlessItHasAColourOfItsOwn()
    {
        var plain = WorldAvatarNameTag.Create("Zed", "zed.one", "Zed One")!;
        var friend = WorldAvatarNameTag.Create("Zed", "zed.one", "Zed One", isFriend: true)!;
        var labelled = WorldAvatarNameTag.Create("Zed", "zed.one", "Zed One", label: new PersonLabel(string.Empty, "#112233"), isFriend: true)!;

        Assert.Null(plain.NameRgb);
        Assert.Equal(WorldAvatarNameTag.FriendRgb, friend.NameRgb);
        Assert.Equal(0x112233u, labelled.NameRgb);
    }

    [Fact]
    public void UsernamesCanBeLeftOutButStillTellWhoALabelMeans()
    {
        Assert.Equal("zed.one", WorldAvatarNameTag.Create("Other", "zed.one", "Zed One")!.SecondaryLine);
        Assert.Equal(string.Empty, WorldAvatarNameTag.Create("Other", "zed.one", "Zed One", showUsername: false)!.SecondaryLine);
        Assert.Equal("zed.one", WorldAvatarNameTag.Create("Other", "zed.one", "Zed One", label: new PersonLabel("Boss", string.Empty), showUsername: false)!.SecondaryLine);
    }

    [Fact]
    public void TheUsualViewAngleComesBackAfterAnRlvLimit()
    {
        var camera = new WorldCamera();
        camera.SetRlvLimits(new WorldCameraRlvLimits(null, null, null, 0.5f, false));
        camera.SetUsualFieldOfView(1.2f);
        Assert.Equal(0.5f, camera.FieldOfView, 3);

        camera.SetRlvLimits(new WorldCameraRlvLimits(null, null, null, null, false));
        Assert.Equal(1.2f, camera.FieldOfView, 3);
    }

    [Fact]
    public void TheCameraFollowsFartherBehindButOwnViewsAndScriptsKeepTheirDistance()
    {
        var camera = new WorldCamera();
        camera.Update(new System.Numerics.Vector3(100f, 100f, 25f), System.Numerics.Vector3.UnitX);
        var usual = Offset(camera);
        camera.FollowDistanceScale = 2f;
        var far = Offset(camera);
        Assert.Equal(usual.X * 2, far.X, 3);

        camera.FollowDistanceScale = 9f;
        Assert.Equal(usual.X * 3, Offset(camera).X, 3);

        camera.SetOwnView((new System.Numerics.Vector3(-4f, 0f, 1f), new System.Numerics.Vector3(1f, 0f, 1f)));
        Assert.Equal(-4f, Offset(camera).X, 3);

        static System.Numerics.Vector3 Offset(WorldCamera camera)
        {
            var (position, heading, _, _, _) = camera.CaptureView();
            var pose = camera.CapturePose();
            var ahead = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3(heading.X, heading.Y, 0));
            return new System.Numerics.Vector3(System.Numerics.Vector3.Dot(pose.Eye - position, ahead), 0, 0);
        }
    }

    [Theory]
    [InlineData(Key.W, KeyModifiers.None, true)]
    [InlineData(Key.H, KeyModifiers.Shift, true)]
    [InlineData(Key.D7, KeyModifiers.None, true)]
    [InlineData(Key.OemQuestion, KeyModifiers.None, true)]
    [InlineData(Key.OemQuotes, KeyModifiers.Shift, true)]
    [InlineData(Key.B, KeyModifiers.Control, false)]
    [InlineData(Key.W, KeyModifiers.Alt, false)]
    [InlineData(Key.Space, KeyModifiers.None, false)]
    [InlineData(Key.Up, KeyModifiers.None, false)]
    [InlineData(Key.F8, KeyModifiers.None, false)]
    [InlineData(Key.LeftShift, KeyModifiers.Shift, false)]
    public void OnlyKeysThatWriteStartAChatLine(Key key, KeyModifiers modifiers, bool expected)
    {
        Assert.Equal(expected, WorldKeyboardBindings.StartsChatLine(key, modifiers));
    }

    [Fact]
    public void TheDiskLimitIsSharedWithoutLosingAnything()
    {
        const long gigabyte = 1L << 30;
        Assert.Equal(4 * gigabyte, DiskSpace.TextureBytes(DiskSpace.DefaultMegabytes));
        Assert.Equal(5 * gigabyte, DiskSpace.DownloadBytes(DiskSpace.DefaultMegabytes));
    }

    [Fact]
    public async Task ASmallerTextureLimitDeletesTheOldestFirst()
    {
        var root = Directory.CreateTempSubdirectory("lfs-cache");
        try
        {
            var folder = Path.Combine(root.FullName, "decoded-textures-v1");
            Directory.CreateDirectory(folder);
            var old = Path.Combine(folder, $"{Guid.NewGuid():N}-512.rgba");
            var recent = Path.Combine(folder, $"{Guid.NewGuid():N}-512.rgba");
            File.WriteAllBytes(old, new byte[6000]);
            File.WriteAllBytes(recent, new byte[6000]);
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-3));
            using var cache = new DecodedTextureDiskCache(root.FullName);

            cache.SetLimit(10_000);
            for (var wait = 0; wait < 100 && File.Exists(old); wait++)
            {
                await Task.Delay(20);
            }

            Assert.False(File.Exists(old));
            Assert.True(File.Exists(recent));
            Assert.Equal(6000, cache.Measure());
            Assert.Equal(6000, cache.Clear());
            Assert.Equal(0, cache.Measure());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
