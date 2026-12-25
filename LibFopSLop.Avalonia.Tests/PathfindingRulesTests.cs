using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PathfindingRulesTests
{
    private static PathfindingLinkset Linkset(bool modifiable = true, bool canBeVolume = true, bool phantom = false, int category = 2, int impact = 1) =>
        new(Guid.NewGuid(), "Box", string.Empty, Guid.NewGuid(), false, Vector3.Zero, impact, modifiable, null, phantom, category, canBeVolume, 100, 90, 80, 70);

    [Fact]
    public void AModifiableConvexLinksetTakesEveryUse() => Assert.Equal(PathfindingRules.Uses, PathfindingRules.PossibleUses([Linkset()]));

    [Fact]
    public void AConcaveLinksetTakesNoVolume() =>
        Assert.DoesNotContain(PathfindingRules.PossibleUses([Linkset(canBeVolume: false)]), static use => use is PathfindingLinksetUse.MaterialVolume or PathfindingLinksetUse.ExclusionVolume);

    [Fact]
    public void ARestrictedLinksetKeepsItsPhantomFlag()
    {
        Assert.Equal(
            [PathfindingLinksetUse.Walkable, PathfindingLinksetUse.StaticObstacle, PathfindingLinksetUse.DynamicObstacle],
            PathfindingRules.PossibleUses([Linkset(modifiable: false)]));
        Assert.Equal([PathfindingLinksetUse.DynamicPhantom], PathfindingRules.PossibleUses([Linkset(modifiable: false, canBeVolume: false, phantom: true)]));
    }

    [Fact]
    public void AChangeThatKeepsThePhantomFlagAsksNothing() => Assert.Null(PathfindingRules.Warning([Linkset()], PathfindingLinksetUse.Walkable));

    [Fact]
    public void WarningsNameTheUseThatRestrictedLinksetsGetInstead()
    {
        var warning = PathfindingRules.Warning([Linkset(), Linkset(modifiable: false)], PathfindingLinksetUse.ExclusionVolume);
        Assert.Contains("phantom", warning);
        Assert.Contains("“Static obstacle” instead of “Exclusion volume”", warning);
        Assert.DoesNotContain("concave", warning);
        Assert.Contains("concave", PathfindingRules.Warning([Linkset(canBeVolume: false, phantom: true)], PathfindingLinksetUse.MaterialVolume));
    }

    [Theory]
    [InlineData("50", 50)]
    [InlineData(" 120 % ", 100)]
    [InlineData("-4", 0)]
    [InlineData("", null)]
    [InlineData("much", null)]
    public void WalkabilityIsAPercentage(string text, int? expected) => Assert.Equal(expected, PathfindingRules.ReadWalkability(text));

    [Fact]
    public void RowsSortByNumberAndThenByDistance()
    {
        PathfindingRow Row(string name, int impact, double metres) =>
            new(Guid.NewGuid(), name, string.Empty, Guid.Empty, false, string.Empty, Vector3.Zero, metres, Linkset(impact: impact), null);
        var rows = new[] { Row("far", 5, 30), Row("big", 12, 1), Row("near", 5, 2) };
        Assert.Equal(["big", "near", "far"], PathfindingViewModel.Order(rows, PathfindingSort.LandImpact, descending: true).Select(static row => row.Name));
        Assert.Equal(["big", "far", "near"], PathfindingViewModel.Order(rows, PathfindingSort.Name, descending: false).Select(static row => row.Name));
    }

    [Fact]
    public void BrokenGesturesAreToldInOneLine()
    {
        Assert.Equal("A gesture you made active could not be loaded: Wave.", MainViewModel.FailedGesturesText(["Wave"]));
        Assert.Equal("2 gestures you made active could not be loaded: Wave and 1 more.", MainViewModel.FailedGesturesText(["Wave", ""]));
        Assert.Equal("7 gestures you made active could not be loaded: a, b, c, d, e and 2 more.", MainViewModel.FailedGesturesText(["g", "f", "e", "d", "c", "b", "a"]));
        Assert.Equal("A gesture you made active could not be loaded.", MainViewModel.FailedGesturesText([""]));
    }
}
