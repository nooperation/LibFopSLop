using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldAvatarMutingTests
{
    [Fact]
    public void AlwaysRenderExemptsOverLimitAvatars()
    {
        Assert.False(WorldAvatarMuting.IsJellyDoll(WorldAvatarRenderMode.AlwaysRender, overComplexityLimit: true));
    }

    [Fact]
    public void NeverRenderAlwaysDrawsAJellyDoll()
    {
        Assert.True(WorldAvatarMuting.IsJellyDoll(WorldAvatarRenderMode.NeverRender, overComplexityLimit: false));
    }

    [Fact]
    public void NormalFollowsTheComplexityLimit()
    {
        Assert.False(WorldAvatarMuting.IsJellyDoll(WorldAvatarRenderMode.Normal, overComplexityLimit: false));
        Assert.True(WorldAvatarMuting.IsJellyDoll(WorldAvatarRenderMode.Normal, overComplexityLimit: true));
    }

    [Fact]
    public void SurfaceAreaLimitMutesNormalAndSparesAlwaysRender()
    {
        // RenderAutoMuteSurfaceAreaLimit shares the isTooComplex gate, so it mutes alongside the
        // complexity limit but never overrides an explicit AlwaysRender setting.
        Assert.True(WorldAvatarMuting.IsJellyDoll(
            WorldAvatarRenderMode.Normal,
            overComplexityLimit: false,
            overSurfaceAreaLimit: true));
        Assert.False(WorldAvatarMuting.IsJellyDoll(
            WorldAvatarRenderMode.AlwaysRender,
            overComplexityLimit: true,
            overSurfaceAreaLimit: true));
    }

    [Fact]
    public void AlwaysShowFriendsExemptsAFriendFromBothLimits()
    {
        Assert.False(WorldAvatarMuting.IsJellyDoll(
            WorldAvatarRenderMode.Normal,
            overComplexityLimit: true,
            overSurfaceAreaLimit: true,
            isFriend: true,
            complexityMode: WorldAvatarComplexityMode.AlwaysShowFriends));
        // A non-friend still follows the limits in the same mode.
        Assert.True(WorldAvatarMuting.IsJellyDoll(
            WorldAvatarRenderMode.Normal,
            overComplexityLimit: true,
            isFriend: false,
            complexityMode: WorldAvatarComplexityMode.AlwaysShowFriends));
    }

    [Fact]
    public void OnlyShowFriendsJelliesNonFriendsEvenBelowBothLimits()
    {
        Assert.True(WorldAvatarMuting.IsJellyDoll(
            WorldAvatarRenderMode.Normal,
            overComplexityLimit: false,
            overSurfaceAreaLimit: false,
            isFriend: false,
            complexityMode: WorldAvatarComplexityMode.OnlyShowFriends));
        Assert.False(WorldAvatarMuting.IsJellyDoll(
            WorldAvatarRenderMode.Normal,
            overComplexityLimit: true,
            overSurfaceAreaLimit: true,
            isFriend: true,
            complexityMode: WorldAvatarComplexityMode.OnlyShowFriends));
        // An explicit NeverRender override still outranks the friends mode.
        Assert.True(WorldAvatarMuting.IsJellyDoll(
            WorldAvatarRenderMode.NeverRender,
            overComplexityLimit: false,
            isFriend: true,
            complexityMode: WorldAvatarComplexityMode.OnlyShowFriends));
    }

    [Fact]
    public void JellyColorDefaultsToTheOfficialGrey()
    {
        var avatarId = new Guid("7a7a7a7a-7a7a-7a7a-7a7a-7a7a7a7a7a7a");

        Assert.Equal(new Vector4(0.3f, 0.3f, 0.3f, 1f), WorldAvatarMuting.JellyColor(
            avatarId,
            WorldAvatarRenderMode.Normal,
            colorize: false));
        Assert.Equal(WorldAvatarMuting.Grey4, WorldAvatarMuting.JellyColor(
            avatarId,
            WorldAvatarRenderMode.NeverRender,
            colorize: false));
        // calcMutedAVColor's first branch keeps an explicitly not-rendered avatar grey even in a
        // colourised build.
        Assert.Equal(WorldAvatarMuting.Grey4, WorldAvatarMuting.JellyColor(
            avatarId,
            WorldAvatarRenderMode.NeverRender,
            colorize: true));
    }

    [Fact]
    public void ColorizedJellyUsesTheMutedSpectrum()
    {
        var avatarId = new Guid("7a7a7a7a-7a7a-7a7a-7a7a-7a7a7a7a7a7a");

        Assert.Equal(
            WorldAvatarComplexityEstimator.MutedColor(avatarId),
            WorldAvatarMuting.JellyColor(avatarId, WorldAvatarRenderMode.Normal, colorize: true));
    }
}
