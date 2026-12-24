using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The text of the link badges (<see cref="LinkBadges"/> draws them). Uses no controls, so any thread may.</summary>
    public static class LinkMarks
    {
        // Word joiners around the marks: invisible, and they let copied text drop the badge without touching a "✓" in chat.
        internal const string Edge = "\u2060";
        private const string OfficialMark = Edge + "\u00A0\u2713\u00A0SL\u00A0" + Edge;
        private const string WarningMark = Edge + "\u00A0\u26A0\u00A0" + Edge;

        /// <summary>The badge text for a link, or empty. A warning wins: an official address can still be misused.</summary>
        public static string For(LinkSafetyReport report)
        {
            if (report.HasWarning == true)
            {
                return WarningMark;
            }

            return report.IsOfficial == true ? OfficialMark : string.Empty;
        }

        /// <summary>Text without the badges drawn into it, for the clipboard.</summary>
        public static string Remove(string text)
        {
            return text.Replace(OfficialMark + " ", string.Empty, StringComparison.Ordinal)
                .Replace(WarningMark + " ", string.Empty, StringComparison.Ordinal)
                .Replace(OfficialMark, string.Empty, StringComparison.Ordinal)
                .Replace(WarningMark, string.Empty, StringComparison.Ordinal);
        }
    }
}
