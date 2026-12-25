using System.Globalization;
using System.Text.RegularExpressions;

namespace LibFopSLop.Avalonia.Scripting
{
    /// <summary>The resident's own text for new scripts, with a few words that are filled in for each of them.</summary>
    public static partial class NewScriptText
    {
        /// <summary>%name% is the name of the script, %me% the resident, %date% the day. Anything else between percent signs stays.</summary>
        public static string Fill(string text, string scriptName, string residentName, DateTime now)
        {
            return Placeholders().Replace(text, match => match.Value switch
            {
                "%name%" => OneLine(scriptName),
                "%me%" => OneLine(residentName),
                _ => now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            });
        }

        private static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();

        [GeneratedRegex("%(name|me|date)%", RegexOptions.CultureInvariant)]
        private static partial Regex Placeholders();
    }
}
