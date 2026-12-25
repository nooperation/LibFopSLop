using System.Globalization;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MapDirectionTests
{
    [Theory]
    [InlineData(0.3, 0.2, "where you are")]
    [InlineData(100, 0, "100 m east of you")]
    [InlineData(-30, 40, "50 m north-west of you")]
    [InlineData(0, -999, "999 m south of you")]
    [InlineData(-2560, -2560, "3.6 km south-west of you")]
    [InlineData(-500, 1, "500 m west of you")]
    [InlineData(-500, -1, "500 m west of you")]
    public void SaysHowFarAndWhichWay(double east, double north, string text)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Assert.Equal(text, MapDirection.Describe(east, north));
    }
}
