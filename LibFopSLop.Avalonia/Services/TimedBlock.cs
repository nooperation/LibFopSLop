namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A block of a person that ends by itself. The grid knows only lasting ones, so the viewer takes it away.</summary>
    public sealed record TimedBlock(Guid AccountId, Guid AgentId, string Name, DateTimeOffset Until)
    {
        public static string Describe(TimeSpan time)
        {
            return time.TotalDays >= 7 ? "a week" : time.TotalDays >= 1 ? "a day" : "an hour";
        }

        /// <summary>When it ends, with the date unless that is today.</summary>
        public static string UntilText(DateTimeOffset until, DateTimeOffset now)
        {
            var (end, today) = (until.ToLocalTime(), now.ToLocalTime());
            return end.Date == today.Date ? $"{end:t}" : $"{end:g}";
        }
    }
}
