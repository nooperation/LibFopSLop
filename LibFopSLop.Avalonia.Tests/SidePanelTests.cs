using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SidePanelTests
{
    [Fact]
    public void OnlyWhatDiffersFromUsualIsKept()
    {
        var changes = SideButtons.Change([], "map", show: false);
        changes = SideButtons.Change(changes, "outfits", show: true);

        Assert.Equal(["-map", "+outfits"], changes);
        Assert.DoesNotContain("map", SideButtons.Shown(changes));
        Assert.Contains("outfits", SideButtons.Shown(changes));
        Assert.Contains("friends", SideButtons.Shown(changes));
        Assert.Empty(SideButtons.Change(SideButtons.Change(changes, "map", show: true), "outfits", show: false));
    }

    [Fact]
    public void UnknownButtonsAreForgotten()
    {
        Assert.Equal(["-map"], SideButtons.Change(["+gone", "-gone"], "map", show: false));
    }

    [Theory]
    [InlineData(0, 1200, 270)]
    [InlineData(40, 1200, 270)]
    [InlineData(400, 1200, 400)]
    [InlineData(900, 1200, 480)]
    [InlineData(400, 500, 270)]
    [InlineData(double.NaN, 1200, 270)]
    public void APanelLeavesRoomForTheMiddle(double remembered, double window, double expected)
    {
        Assert.Equal(expected, MainWindow.SidePanelWidth(remembered, 270, window));
    }

    [Theory]
    [InlineData("Some One", 12.4, "Ahern", "3 years", "Some One\t12 m\tAhern\t3 years")]
    [InlineData("Some\tOne", null, "", "", "Some One")]
    [InlineData("Some One", null, "Ahern", "", "Some One\t\tAhern")]
    public void APersonIsALineOfColumns(string name, double? distance, string region, string age, string line)
    {
        Assert.Equal(line, MainViewModel.NearbyLine(name, distance, region, age));
    }
}
