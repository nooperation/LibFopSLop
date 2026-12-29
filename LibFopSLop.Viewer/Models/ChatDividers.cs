using System.Globalization;

namespace LibFopSLop.Avalonia.Models
{
    /// <summary>The lines between messages: where a new day begins and where the unread ones do.</summary>
    public static class ChatDividers
    {
        public const string NewMessages = "New messages";

        /// <summary>
        /// The day to name above a message, or null. The first message names its day only when that is not today, so an
        /// ordinary chat has no such line.
        /// </summary>
        public static string? Day(DateTimeOffset? previous, DateTimeOffset message, DateTimeOffset now, CultureInfo? culture = null)
        {
            var day = message.ToLocalTime().Date;
            var before = (previous ?? now).ToLocalTime().Date;
            return day == before ? null : day.ToString("D", culture ?? CultureInfo.CurrentCulture);
        }

        public static string Line(string text) => $"———  {text}  ———";
    }
}
