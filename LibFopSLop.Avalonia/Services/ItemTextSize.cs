using System.Text;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// How long a notecard or script may be, counted in UTF-8 bytes as LLTextEditor does (lltexteditor.cpp:1193): max_length of
    /// floater_preview_notecard.xml:70 and panel_script_ed.xml:179.
    /// </summary>
    public static class ItemTextSize
    {
        public const int MostScriptBytes = 262144;

        public static int Limit(bool isScript) => isScript ? MostScriptBytes : NotecardCodec.MaximumTextBytes;

        /// <summary>The size beside the limit once three quarters are used; empty before that.</summary>
        public static string Describe(string text, bool isScript)
        {
            var limit = Limit(isScript);
            // A character is one to three bytes per UTF-16 unit, so most texts need no count
            if (text.Length * 3L < limit * 3L / 4)
            {
                return string.Empty;
            }

            var bytes = Encoding.UTF8.GetByteCount(text);
            return bytes * 4L < limit * 3L ? string.Empty
                : bytes <= limit ? $"{bytes:N0} of {limit:N0} bytes"
                : $"{bytes - limit:N0} bytes too long";
        }

        /// <summary>Why a text cannot be saved, or null when it can.</summary>
        public static string? DescribeTooLong(string text, bool isScript)
        {
            var limit = Limit(isScript);
            var over = Encoding.UTF8.GetByteCount(text) - limit;
            return over <= 0 ? null
                : $"{(isScript ? "A script" : "A notecard")} holds at most {limit:N0} bytes, and this text is {over:N0} too long. Shorten it, then save again.";
        }
    }
}
