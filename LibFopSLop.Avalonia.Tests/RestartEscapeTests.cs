using System.Numerics;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class RestartEscapeTests
{
    private static readonly DateTimeOffset s_deadline = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(300, false)]
    [InlineData(61, false)]
    [InlineData(60, true)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(-5, false)]
    public void TheAvatarLeavesInTheLastMinute(int secondsLeft, bool leaves)
    {
        Assert.Equal(leaves, RestartEscape.IsTimeToLeave(new RegionRestartTime(s_deadline, default), s_deadline.AddSeconds(-secondsLeft)));
    }

    [Fact]
    public void AFailedTeleportIsNotRepeatedAtOnce()
    {
        var restart = new RegionRestartTime(s_deadline, s_deadline.AddSeconds(-30));

        Assert.False(RestartEscape.IsTimeToLeave(restart, s_deadline.AddSeconds(-40)));
        Assert.True(RestartEscape.IsTimeToLeave(restart, s_deadline.AddSeconds(-30)));
    }

    [Fact]
    public void TheWayBackStartsAfterTheRestart()
    {
        var plan = RestartEscape.PlanReturn("Dore", 7, new Vector3(1, 2, 3), waitingIn: 9, s_deadline);

        Assert.True(plan.NextLook > s_deadline);
        Assert.True(plan.GiveUpAt > plan.NextLook + RestartEscape.LookAgain);
        Assert.Equal((7ul, 9ul, new Vector3(1, 2, 3)), (plan.RegionHandle, plan.WaitingIn, plan.Position));
    }

    [Fact]
    public void AHomeInTheSameRegionIsRecognised()
    {
        Assert.True(RestartEscape.IsThereAlready("Could not teleport closer to destination"));
        Assert.False(RestartEscape.IsThereAlready("no_host"));
    }
}
