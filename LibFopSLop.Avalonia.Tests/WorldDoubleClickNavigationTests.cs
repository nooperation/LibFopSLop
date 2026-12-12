using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldDoubleClickNavigationTests
{
    [Theory]
    [InlineData(false, false, false, WorldDoubleClickOutcome.Walk)]
    [InlineData(false, true, false, WorldDoubleClickOutcome.WalkForwardOfSelf)]
    [InlineData(true, false, false, WorldDoubleClickOutcome.Teleport)]
    [InlineData(true, true, false, WorldDoubleClickOutcome.IgnoreSelf)]
    [InlineData(true, false, true, WorldDoubleClickOutcome.IgnoreObjectInteraction)]
    [InlineData(false, false, true, WorldDoubleClickOutcome.Walk)]
    public void ResolveFollowsWalkAndTeleportToClickedLocation(
        bool teleport,
        bool pickedSelf,
        bool objectHasClickOrTouch,
        WorldDoubleClickOutcome expected)
    {
        Assert.Equal(
            expected,
            WorldDoubleClickNavigation.Resolve(teleport, pickedSelf, objectHasClickOrTouch));
    }

    [Fact]
    public void WalkForwardOfSelfTargetsThreeMetresAlongTheAtAxis()
    {
        var target = WorldDoubleClickNavigation.WalkForwardOfSelf(
            new Vector3(10, 20, 21),
            new Vector3(0, 0, 2));

        Assert.Equal(new Vector3(10, 20, 24), target);
    }

    [Fact]
    public void WalkForwardOfSelfKeepsThePositionForADegenerateAxis()
    {
        var position = new Vector3(10, 20, 21);

        Assert.Equal(position, WorldDoubleClickNavigation.WalkForwardOfSelf(position, Vector3.Zero));
        Assert.Equal(position, WorldDoubleClickNavigation.WalkForwardOfSelf(position, new Vector3(float.NaN)));
    }
}
