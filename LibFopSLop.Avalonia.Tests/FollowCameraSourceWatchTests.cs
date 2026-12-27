using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class FollowCameraSourceWatchTests
{
    private static readonly Guid s_vehicle = Guid.NewGuid();
    private static readonly Guid s_other = Guid.NewGuid();
    private readonly FollowCameraSourceWatch _watch = new();

    private bool Look(bool isThere, double seconds, Guid? source = null) =>
        _watch.IsGone(source ?? s_vehicle, isThere, TimeSpan.FromSeconds(seconds));

    [Fact]
    public void AVanishedObjectLosesTheCameraAfterThreeSeconds()
    {
        Assert.False(Look(true, 0));
        Assert.False(Look(false, 10));
        Assert.True(_watch.IsMissing);
        Assert.False(Look(false, 12.9));
        Assert.True(Look(false, 13));
        Assert.False(Look(false, 20), "it is told once");
    }

    [Fact]
    public void AnObjectThatComesBackKeepsTheCamera()
    {
        Look(true, 0);
        Look(false, 1);
        Assert.False(Look(true, 3));
        Assert.False(_watch.IsMissing);
        Assert.False(Look(false, 5), "the time starts again");
        Assert.False(Look(false, 7.9));
        Assert.True(Look(false, 8));
    }

    [Fact]
    public void AnObjectThatWasNeverSeenIsNotGone()
    {
        Assert.False(Look(false, 0));
        Assert.False(Look(false, 100));
        Assert.False(_watch.IsMissing);
    }

    [Fact]
    public void AnotherSourceAndATeleportStartAnew()
    {
        Look(true, 0);
        Look(false, 1);
        Assert.False(Look(false, 10, s_other));
        Look(true, 11);
        Look(false, 12);
        _watch.Reset();
        Assert.False(Look(false, 100));
    }
}
