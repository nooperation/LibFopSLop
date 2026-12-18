using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Lag meter support (LG1): the inputs <see cref="LagMeter"/> reads, gathered without allocation-heavy scans.</summary>
    public sealed partial class MainViewModel
    {
        private IReadOnlyDictionary<uint, float>? _lastSimStats;

        public event EventHandler? LagMeterRequested;

        public void RequestLagMeter()
        {
            LagMeterRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Reads the current lag meter state; <paramref name="clientFrameMilliseconds"/> comes from the viewport.</summary>
        public LagMeterReading ReadLagMeter(bool appHasFocus, double? clientFrameMilliseconds)
        {
            double loss = 0;
            double? ping = null;
            if (_session.Client is { } client)
            {
                try
                {
                    var health = client.Diagnostics.GetCircuitHealth();
                    loss = health.PacketLossPercent;
                    ping = health.PingMilliseconds;
                }
                catch (InvalidOperationException)
                {
                }
            }

            return LagMeter.Evaluate(new LagMeterInputs(
                appHasFocus,
                clientFrameMilliseconds,
                EffectiveWorldDrawDistance,
                _worldTextureAssets.ActiveDownloads + _worldTextureAssets.QueuedDownloads,
                loss,
                ping,
                _lastSimStats));
        }
    }
}
