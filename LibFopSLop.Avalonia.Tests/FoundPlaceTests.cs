using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class FoundPlaceTests
{
    [Fact]
    public void RegionOfThatNameComesFirstAndPlacesFollow()
    {
        var parcel = Guid.NewGuid();
        var found = FoundPlace.Join("dore", [Region("Dorelei"), Region("Dore")],
        [
            new DirectoryPlace(parcel, " Dore Beach ", false, false, 1200, 0),
            new DirectoryPlace(parcel, "Dore Beach", false, false, 1200, 0),
            new DirectoryPlace(Guid.NewGuid(), " ", false, false, 5, 0),
        ]);

        Assert.Equal(["Dore", "Dorelei", "Dore Beach"], found.Select(static place => place.Name));
        Assert.Equal("Dore (128, 128, 0)", found[0].Place?.Text);
        Assert.Null(found[2].Place);
        Assert.Equal(parcel, found[2].ParcelId);
    }

    [Fact]
    public void PlaceOfAParcelIsCountedFromItsRegion()
    {
        Assert.Equal("Dore (12, 34, 25)", FoundPlace.PlaceOf("Dore", new Vector3(1000 * 256 + 12, 900 * 256 + 34, 25)).Text);
    }

    private static MapRegion Region(string name) => new(1000, 900, name, 13, 0, 20, 0, Guid.Empty);
}
