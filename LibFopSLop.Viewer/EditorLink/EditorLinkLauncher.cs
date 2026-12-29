using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace LibFopSLop.Avalonia.EditorLink
{
    /// <summary>Tells Visual Studio Code to connect (buildVSCodeURI and launchVSCode, llscripteditorws.cpp:361-420).</summary>
    internal static class EditorLinkLauncher
    {
        /// <summary>Whether a command for editing scripts starts Visual Studio Code.</summary>
        public static bool IsVisualStudioCode(string command)
        {
            var trimmed = command.Trim().Trim('"');
            var program = File.Exists(trimmed) ? trimmed : Services.ExternalEditor.Split(command).FirstOrDefault() ?? string.Empty;
            return Path.GetFileNameWithoutExtension(program).ToLowerInvariant() is "code" or "code - insiders" or "code-insiders";
        }

        private const string Scheme = "vscode";

        /// <param name="rootId">The shared object, or an empty id for a script in a file.</param>
        /// <param name="script">The item in that object, or the script's id on the connection.</param>
        public static string AddressFor(int port, Guid rootId, string script)
        {
            var place = rootId == Guid.Empty ? string.Empty : $"&object={rootId:D}";
            return $"{Scheme}://lindenlab.sl-vscode-plugin/connect?port={port}{place}{(script.Length > 0 ? $"&script={script}" : string.Empty)}";
        }

        /// <summary>The reason when it did not start, otherwise empty.</summary>
        public static string Open(string address)
        {
            const string Missing = "Visual Studio Code was not found on this computer. It also needs Linden Lab's \"Second Life VSCode Plugin\".";
            try
            {
                // Windows starts the program that registered the scheme, without a command line in between
                if (OperatingSystem.IsWindows())
                {
                    using var registered = Registry.ClassesRoot.OpenSubKey($@"{Scheme}\shell\open\command");
                    if (registered is null)
                    {
                        return Missing;
                    }
                }

                var start = OperatingSystem.IsWindows() ? new ProcessStartInfo(address) { UseShellExecute = true } : new ProcessStartInfo("code", ["--open-url", address]);
                using var process = Process.Start(start);
                return string.Empty;
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return OperatingSystem.IsWindows() ? $"Visual Studio Code did not start: {exception.Message}" : Missing;
            }
        }
    }
}
