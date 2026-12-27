using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>The warning at four fifths of the data the user allows for a month, and at all of it.</summary>
    public static class DataLimit
    {
        public const long Gigabyte = 1_000_000_000;
        private const int Early = 80;
        private const int Full = 100;

        /// <summary>The <see cref="Step"/> of a limit that is reached.</summary>
        public const int UsedUp = Full;

        /// <summary>0, 80 or 100: how much of the limit is used.</summary>
        public static int Step(long used, int limitGigabytes)
        {
            if (limitGigabytes <= 0)
            {
                return 0;
            }

            var share = used * 100.0 / (limitGigabytes * (double)Gigabyte);
            return share >= Full ? Full : share >= Early ? Early : 0;
        }

        /// <summary>What to say now, or null. <paramref name="warned"/> is what was said last, such as "2026-12 10 80", and is changed.</summary>
        public static string? Warn(long used, int limitGigabytes, DateOnly today, ref string warned)
        {
            var step = Step(used, limitGigabytes);
            if (step == 0)
            {
                return null;
            }

            var month = string.Create(CultureInfo.InvariantCulture, $"{today:yyyy-MM} {limitGigabytes}");
            if (warned == $"{month} {Full}" || warned == $"{month} {step}")
            {
                return null;
            }

            warned = $"{month} {step}";
            return step == Full
                ? $"You have used the {limitGigabytes} GB of data you allow for this month ({DataAmount.Format(used)}). The viewer goes on; Preferences > Network can save data, and lite mode in the View menu needs less."
                : $"You have used {DataAmount.Format(used)} of the {limitGigabytes} GB of data you allow for this month.";
        }
    }
}
