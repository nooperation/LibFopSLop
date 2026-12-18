namespace LibFopSLop.Avalonia.Services
{
    public enum LagLevel
    {
        Normal,
        Warning,
        Critical,
    }

    /// <summary>One lag meter row: the light, its message and an optional "Possible cause" line.</summary>
    public sealed record LagMeterRow(LagLevel Level, string Text, string Cause);

    public sealed record LagMeterReading(LagMeterRow Client, LagMeterRow Network, LagMeterRow Server);

    /// <summary>Inputs the lag meter reads each refresh.</summary>
    public sealed record LagMeterInputs(
        bool AppHasFocus,
        double? ClientFrameMilliseconds,
        float DrawDistance,
        int TextureRequests,
        double PacketLossPercent,
        double? PingMilliseconds,
        IReadOnlyDictionary<uint, float>? SimStats);

    /// <summary>
    /// <c>LLFloaterLagMeter::determineClient/Network/Server</c> (llfloaterlagmeter.cpp:150-300) with the
    /// floater_lagmeter.xml thresholds and messages. One deliberate divergence: the official reads
    /// <c>server_single_process_max_time_ms</c> (20) as seconds (<c>F32Seconds</c>, :93), so its per-process server
    /// causes never trigger; here the limit is the intended 20 ms.
    /// </summary>
    public static class LagMeter
    {
        public const double ClientCriticalFps = 10;
        public const double ClientWarningFps = 15;
        public const double PacketLossCriticalPercent = 10;
        public const double PacketLossWarningPercent = 5;
        public const double PingCriticalMilliseconds = 600;
        public const double PingWarningMilliseconds = 300;
        public const double ServerCriticalFps = 20;
        public const double ServerWarningFps = 30;
        public const double ServerSingleProcessMaxMilliseconds = 20;

        // LL_SIM_STAT_* ids (llviewerstats.h:37-50).
        private const uint StatFrameMs = 4;
        private const uint StatNetMs = 5;
        private const uint StatPhysicsMs = 7;
        private const uint StatAgentMs = 8;
        private const uint StatImagesMs = 9;
        private const uint StatScriptMs = 10;

        public static LagMeterReading Evaluate(LagMeterInputs inputs)
        {
            return new LagMeterReading(Client(inputs), Network(inputs), Server(inputs));
        }

        private static LagMeterRow Client(LagMeterInputs inputs)
        {
            if (inputs.AppHasFocus == false)
            {
                return new LagMeterRow(LagLevel.Normal, "Normal, window in background", string.Empty);
            }

            var frame = inputs.ClientFrameMilliseconds ?? 0;
            LagLevel level;
            string text;
            if (frame >= 1000 / ClientCriticalFps)
            {
                (level, text) = (LagLevel.Critical, $"Client frame rate below {ClientCriticalFps:0}");
            }
            else if (frame >= 1000 / ClientWarningFps)
            {
                (level, text) = (LagLevel.Warning, $"Client frame rate between {ClientCriticalFps:0} and {ClientWarningFps:0}");
            }
            else
            {
                return new LagMeterRow(LagLevel.Normal, "Normal", string.Empty);
            }

            var cause = inputs.DrawDistance > 128
                ? "Possible cause: Draw distance set too high"
                : inputs.TextureRequests > 2
                    ? "Possible cause: Images loading"
                    : "Possible cause: Too many complex objects in scene";
            return new LagMeterRow(level, text, cause);
        }

        private static LagMeterRow Network(LagMeterInputs inputs)
        {
            var loss = inputs.PacketLossPercent;
            // No circuit yet reads like the official's missing-circuit sample of 10 s.
            var ping = inputs.PingMilliseconds ?? 10_000;
            var frame = inputs.ClientFrameMilliseconds ?? 0;
            const string lossCause = "Possible bad connection or 'Bandwidth' pref too high.";
            const string pingCause = "Possible bad connection or file-sharing app.";
            if (loss >= PacketLossCriticalPercent)
            {
                return new LagMeterRow(LagLevel.Critical, $"Connection is dropping over {PacketLossCriticalPercent:0}% of packets", lossCause);
            }

            if (ping >= PingCriticalMilliseconds)
            {
                // A low frame rate inflates ping, so the official only blames the connection when frames are fast.
                return frame < PingCriticalMilliseconds
                    ? new LagMeterRow(LagLevel.Critical, $"Connection ping time is over {PingCriticalMilliseconds:0} ms", pingCause)
                    : new LagMeterRow(LagLevel.Critical, string.Empty, string.Empty);
            }

            if (loss >= PacketLossWarningPercent)
            {
                return new LagMeterRow(LagLevel.Warning, $"Connection is dropping {PacketLossWarningPercent:0}%-{PacketLossCriticalPercent:0}% of packets", lossCause);
            }

            if (ping >= PingWarningMilliseconds)
            {
                return frame < PingWarningMilliseconds
                    ? new LagMeterRow(LagLevel.Warning, $"Connection ping time is {PingWarningMilliseconds:0}-{PingCriticalMilliseconds:0} ms", pingCause)
                    : new LagMeterRow(LagLevel.Warning, string.Empty, string.Empty);
            }

            return new LagMeterRow(LagLevel.Normal, "Normal", string.Empty);
        }

        private static LagMeterRow Server(LagMeterInputs inputs)
        {
            var stats = inputs.SimStats;
            var frame = Stat(stats, StatFrameMs);
            LagLevel level;
            string text;
            if (frame >= 1000 / ServerCriticalFps)
            {
                (level, text) = (LagLevel.Critical, $"Simulator framerate below {ServerCriticalFps:0}");
            }
            else if (frame >= 1000 / ServerWarningFps)
            {
                (level, text) = (LagLevel.Warning, $"Simulator framerate between {ServerCriticalFps:0} and {ServerWarningFps:0}");
            }
            else
            {
                return new LagMeterRow(LagLevel.Normal, "Normal", string.Empty);
            }

            var cause = Stat(stats, StatPhysicsMs) > ServerSingleProcessMaxMilliseconds ? "Possible Cause: Too many physical objects"
                : Stat(stats, StatScriptMs) > ServerSingleProcessMaxMilliseconds ? "Possible Cause: Too many scripted objects"
                : Stat(stats, StatNetMs) > ServerSingleProcessMaxMilliseconds ? "Possible Cause: Too much network traffic"
                : Stat(stats, StatAgentMs) > ServerSingleProcessMaxMilliseconds ? "Possible Cause: Too many moving people in region"
                : Stat(stats, StatImagesMs) > ServerSingleProcessMaxMilliseconds ? "Possible Cause: Too many image calculations"
                : "Possible Cause: Simulator load too heavy";
            return new LagMeterRow(level, text, cause);
        }

        private static float Stat(IReadOnlyDictionary<uint, float>? stats, uint id)
        {
            return stats is not null && stats.TryGetValue(id, out var value) ? value : 0f;
        }
    }
}
