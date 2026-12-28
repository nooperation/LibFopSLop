using System.Numerics;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>When a cell built for one camera position is built again for another. Render space: Y is up.</summary>
public sealed class StaticCellCameraTests
{
    private static readonly Vector3 s_far = new(100f, 25f, 0f);
    private static readonly Vector3 s_near = new(20f, 25f, 0f);

    [Fact]
    public void ComingNearBuildsAnOrdinaryCellAgain()
    {
        Assert.False(WorldStaticCellCache.IsCameraCloseEnough(s_far, s_near, new Vector3(0f, 25f, 0f), 23f));
    }

    [Fact]
    public void ComingNearBuildsACellWithSomethingHighInTheSkyAgain()
    {
        // London City: ground objects and one at 1,200 m in the same cell
        var center = new Vector3(0f, 623f, 0f);
        Assert.False(WorldStaticCellCache.IsCameraCloseEnough(s_far, s_near, center, 600f));
        Assert.False(WorldStaticCellCache.IsCameraCloseEnough(s_near, s_far, center, 600f));
    }

    [Fact]
    public void GoingUpInsideATallCellBuildsItAgain()
    {
        var center = new Vector3(0f, 623f, 0f);
        Assert.False(WorldStaticCellCache.IsCameraCloseEnough(s_near, s_near with { Y = 300f }, center, 600f));
    }

    [Fact]
    public void ASmallMoveKeepsTheCell()
    {
        var center = new Vector3(0f, 623f, 0f);
        Assert.True(WorldStaticCellCache.IsCameraCloseEnough(s_near, s_near + new Vector3(3f, 0f, 0f), center, 600f));
        Assert.True(WorldStaticCellCache.IsCameraCloseEnough(s_far, s_far + new Vector3(15f, 0f, 0f), center, 600f));
    }

    [Fact]
    public void ACellFarBelowTheCameraIsMeasuredFromItsTop()
    {
        // 500 m over the ground a walk of 80 m changes nothing there
        var center = new Vector3(0f, 25f, 0f);
        Assert.True(WorldStaticCellCache.IsCameraCloseEnough(s_far with { Y = 525f }, s_near with { Y = 525f }, center, 23f));
    }
}
