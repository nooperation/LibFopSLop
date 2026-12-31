using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PlaceTextTests
{
    [Theory]
    [InlineData("Come and see\nsecondlife://Sandbox%20Island/172/154/26", "Come and see\nSandbox Island (172, 154, 26)")]
    [InlineData("secondlife://Dore/1/2/ now", "Dore (1, 2) now")]
    [InlineData("secondlife:///app/agent/00000000-0000-0000-0000-000000000000/about", "secondlife:///app/agent/00000000-0000-0000-0000-000000000000/about")]
    [InlineData("secondlife://A%0AB/1/2/3", "secondlife://A%0AB/1/2/3")]
    [InlineData("https://secondlife.com/", "https://secondlife.com/")]
    [InlineData("", "")]
    public void AddressesBecomeNamesOfPlaces(string text, string expected)
    {
        Assert.Equal(expected, PlaceText.Readable(text));
    }

    [Theory]
    [InlineData("Protected Land, Dore (128, 128, 42) - General", "Dore (128, 128, 42)")]
    [InlineData("Shoes, hats, and more, Sandbox Island (1, 2, 3)", "Sandbox Island (1, 2, 3)")]
    [InlineData("Dore (128, 128, 42)", "Dore (128, 128, 42)")]
    [InlineData("The best club (really)", null)]
    [InlineData("", null)]
    public void DescriptionOfALandmarkNamesItsPlace(string description, string? expected)
    {
        Assert.Equal(expected, PlaceText.OfLandmark(description)?.Text);
    }

    [Fact]
    public void AFewStepsAwayIsTheSamePlace()
    {
        var place = new LinkedPlace("Dore", new(128, 128, 42));

        Assert.True(PlaceText.IsSame(place, new LinkedPlace("dore", new(131, 125, 42))));
        Assert.False(PlaceText.IsSame(place, new LinkedPlace("Dore", new(160, 128, 42))));
        Assert.False(PlaceText.IsSame(place, new LinkedPlace("Ahern", new(128, 128, 42))));
        Assert.False(PlaceText.IsSame(place, null));
    }

    [Theory]
    [InlineData("Protected Land, Dore", "Dore", "Protected Land")]
    [InlineData("Shoes, hats, and more, Sandbox Island", "Sandbox Island", "Shoes, hats, and more")]
    [InlineData("Voice Echo Canyon, Voice Echo Canyon", "Voice Echo Canyon", "Voice Echo Canyon")]
    [InlineData("Dore", "Dore", "Dore")]
    [InlineData(", Dore", "Dore", "Dore")]
    [InlineData("Renamed since, Dora", "Dore", "Renamed since, Dora")]
    [InlineData("Shoes, hats", "", "Shoes, hats")]
    public void VisitedPlaceIsNamedByItsParcel(string title, string region, string expected)
    {
        Assert.Equal(expected, PlaceText.ParcelOf(title, region));
    }
}
