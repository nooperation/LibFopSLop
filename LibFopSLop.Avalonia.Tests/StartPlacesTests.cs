using LibFopSLop.Avalonia.Services;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class StartPlacesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"fopslop-start-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("Tester")]
    [InlineData("tester resident")]
    [InlineData("tester.resident")]
    public void EverySpellingOfAnAccountHasTheFolderOfItsFullName(string typed)
    {
        Assert.Equal(ViewerPaths.AccountDirectory("Tester Resident"), StartPlaces.Directory(typed));
    }

    [Fact]
    public void FavoritesAreKeptUntilTheyAreForgotten()
    {
        StartPlace[] places = [new("The_Shop", "Ahern/1/2/3", Guid.NewGuid()), new("Home", "Dore/4/5/6", Guid.NewGuid())];
        Assert.Empty(StartPlaces.LoadFavorites(_directory));

        StartPlaces.SaveFavorites(_directory, places);
        Assert.Equal(places, StartPlaces.LoadFavorites(_directory));

        StartPlaces.Forget(_directory);
        Assert.Empty(StartPlaces.LoadFavorites(_directory));
    }

    [Fact]
    public void ABrokenFileHasNoPlaces()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, StartPlaces.FileName), "[{");

        Assert.Empty(StartPlaces.LoadFavorites(_directory));
    }

    [Fact]
    public void EachRegionVisitedIsOfferedOnceTheLastFirst()
    {
        var visits = new[] { ("Shop, Ahern", "Ahern", 10.0), ("Dore", "Dore", 20.0), ("Ahern", "Ahern", 30.0), ("Unknown", "", 40.0) }
            .Select((visit, index) => new TeleportHistoryEntry(visit.Item1, (256 * 1000) + visit.Item3, (256 * 1000) + 7.6, 25.2, DateTimeOffset.UnixEpoch.AddDays(-index)) { RegionName = visit.Item2 });

        Assert.Equal([new StartPlace("Shop, Ahern", "Ahern/10/8/25"), new StartPlace("Dore", "Dore/20/8/25")], StartPlaces.PickRecent(visits));
    }
}
