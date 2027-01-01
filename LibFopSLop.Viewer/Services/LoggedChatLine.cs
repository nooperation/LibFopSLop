namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// A line of the chat log taken apart again, for a screen that shows who said what and not the line as it was written
    /// (<see cref="Models.ChatMessage.Create"/>: time in brackets, name, " whispers" or " shouts", a colon, the words).
    /// </summary>
    public readonly record struct LoggedChatLine(string Sender, string Text, bool IsFromObject, string Manner)
    {
        private const int LongestTime = 24;
        private const int LongestSender = 100;
        private const int MostWordsOfABareName = 4;
        private const int LongestBareName = 40;

        private static readonly string[] s_manners = [" whispers", " shouts"];
        private static readonly string[] s_viewerNames = ["System", "Error", "Notice"];

        /// <summary>
        /// False for what nobody said: an emote, a line of the viewer itself, or one that cannot be told apart safely. Those
        /// are shown as they were written.
        /// </summary>
        public static bool TryRead(string line, out LoggedChatLine read)
        {
            read = default;
            if (string.IsNullOrEmpty(line) || line.Contains('\n'))
            {
                return false;
            }

            var rest = line.AsSpan();
            if (rest[0] == '[')
            {
                // The time the line was shown with; the log has the real one
                var end = rest.IndexOf("] ");
                if (end < 0 || end > LongestTime || rest[1..end].Contains(':') == false)
                {
                    return false;
                }

                rest = rest[(end + 2)..];
            }

            var colon = rest.IndexOf(": ");
            if (colon <= 0 || colon > LongestSender || colon + 2 >= rest.Length)
            {
                return false;
            }

            var sender = rest[..colon];
            var manner = string.Empty;
            foreach (var candidate in s_manners)
            {
                if (sender.EndsWith(candidate))
                {
                    manner = candidate.Trim();
                    sender = sender[..^candidate.Length];
                    break;
                }
            }

            var isFromObject = false;
            foreach (var mark in (ReadOnlySpan<string>)[" (object)", " (object alert)"])
            {
                if (sender.EndsWith(mark))
                {
                    isFromObject = true;
                    sender = sender[..^mark.Length];
                    break;
                }
            }

            sender = sender.Trim();
            if (sender.Length == 0 || IsViewerName(sender))
            {
                return false;
            }

            // "Alex (alex.resident)" is a name for certain. Without the brackets a short one is taken for a name: an emote
            // such as "Alex leans over and says: hello" is longer. Words after the brackets are an emote of any length.
            var isBare = isFromObject == false && sender[^1] != ')';
            if (isBare && (sender.Length > LongestBareName || sender.Count(' ') >= MostWordsOfABareName || sender.Contains(") ", StringComparison.Ordinal)))
            {
                return false;
            }

            read = new LoggedChatLine(sender.ToString(), rest[(colon + 2)..].ToString(), isFromObject, manner);
            return true;
        }

        /// <summary>A line such as "System: …", which nobody said.</summary>
        internal static bool IsFromViewer(string text) => text.IndexOf(": ", StringComparison.Ordinal) is > 0 and var colon && IsViewerName(text.AsSpan(0, colon));

        /// <summary>How far into the line the words begin.</summary>
        public int TextStart(string line) => line.Length - Text.Length;

        private static bool IsViewerName(ReadOnlySpan<char> sender)
        {
            foreach (var name in s_viewerNames)
            {
                if (sender.SequenceEqual(name))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
