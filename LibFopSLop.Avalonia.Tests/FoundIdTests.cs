using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Tests;

public sealed class FoundIdTests
{
    private const string Id = "1e74751f-3c45-44a1-8726-cf424b3c0403";

    [Theory]
    [InlineData(Id)]
    [InlineData("  1E74751F-3C45-44A1-8726-CF424B3C0403\n")]
    [InlineData("1e74751f3c4544a18726cf424b3c0403")]
    [InlineData("secondlife:///app/agent/" + Id + "/about")]
    [InlineData("key owner = \"" + Id + "\"; // 00000000-0000-0000-0000-000000000000")]
    [InlineData("00000000-0000-0000-0000-000000000000 " + Id)]
    public void TheFirstIdOfATextIsFound(string text) => Assert.Equal(Guid.Parse(Id), FoundId.FirstIn(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("shirt")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("a1e74751f-3c45-44a1-8726-cf424b3c0403")]
    [InlineData("1e74751f-3c45-44a1-8726-cf424b3c04031")]
    public void ATextWithoutOneHasNone(string? text) => Assert.Null(FoundId.FirstIn(text));

    [Theory]
    [InlineData("Garden", "Dore", "Place: Garden, Dore")]
    [InlineData("", "Dore", "Place: Dore")]
    [InlineData("", "", null)]
    public void APlaceIsNamedWithItsRegion(string name, string region, string? expected)
    {
        var id = Guid.Parse(Id);
        var place = new ParcelInfo(id, Guid.Empty, name, string.Empty, 0, 0, 0, Vector3.Zero, region, Guid.Empty, 0, 0, 0);
        Assert.Equal(expected, FoundId.OfPlace(id, place)?.ToString());
    }
}
