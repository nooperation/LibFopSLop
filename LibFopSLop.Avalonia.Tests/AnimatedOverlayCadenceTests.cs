using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AnimatedOverlayCadenceTests
{
    [Theory]
    [InlineData(false, 2f, 0.05)]
    [InlineData(true, 2f, 0.05)]
    [InlineData(true, 8f, 0.05)]
    [InlineData(true, 12f, 0.1)]
    [InlineData(true, 24f, 0.1)]
    [InlineData(true, 30f, 0.2)]
    [InlineData(true, float.PositiveInfinity, 0.2)]
    public void SlowTiersApplyOnlyToDistantAnimatedOverlays(bool animated, float distance, double expected)
    {
        Assert.Equal(expected, WorldViewport.SelectAnimatedOverlayRebuildSeconds(animated, distance), 3);
    }
}
