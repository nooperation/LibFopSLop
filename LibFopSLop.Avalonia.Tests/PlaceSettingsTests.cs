using System.Text.Json;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PlaceSettingsTests
{
    private readonly Dictionary<PlaceSetting, PlaceLoan> _loans = [];
    private readonly Dictionary<PlaceSetting, double> _now = Enum.GetValues<PlaceSetting>().ToDictionary(static setting => setting, static _ => 50d);

    private int Arrive(params (PlaceSetting Setting, double Value)[] place)
    {
        var changes = PlaceLoan.Arrive(_loans, place.Length == 0 ? null : place.ToDictionary(static row => row.Setting, static row => row.Value), setting => _now[setting]);
        foreach (var (setting, value) in changes)
        {
            _now[setting] = value;
        }

        return changes.Count;
    }

    [Fact]
    public void TheParcelGoesBeforeItsRegion()
    {
        var region = new PlaceSettings("Ahern", null, new() { [PlaceSetting.Music] = 10 });
        var parcel = new PlaceSettings("Ahern", "The Club", new() { [PlaceSetting.Music] = 20 });
        Assert.Same(parcel, PlaceSettings.Find([region, parcel], "ahern", "the club"));
        Assert.Same(region, PlaceSettings.Find([region, parcel], "Ahern", "Another"));
        Assert.Null(PlaceSettings.Find([region, parcel], "Dore", "The Club"));
    }

    [Fact]
    public void TheUsualValuesComeBackAlsoAfterSeveralPlaces()
    {
        Assert.Equal(2, Arrive((PlaceSetting.Music, 20), (PlaceSetting.DrawDistance, 64)));
        Assert.Equal((20, 64, 50), (_now[PlaceSetting.Music], _now[PlaceSetting.DrawDistance], _now[PlaceSetting.Voice]));

        // The next place sets only the music, so the draw distance is the usual one there
        Assert.Equal(2, Arrive((PlaceSetting.Music, 30)));
        Assert.Equal((30, 50), (_now[PlaceSetting.Music], _now[PlaceSetting.DrawDistance]));
        Assert.Equal(0, Arrive((PlaceSetting.Music, 30)));

        Assert.Equal(1, Arrive());
        Assert.Equal(50, _now[PlaceSetting.Music]);
        Assert.Empty(_loans);
        Assert.Equal(0, Arrive());
    }

    [Fact]
    public void WhatTheUserChangedMeanwhileStays()
    {
        Arrive((PlaceSetting.Music, 20), (PlaceSetting.Voice, 0));
        _now[PlaceSetting.Music] = 35;
        Assert.Equal(1, Arrive());
        Assert.Equal((35, 50), (_now[PlaceSetting.Music], _now[PlaceSetting.Voice]));
        Assert.Empty(_loans);
    }

    [Fact]
    public void AValueThatIsSetAlreadyIsNoLoan()
    {
        Assert.Equal(0, Arrive((PlaceSetting.Music, 50)));
        Assert.Empty(_loans);
    }

    [Fact]
    public void PlacesSurviveTheSettingsFileAndBadOnesDoNot()
    {
        var place = new PlaceSettings("Ahern", null, new() { [PlaceSetting.Music] = 10, [PlaceSetting.People] = 1 });
        var read = JsonSerializer.Deserialize<PlaceSettings>(JsonSerializer.Serialize(place))!;
        Assert.True(PlaceSettings.IsValid(read));
        Assert.Equal("Ahern: music 10 %, only friends drawn", read.ToString());
        Assert.False(PlaceSettings.IsValid(new PlaceSettings("Ahern", null, [])));
        Assert.False(PlaceSettings.IsValid(new PlaceSettings("Ahern", null, new() { [(PlaceSetting)99] = 1 })));
        Assert.Equal((32, 100, 2), (PlaceSettings.Clean(PlaceSetting.DrawDistance, 5), PlaceSettings.Clean(PlaceSetting.Music, 400), PlaceSettings.Clean(PlaceSetting.People, 9)));
    }
}
