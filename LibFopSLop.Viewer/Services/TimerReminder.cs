using System.Globalization;
using System.Text.RegularExpressions;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Something the user wants to be told at a time, set with /timer.</summary>
    public sealed partial record TimerReminder(DateTimeOffset Due, string Text)
    {
        public const int MostReminders = 20;
        public const int LongestText = 200;
        public const string Usage = "Usage: /timer 10 tea (minutes), /timer 1h30, /timer 45s or /timer 21:30 (the clock of this computer), each with or without a text. /timer alone lists them, /timer stop 1 takes the first away and /timer stop all of them.";
        private static readonly TimeSpan s_longest = TimeSpan.FromDays(7);

        /// <summary>Null when the first word is no time.</summary>
        public static TimerReminder? Parse(string argument, DateTimeOffset now)
        {
            var space = argument.IndexOf(' ');
            var time = space < 0 ? argument : argument[..space];
            var text = space < 0 ? string.Empty : argument[(space + 1)..].Trim();
            if (ParseTime(time, now) is not { } due)
            {
                return null;
            }

            return new TimerReminder(due, text.Length > LongestText ? text[..LongestText] : text);
        }

        /// <summary>When it is due, with how long that is.</summary>
        public string Describe(DateTimeOffset now)
        {
            var text = Text.Length == 0 ? string.Empty : $": {Text}";
            return $"{TimedBlock.UntilText(Due, now)}, in {LengthText(Due - now)}{text}";
        }

        internal static string LengthText(TimeSpan time)
        {
            var seconds = Math.Max(0, (long)Math.Round(time.TotalSeconds));
            if (seconds < 60)
            {
                return seconds == 1 ? "1 second" : $"{seconds} seconds";
            }

            var minutes = (seconds + 30) / 60;
            var (hours, rest) = (minutes / 60, minutes % 60);
            var parts = new List<string>();
            if (hours > 0)
            {
                parts.Add(hours == 1 ? "1 hour" : $"{hours:N0} hours");
            }

            if (rest > 0)
            {
                parts.Add(rest == 1 ? "1 minute" : $"{rest} minutes");
            }

            return string.Join(" ", parts);
        }

        private static DateTimeOffset? ParseTime(string text, DateTimeOffset now)
        {
            if (TimeOnly.TryParseExact(text, ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var clock))
            {
                var today = now.LocalDateTime.Date + clock.ToTimeSpan();
                return new DateTimeOffset(today > now.LocalDateTime ? today : today.AddDays(1));
            }

            if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes))
            {
                return After(minutes * 60d);
            }

            if (LengthPattern().Match(text) is not { Success: true } match || text.Length == 0)
            {
                return null;
            }

            return After((Number(match, "h") * 3600) + (Number(match, "m") * 60) + Number(match, "s"));

            DateTimeOffset? After(double seconds) => seconds > 0 && seconds <= s_longest.TotalSeconds ? now.AddSeconds(seconds) : null;
        }

        private static double Number(Match match, string group) =>
            match.Groups[group] is { Success: true } found && double.TryParse(found.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;

        // 1h, 1h30, 1h30m, 90m, 5m30s, 45s
        [GeneratedRegex(@"^(?:(?<h>\d{1,6})h)?(?:(?<m>\d{1,6})(?:m|$))?(?:(?<s>\d{1,6})s)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex LengthPattern();
    }
}
