namespace LibFopSLop.Avalonia.Models
{
    /// <summary>
    /// "/me waves" is said as "Alex waves" (<c>llchathistory.cpp:1390</c>, <c>llviewermessage.cpp:2469</c>). Only a small
    /// "/me" followed by a space or an apostrophe counts.
    /// </summary>
    public static class Emote
    {
        public static bool Is(string text) =>
            text.StartsWith("/me ", StringComparison.Ordinal) || text.StartsWith("/me'", StringComparison.Ordinal);

        /// <summary>What follows the name, with its space or apostrophe; any other text as it is.</summary>
        public static string Body(string text) => Is(text) ? text[3..] : text;

        /// <summary>The line with the name in place of "/me"; any other text as it is.</summary>
        public static string WithName(string name, string text) => Is(text) ? name + text[3..] : text;
    }
}
