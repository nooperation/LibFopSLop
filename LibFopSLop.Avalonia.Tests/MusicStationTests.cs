using LibFopSLop.Avalonia.Models;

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
