using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Makes a Windows shortcut that signs in to a saved account (<see cref="StartArguments"/>).</summary>
    public static class AccountShortcut
    {
        /// <summary>The viewer's own program, or null when it runs in another one, such as dotnet.</summary>
        public static string? Program =>
            Environment.ProcessPath is { } path && Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase) == false ? path : null;

        public static bool IsAvailable => OperatingSystem.IsWindows() && Program is not null;

        /// <summary>The line after the program. A name with a quotation mark is no account name.</summary>
        internal static string? ArgumentsFor(string account) => account.Contains('"') || account.Any(char.IsControl) ? null : $"--account \"{account.Trim()}\"";

        internal static string FileNameFor(string account)
        {
            var name = string.Concat(account.Trim().Select(static letter => Path.GetInvalidFileNameChars().Contains(letter) ? '_' : letter));
            return $"Second Life - {name}.lnk";
        }

        /// <summary>Writes the shortcut, in place of an earlier one for the account, and returns its path.</summary>
        /// <exception cref="IOException">It could not be written.</exception>
        [SupportedOSPlatform("windows")]
        public static string Create(string folder, string account, string program)
        {
            var path = Path.Combine(folder, FileNameFor(account));
            object? link = null;
            try
            {
                link = CreateLink(account, program);
                ((IPersistFile)link).Save(path, true);
                return path;
            }
            catch (Exception exception) when (exception is COMException or InvalidCastException or UnauthorizedAccessException)
            {
                throw new IOException($"The shortcut could not be made: {exception.Message}", exception);
            }
            finally
            {
                if (link is not null)
                {
                    Marshal.FinalReleaseComObject(link);
                }
            }
        }

        /// <summary>The shortcut as an object of Windows, which the caller releases.</summary>
        /// <exception cref="IOException">The account name does not fit, or Windows has no shortcuts.</exception>
        [SupportedOSPlatform("windows")]
        internal static object CreateLink(string account, string program)
        {
            var arguments = ArgumentsFor(account) ?? throw new IOException("This account name cannot be used in a shortcut.");
            var type = Type.GetTypeFromCLSID(s_shellLink) ?? throw new IOException("Windows does not offer shortcuts here.");
            var link = Activator.CreateInstance(type) ?? throw new IOException("Windows does not offer shortcuts here.");
            var shell = (IShellLinkW)link;
            shell.SetPath(program);
            shell.SetArguments(arguments);
            shell.SetWorkingDirectory(Path.GetDirectoryName(program) ?? string.Empty);
            shell.SetDescription($"Signs in to Second Life as {account.Trim()}");
            shell.SetIconLocation(program, 0);
            return link;
        }

        private static readonly Guid s_shellLink = new("00021401-0000-0000-C000-000000000046");

        /// <summary>IShellLinkW (shobjidl_core.h). Only the setters are used; the rest keeps the order.</summary>
        [ComImport]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath(nint file, int length, nint data, uint flags);

            void GetIDList(out nint list);

            void SetIDList(nint list);

            void GetDescription(nint name, int length);

            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);

            void GetWorkingDirectory(nint directory, int length);

            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);

            void GetArguments(nint arguments, int length);

            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);

            void GetHotkey(out ushort key);

            void SetHotkey(ushort key);

            void GetShowCmd(out int command);

            void SetShowCmd(int command);

            void GetIconLocation(nint path, int length, out int icon);

            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);

            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);

            void Resolve(nint window, uint flags);

            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }
    }
}
