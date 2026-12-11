using System.Diagnostics;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Feeds <see cref="Trace"/> warnings and errors into <see cref="DiagnosticsHub"/> so an agent can read
    /// shader-compile fallbacks, renderer warnings and GL problems through the /events endpoint without a
    /// debugger or stderr capture. Informational trace output is ignored, identical messages are deduplicated,
    /// and the rate is capped because a failing draw path can log every frame.
    /// </summary>
    internal sealed class DiagnosticsTraceListener : TraceListener
    {
        private static readonly TimeSpan DuplicateWindow = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan RateWindow = TimeSpan.FromSeconds(10);
        private const int MaximumPerRateWindow = 40;

        private static readonly object s_gate = new();
        private static readonly Dictionary<string, DateTimeOffset> s_recent = new(StringComparer.Ordinal);
        private static DateTimeOffset s_rateWindowStart;
        private static int s_rateWindowCount;
        private static int s_suppressedInWindow;
        private static DiagnosticsTraceListener? s_listener;

        /// <summary>Adds the listener when diagnostics are enabled; safe to call more than once.</summary>
        public static void Attach()
        {
            if (DiagnosticsHub.IsEnabled == false)
            {
                return;
            }

            lock (s_gate)
            {
                if (s_listener is not null)
                {
                    return;
                }

                s_listener = new DiagnosticsTraceListener { Name = "LibFopSLop diagnostics" };
                Trace.Listeners.Add(s_listener);
            }
        }

        public static void Detach()
        {
            DiagnosticsTraceListener? listener;
            lock (s_gate)
            {
                listener = s_listener;
                s_listener = null;
                s_recent.Clear();
                s_rateWindowCount = 0;
                s_suppressedInWindow = 0;
            }

            if (listener is not null)
            {
                Trace.Listeners.Remove(listener);
            }
        }

        public override void Write(string? message)
        {
            // Unstructured writes (Console-style) carry no severity; only TraceEvent matters here.
        }

        public override void WriteLine(string? message)
        {
        }

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
        {
            if (eventType is not (TraceEventType.Warning or TraceEventType.Error or TraceEventType.Critical))
            {
                return;
            }

            Record(source, eventType, id, message ?? string.Empty);
        }

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? format, params object?[]? args)
        {
            if (eventType is not (TraceEventType.Warning or TraceEventType.Error or TraceEventType.Critical))
            {
                return;
            }

            string message;
            try
            {
                message = args is { Length: > 0 } && string.IsNullOrEmpty(format) == false
                    ? string.Format(System.Globalization.CultureInfo.InvariantCulture, format, args)
                    : format ?? string.Empty;
            }
            catch (FormatException)
            {
                message = format ?? string.Empty;
            }

            Record(source, eventType, id, message);
        }

        public override void Fail(string? message)
        {
            Record("Trace", TraceEventType.Error, 0, message ?? "Assertion failed.");
        }

        public override void Fail(string? message, string? detailMessage)
        {
            Record("Trace", TraceEventType.Error, 0, string.IsNullOrEmpty(detailMessage) ? message ?? "Assertion failed." : $"{message} {detailMessage}");
        }

        private static void Record(string source, TraceEventType eventType, int id, string message)
        {
            if (DiagnosticsHub.IsEnabled == false || message.Length == 0)
            {
                return;
            }

            if (message.Length > 2000)
            {
                message = message[..2000];
            }

            var now = DateTimeOffset.UtcNow;
            var key = source + "\u001f" + message;
            var suppressedSummary = 0;
            lock (s_gate)
            {
                if (s_rateWindowStart == default || now - s_rateWindowStart >= RateWindow)
                {
                    suppressedSummary = s_suppressedInWindow;
                    s_rateWindowStart = now;
                    s_rateWindowCount = 0;
                    s_suppressedInWindow = 0;
                }

                if (s_rateWindowCount >= MaximumPerRateWindow)
                {
                    s_suppressedInWindow++;
                    return;
                }

                if (s_recent.TryGetValue(key, out var previous) && now - previous < DuplicateWindow)
                {
                    s_suppressedInWindow++;
                    return;
                }

                s_recent[key] = now;
                if (s_recent.Count > 256)
                {
                    // Keep the duplicate window bounded on long sessions.
                    foreach (var pair in s_recent.Where(pair => now - pair.Value >= DuplicateWindow).Take(128).ToArray())
                    {
                        s_recent.Remove(pair.Key);
                    }
                }

                s_rateWindowCount++;
            }

            // DiagnosticsHub.Record is called outside the throttle lock: it invokes subscribers
            // synchronously, and a subscriber that traces must not re-enter this lock.
            if (suppressedSummary > 0)
            {
                DiagnosticsHub.Record("trace", "Trace events were throttled.", new { suppressed = suppressedSummary });
            }

            DiagnosticsHub.Record("trace", message, new
            {
                source,
                level = eventType.ToString(),
                id,
            });
        }
    }
}
