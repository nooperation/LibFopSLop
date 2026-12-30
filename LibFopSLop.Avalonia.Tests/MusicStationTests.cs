using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MusicStationTests
{
    [Theory]
    [InlineData("Jazz", "http://radio.example:8000/live", "Jazz", "http://radio.example:8000/live")]
    [InlineData(" Jazz ", "  https://radio.example/a.pls ", "Jazz", "https://radio.example/a.pls")]
    [InlineData("", "radio.example/live", "radio.example", "http://radio.example/live")]
    [InlineData(null, "radio.example:8000", "radio.example", "http://radio.example:8000/")]
    public void AStationIsMadeOfWhatWasTyped(string? name, string url, string expectedName, string expectedUrl)
    {
        Assert.Equal(new MusicStation(expectedName, expectedUrl), MusicStation.Create(name, url));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("file:///c:/music.mp3")]
    [InlineData("\\\\server\\share\\music.mp3")]
    [InlineData("ftp://radio.example/live")]
    public void OnlyWebAddressesAreTaken(string? url) => Assert.Null(MusicStation.Create("Jazz", url));

    [Theory]
    [InlineData("b", 1, "c")]
    [InlineData("c", 1, "a")]
    [InlineData("a", -1, "c")]
    [InlineData("parcel", 1, "a")]
    [InlineData("parcel", -1, "c")]
    [InlineData(null, 1, "a")]
    public void TheStationsGoRound(string? playing, int step, string expected)
    {
        MusicStation[] stations = [new("A", "a"), new("B", "b"), new("C", "c")];
        Assert.Equal(expected, MusicStation.Beside(stations, playing, step)?.Url);
    }

    [Fact]
    public void TheOnlyStationHasNoNeighbour()
    {
        Assert.Null(MusicStation.Beside([], "a", 1));
        Assert.Null(MusicStation.Beside([new("A", "a")], "a", 1));
        Assert.Equal("a", MusicStation.Beside([new("A", "a")], "parcel", -1)?.Url);
    }

    [Fact]
    public void AStationThatStaysAwayIsGivenUpAfterFiveAttempts()
    {
        var delays = Enumerable.Range(0, 5).Select(MusicPlayer.RetryDelay).ToArray();
        Assert.All(delays, delay => Assert.NotNull(delay));
        Assert.Equal(delays.Order(), delays);
        Assert.Null(MusicPlayer.RetryDelay(5));
    }

    [Fact]
    public void ALongNameIsCut() => Assert.Equal(MusicStation.LongestName, MusicStation.Create(new string('a', 300), "http://radio.example/")!.Name.Length);

    [Theory]
    [InlineData("https://somafm.com/a.pls", "https://ice6.somafm.com/a", true)]
    [InlineData("http://somafm.com/a.pls", "http://ice6.somafm.com/a", true)]
    [InlineData("https://somafm.com/a.pls", "http://ice6.somafm.com/a", false)]
    [InlineData("http://somafm.com/a.pls", "http://somafm.example.com/a", false)]
    [InlineData("http://10.0.0.1/a", "http://10.0.0.2/a", false)]
    [InlineData("http://one.co.uk/a", "http://two.co.uk/a", false)]
    public void OnlyServersOfTheSameSiteAreFollowedUnasked(string entered, string next, bool same)
    {
        Assert.Equal(same, MusicStation.IsSameSite(new Uri(entered), new Uri(next)));
    }
}
