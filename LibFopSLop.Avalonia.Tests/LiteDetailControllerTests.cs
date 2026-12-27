using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class LiteDetailControllerTests
{
    private const double Target = 1000.0 / 60.0;
    private const double Budget = Target * 0.85;
    private const double FrameSeconds = 1.0 / 60.0;

    private static LiteDetailSample Sample(double time, double gpu, double cpu = 3, bool atMinimum = true, bool measured = true)
    {
        return new LiteDetailSample(time, Target, Budget, measured, gpu, cpu, atMinimum);
    }

    private static double Run(LiteDetailController controller, double from, double seconds, Func<double, LiteDetailSample> sample)
    {
        var time = from;
        for (; time < from + seconds; time += FrameSeconds)
        {
            controller.Update(sample(time));
        }

        return time;
    }

    [Fact]
    public void StaysFullWhileTheRenderScaleStillHasRoom()
    {
        var controller = new LiteDetailController();
        Run(controller, 0, 5, time => Sample(time, gpu: Budget * 2, atMinimum: false));

        Assert.Equal(1.0, controller.Detail);
        Assert.Equal(0, controller.Adjustments);
    }

    [Fact]
    public void StepsDownOncePerIntervalWhenTheGpuIsOverBudgetAtTheScaleFloor()
    {
        var controller = new LiteDetailController();
        Assert.True(controller.Update(Sample(0, gpu: Budget * 1.5)));
        Assert.Equal(1.0 - controller.Step, controller.Detail, 6);
        Assert.Equal("gpu-over-budget", controller.Reason);

        // Inside the interval nothing moves, however far over budget.
        Assert.False(controller.Update(Sample(0.2, gpu: Budget * 4)));
        Assert.True(controller.Update(Sample(0.51, gpu: Budget * 4)));
        Assert.Equal(1.0 - (2 * controller.Step), controller.Detail, 6);

        Run(controller, 1, 10, time => Sample(time, gpu: Budget * 1.5));
        Assert.Equal(0.0, controller.Detail);
        Assert.Equal("at-minimum", controller.Reason);
    }

    [Fact]
    public void ASlowRenderCallbackLowersDetailWhateverTheRenderScale()
    {
        var controller = new LiteDetailController();
        Run(controller, 0, 2, time => Sample(time, gpu: 2, cpu: Target, atMinimum: false, measured: false));

        Assert.True(controller.Detail < 1.0);
        Assert.True(controller.Adjustments > 0);
    }

    [Fact]
    public void GpuTimeIsIgnoredWithoutFreshMeasurements()
    {
        var controller = new LiteDetailController();
        Run(controller, 0, 5, time => Sample(time, gpu: Budget * 3, measured: false));

        Assert.Equal(1.0, controller.Detail);
    }

    [Fact]
    public void ComesBackOneStepAtATimeAfterSustainedHeadroom()
    {
        var controller = new LiteDetailController();
        var time = Run(controller, 0, 3, at => Sample(at, gpu: Budget * 1.5));
        var lowered = controller.Detail;
        Assert.True(lowered < 1.0);

        // Under budget but not comfortably: hold, so a level that just fits does not flip back.
        time = Run(controller, time, 10, at => Sample(at, gpu: Budget * 0.9));
        Assert.Equal(lowered, controller.Detail);
        Assert.Equal("holding", controller.Reason);

        // Comfortable: nothing for the first two seconds, then one step every two.
        time = Run(controller, time, 1.5, at => Sample(at, gpu: Budget * 0.5));
        Assert.Equal(lowered, controller.Detail);
        time = Run(controller, time, 1.0, at => Sample(at, gpu: Budget * 0.5));
        Assert.Equal(lowered + controller.Step, controller.Detail, 6);

        Run(controller, time, 60, at => Sample(at, gpu: Budget * 0.5));
        Assert.Equal(1.0, controller.Detail);
        Assert.Equal("full", controller.Reason);
    }

    [Fact]
    public void ABusySpellRestartsTheRecoveryWait()
    {
        var controller = new LiteDetailController();
        var time = Run(controller, 0, 1, at => Sample(at, gpu: Budget * 1.5));
        var lowered = controller.Detail;

        time = Run(controller, time, 1.5, at => Sample(at, gpu: Budget * 0.5));
        time = Run(controller, time, 0.1, at => Sample(at, gpu: Budget * 0.9));
        Run(controller, time, 1.5, at => Sample(at, gpu: Budget * 0.5));

        Assert.Equal(lowered, controller.Detail);
    }

    [Fact]
    public void ResetReturnsToFullDetail()
    {
        var controller = new LiteDetailController();
        Run(controller, 0, 3, time => Sample(time, gpu: Budget * 2));
        Assert.True(controller.Detail < 1.0);

        controller.Reset();

        Assert.Equal(1.0, controller.Detail);
        Assert.Equal("idle", controller.Reason);
    }

    private static LiteDetailSample Untimed(double time, double interval, double cpu = 3)
    {
        return new LiteDetailSample(time, Target, Budget, false, 0, cpu, true, interval);
    }

    [Fact]
    public void WithoutGpuTimings_SlowFramesLowerDetailButADoubledRefreshDoesNot()
    {
        var controller = new LiteDetailController();
        var time = Run(controller, 0, 30, t => Untimed(t, Target * 2));
        Assert.Equal(1.0, controller.Detail);

        time = Run(controller, time, 1.5, t => Untimed(t, Target * 4));
        Assert.Equal(1.0, controller.Detail);
        Run(controller, time, 1, t => Untimed(t, Target * 4));
        Assert.Equal(1.0 - controller.Step, controller.Detail, 6);
        Assert.Equal(1, controller.Adjustments);
    }

    [Fact]
    public void AfterSlowFrames_TheDetailComesBackOnlyAfterALongWait()
    {
        var controller = new LiteDetailController();
        var time = Run(controller, 0, 2.5, t => Untimed(t, Target * 4));
        Assert.Equal(1.0 - controller.Step, controller.Detail, 6);

        time = Run(controller, time, 15, t => Untimed(t, Target));
        Assert.Equal(1.0 - controller.Step, controller.Detail, 6);
        Run(controller, time, 6, t => Untimed(t, Target));
        Assert.Equal(1.0, controller.Detail);
    }

    [Fact]
    public void WithGpuTimings_TheFrameIntervalSaysNothing()
    {
        var controller = new LiteDetailController();
        Run(controller, 0, 10, t => new LiteDetailSample(t, Target, Budget, true, 3, 3, true, Target * 6));
        Assert.Equal(1.0, controller.Detail);
    }
}
