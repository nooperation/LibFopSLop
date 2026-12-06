using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MapTileMathTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(8, 128)]
    public void TileCoverageDoublesPerZoom(int zoom, int expectedRegions)
    {
        Assert.Equal(expectedRegions, MapTileMath.TileRegions(zoom));
    }

    [Theory]
    [InlineData(1000, 1, 1000)]
    [InlineData(1001, 2, 1000)]
    [InlineData(1024, 3, 1024)]
    [InlineData(1025, 3, 1024)]
    [InlineData(1023, 3, 1020)]
    [InlineData(-5, 3, 0)]
    public void AlignsRegionCoordinatesToTileOrigins(int coordinate, int zoom, int expected)
    {
        Assert.Equal(expected, MapTileMath.AlignToTile(coordinate, zoom));
    }

    [Theory]
    [InlineData(1, 256)]
    [InlineData(2, 128)]
    [InlineData(3, 64)]
    [InlineData(8, 2)]
    public void PixelScaleMatchesTileCoverage(int zoom, double pixelsPerRegion)
    {
        Assert.Equal(pixelsPerRegion, MapTileMath.PixelsPerRegion(zoom));
    }

    [Theory]
    [InlineData(-3, 1)]
    [InlineData(0, 1)]
    [InlineData(4, 4)]
    [InlineData(12, 8)]
    public void ZoomIsClamped(int input, int expected)
    {
        Assert.Equal(expected, MapTileMath.ClampZoom(input));
    }

    [Theory]
    [InlineData(8, "8×")]
    [InlineData(2, "2×")]
    [InlineData(1, "1×")]
    [InlineData(0.5, "1/2×")]
    [InlineData(0.25, "1/4×")]
    [InlineData(0.125, "1/8×")]
    public void MagnificationFormatIncludesZoomedOutFractions(double magnification, string expected)
    {
        Assert.Equal(expected, MapTileMath.FormatMagnification(magnification));
    }
}
