using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class DynamicResolutionTests
{
    private const double Target = 1000.0 / 60.0;

    [Fact]
    public void CompositorCadenceLockDoesNotLowerAnAlreadyCheapFrame()
    {
        // 33.3 ms interval with 2.5 ms of render work is the known Avalonia 2x-vsync cadence lock;
        // lowering the render scale would not fix it.
        Assert.False(WorldViewport.ShouldLowerDynamicRenderScale(0.9, 2.5, 33.3, Target));
    }

    [Theory]
    [InlineData(0.9, 18.0, 33.3)] // render callback above the target
    [InlineData(1.0, 13.0, 33.3)] // long interval paired with a substantial stage cost
    public void RealRenderPressureLowersTheScale(double scale, double stageMilliseconds, double frameMilliseconds)
    {
        Assert.True(WorldViewport.ShouldLowerDynamicRenderScale(
            scale,
            stageMilliseconds,
            frameMilliseconds,
            Target));
    }

    [Fact]
    public void ScaleDoesNotLowerBelowTheFloor()
    {
        Assert.False(WorldViewport.ShouldLowerDynamicRenderScale(0.5, 40, 80, Target));
    }

    [Theory]
    [InlineData(0.5, 8.0, true)]
    [InlineData(0.5, 12.0, false)]
    [InlineData(1.0, 4.0, false)]
    public void ScaleRaisesOnlyWhenRenderCostIsComfortablyLow(double scale, double stageMilliseconds, bool expected)
    {
        Assert.Equal(expected, WorldViewport.ShouldRaiseDynamicRenderScale(scale, stageMilliseconds, Target));
    }
}
