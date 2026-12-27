using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Second Life time, which is the time in California (llstatusbar.cpp:300-320 and panel_status_bar.xml).</summary>
    public static class GridClock
    {
        private static readonly TimeZoneInfo? s_pacific = FindPacific();

        public static DateTimeOffset At(DateTimeOffset time)
        {
            return s_pacific is null ? time.ToOffset(TimeSpan.FromHours(-8)) : TimeZoneInfo.ConvertTime(time, s_pacific);
        }

        /// <summary>The local time of a wall clock time in Second Life. An hour the clock skipped in spring counts as the one after.</summary>
        public static DateTime ToLocal(DateTime gridTime)
        {
            var time = DateTime.SpecifyKind(gridTime, DateTimeKind.Unspecified);
            if (s_pacific is null)
            {
                return new DateTimeOffset(time, TimeSpan.FromHours(-8)).LocalDateTime;
            }

            if (s_pacific.IsInvalidTime(time))
            {
                time = time.AddHours(1);
            }

            return TimeZoneInfo.ConvertTimeToUtc(time, s_pacific).ToLocalTime();
        }

        /// <summary>"8:05 AM PST" or "08:05 PST".</summary>
        public static string Describe(DateTimeOffset time, bool use24Hours)
        {
            var grid = At(time);
            var zone = s_pacific?.IsDaylightSavingTime(grid) == true ? "PDT" : "PST";
            return $"{grid.ToString(use24Hours ? "HH:mm" : "h:mm tt", CultureInfo.InvariantCulture)} {zone}";
        }

        /// <summary>"3 min" or "2 h 5 min".</summary>
        public static string Duration(TimeSpan time)
        {
            var minutes = Math.Max(0, (int)time.TotalMinutes);
            return minutes < 60 ? $"{minutes} min" : $"{minutes / 60} h {minutes % 60} min";
        }

        private static TimeZoneInfo? FindPacific()
        {
            foreach (var id in new[] { "America/Los_Angeles", "Pacific Standard Time" })
            {
                if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone))
                {
                    return zone;
                }
            }

            return null;
        }
    }
}
