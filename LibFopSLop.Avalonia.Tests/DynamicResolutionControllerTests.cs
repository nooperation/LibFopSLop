using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class DynamicResolutionControllerTests
{
    private const double Target = 1000.0 / 60.0;
    private const double FrameSeconds = 1.0 / 60.0;

    /// <summary>
    /// Frame loop with a GPU cost model <c>fixed + perPixel * scale^2</c> and timer results delivered three
    /// frames late, as the viewport's query ring does.
    /// </summary>
    private sealed class Simulator
    {
        private readonly Queue<double> _inFlight = new();

        public Simulator(DynamicResolutionController controller)
        {
            Controller = controller;
        }

        public DynamicResolutionController Controller { get; }
        public double Time { get; private set; }
        public double FixedGpuMilliseconds { get; set; } = 2;
        public double PerPixelGpuMilliseconds { get; set; } = 16;
        public double CpuRenderMilliseconds { get; set; } = 8;
        public double CpuStageMilliseconds { get; set; } = 6;
        public bool GpuAvailable { get; set; } = true;
        public bool DeliverGpuSamples { get; set; } = true;
        public Func<double>? Noise { get; set; }
        public List<(double Time, double From, double To)> Changes { get; } = new();

        public double GpuAt(double scale)
        {
            return FixedGpuMilliseconds + (PerPixelGpuMilliseconds * scale * scale);
        }

        public void Run(double seconds)
        {
            var frames = (int)Math.Round(seconds / FrameSeconds);
            for (var frame = 0; frame < frames; frame++)
            {
                Time += FrameSeconds;
                _inFlight.Enqueue(GpuAt(Controller.Scale) + (Noise?.Invoke() ?? 0));
                double? gpu = null;
                if (_inFlight.Count > 3)
                {
                    var delivered = _inFlight.Dequeue();
                    gpu = DeliverGpuSamples == true ? delivered : null;
                }

                var before = Controller.Scale;
                var changed = Controller.Update(new DynamicResolutionSample(
                    Time,
                    Target,
                    GpuAvailable,
                    gpu,
                    CpuRenderMilliseconds,
                    CpuStageMilliseconds,
                    FrameSeconds * 1000.0));
                if (changed == true)
                {
                    Changes.Add((Time, before, Controller.Scale));
                }
            }
        }
    }

    [Fact]
    public void QuantizeSnapsDownToLevelsWithinBounds()
    {
        var controller = new DynamicResolutionController();

        Assert.Equal(0.9, controller.Quantize(0.93), 6);
        Assert.Equal(0.95, controller.Quantize(0.95), 6);
        Assert.Equal(0.95, controller.Quantize(1.0 - 0.05), 6);
        Assert.Equal(0.5, controller.Quantize(0.3), 6);
        Assert.Equal(1.0, controller.Quantize(1.4), 6);
    }

    [Fact]
    public void ConvergesDownWhenGpuBoundWithinRateLimits()
    {
        // 18 ms of GPU at full resolution against a 14.2 ms budget (85% of 16.7 ms).
        var simulator = new Simulator(new DynamicResolutionController());

        simulator.Run(10);

        var controller = simulator.Controller;
        Assert.Equal(DynamicResolutionMode.Gpu, controller.Mode);
        Assert.InRange(controller.Scale, 0.8, 0.85 + 1e-9);
        Assert.True(simulator.GpuAt(controller.Scale) <= controller.BudgetMilliseconds);
        Assert.NotEmpty(simulator.Changes);
        for (var index = 0; index < simulator.Changes.Count; index++)
        {
            var change = simulator.Changes[index];
            Assert.True(change.To < change.From);
            Assert.True(change.From - change.To <= 0.05 + 1e-9);
            if (index > 0)
            {
                Assert.True(change.Time - simulator.Changes[index - 1].Time >= 0.25 - 1e-9);
            }
        }
    }

    [Fact]
    public void HoldsWhenCpuBound()
    {
        // GPU slightly over budget but the CPU render takes 25 ms: fewer pixels would not raise the frame rate.
        var simulator = new Simulator(new DynamicResolutionController())
        {
            FixedGpuMilliseconds = 0,
            PerPixelGpuMilliseconds = 14.8,
            CpuRenderMilliseconds = 25,
            CpuStageMilliseconds = 22,
        };

        simulator.Run(10);

        Assert.Equal(1.0, simulator.Controller.Scale);
        Assert.Empty(simulator.Changes);
        Assert.Equal("cpu-bound", simulator.Controller.Reason);
        Assert.Equal(DynamicResolutionMode.Gpu, simulator.Controller.Mode);
    }

    [Fact]
    public void RecoversUpwardSlowlyOneLevelAtATime()
    {
        var simulator = new Simulator(new DynamicResolutionController())
        {
            PerPixelGpuMilliseconds = 30,
        };
        simulator.Run(10);
        var lowered = simulator.Controller.Scale;
        Assert.InRange(lowered, 0.55, 0.65);

        // The scene gets cheap: the scale climbs back, one 0.05 level per second at most.
        simulator.PerPixelGpuMilliseconds = 8;
        simulator.Changes.Clear();
        simulator.Run(25);

        Assert.Equal(1.0, simulator.Controller.Scale);
        Assert.Equal((int)Math.Round((1.0 - lowered) / 0.05), simulator.Changes.Count);
        for (var index = 0; index < simulator.Changes.Count; index++)
        {
            var change = simulator.Changes[index];
            Assert.Equal(0.05, change.To - change.From, 6);
            if (index > 0)
            {
                Assert.True(change.Time - simulator.Changes[index - 1].Time >= 1.0 - 1e-9);
            }
        }
    }

    [Fact]
    public void HysteresisPreventsOscillationAroundTheBudget()
    {
        // 15 ms at full scale (just over 14.2) and 13.7 ms one level down, with +-1.5 ms frame noise.
        var random = new Random(1234);
        var simulator = new Simulator(new DynamicResolutionController())
        {
            FixedGpuMilliseconds = 2,
            PerPixelGpuMilliseconds = 13,
            Noise = () => (random.NextDouble() * 3.0) - 1.5,
        };

        simulator.Run(30);

        Assert.InRange(simulator.Changes.Count, 1, 2);
        Assert.All(simulator.Changes, change => Assert.True(change.To < change.From));
        Assert.InRange(simulator.Controller.Scale, 0.9, 0.95 + 1e-9);
    }

    [Fact]
    public void SingleSpikeDoesNotLowerTheScale()
    {
        var simulator = new Simulator(new DynamicResolutionController())
        {
            FixedGpuMilliseconds = 2,
            PerPixelGpuMilliseconds = 8,
        };
        simulator.Run(2);
        var spikeFrames = 0;
        simulator.Noise = () => spikeFrames++ == 0 ? 60 : 0;

        simulator.Run(3);

        Assert.Equal(1.0, simulator.Controller.Scale);
        Assert.Empty(simulator.Changes);
    }

    [Fact]
    public void FallsBackToCpuHeuristicWithoutTimerQueries()
    {
        // No timer queries: a 20 ms CPU stage cost over a 16.7 ms target lowers 0.1 per second.
        var simulator = new Simulator(new DynamicResolutionController())
        {
            GpuAvailable = false,
            CpuStageMilliseconds = 20,
            CpuRenderMilliseconds = 22,
        };

        simulator.Run(3.5);

        var controller = simulator.Controller;
        Assert.Equal(DynamicResolutionMode.Cpu, controller.Mode);
        Assert.Equal("cpu-heuristic-lower", controller.Reason);
        Assert.Equal(0L, controller.GpuSamples);
        // First CPU frame starts the interval; decisions at ~1, 2 and 3 s each lower one 0.1 step.
        Assert.Equal(0.7, controller.Scale, 6);
        Assert.All(simulator.Changes, change => Assert.Equal(0.1, change.From - change.To, 6));
    }

    [Fact]
    public void FallsBackToCpuHeuristicWhenGpuResultsStopArriving()
    {
        // Queries are nominally available but every result is lost (for example persistently disjoint).
        var simulator = new Simulator(new DynamicResolutionController())
        {
            DeliverGpuSamples = false,
            CpuStageMilliseconds = 4,
        };

        simulator.Run(0.5);
        Assert.Equal(DynamicResolutionMode.Gpu, simulator.Controller.Mode);
        Assert.Equal("warming-up", simulator.Controller.Reason);

        simulator.Run(3);
        Assert.Equal(DynamicResolutionMode.Cpu, simulator.Controller.Mode);
        Assert.Equal(1.0, simulator.Controller.Scale);
        Assert.StartsWith("cpu-heuristic", simulator.Controller.Reason);
    }

    [Fact]
    public void ResetReturnsToFullScaleAndIdle()
    {
        var simulator = new Simulator(new DynamicResolutionController())
        {
            PerPixelGpuMilliseconds = 30,
        };
        simulator.Run(5);
        Assert.True(simulator.Controller.Scale < 1.0);

        simulator.Controller.Reset();

        Assert.Equal(1.0, simulator.Controller.Scale);
        Assert.Equal(DynamicResolutionMode.Idle, simulator.Controller.Mode);
        Assert.Equal(0.0, simulator.Controller.SmoothedGpuMilliseconds);
    }
}
