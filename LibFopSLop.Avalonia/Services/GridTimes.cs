using System.Globalization;
using System.Text.RegularExpressions;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// A time in Second Life time that somebody wrote ("Saturday 8-10pm SLT"), drawn as a link that tells the reader's own time.
    /// It has no address: nothing about it leaves the viewer.
    /// </summary>
    public sealed record GridTimeMatch(int Start, int Length, string Label, DateTimeOffset From, DateTimeOffset? Until, int DayShift, bool IsDayKnown, string Line)
        : SlUrlMatch(Start, Length, SlUrlKind.NoLink, string.Empty, Label, string.Empty, string.Empty, string.Empty, Guid.Empty, SlUrlUnderline.OnHover, IsLink: true, SlUrlLabelLookup.None)
    {
        /// <summary>"Tomorrow 05:00 to 07:00 your time, in 9 hours".</summary>
        public string Describe(DateTimeOffset now, bool use24Hours)
        {
            var clock = Clock(From, use24Hours) + (Until is { } until ? $" to {Clock(until, use24Hours)}" : string.Empty) + " your time";
            if (IsDayKnown == false)
            {
                return DayShift switch
                {
                    > 0 => $"{clock}, on the day after",
                    < 0 => $"{clock}, on the day before",
                    _ => clock,
                };
            }

            var days = (From.ToLocalTime().Date - now.ToLocalTime().Date).Days;
            var day = days switch
            {
                0 => "Today",
                1 => "Tomorrow",
                -1 => "Yesterday",
                _ => From.ToLocalTime().ToString("dddd, d MMMM", CultureInfo.InvariantCulture),
            };
            var distance = From - now;
            var when = distance > TimeSpan.Zero ? $"in {Span(distance)}"
                : Until is { } end && end > now ? $"began {Span(-distance)} ago"
                : $"{Span(-distance)} ago";
            return $"{day} {clock}, {when}";
        }

        /// <summary>The same for the clipboard, without the part that is only true now.</summary>
        public string OwnTime(bool use24Hours)
        {
            var day = IsDayKnown ? $"{From.ToLocalTime().ToString("dddd, d MMMM", CultureInfo.InvariantCulture)}, " : string.Empty;
            return day + Clock(From, use24Hours) + (Until is { } until ? $" to {Clock(until, use24Hours)}" : string.Empty);
        }

        private static string Clock(DateTimeOffset time, bool use24Hours) => time.ToLocalTime().ToString(use24Hours ? "HH:mm" : "h:mm tt", CultureInfo.InvariantCulture);

        private static string Span(TimeSpan time) => time.TotalDays >= 2 ? $"{Math.Round(time.TotalDays)} days" : TimerReminder.LengthText(time);
    }

    /// <summary>Finds times in Second Life time in what people write.</summary>
    public static partial class GridTimes
    {
        private const int MostTimes = 20;
        private const int LongestText = 8192;

        // "It began at 8pm SLT" is about today, also a while after eight
        private static readonly TimeSpan s_mayBePast = TimeSpan.FromHours(2);

        /// <summary>The user's choice; off, the times are plain text.</summary>
        public static bool IsEnabled { get; set; } = true;

        /// <summary>The links of a text with the times among them.</summary>
        /// <param name="links">What the link finder found, in order.</param>
        /// <param name="text">The text both are in.</param>
        /// <param name="written">When it was written, which decides the day a time is on; null when that is not known.</param>
        public static IReadOnlyList<SlUrlMatch> AddTo(IReadOnlyList<SlUrlMatch> links, string text, DateTimeOffset? written)
        {
            if (IsEnabled == false)
            {
                return links;
            }

            var times = FindAll(text, written);
            if (times.Count == 0)
            {
                return links;
            }

            // An address that has a time in it stays whole
            return [.. links
                .Concat(times.Where(time => links.All(link => link.End <= time.Start || link.Start >= time.End)))
                .OrderBy(static match => match.Start)];
        }

        public static IReadOnlyList<GridTimeMatch> FindAll(string text, DateTimeOffset? written)
        {
            var result = new List<GridTimeMatch>();
            if (text.Length is < 5 or > LongestText)
            {
                return result;
            }

            foreach (Match match in TimePattern().Matches(text))
            {
                if (result.Count == MostTimes)
                {
                    break;
                }

                if (ReadClock(match) is { } clock)
                {
                    result.Add(Create(text, match, clock.From, clock.Until, written));
                }
            }

            return result;
        }

        private static GridTimeMatch Create(string text, Match match, TimeSpan from, TimeSpan? until, DateTimeOffset? written)
        {
            var lineStart = text.LastIndexOf('\n', match.Index) + 1;
            var lineEnd = text.IndexOf('\n', match.Index + match.Length);
            var line = text[lineStart..(lineEnd < 0 ? text.Length : lineEnd)].Trim();
            var gridNow = GridClock.At(written ?? TrueTime.UtcNow).DateTime;
            var day = ReadDay(line, gridNow, from, written is not null);
            if (day.Kind == DayKind.None)
            {
                day = ReadDay(text, gridNow, from, written is not null);
            }

            var isKnown = day.Kind == DayKind.Known || (day.Kind == DayKind.None && written is not null);
            var date = day.Kind == DayKind.Known ? day.Date : NextDay(gridNow, from);
            if (day.Kind == DayKind.Known && match.Groups["h1"].Success == false && match.Groups["w"].Value.StartsWith("m", StringComparison.OrdinalIgnoreCase))
            {
                // "Saturday at midnight" is when Saturday ends
                date = date.AddDays(1);
            }

            var start = Local(date + from);
            DateTimeOffset? end = until is { } last ? Local(date + last + (last <= from ? TimeSpan.FromDays(1) : TimeSpan.Zero)) : null;
            var shift = (start.LocalDateTime.Date - date).Days;
            return new GridTimeMatch(match.Index, match.Length, match.Value, start, end, shift, isKnown, line);

            static DateTimeOffset Local(DateTime gridTime) => new(GridClock.ToLocal(gridTime));
        }

        private static DateTime NextDay(DateTime gridNow, TimeSpan clock)
        {
            return gridNow.Date + clock < gridNow - s_mayBePast ? gridNow.Date.AddDays(1) : gridNow.Date;
        }

        private static (TimeSpan From, TimeSpan? Until)? ReadClock(Match match)
        {
            if (match.Groups["w"] is { Success: true } word)
            {
                TimeSpan named = word.Value.StartsWith("n", StringComparison.OrdinalIgnoreCase) ? TimeSpan.FromHours(12) : TimeSpan.Zero;
                return match.Groups["h1"].Success == false ? (named, null)
                    : Read("1", Half("1") ?? 'p') is { } before ? (before, named)
                    : null;
            }

            var (firstHalf, lastHalf) = (Half("1"), Half("2"));
            if (match.Groups["h1"].Success == false)
            {
                // "8 SLT" could be either; "20 SLT" and "8:00 SLT" are the 24 hour clock
                return (lastHalf is not null || match.Groups["m2"].Success || Number("h2") > 12) && Read("2", lastHalf) is { } only ? (only, null) : null;
            }

            if (firstHalf is null && lastHalf is null && match.Groups["m1"].Success == false && match.Groups["m2"].Success == false && Number("h2") <= 12)
            {
                return null;
            }

            if (Read("1", firstHalf ?? lastHalf) is not { } from || Read("2", lastHalf ?? firstHalf) is not { } until)
            {
                return null;
            }

            // "11-1pm" begins before noon, "10pm-2 SLT" ends after midnight
            if (firstHalf is null && lastHalf is not null && from >= until)
            {
                from = Other(from);
            }
            else if (lastHalf is null && firstHalf is not null && until <= from)
            {
                until = Other(until);
            }

            return (from, until);

            char? Half(string which) => match.Groups["a" + which] is { Success: true } half ? char.ToLowerInvariant(half.Value[0]) : null;

            int Number(string group) => int.Parse(match.Groups[group].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);

            TimeSpan? Read(string which, char? half)
            {
                var hour = Number("h" + which);
                var minute = match.Groups["m" + which].Success ? Number("m" + which) : 0;
                if (half is null)
                {
                    return hour < 24 ? new TimeSpan(hour, minute, 0) : null;
                }

                return hour is >= 1 and <= 12 ? new TimeSpan((hour % 12) + (half == 'p' ? 12 : 0), minute, 0) : null;
            }

            static TimeSpan Other(TimeSpan time) => time.Hours < 12 ? time + TimeSpan.FromHours(12) : time - TimeSpan.FromHours(12);
        }

        private enum DayKind
        {
            /// <summary>The text says nothing about the day.</summary>
            None,
            Known,

            /// <summary>It names several days, or one that depends on when it was written or how dates are read.</summary>
            Unclear,
        }

        private static (DayKind Kind, DateTime Date) ReadDay(string text, DateTime gridNow, TimeSpan clock, bool isWrittenKnown)
        {
            var dates = new HashSet<DateTime>();
            foreach (Match match in DatePattern().Matches(text))
            {
                var month = "janfebmaraprmayjunjulaugsepoctnovdec".IndexOf(match.Groups["month"].Value[..3], StringComparison.OrdinalIgnoreCase) / 3;
                var day = int.Parse(match.Groups["day"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);
                if (day < 1 || day > DateTime.DaysInMonth(2024, month + 1))
                {
                    continue;
                }

                // The year is the one that puts it nearest
                var years = Enumerable.Range(gridNow.Year - 1, 3).Where(year => day <= DateTime.DaysInMonth(year, month + 1)).ToArray();
                if (years.Length > 0)
                {
                    dates.Add(years.Select(year => new DateTime(year, month + 1, day)).MinBy(date => Math.Abs((date - gridNow).TotalDays)));
                }
            }

            if (dates.Count > 0)
            {
                return dates.Count == 1 ? (DayKind.Known, dates.First()) : (DayKind.Unclear, default);
            }

            if (NumberDatePattern().IsMatch(text))
            {
                return (DayKind.Unclear, default);
            }

            foreach (Match match in DayPattern().Matches(text))
            {
                var name = match.Value;
                if (name.StartsWith("tod", StringComparison.OrdinalIgnoreCase) || name.StartsWith("ton", StringComparison.OrdinalIgnoreCase))
                {
                    dates.Add(gridNow.Date);
                    continue;
                }

                if (name.StartsWith("tom", StringComparison.OrdinalIgnoreCase))
                {
                    dates.Add(gridNow.Date.AddDays(1));
                    continue;
                }

                var weekday = "sunmontuewedthufrisat".IndexOf(name[..3], StringComparison.OrdinalIgnoreCase) / 3;
                var ahead = (weekday - (int)gridNow.DayOfWeek + 7) % 7;
                dates.Add(ahead == 0 && gridNow.Date + clock < gridNow - s_mayBePast ? gridNow.Date.AddDays(7) : gridNow.Date.AddDays(ahead));
            }

            return dates.Count switch
            {
                0 => (DayKind.None, default),
                1 when isWrittenKnown => (DayKind.Known, dates.First()),
                _ => (DayKind.Unclear, default),
            };
        }

        // 8pm SLT, 8:30 PM PDT, 20:00 slt, 2-4pm SLT, 10 pm to 2 am SLT, noon SLT
        [GeneratedRegex(
            @"(?<![\w:.,/$]|\d-)(?:(?<h1>\d{1,2})(?:[:.](?<m1>[0-5]\d))?\s{0,2}(?<a1>[ap](?:\.m\.|m\b))?\s{0,2}(?:-|–|—|to\b|until\b|till\b)\s{0,2})?(?:(?<h2>\d{1,2})(?:[:.](?<m2>[0-5]\d))?\s{0,2}(?<a2>[ap](?:\.m\.|m(?![a-z])))?|(?<w>noon|midnight))\s{0,2}(?:SLT|PDT|PST|PT)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex TimePattern();

        [GeneratedRegex(
            @"\b(?:(?<month>jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sept?(?:ember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)\.?\s{0,2}(?<day>\d{1,2})(?:st|nd|rd|th)?(?![\d:]|\s{0,2}[ap]\.?m)|(?<day>\d{1,2})(?:st|nd|rd|th)?\.?\s{0,2}(?:of\s)?(?<month>jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sept?(?:ember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?))\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex DatePattern();

        [GeneratedRegex(@"(?<!\d)\d{1,4}[/-]\d{1,2}(?:[/-]\d{1,4})(?!\d)|(?<!\d)\d{1,2}/\d{1,2}(?!\d)", RegexOptions.CultureInvariant)]
        private static partial Regex NumberDatePattern();

        [GeneratedRegex(@"\b(?:mon|tues|wednes|thurs|fri|satur|sun)days?\b|\btomorrow\b|\btoday\b|\btonight\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex DayPattern();
    }
}
