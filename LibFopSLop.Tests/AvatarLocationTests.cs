using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Tests;

public sealed class AvatarLocationTests
{
    [Fact]
    public void GlobalCoordinatesAddTheRegionOriginInMetres()
    {
        var location = new AvatarLocation(0x0003E0000003E300UL, new Vector3(10, 20, 30));

        Assert.Equal(253_962, location.GlobalX, 3);
        Assert.Equal(254_740, location.GlobalY, 3);
        Assert.Equal(30, location.GlobalZ, 3);
    }
}
