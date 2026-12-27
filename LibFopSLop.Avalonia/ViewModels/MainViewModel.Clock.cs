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

        private static readonly TimeSpan s_clockTolerance = TimeSpan.FromMinutes(2);

        /// <summary>The viewer goes by the grid's clock when this computer's is wrong (<see cref="TrueTime"/>); the user hears of it.</summary>
        private void CheckClock(TimeSpan? offset)
        {
            TickClock();
            if (offset is not { } known || known.Duration() < s_clockTolerance)
            {
                return;
            }

            DiagnosticsHub.Record("clock", "This computer's clock is wrong.", new { seconds = Math.Round(known.TotalSeconds) });
            AddSystemMessage(DescribeClock(known), Models.ChatMessageKind.System);
        }

        internal void OnClockSet()
        {
            TickClock();
            DiagnosticsHub.Record("clock", "The clock or the time zone was set.", new { zone = TimeZoneInfo.Local.Id, viewer = TrueTime.UtcNow, computer = TrueTime.ComputerUtcNow });
        }

        internal static string DescribeClock(TimeSpan offset)
        {
            var days = (int)offset.Duration().TotalDays;
            var amount = days >= 2 ? $"{days} days" : GridClock.Duration(offset.Duration());
            return $"This computer's clock is {amount} {(offset > TimeSpan.Zero ? "slow" : "fast")}, compared with Second Life's. The viewer goes by Second Life's clock, so the times it shows are right. Other programs, and the dates of files, go wrong until you set the clock.";
        }

        private void ApplyGridTimes()
        {
            GridTimes.IsEnabled = _settings.LinkGridTimes;
            Views.LinkBadges.Use24HourClock = _settings.Use24HourClock;
        }

        private void TickClock()
        {
            var now = TrueTime.Now;
            GridTime = GridClock.Describe(now, _settings.Use24HourClock);
            GridDate = $"Second Life time, {GridClock.At(now):dddd, d MMMM yyyy}. Your time: {now.ToString(_settings.Use24HourClock ? "HH:mm" : "h:mm tt")}."
                + (State == SessionState.Connected && SignedInAt != default ? $" Signed in for {GridClock.Duration(now - SignedInAt)}." : string.Empty);
        }
    }
}
