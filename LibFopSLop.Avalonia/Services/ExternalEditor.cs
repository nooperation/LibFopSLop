using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Opens a script in a program of the user's own (LLExternalEditor, llexternaleditor.cpp). The setting is a command line
    /// in which %s stands for the file; without %s the file comes last, and an empty setting leaves the choice to Windows.
    /// </summary>
    public static class ExternalEditor
    {
        public const string FileMarker = "%s";

        private const int MostNameLength = 60;

        /// <summary>Splits a command line at spaces that are not inside double quotes.</summary>
        public static IReadOnlyList<string> Split(string command)
        {
            var parts = new List<string>();
            var part = new StringBuilder();
            var quoted = false;
            var started = false;
            foreach (var letter in command)
            {
                if (letter == '"')
                {
                    quoted = quoted == false;
                    started = true;
                }
                else if (char.IsWhiteSpace(letter) && quoted == false)
                {
                    if (started)
                    {
                        parts.Add(part.ToString());
                        part.Clear();
                        started = false;
                    }
                }
                else
                {
                    part.Append(letter);
                    started = true;
                }
            }

            if (started)
            {
                parts.Add(part.ToString());
            }

            return parts;
        }

        /// <summary>What to start for <paramref name="file"/>; null with a reason when the program is not there.</summary>
        public static ProcessStartInfo? Prepare(string command, string file, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(command))
            {
                return new ProcessStartInfo(file) { UseShellExecute = true };
            }

            // A path with spaces is accepted without quotes when it is the whole setting
            var parts = File.Exists(command.Trim()) ? [command.Trim()] : Split(command);
            var program = parts.Count > 0 ? FindProgram(parts[0]) : null;
            if (program is null)
            {
                error = $"The program for editing scripts was not found: {(parts.Count > 0 ? parts[0] : command)}. Choose another in Preferences > Appearance.";
                return null;
            }

            var start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true };
            var placed = false;
            foreach (var part in parts.Skip(1))
            {
                placed |= part.Contains(FileMarker, StringComparison.Ordinal);
                start.ArgumentList.Add(part.Replace(FileMarker, file, StringComparison.Ordinal));
            }

            if (placed == false)
            {
                start.ArgumentList.Add(file);
            }

            return start;
        }

        /// <summary>Starts the program and leaves it running; the reason when that failed, otherwise empty.</summary>
        public static string Open(string command, string file)
        {
            if (Prepare(command, file, out var error) is not { } start)
            {
                return error;
            }

            try
            {
                using var process = Process.Start(start);
                return string.Empty;
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
            {
                return $"The program for editing scripts did not start: {exception.Message}";
            }
        }

        /// <summary>
        /// sl_script_NAME_ID.lsl (LLScriptEdContainer::getTmpFileName, llpreviewscript.cpp:1637). The name of a script comes from
        /// other people, so only letters, digits, spaces, dots, dashes and underscores of it are kept.
        /// </summary>
        public static string FileNameFor(string scriptName, Guid objectId, Guid itemId, bool luau)
        {
            var name = new string(scriptName.Where(static letter => char.IsAsciiLetterOrDigit(letter) || letter is ' ' or '.' or '-' or '_').Take(MostNameLength).ToArray()).Trim(' ', '.');
            var id = objectId == Guid.Empty ? $"{itemId:N}" : $"{objectId.ToString("N")[..8]}{itemId:N}";
            return $"sl_script_{(name.Length > 0 ? name + "_" : string.Empty)}{id}{(luau ? ".luau" : ".lsl")}";
        }

        private static string? FindProgram(string program)
        {
            if (Path.IsPathFullyQualified(program))
            {
                return File.Exists(program) ? program : null;
            }

            // A bare name such as "code" is looked for on the path, never in the folder the viewer runs in
            if (program.Length == 0 || program.IndexOfAny(['\\', '/', ':']) >= 0)
            {
                return null;
            }

            string[] endings = Path.HasExtension(program) || OperatingSystem.IsWindows() == false ? [string.Empty] : [".exe", ".cmd", ".bat"];
            foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (Path.IsPathFullyQualified(folder) == false)
                {
                    continue;
                }

                foreach (var ending in endings)
                {
                    var candidate = Path.Combine(folder, program + ending);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }

            return null;
        }
    }
}
