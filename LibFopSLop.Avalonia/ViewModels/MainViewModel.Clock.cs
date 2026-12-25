using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The time in Second Life, in the status bar.</summary>
    public sealed partial class MainViewModel
    {
        private string _gridTime = string.Empty;
        private string _gridDate = string.Empty;

        public string GridTime { get => _gridTime; private set => SetProperty(ref _gridTime, value); }

        /// <summary>The date there and the time here.</summary>
        public string GridDate { get => _gridDate; private set => SetProperty(ref _gridDate, value); }

        private void TickClock()
        {
            var now = DateTimeOffset.Now;
            GridTime = GridClock.Describe(now, _settings.Use24HourClock);
            GridDate = $"Second Life time, {GridClock.At(now):dddd, d MMMM yyyy}. Your time: {now.ToString(_settings.Use24HourClock ? "HH:mm" : "h:mm tt")}."
                + (State == SessionState.Connected && SignedInAt != default ? $" Signed in for {GridClock.Duration(now - SignedInAt)}." : string.Empty);
        }
    }
}
