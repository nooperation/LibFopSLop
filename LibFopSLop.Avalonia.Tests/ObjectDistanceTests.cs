using System.Globalization;
using System.Numerics;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ObjectDistanceTests
{
    [Fact]
    public void ObjectsOnBothSidesOfARegionBorderAreClose()
    {
        const ulong West = (1000UL * 256 << 32) | (1000 * 256);
        const ulong East = (1001UL * 256 << 32) | (1000 * 256);

        Assert.Equal(new Vector3(4, 3, 0), ObjectDistance.Between(West, new Vector3(254, 10, 20), East, new Vector3(2, 13, 20)));
        Assert.Equal(new Vector3(-4, -3, 0), ObjectDistance.Between(East, new Vector3(2, 13, 20), West, new Vector3(254, 10, 20)));
    }

    [Fact]
    public void TheTextNamesTheDistanceAndEachAxis()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal("5 m apart, centre to centre: X 4, Y 3, Z 0", ObjectDistance.Describe(new Vector3(-4, 3, 0)));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
