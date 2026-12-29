using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Lower frame rate caps for the 3D view on the battery and while another program is in front.</summary>
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan s_powerCheckInterval = TimeSpan.FromSeconds(10);
        private long _powerCheckedAt;

        // Nobody sees the view then; streaming, avatars and uploads still go on with the frames
        private const int MinimizedFrameRate = 5;

        public bool IsOnBattery { get; private set; }

        /// <summary>What the 3D view is held to now; <see cref="WorldMaximumFrameRate"/> is the user's choice.</summary>
        public int CurrentWorldFrameRateCap => PowerSource.FrameRateCap(
            PowerSource.FrameRateCap(
                PowerSource.FrameRateCap(WorldMaximumFrameRate, _settings.BatteryFrameRate, IsOnBattery),
                _settings.BackgroundFrameRate,
                IsInBackground),
            MinimizedFrameRate,
            IsMinimized);

        public bool IsMinimized { get; private set; }

        /// <summary>No window of the viewer is in front.</summary>
        public bool IsInBackground { get; private set; }

        internal void SetInBackground(bool inBackground)
        {
            if (IsInBackground != inBackground)
            {
                IsInBackground = inBackground;
                DiagnosticsHub.Record("foreground", "The viewer came to the front or left it.", new { inBackground, cap = CurrentWorldFrameRateCap });
                OnPropertyChanged(nameof(IsInBackground));
                OnPropertyChanged(nameof(CurrentWorldFrameRateCap));
            }
        }

        internal void SetMinimized(bool minimized)
        {
            if (IsMinimized != minimized)
            {
                IsMinimized = minimized;
                TickWorldRest();
                OnPropertyChanged(nameof(CurrentWorldFrameRateCap));
            }
        }

        private void TickPowerSource()
        {
            if (_powerCheckedAt == 0 || System.Diagnostics.Stopwatch.GetElapsedTime(_powerCheckedAt) >= s_powerCheckInterval)
            {
                _powerCheckedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                SetOnBattery(PowerSource.IsOnBattery());
            }
        }

        /// <summary>Diagnostics can pretend with it, until the next look.</summary>
        internal void SetOnBattery(bool onBattery)
        {
            if (IsOnBattery != onBattery)
            {
                IsOnBattery = onBattery;
                DiagnosticsHub.Record("power-source", "The power source changed.", new { onBattery, cap = CurrentWorldFrameRateCap });
                OnPropertyChanged(nameof(CurrentWorldFrameRateCap));
            }
        }
    }
}
