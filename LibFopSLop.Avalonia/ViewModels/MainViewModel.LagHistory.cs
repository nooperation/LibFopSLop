using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>LL_SIM_STAT_FPS (llviewerstats.h:39).</summary>
        private const uint RegionFramesStat = 1;

        public LagHistory LagHistory { get; } = new();

        /// <param name="frames">All frames the World view has drawn, or null while it is not shown.</param>
        internal void TakeLagSample(long? frames)
        {
            if (IsConnected == false || _session.Client is not { } client)
            {
                return;
            }

            try
            {
                var health = client.Diagnostics.GetCircuitHealth();
                LagHistory.Add(
                    DateTimeOffset.UtcNow,
                    frames,
                    health.PingMilliseconds,
                    health.PacketsIn,
                    health.PacketsLost,
                    _lastSimStats is { } stats && stats.TryGetValue(RegionFramesStat, out var regionFrames) ? regionFrames : null,
                    RegionName);
            }
            catch (InvalidOperationException)
            {
                // Between two regions there is no circuit to ask
            }
        }
    }
}
