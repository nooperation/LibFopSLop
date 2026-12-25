using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    public static class PersonCardText
    {
        /// <summary>"5 years in Second Life, since 12 March 2019", or that today is the day.</summary>
        public static string Age(DateOnly since, DateOnly today)
        {
            var date = since.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
            if (since < today && IsRezDay(since, today))
            {
                var years = today.Year - since.Year;
                return $"Rez day today: {years} year{(years == 1 ? string.Empty : "s")} in Second Life, since {date}";
            }

            return since == today ? "New today in Second Life" : $"{AccountAge.Text(since, today)} in Second Life, since {date}";
        }

        /// <summary>Somebody of 29 February has it on the 28th in other years.</summary>
        public static bool IsRezDay(DateOnly since, DateOnly today) => today.Year > since.Year && since.AddYears(today.Year - since.Year) == today;

        /// <summary>On as few lines as it can be, cut at a word.</summary>
        public static string Shorten(string? text, int most)
        {
            var words = (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var whole = string.Join(' ', words);
            if (whole.Length <= most)
            {
                return whole;
            }

            var end = whole.LastIndexOf(' ', most);
            if (end < most / 2)
            {
                end = char.IsHighSurrogate(whole[most - 1]) ? most - 1 : most;
            }

            return whole[..end] + "…";
        }
    }
}
