using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using LibFopSLop.Client;
using Microsoft.Win32;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Second Life links that come from another program, usually a web browser: on the command line, and handed on to a viewer
    /// that already runs (LLAppViewer::sendURLToOtherInstance, llappviewer.cpp:3106; the official viewer uses WM_COPYDATA).
    /// Whoever wrote the page chose the link, so it is treated like one in chat, not like a trusted one.
    /// </summary>
    public static class OutsideLinks
    {
        public const string PipeName = "LibFopSLop.Links";
        private const int MostCharacters = 2000;
        private static readonly TimeSpan s_readTimeout = TimeSpan.FromSeconds(2);
        private static readonly string[] s_switches = ["--url", "-url", "/url"];

        /// <summary>The link this viewer was started with, when no other viewer took it.</summary>
        public static string? StartupLink { get; set; }

        /// <summary>The link behind <c>--url</c>, or one that stands alone. Null when there is none that can be opened.</summary>
        public static string? FromArguments(IReadOnlyList<string> arguments)
        {
            for (var index = 0; index < arguments.Count; index++)
            {
                if (s_switches.Contains(arguments[index], StringComparer.OrdinalIgnoreCase))
                {
                    return index + 1 < arguments.Count && IsLink(arguments[index + 1]) ? arguments[index + 1] : null;
                }
            }

            return arguments.FirstOrDefault(IsLink);
        }

        /// <summary>Whether the line is one that Windows makes for a link, also for a link that cannot be opened.</summary>
        internal static bool HasLink(IReadOnlyList<string> arguments) =>
            arguments.Any(static argument => s_switches.Contains(argument, StringComparer.OrdinalIgnoreCase) || argument.Contains("://", StringComparison.Ordinal));

        /// <summary>Only places and app commands of Second Life; never a web page or a file.</summary>
        public static bool IsLink(string text) =>
            text.Length <= MostCharacters
            && text.Contains("://", StringComparison.Ordinal)
            && text.Any(char.IsControl) == false
            && SlUrl.Parse(text).Type is SlUrlType.Location or SlUrlType.App;

        /// <summary>Gives the link to a viewer of the same user that already runs.</summary>
        /// <returns>False when there is none.</returns>
        public static bool TrySend(string link, string pipeName = PipeName)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                pipe.Connect(300);
                if (OperatingSystem.IsWindows())
                {
                    // The browser's click made this process the one that may come to the front; pass that on
                    AllowSetForegroundWindow(-1);
                }

                pipe.Write(Encoding.UTF8.GetBytes(link));
                pipe.Flush();
                return true;
            }
            catch (Exception exception) when (exception is TimeoutException or IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>Takes links from viewers started later until <paramref name="token"/> ends it.</summary>
        public static async Task ListenAsync(Action<string> received, CancellationToken token, string pipeName = PipeName)
        {
            while (token.IsCancellationRequested == false)
            {
                try
                {
                    await using var pipe = new NamedPipeServerStream(
                        pipeName,
                        PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(s_readTimeout);
                    var buffer = new byte[(MostCharacters * 3) + 1];
                    var length = await pipe.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, deadline.Token).ConfigureAwait(false);
                    var link = Encoding.UTF8.GetString(buffer, 0, length);
                    if (IsLink(link))
                    {
                        received(link);
                    }
                }
                catch (OperationCanceledException)
                {
                    // The viewer closes, or someone connected and said nothing
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    DiagnosticsHub.Record("outside-link", "Listening for links failed.", new { error = exception.Message });
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AllowSetForegroundWindow(int processId);
    }

    /// <summary>
    /// Makes this viewer the program that Windows opens Second Life links with, for the current user only. What was there before
    /// is kept and comes back when it is switched off. The keys are those of the official installer (installer_template.nsi:530-535).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class LinkHandlerRegistration(string programPath, string root = @"Software\Classes")
    {
        private const string Before = "LibFopSLop.Before";
        private const string Command = @"shell\open\command";
        private static readonly string[] s_schemes = ["secondlife", "x-grid-location-info"];

        private string OwnCommand => $"\"{programPath}\" --url \"%1\"";

        public bool IsRegistered => s_schemes.All(scheme => ReadCommand(scheme) == OwnCommand);

        public void Register()
        {
            foreach (var scheme in s_schemes)
            {
                var before = ReadCommand(scheme);
                using var key = Registry.CurrentUser.CreateSubKey($@"{root}\{scheme}");
                if (before != OwnCommand && key.GetValue(Before) is null)
                {
                    key.SetValue(Before, before ?? string.Empty);
                }

                if (before is null)
                {
                    key.SetValue(null, "URL:Second Life");
                    key.SetValue("URL Protocol", string.Empty);
                }

                using var command = key.CreateSubKey(Command);
                command.SetValue(null, OwnCommand);
            }
        }

        public void Unregister()
        {
            foreach (var scheme in s_schemes)
            {
                // Another viewer may have taken the links over since
                if (ReadCommand(scheme) != OwnCommand)
                {
                    continue;
                }

                using var key = Registry.CurrentUser.CreateSubKey($@"{root}\{scheme}");
                if (key.GetValue(Before) is string { Length: > 0 } before)
                {
                    using var command = key.CreateSubKey(Command);
                    command.SetValue(null, before);
                    key.DeleteValue(Before);
                }
                else
                {
                    Registry.CurrentUser.DeleteSubKeyTree($@"{root}\{scheme}", throwOnMissingSubKey: false);
                }
            }
        }

        private string? ReadCommand(string scheme)
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"{root}\{scheme}\{Command}");
            return key?.GetValue(null) as string;
        }
    }
}
