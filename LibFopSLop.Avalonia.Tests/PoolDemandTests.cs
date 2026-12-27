using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PoolDemandTests
{
    [Fact]
    public void ABusyMomentCountsForOneMoreWindow()
    {
        var demand = new PoolDemand(TimeSpan.FromSeconds(30));
        for (var index = 0; index < 5; index++)
        {
            demand.Rent();
        }

        for (var index = 0; index < 5; index++)
        {
            demand.Return();
        }

        Assert.Equal(5, demand.Peak(TimeSpan.FromSeconds(10)));
        Assert.Equal(5, demand.Peak(TimeSpan.FromSeconds(40)));

        // From here on one at a time
        demand.Rent();
        demand.Return();
        demand.Rent();
        demand.Return();
        Assert.Equal(5, demand.Peak(TimeSpan.FromSeconds(69)));
        Assert.Equal(1, demand.Peak(TimeSpan.FromSeconds(70)));
        Assert.Equal(0, demand.Peak(TimeSpan.FromSeconds(100)));
    }

    [Fact]
    public void WhatIsStillRentedCounts()
    {
        var demand = new PoolDemand(TimeSpan.FromSeconds(30));
        demand.Rent();
        demand.Rent();
        _ = demand.Peak(TimeSpan.FromSeconds(30));
        _ = demand.Peak(TimeSpan.FromSeconds(60));
        Assert.Equal(2, demand.Peak(TimeSpan.FromSeconds(90)));
    }
}
