using System.Numerics;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Tests;

public sealed class LandHoldingRowTests
{
    [Fact]
    public void ARowTellsThePlaceAndTheArea()
    {
        var row = LandHoldingRow.From(Place(Guid.NewGuid(), 512, 512))!;
        Assert.Equal(("Home", "Dore (28, 40)", $"{512:N0} m²"), (row.Entry.Title, row.Place, row.Area));
        Assert.Equal((1000UL * 256 << 32) | (1001UL * 256), row.Entry.RegionHandle);
        Assert.Equal(new Vector3(28, 40, 22), row.Entry.LocalPosition);
        Assert.Equal($"{256:N0} / {512:N0} m²", LandHoldingRow.From(Place(Guid.NewGuid(), 512, 256))!.Area);
    }

    [Fact]
    public void TheGridsEmptyRowIsNoParcel()
    {
        Assert.Null(LandHoldingRow.From(Place(Guid.Empty, 0, 0)));
    }

    [Fact]
    public void AGroupsLandHasItsContributionsInTheRowWithoutAnOwner()
    {
        var group = Guid.NewGuid();
        var land = GroupLand.From([Place(Guid.Empty, 2000, 0), Place(group, 1024, 512), Place(group, 512, 512)]);
        Assert.Equal((2, 2000L, 1024L), (land.Parcels.Count, land.Contributed, land.InUse));
        Assert.Contains($"{976:N0} m² free", land.Summary, StringComparison.Ordinal);
        Assert.Contains($"{24:N0} m² too little", GroupLand.From([Place(Guid.Empty, 1000, 0), Place(group, 1024, 1024)]).Summary, StringComparison.Ordinal);
        Assert.Equal((0, 0L, 300L), (GroupLand.From([Place(Guid.Empty, 0, 300)]).Parcels.Count, GroupLand.From([]).InUse, GroupLand.From([Place(Guid.Empty, 0, 300)]).InUse));
    }

    private static SimPlaceRow Place(Guid owner, int actual, int billable) =>
        new(owner, "Home", string.Empty, actual, billable, 0, 1000 * 256 + 28, 1001 * 256 + 40, 22, "Dore", Guid.Empty, 0, 0);
}
