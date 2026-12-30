using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class LinkedPlaceTests
{
    [Theory]
    [InlineData("secondlife://Sandbox%20Island/172/154/26", "Sandbox Island (172, 154, 26)")]
    [InlineData("https://maps.secondlife.com/secondlife/Dore/1/2/3", "Dore (1, 2, 3)")]
    [InlineData("secondlife:///app/teleport/Ahern/10/20/30", "Ahern (10, 20, 30)")]
    [InlineData("secondlife:///app/worldmap/Ahern", "Ahern (128, 128, 0)")]
    [InlineData("secondlife:///app/teleport", null)]
    [InlineData("secondlife:///app/agent/00000000-0000-0000-0000-000000000001/about", null)]
    [InlineData("secondlife://A%0AB/1/2/3", "AB (1, 2, 3)")]
    [InlineData("https://example.com/Dore/1/2/3", null)]
    public void PlaceIsReadFromTheAddress(string url, string? expected)
    {
        Assert.Equal(expected, LinkedPlace.Of(url)?.Text);
    }

    [Theory]
    [InlineData("secondlife://Sandbox%20Island/172/154/26", "Sandbox Island (172, 154, 26)")]
    [InlineData("https://maps.secondlife.com/secondlife/Dore/1/2/3", "Dore (1, 2, 3)")]
    [InlineData("https://example.com/Dore/1/2/3", "https://example.com/Dore/1/2/3")]
    public void MessageShowsNamesOfPlacesAndWholeWebAddresses(string text, string expected)
    {
        var link = Assert.Single(SlUrlMatcher.FindAll(text));

        Assert.Equal(expected, LinkedPlace.ShownFor(link, text.Substring(link.Start, link.Length), null));
    }

    [Fact]
    public void TheAddressGivenToOthersLeadsBackToThePlace()
    {
        var place = new LinkedPlace("Sandbox Island", new(171.6f, 154.2f, 26));

        Assert.Equal("https://maps.secondlife.com/secondlife/Sandbox%20Island/172/154/26", place.Url);
        Assert.Equal(place.Text, LinkedPlace.Of(place.Url)?.Text);
    }

    [Theory]
    [InlineData("See secondlife://Dore/1/2/3 and https://example.com/ now", "See Dore (1, 2, 3) and https://example.com/ now")]
    [InlineData("No link here", "No link here")]
    [InlineData("", "")]
    public void MessageKeepsWhatStandsAroundItsLinks(string text, string expected)
    {
        Assert.Equal(expected, MessageParts.Text(text, SlUrlMatcher.FindAll(text), null));
    }
}
