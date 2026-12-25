using Avalonia;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WindowPlacementTests
{
    private static readonly (PixelRect, double) s_main = (new PixelRect(0, 0, 1920, 1040), 1);
    private static readonly (PixelRect, double) s_right = (new PixelRect(1920, 0, 2560, 1400), 1.25);

    [Fact]
    public void AWindowReturnsToItsPlaceOnEitherScreen()
    {
        Assert.Equal((600, 400, new PixelPoint(50, 60)), new WindowPlacement(50, 60, 600, 400).Fit([s_main, s_right]));
        Assert.Equal((600, 400, new PixelPoint(2000, 60)), new WindowPlacement(2000, 60, 600, 400).Fit([s_main, s_right]));
    }

    [Fact]
    public void AWindowOfAScreenThatIsGoneKeepsOnlyItsSize()
    {
        Assert.Equal((600, 400, (PixelPoint?)null), new WindowPlacement(2000, 60, 600, 400).Fit([s_main]));
        Assert.Equal((1920, 1040, (PixelPoint?)null), new WindowPlacement(2000, 60, 2500, 1300).Fit([s_main]));
    }

    [Theory]
    [InlineData(100, -200)]
    [InlineData(100, 1035)]
    [InlineData(-590, 100)]
    [InlineData(1900, 100)]
    [InlineData(-32000, -32000)]
    public void ATitleBarOutOfReachIsNoPlace(int x, int y)
    {
        Assert.Null(new WindowPlacement(x, y, 600, 400).Fit([s_main]).Place);
    }
}
