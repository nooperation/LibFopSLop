using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What one refresh of the Statistics window reads; counters are cumulative, the sampler derives rates.</summary>
    internal readonly record struct StatisticsInputs(
        double ElapsedSeconds,
        double MeanFrameMilliseconds,
        double MeanJitterMilliseconds,
        FrameTimeStatistics? Frames,
        CircuitHealth? Health,
        int TrianglesPerFrame,
        int Objects,
        long ObjectAdds,
        int OccludedCells,
        int Textures,
        long TextureBytes,
        int Materials,
        IReadOnlyDictionary<uint, float>? Simulator);

    /// <summary>One row of the Statistics window (an official <c>stat_bar</c> in <c>floater_stats.xml</c>).</summary>
    internal sealed record StatisticDefinition(
        string Section,
        string Label,
        string Unit,
        int Decimals,
        double BarMax,
        bool ShowHistory,
        string Description);

    /// <summary>
    /// The Statistics floater's rows (<c>floater_stats.xml</c>; simulator ids from <c>ESimStatID</c>, llviewerstats.h:35-77)
    /// and a sampler that turns cumulative counters into per-second rates. Voice rows and the LLTrace memory view are
    /// left out (no voice; our memory figures live in the Performance window and diagnostics).
    /// </summary>
    internal sealed class ViewerStatisticsSampler
    {
        public const string Basic = "Basic";
        public const string Render = "Render";
        public const string Texture = "Texture";
        public const string Network = "Network";
        public const string Simulator = "Simulator";
        public const string PhysicsDetails = "Physics details";
        public const string Pathfinding = "Pathfinding";
        public const string Time = "Time";
        public const string TimeDetails = "Time details";

        private static readonly StatisticRow[] s_rows =
        [
            Row(Basic, "FPS", "fps", 1, 60, true, "Frames drawn per second", (i, _) => i.MeanFrameMilliseconds > 0 ? 1000 / i.MeanFrameMilliseconds : null),
            Row(Basic, "Frame (mean)", "ms", 1, 0, false, "Mean frame time since the last refresh", (i, _) => i.MeanFrameMilliseconds > 0 ? i.MeanFrameMilliseconds : null),
            Row(Basic, "Frame (median)", "ms", 1, 0, false, "Median frame time of the last 5 second period", (i, _) => Period(i)?.MedianMilliseconds),
            Row(Basic, "Jitter", "ms", 1, 0, false, "Average change between successive frame times", (i, _) => i.MeanFrameMilliseconds > 0 ? i.MeanJitterMilliseconds : null),
            Row(Basic, "Normalized session jitter", "", 4, 0, false, "Total jitter divided by total time since the window opened", (i, _) => i.Frames?.NormalizedSessionJitter),
            Row(Basic, "Normalized period jitter", "", 4, 0, false, "Jitter divided by time over the last 5 seconds", (i, _) => Period(i)?.NormalizedPeriodJitter),
            Row(Basic, "Normalized frametime variation", "", 4, 0, false, "Jitter standard deviation over the mean frame time", (i, _) => Period(i)?.NormalizedFrameTimeVariation),
            Row(Basic, "Frame events/minute", "", 2, 0, false, "Frames more than 10% longer than the previous one, per minute", (i, _) => i.Frames?.FrameEventsPerMinute),
            Row(Basic, "Frame events last min.", "", 0, 0, false, "Frame events in the last full minute", (i, _) => i.Frames?.FrameEventsLastMinute),
            Row(Basic, "UDP data received", "kbps", 0, 0, true, "UDP data received from every simulator circuit", (_, r) => r.KilobitsIn),
            Row(Basic, "Packet loss", "%", 1, 0, false, "Packets lost as a share of packets received", (i, _) => i.Health?.PacketLossPercent),
            Row(Basic, "Ping sim", "ms", 0, 0, false, "Round trip to the agent's simulator", (i, _) => i.Health?.PingMilliseconds),

            Row(Render, "Jitter cumulative", "ms", 1, 0, false, "Total frame-time jitter since the window opened", (i, _) => i.Frames?.CumulativeJitterMilliseconds),
            Row(Render, "Jitter 99th percentile", "ms", 1, 0, false, "Over the last 5 seconds", (i, _) => Period(i)?.Jitter99Milliseconds),
            Row(Render, "Jitter 95th percentile", "ms", 1, 0, false, "Over the last 5 seconds", (i, _) => Period(i)?.Jitter95Milliseconds),
            Row(Render, "Frametime jitter std dev", "ms", 1, 0, false, "Over the last 5 seconds", (i, _) => Period(i)?.JitterStandardDeviationMilliseconds),
            Row(Render, "Frametime 99th percentile", "ms", 1, 0, false, "Over the last 5 seconds", (i, _) => Period(i)?.Percentile99Milliseconds),
            Row(Render, "Frametime 95th percentile", "ms", 1, 0, false, "Over the last 5 seconds", (i, _) => Period(i)?.Percentile95Milliseconds),
            Row(Render, "Frametime std dev", "ms", 1, 0, false, "Over the last 5 seconds", (i, _) => Period(i)?.StandardDeviationMilliseconds),
            Row(Render, "Frametime events", "", 0, 0, false, "Frame events since the window opened", (i, _) => i.Frames?.FrameEvents),
            Row(Render, "KTris per frame", "ktris/fr", 0, 0, false, "Thousands of opaque, avatar and flexible triangles drawn in the last frame", (i, _) => i.TrianglesPerFrame / 1000.0),
            Row(Render, "KTris per sec", "ktris/s", 0, 0, false, "Thousands of triangles drawn per second", (i, _) => i.MeanFrameMilliseconds > 0 ? i.TrianglesPerFrame / i.MeanFrameMilliseconds : null),
            Row(Render, "Total objects", "", 0, 0, false, "Objects in the scene, neighbour regions included", (i, _) => i.Objects),
            Row(Render, "New objects", "/sec", 1, 0, false, "Object rows reported as new per second", (_, r) => r.ObjectAddsPerSecond),
            Row(Render, "Objects occluded", "cells", 0, 0, false, "Static cells hidden by occlusion queries in the last frame", (i, _) => i.OccludedCells),

            Row(Texture, "Count", "", 0, 0, false, "Textures resident on the GPU", (i, _) => i.Textures),
            Row(Texture, "GL mem", "MB", 1, 0, false, "GPU texture memory", (i, _) => i.TextureBytes / (1024.0 * 1024.0)),
            Row(Texture, "Materials", "", 0, 0, false, "Distinct interned surface materials", (i, _) => i.Materials),

            Row(Network, "Packets in", "/sec", 1, 0, false, "Packets received per second on every circuit", (_, r) => r.PacketsInPerSecond),
            Row(Network, "Packets out", "/sec", 1, 0, false, "Packets sent per second on every circuit", (_, r) => r.PacketsOutPerSecond),
            Row(Network, "Actual in", "kbps", 1, 0, false, "Bytes received on every circuit", (_, r) => r.KilobitsIn),
            Row(Network, "Actual out", "kbps", 1, 0, false, "Bytes sent on every circuit", (_, r) => r.KilobitsOut),

            Sim(Simulator, "Time dilation", "", 2, 1, 0, "Simulator time scale"),
            Sim(Simulator, "Sim FPS", "fps", 1, 45, 1, "Simulator frames per second"),
            Sim(Simulator, "Physics FPS", "fps", 1, 45, 2, "Physics frames per second"),

            Sim(PhysicsDetails, "Pinned objects", "", 0, 0, 25, "Physics pinned tasks"),
            Sim(PhysicsDetails, "Low LOD objects", "", 0, 0, 26, "Physics low level-of-detail tasks"),
            Sim(PhysicsDetails, "Memory allocated", "MB", 1, 0, 30, "Physics memory"),
            Sim(PhysicsDetails, "Agent updates/sec", "", 1, 0, 3, "Agent updates per second"),
            Sim(PhysicsDetails, "Main agents", "", 0, 0, 13, "Agents in the region"),
            Sim(PhysicsDetails, "Child agents", "", 0, 0, 14, "Agents seeing the region from a neighbour"),
            Sim(PhysicsDetails, "Objects", "", 0, 0, 11, "Tasks in the region"),
            Sim(PhysicsDetails, "Active objects", "", 0, 0, 12, "Active tasks"),
            Sim(PhysicsDetails, "Active scripts", "", 0, 0, 15, "Running scripts"),
            Sim(PhysicsDetails, "Scripts run", "%", 0, 0, 35, "Share of scripts run each frame"),
            Sim(PhysicsDetails, "Script events", "eps", 0, 0, 31, "Script events per second"),

            Sim(Pathfinding, "AI step time", "ms", 1, 0, 38, "Pathfinding step time"),
            Sim(Pathfinding, "Skipped silhouette steps", "/sec", 0, 0, 39, "Skipped AI silhouette steps per second"),
            Sim(Pathfinding, "Characters updated", "%", 1, 0, 40, "Share of characters stepped"),
            Sim(Pathfinding, "Packets in", "pkt/sec", 0, 0, 17, "Simulator packets in per second"),
            Sim(Pathfinding, "Packets out", "pkt/sec", 0, 0, 18, "Simulator packets out per second"),
            Sim(Pathfinding, "Pending downloads", "", 0, 0, 19, "Pending asset downloads"),
            Sim(Pathfinding, "Pending uploads", "", 0, 0, 20, "Pending asset uploads"),
            Sim(Pathfinding, "Total unacked data", "KB", 1, 0, 24, "Unacknowledged reliable data"),

            Sim(Time, "Total frame time", "ms", 1, 0, 4, "Simulator frame time"),
            Sim(Time, "Net time", "ms", 1, 0, 5, "Network time per frame"),
            Sim(Time, "Physics time", "ms", 1, 0, 7, "Physics time per frame"),
            Sim(Time, "Simulation time", "ms", 1, 0, 6, "Other simulation time per frame"),
            Sim(Time, "Agent time", "ms", 1, 0, 8, "Agent time per frame"),
            Sim(Time, "Images time", "ms", 1, 0, 9, "Image time per frame"),
            Sim(Time, "Script time", "ms", 1, 0, 10, "Script time per frame"),
            Sim(Time, "Spare time", "ms", 1, 0, 32, "Spare time per frame"),

            Sim(TimeDetails, "Physics step", "ms", 1, 0, 27, "Physics step time"),
            Sim(TimeDetails, "Update phys shapes", "ms", 1, 0, 28, "Physics shape update time"),
            Sim(TimeDetails, "Physics other", "ms", 1, 0, 29, "Other physics time"),
            Sim(TimeDetails, "Sleep time", "ms", 1, 0, 33, "Simulator sleep time"),
            Sim(TimeDetails, "Pump IO", "ms", 1, 0, 34, "IO pump time"),
        ];

        private readonly double?[] _values = new double?[s_rows.Length];
        private const int RateHistory = 5;
        private readonly CounterSample[] _history = new CounterSample[RateHistory];
        private int _historyNext;
        private int _historyCount;
        private double _clock;

        public static IReadOnlyList<StatisticDefinition> Definitions { get; } = Array.ConvertAll(s_rows, row => row.Definition);

        /// <summary>Values from the last <see cref="Sample"/>, aligned with <see cref="Definitions"/>; null means no data.</summary>
        public IReadOnlyList<double?> Values => _values;

        public void Sample(in StatisticsInputs inputs)
        {
            var rates = ReadRates(inputs);
            for (var index = 0; index < s_rows.Length; index++)
            {
                var row = s_rows[index];
                _values[index] = row.Read is { } read
                    ? read(inputs, rates)
                    : inputs.Simulator is { } simulator && simulator.TryGetValue(row.SimulatorId, out var value) ? value : null;
            }
        }

        private Rates ReadRates(in StatisticsInputs inputs)
        {
            // Rates span the last ~2 s of refreshes (the official bars average a period too); a single 0.5 s tick of a
            // 4 Hz counter snapshot would read 0 or one packet's worth.
            _clock += Math.Max(0, inputs.ElapsedSeconds);
            var health = inputs.Health;
            var current = new CounterSample(_clock, inputs.ObjectAdds, health?.TotalPacketsIn ?? -1, health?.TotalPacketsOut ?? -1,
                health?.TotalBytesIn ?? -1, health?.TotalBytesOut ?? -1);
            var oldest = _historyCount == 0 ? current : _history[(_historyNext - _historyCount + RateHistory) % RateHistory];
            _history[_historyNext] = current;
            _historyNext = (_historyNext + 1) % RateHistory;
            _historyCount = Math.Min(_historyCount + 1, RateHistory);
            var seconds = current.Time - oldest.Time;
            if (seconds <= 0)
            {
                return default;
            }

            return new Rates(
                PerSecond(current.PacketsIn, oldest.PacketsIn),
                PerSecond(current.PacketsOut, oldest.PacketsOut),
                PerSecond(current.BytesIn, oldest.BytesIn) * 8 / 1000.0,
                PerSecond(current.BytesOut, oldest.BytesOut) * 8 / 1000.0,
                PerSecond(current.ObjectAdds, oldest.ObjectAdds));

            double? PerSecond(long now, long then) => now < 0 || then < 0 ? null : Math.Max(0, now - then) / seconds;
        }

        private static FrameTimePeriod? Period(in StatisticsInputs inputs) =>
            inputs.Frames is { Period.MedianMilliseconds: > 0 } frames ? frames.Period : null;

        private static StatisticRow Row(string section, string label, string unit, int decimals, double barMax, bool history, string description,
            Func<StatisticsInputs, Rates, double?> read) =>
            new(new StatisticDefinition(section, label, unit, decimals, barMax, history, description), read, 0);

        /// <summary>A simulator row reads its <c>ESimStatID</c> from the last SimStats message.</summary>
        private static StatisticRow Sim(string section, string label, string unit, int decimals, double barMax, uint id, string description) =>
            new(new StatisticDefinition(section, label, unit, decimals, barMax, section == Simulator, description), null, id);

        private sealed record StatisticRow(StatisticDefinition Definition, Func<StatisticsInputs, Rates, double?>? Read, uint SimulatorId);

        private readonly record struct CounterSample(double Time, long ObjectAdds, long PacketsIn, long PacketsOut, long BytesIn, long BytesOut);

        internal readonly record struct Rates(double? PacketsInPerSecond, double? PacketsOutPerSecond, double? KilobitsIn, double? KilobitsOut, double? ObjectAddsPerSecond);
    }
}
