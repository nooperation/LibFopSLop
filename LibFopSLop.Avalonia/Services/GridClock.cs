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
