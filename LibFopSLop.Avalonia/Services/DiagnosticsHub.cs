using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>One optional diagnostics record. Nothing is recorded unless diagnostics are enabled by environment.</summary>
    public sealed record DiagnosticsEvent(
        long Sequence,
        DateTimeOffset Timestamp,
        string Category,
        string Message,
        JsonElement? Data);

    /// <summary>
    /// Process-wide, opt-in feedback channel. Disabled by default: normal clients and bots pay only one static boolean
    /// check per call, and no threads, listeners, files, or history exist until
    /// <see cref="ConfigureFromEnvironment"/> sees an enabling variable.
    /// </summary>
    public static class DiagnosticsHub
    {
        public const string EnableEnvironmentVariable = "LIBFOPSLOP_DIAGNOSTICS";
        public const string PortEnvironmentVariable = "LIBFOPSLOP_DIAGNOSTICS_PORT";
        public const string TokenEnvironmentVariable = "LIBFOPSLOP_DIAGNOSTICS_TOKEN";
        public const string LogEnvironmentVariable = "LIBFOPSLOP_DIAGNOSTICS_LOG";
        public const int DefaultPort = 46290;

        private const int MaximumEventCount = 4096;
        private static readonly Lock s_gate = new();
        private static readonly Queue<DiagnosticsEvent> s_events = new();
        private static readonly JsonSerializerOptions s_jsonOptions = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        private static long s_sequence;
        private static StreamWriter? s_logWriter;
        private static string? s_logPath;

        public static bool IsEnabled { get; private set; }

        public static int RequestedPort { get; private set; } = DefaultPort;

        public static string? AccessToken { get; private set; }

        /// <summary>Raised for each record when diagnostics are enabled. Subscribers must not throw.</summary>
        public static event Action<DiagnosticsEvent>? Recorded;

        public static void ConfigureFromEnvironment()
        {
            var enabledValue = Environment.GetEnvironmentVariable(EnableEnvironmentVariable);
            var portValue = Environment.GetEnvironmentVariable(PortEnvironmentVariable);
            var logPath = Environment.GetEnvironmentVariable(LogEnvironmentVariable);
            var token = Environment.GetEnvironmentVariable(TokenEnvironmentVariable);

            var enabled = false;
            var port = DefaultPort;
            if (string.IsNullOrWhiteSpace(portValue) == false
                && int.TryParse(portValue, out var parsedPort) == true
                && parsedPort is > 0 and <= 65535)
            {
                port = parsedPort;
                enabled = true;
            }

            if (string.Equals(enabledValue, "1", StringComparison.Ordinal) == true
                || string.Equals(enabledValue, "true", StringComparison.OrdinalIgnoreCase) == true)
            {
                enabled = true;
            }
            else if (int.TryParse(enabledValue, out var enabledPort) == true && enabledPort is > 0 and <= 65535)
            {
                enabled = true;
                port = enabledPort;
            }

            if (string.IsNullOrWhiteSpace(logPath) == false)
            {
                enabled = true;
            }

            if (enabled == false)
            {
                IsEnabled = false;
                return;
            }

            lock (s_gate)
            {
                IsEnabled = true;
                RequestedPort = port;
                AccessToken = string.IsNullOrWhiteSpace(token) == true ? null : token;
                if (string.IsNullOrWhiteSpace(logPath) == false && string.Equals(logPath, s_logPath, StringComparison.OrdinalIgnoreCase) == false)
                {
                    CloseLogWriter();
                    try
                    {
                        var directory = Path.GetDirectoryName(Path.GetFullPath(logPath));
                        if (string.IsNullOrEmpty(directory) == false)
                        {
                            Directory.CreateDirectory(directory);
                        }

                        var stream = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                        s_logWriter = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                        {
                            AutoFlush = true,
                        };
                        s_logPath = logPath;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        Debug.WriteLine($"Could not open the diagnostics log: {exception.Message}");
                    }
                }
            }

            Record("diagnostics", "Diagnostics enabled.", new
            {
                port = RequestedPort,
                log = s_logPath,
                tokenRequired = AccessToken is not null,
            });
        }

        // Categories whose message text is fixed wording (checked: no names, titles or other user text). Their events
        // go into crash reports as written; every other category contributes its name only.
        private static readonly HashSet<string> s_breadcrumbMessages = new(StringComparer.Ordinal)
        {
            "agent-state", "asset-cache", "avatar-animation", "avatar-texture", "environment", "frame-hitch", "gesture",
            "input", "neighbor", "outfit", "region-restart", "renderer", "teleport-history", "terrain", "texture",
            "upload", "viewer", "voice",
        };

        public static void Record(string category, string message, object? data = null)
        {
            // Always, also with the diagnostics port off: the crash report's "viewer activity" list. Trace
            // output reaches the reporter through its own listener.
            if (category != "trace")
            {
                CrashReporter.Activity(category, s_breadcrumbMessages.Contains(category) ? message : string.Empty);
            }

            if (IsEnabled == false)
            {
                return;
            }

            DiagnosticsEvent entry;
            lock (s_gate)
            {
                var sequence = ++s_sequence;
                var dataElement = data is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(data, s_jsonOptions);
                entry = new DiagnosticsEvent(sequence, DateTimeOffset.UtcNow, category, message, dataElement);
                s_events.Enqueue(entry);
                while (s_events.Count > MaximumEventCount)
                {
                    s_events.Dequeue();
                }

                if (s_logWriter is not null)
                {
                    try
                    {
                        s_logWriter.WriteLine(JsonSerializer.Serialize(entry, s_jsonOptions));
                    }
                    catch (Exception exception) when (exception is IOException or ObjectDisposedException)
                    {
                        Debug.WriteLine($"Could not write the diagnostics log: {exception.Message}");
                    }
                }
            }

            try
            {
                Recorded?.Invoke(entry);
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"A diagnostics subscriber failed: {exception}");
            }
        }

        /// <summary>Returns buffered events with a sequence greater than <paramref name="afterSequence"/>.</summary>
        public static IReadOnlyList<DiagnosticsEvent> Snapshot(long afterSequence = 0)
        {
            lock (s_gate)
            {
                if (s_events.Count == 0)
                {
                    return Array.Empty<DiagnosticsEvent>();
                }

                return s_events.Where(entry => entry.Sequence > afterSequence).ToArray();
            }
        }

        public static void Shutdown()
        {
            lock (s_gate)
            {
                CloseLogWriter();
                s_events.Clear();
                IsEnabled = false;
                AccessToken = null;
            }
        }

        private static void CloseLogWriter()
        {
            try
            {
                s_logWriter?.Dispose();
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                Debug.WriteLine($"Could not close the diagnostics log: {exception.Message}");
            }

            s_logWriter = null;
            s_logPath = null;
        }
    }
}
