using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ViewerStatisticsTests
    {
        [Fact]
        public void PercentileInterpolatesLikeTheOfficialHelper()
        {
            float[] sorted = [10, 20, 30, 40];
            Assert.Equal(10, FrameTimeStatistics.Percentile(sorted, 0));
            Assert.Equal(25, FrameTimeStatistics.Percentile(sorted, 0.5), 6);
            Assert.Equal(39.1, FrameTimeStatistics.Percentile(sorted, 0.97), 4);
            Assert.Equal(0, FrameTimeStatistics.Percentile([], 0.5));
        }

        [Fact]
        public void StandardDeviationIsPopulationAndZeroForOneSample()
        {
            float[] values = [2, 4, 4, 4, 5, 5, 7, 9];
            Assert.Equal(2, FrameTimeStatistics.StandardDeviation(values, out var mean), 6);
            Assert.Equal(5, mean, 6);
            Assert.Equal(0, FrameTimeStatistics.StandardDeviation([3], out _));
        }

        [Fact]
        public void FramePeriodClosesAfterFiveSecondsWithJitterAndEvents()
        {
            var statistics = new FrameTimeStatistics();
            // Alternating 10 ms / 30 ms frames: every 30 ms frame is a frame event (more than 10% over the previous).
            for (var index = 0; index < 400; index++)
            {
                statistics.Record(index % 2 == 0 ? 10 : 30);
            }

            var period = statistics.Period;
            Assert.True(period.MedianMilliseconds > 0);
            Assert.Equal(30, period.Percentile95Milliseconds, 6);
            Assert.Equal(10, period.StandardDeviationMilliseconds, 3);
            // Every frame after the first differs from the previous one by 20 ms.
            Assert.Equal(20, period.Jitter95Milliseconds, 6);
            Assert.Equal(0, period.JitterStandardDeviationMilliseconds, 6);
            Assert.Equal(1, period.NormalizedPeriodJitter, 2);
            Assert.Equal(200, statistics.FrameEvents);
            Assert.Equal(1, statistics.NormalizedSessionJitter, 2);
        }

        [Fact]
        public void ReadWindowAveragesSinceThePreviousRead()
        {
            var statistics = new FrameTimeStatistics();
            statistics.Record(16);
            statistics.Record(16);
            statistics.Record(32);
            var (mean, jitter, frames) = statistics.ReadWindow();
            Assert.Equal(2, frames);
            Assert.Equal(24, mean, 6);
            Assert.Equal(8, jitter, 6);
            Assert.Equal(0, statistics.ReadWindow().Frames);
        }

        [Fact]
        public void SamplerDerivesRatesAndReadsSimulatorIds()
        {
            var sampler = new ViewerStatisticsSampler();
            var simulator = new Dictionary<uint, float> { [0] = 0.98f, [1] = 44.5f, [13] = 6 };
            sampler.Sample(Inputs(0, new CircuitHealth(80, 80, 100, 1, 100, 50, 10_000, 2_000), simulator, objectAdds: 10));
            sampler.Sample(Inputs(1, new CircuitHealth(80, 80, 120, 1, 140, 60, 20_000, 3_000), simulator, objectAdds: 30));
            var values = Read(sampler);
            Assert.Equal(40, values[(ViewerStatisticsSampler.Network, "Packets in")]!.Value, 6);
            Assert.Equal(10, values[(ViewerStatisticsSampler.Network, "Packets out")]!.Value, 6);
            Assert.Equal(80, values[(ViewerStatisticsSampler.Network, "Actual in")]!.Value, 6);
            Assert.Equal(20, values[(ViewerStatisticsSampler.Render, "New objects")]!.Value, 6);
            Assert.Equal(0.98, values[(ViewerStatisticsSampler.Simulator, "Time dilation")]!.Value, 5);
            Assert.Equal(6, values[(ViewerStatisticsSampler.PhysicsDetails, "Main agents")]!.Value, 6);
            Assert.Null(values[(ViewerStatisticsSampler.Time, "Total frame time")]);
            Assert.Equal(1000 / 20.0, values[(ViewerStatisticsSampler.Basic, "FPS")]!.Value, 6);
        }

        [Fact]
        public void EveryDefinitionHasAUniqueLabelWithinItsSection()
        {
            var keys = ViewerStatisticsSampler.Definitions.Select(definition => (definition.Section, definition.Label)).ToArray();
            Assert.Equal(keys.Length, keys.Distinct().Count());
        }

        private static StatisticsInputs Inputs(double elapsed, CircuitHealth health, IReadOnlyDictionary<uint, float> simulator, long objectAdds) =>
            new(elapsed, 20, 1, null, health, 1000, 10, objectAdds, 0, 5, 1 << 20, 3, simulator);

        private static Dictionary<(string, string), double?> Read(ViewerStatisticsSampler sampler)
        {
            var result = new Dictionary<(string, string), double?>();
            for (var index = 0; index < ViewerStatisticsSampler.Definitions.Count; index++)
            {
                var definition = ViewerStatisticsSampler.Definitions[index];
                result[(definition.Section, definition.Label)] = sampler.Values[index];
            }

            return result;
        }
    }
}
