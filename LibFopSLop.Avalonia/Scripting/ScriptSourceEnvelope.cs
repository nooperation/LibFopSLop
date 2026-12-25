using System.Globalization;
using System.Text.RegularExpressions;

namespace LibFopSLop.Avalonia.Scripting
{
    /// <summary>
    /// A preprocessed script as it is stored: the text its author wrote in a comment at the top, then what the compiler
    /// gets. The layout is the one other viewers with a preprocessor read and write, so a script opens in either.
    /// </summary>
    public static partial class ScriptSourceEnvelope
    {
        private const string Start = "//start_unprocessed_text\n/*";
        private const string End = "*/\n//end_unprocessed_text";

        /// <summary>Puts source and result together; <paramref name="firstLine"/> is the line the result starts at.</summary>
        public static string Wrap(string source, string output, bool isMono, DateTimeOffset now, out int firstLine)
        {
            // A bar between the characters keeps comments in the source from ending the one around it
            var head = Start + CommentMark().Replace(source, "$1|") + End
                + "\n//nfo_preprocessor_version 0\n//program_version LibFopSLop\n//last_compiled "
                + now.UtcDateTime.ToString("MM/dd/yyyy HH:mm:ss", CultureInfo.InvariantCulture)
                + (isMono ? "\n//mono\n" : "\n//lsl2\n") + "\n\n";
            firstLine = head.AsSpan().Count('\n');
            return head + output;
        }

        /// <summary>The text the author wrote. A script without the comment is its own source.</summary>
        public static (string Source, bool WasWrapped) Unwrap(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            var body = text.Contains('\r') ? text.Replace("\r\n", "\n", StringComparison.Ordinal) : text;
            if (body.StartsWith(Start, StringComparison.Ordinal) == false)
            {
                return (text, false);
            }

            var end = body.IndexOf(End, Start.Length, StringComparison.Ordinal);
            return end < 0 ? (text, false) : (GuardedMark().Replace(body[Start.Length..end], "$1"), true);
        }

        [GeneratedRegex(@"([/*])(?=[/*|])")]
        private static partial Regex CommentMark();

        [GeneratedRegex(@"([/*])\|")]
        private static partial Regex GuardedMark();
    }
}
