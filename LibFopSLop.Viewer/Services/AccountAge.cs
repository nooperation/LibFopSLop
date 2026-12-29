using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>How long a resident has been in Second Life, from the "member since" date of the profile.</summary>
    public static class AccountAge
    {
        /// <summary>Second Life opened to the public in 2003; the first accounts of its makers are a little older.</summary>
        private static readonly DateOnly s_earliest = new(2001, 1, 1);

        public static DateOnly? Since(string? memberSince, bool? hidden)
        {
            if (hidden == true
                || DateTimeOffset.TryParse(memberSince, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) == false)
            {
                return null;
            }

            var day = DateOnly.FromDateTime(parsed.UtcDateTime);
            return day < s_earliest ? null : day;
        }

        public static int Days(DateOnly since, DateOnly today) => Math.Max(0, today.DayNumber - since.DayNumber);

        /// <summary>Whole days in the first two months, then whole months up to two years, then whole years.</summary>
        public static string Text(DateOnly since, DateOnly today)
        {
            var days = Days(since, today);
            if (days < 60)
            {
                return Count(days, "day");
            }

            var months = ((today.Year - since.Year) * 12) + today.Month - since.Month - (today.Day < since.Day ? 1 : 0);
            return months < 24 ? Count(months, "month") : Count(months / 12, "year");
        }

        private static string Count(int number, string unit) => number == 1 ? $"1 {unit}" : $"{number} {unit}s";
    }
}
