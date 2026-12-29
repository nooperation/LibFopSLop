using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.EditorLink
{
    /// <summary>How scripts, their compile targets and the compiler's messages are written for another program.</summary>
    internal static partial class EditorLinkScripts
    {
        /// <summary>The name of a script on the connection and in its file (buildScriptSubscriptionId, llscripteditorws.cpp:349).</summary>
        public static string SubscriptionId(Guid objectId, Guid itemId) =>
            Convert.ToHexStringLower(MD5.HashData(Encoding.ASCII.GetBytes($"{objectId:D}_{itemId:D}")));

        /// <summary>
        /// The compile target of a save: "luau" means the virtual machine, so an LSL script becomes "lsl-luau"
        /// (handleObjectContentSave). Null for one that does not exist.
        /// </summary>
        public static string? TargetFor(string? asked, bool isLua, string? runtime)
        {
            var target = string.IsNullOrEmpty(asked) ? runtime : asked;
            if (isLua)
            {
                return string.IsNullOrEmpty(target) || target == "luau" ? "luau" : null;
            }

            return target switch
            {
                null or "" => "mono",
                "luau" or "lsl-luau" => "lsl-luau",
                "mono" or "lsl2" => target,
                _ => null,
            };
        }

        /// <summary>Lines and columns count from 1 for the other program; 0 is "somewhere".</summary>
        public static JsonArray Diagnostics(IEnumerable<ScriptErrorRow> rows, bool isLuau)
        {
            var list = new JsonArray();
            foreach (var row in rows)
            {
                var found = Diagnose(row.Text.Trim(), isLuau);
                if (row.HasPosition)
                {
                    // Where the author can find it, which the text of a preprocessed script does not say
                    found["row"] = row.Line + 1;
                    found["column"] = row.Column + 1;
                }

                list.Add(found);
            }

            return list;
        }

        private static JsonObject Diagnose(string error, bool isLuau)
        {
            if (isLuau && LuauPlace().Match(error) is { Success: true } luau && TryNumber(luau.Groups[2].Value, out var luauLine))
            {
                return Diagnostic(luauLine, 0, "ERROR", luau.Groups[3].Value);
            }

            if (isLuau == false && LslPlace().Match(error) is { Success: true } lsl
                && TryNumber(lsl.Groups[1].Value, out var line) && TryNumber(lsl.Groups[2].Value, out var column))
            {
                var found = Diagnostic(line + 1, column + 1, lsl.Groups[3].Value.Trim(), lsl.Groups[4].Value);
                found["format"] = "lsl";
                return found;
            }

            return Diagnostic(0, 0, "ERROR", error);
        }

        private static JsonObject Diagnostic(int row, int column, string level, string message) => new()
        {
            ["row"] = row,
            ["column"] = column,
            ["level"] = level,
            ["message"] = message,
        };

        internal static bool TryNumber(string text, out int number) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number < int.MaxValue;

        [GeneratedRegex(@"^([^:]*):([0-9]+):\s*(.*)$", RegexOptions.Singleline)]
        internal static partial Regex LuauPlace();

        [GeneratedRegex(@"^\((\d+), (\d+)\) : ([^:]+) : (.+)$", RegexOptions.Singleline)]
        internal static partial Regex LslPlace();
    }
}
