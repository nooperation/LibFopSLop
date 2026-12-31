using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PixelDensityTests
{
    [Theory]
    [InlineData(1, 2.5, 0.8)]
    [InlineData(1, 4, 0.5)]
    [InlineData(0.8, 2.5, 0.64)]
    public void ADenseScreenGetsTwoPixelsForAPoint(double scale, double pixelsPerPoint, double expected)
    {
        Assert.Equal(expected, WorldViewport.LimitPixelsPerPoint(scale, pixelsPerPoint, 2), 6);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(0.7, 2)]
    public void ACoarseScreenKeepsItsOwn(double scale, double pixelsPerPoint)
    {
        Assert.Equal(scale, WorldViewport.LimitPixelsPerPoint(scale, pixelsPerPoint, 2));
    }

    [Theory]
    [InlineData(0.6, 0.5)]
    [InlineData(0.5, 0.5)]
    [InlineData(0.25, 0.25)]
    public void ItDoesNotAddToWhatIsCoarseAlready(double scale, double expected)
    {
        Assert.Equal(expected, WorldViewport.LimitPixelsPerPoint(scale, 3.5, 2), 6);
    }

    [Fact]
    public void ADesktopHasNoLimit()
    {
        Assert.Equal(1, WorldViewport.LimitPixelsPerPoint(1, 3.5, double.PositiveInfinity));
        Assert.Equal(double.PositiveInfinity, WorldViewport.MaximumPixelsPerPoint);
    }
}
