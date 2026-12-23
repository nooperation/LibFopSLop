using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class LiteLeafThinningGovernorTests
{
    private const double Budget = 14.0;
    private const double FrameSeconds = 1.0 / 60.0;

    private static double Run(LiteLeafThinningGovernor governor, double from, double seconds, bool pressure, double gpu, bool measured = true)
    {
        var time = from;
        for (; time < from + seconds; time += FrameSeconds)
        {
            governor.Update(time, pressure, measured, gpu, Budget);
        }

        return time;
    }

    [Fact]
    public void LeavesStayWhileTheGpuKeepsUp()
    {
        var governor = new LiteLeafThinningGovernor();
        Run(governor, 0, 60, pressure: false, gpu: Budget * 0.9);

        Assert.False(governor.Thinned);
        Assert.Equal(0, governor.Changes);
    }

    [Fact]
    public void AShortSpellOfPressureDoesNotThin()
    {
        var governor = new LiteLeafThinningGovernor();
        var time = Run(governor, 0, 2, pressure: true, gpu: Budget * 1.3);
        time = Run(governor, time, 1, pressure: false, gpu: Budget * 0.8);
        Run(governor, time, 2, pressure: true, gpu: Budget * 1.3);

        Assert.False(governor.Thinned);
    }

    [Fact]
    public void SustainedPressureThinsOnce()
    {
        var governor = new LiteLeafThinningGovernor();
        Run(governor, 0, 10, pressure: true, gpu: Budget * 1.3);

        Assert.True(governor.Thinned);
        Assert.Equal(1, governor.Changes);
    }

    [Fact]
    public void LeavesDoNotReturnWithoutHeadRoomForThem()
    {
        var governor = new LiteLeafThinningGovernor();
        var time = Run(governor, 0, 5, pressure: true, gpu: Budget * 1.3);

        // The pressure is gone, but only just: with the leaves back the frame would be over budget again.
        Run(governor, time, 120, pressure: false, gpu: Budget * 0.8);

        Assert.True(governor.Thinned);
        Assert.Equal(1, governor.Changes);
    }

    [Fact]
    public void LeavesReturnAfterALongSpellOfHeadRoom()
    {
        var governor = new LiteLeafThinningGovernor();
        var time = Run(governor, 0, 5, pressure: true, gpu: Budget * 1.3);
        time = Run(governor, time, 10, pressure: false, gpu: Budget * 0.4);
        Assert.True(governor.Thinned);

        Run(governor, time, 11, pressure: false, gpu: Budget * 0.4);

        Assert.False(governor.Thinned);
        Assert.Equal(2, governor.Changes);
    }

    [Fact]
    public void AnInterruptionRestartsTheWaitForTheLeaves()
    {
        var governor = new LiteLeafThinningGovernor();
        var time = Run(governor, 0, 5, pressure: true, gpu: Budget * 1.3);
        time = Run(governor, time, 15, pressure: false, gpu: Budget * 0.4);
        time = Run(governor, time, 0.5, pressure: true, gpu: Budget * 1.1);
        Run(governor, time, 15, pressure: false, gpu: Budget * 0.4);

        Assert.True(governor.Thinned);
    }

    [Fact]
    public void WithoutGpuTimingsTheLeavesReturnOnTheAbsenceOfPressureAfterTwiceTheWait()
    {
        var governor = new LiteLeafThinningGovernor();
        var time = Run(governor, 0, 5, pressure: true, gpu: 0, measured: false);
        time = Run(governor, time, 30, pressure: false, gpu: 0, measured: false);
        Assert.True(governor.Thinned);

        Run(governor, time, 11, pressure: false, gpu: 0, measured: false);

        Assert.False(governor.Thinned);
    }

    [Fact]
    public void ResetRestoresTheLeaves()
    {
        var governor = new LiteLeafThinningGovernor();
        Run(governor, 0, 5, pressure: true, gpu: Budget * 1.3);

        governor.Reset();

        Assert.False(governor.Thinned);
    }
}
