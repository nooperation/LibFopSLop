using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Writes a plain-text report when the viewer fails, made to be pasted whole into a bug report or an assistant
    /// session: the exception with its stack, what the session and renderer were doing, the last things that happened
    /// (breadcrumbs, client event types, earlier exceptions) and the machine. Always on; it needs no diagnostics port.
    /// <para>
    /// Reports go to <c>%LOCALAPPDATA%/LibFopSLop/viewer/crash-reports</c> (the newest twenty are kept) and pass through
    /// <see cref="CrashReportScrubber"/>, so they hold no avatar or account name, no agent or session identifier, no
    /// capability URL, address or home directory, and no chat, message or inventory text. Region names and positions
    /// are kept: a crossing fault cannot be reproduced without them.
    /// </para>
    /// <para>
    /// Kinds: <c>fatal</c> (an unhandled exception ended the process), <c>ui-thread</c> (an exception escaped to the
    /// dispatcher; the viewer kept running, see <see cref="HandleUiThreadException"/>) and <c>manual</c> (asked for).
    /// </para>
    /// </summary>
    public static class CrashReporter
    {
        /// <summary>Set to 1 to let an exception that reaches the dispatcher end the process, as before the reporter existed.</summary>
        public const string FatalEnvironmentVariable = "LIBFOPSLOP_CRASH_FATAL";

        private const int BreadcrumbCapacity = 256;
        private const int EventCrumbCapacity = 192;
        private const int ActivityCapacity = 192;
        private const int MaximumActivityPrinted = 70;
        private const int MaximumEarlierExceptions = 32;
        private const int MaximumBreadcrumbsPrinted = 150;
        private const int MaximumEventCrumbsPrinted = 70;
        private const int EarlierStackLines = 6;
        private const int MaximumUnobserved = 8;
        private const int MaximumReportsKept = 20;
        private const int MaximumContinuedReports = 12;
        private const int MaximumStackLines = 70;
        private const int MaximumMessageLength = 600;
        private const int SectionBudgetMilliseconds = 2000;
        // More than this many dispatcher exceptions a minute is a broken state, not a stumble: stop catching them.
        private const int MaximumUiFaultsPerMinute = 3;
        private static readonly TimeSpan EventCrumbInterval = TimeSpan.FromSeconds(2);

        private static readonly Lock s_gate = new();
        private static readonly Lock s_reportGate = new();
        private static readonly long s_started = Stopwatch.GetTimestamp();
        private static readonly Crumb[] s_breadcrumbs = new Crumb[BreadcrumbCapacity];
        private static readonly Crumb[] s_eventCrumbs = new Crumb[EventCrumbCapacity];
        private static readonly Dictionary<Type, EventCounter> s_eventCounters = [];
        private static readonly Crumb[] s_activity = new Crumb[ActivityCapacity];
        private static readonly Dictionary<(string Category, int Shape), EventCounter> s_activityCounters = [];
        private static long s_activityCount;
        private static readonly Dictionary<(Type Type, int Message), EarlierException> s_earlier = [];
        private static readonly List<(long Timestamp, string Text)> s_unobserved = [];
        private static readonly List<(string Value, string Label)> s_sensitive = [];
        private static readonly List<(string Title, Func<string?> Provider)> s_sections = [];
        private static readonly List<long> s_uiFaults = [];
        private static readonly Dictionary<string, (string Path, int Repeats)> s_continued = new(StringComparer.Ordinal);
        private static long s_breadcrumbCount;
        private static long s_eventCrumbCount;
        private static long s_stackWindowStart;
        private static int s_stackWindowCount;
        private static int s_installed;
        private static int s_uiThreadId;
        private static object? s_reportedFatal;
        private static string? s_latestPath;
        private static string? s_directoryOverride;
        [ThreadStatic]
        private static bool t_busy;

        private struct Crumb
        {
            public long Timestamp;
            public string Category;
            public string Text;
            public int Repeats;
        }

        private sealed class EventCounter
        {
            public long Total;
            public long SinceCrumb;
            public long LastCrumb;
            // Where this counter's newest line sits in its ring, so the count of what followed can be put on it.
            public long Sequence = -1;
        }

        private sealed class EarlierException
        {
            public required string Type;
            // The newest message of this shape (see MessageShape).
            public required string Message;
            public StackTrace? Stack;
            public long Count;
            public long First;
            public long Last;
        }

        /// <summary>Raised after a report is written, with its kind and path, on the thread that failed.</summary>
        public static event Action<string, string>? Reported;

        /// <summary>The folder reports are written to.</summary>
        public static string DirectoryPath => s_directoryOverride ?? Path.Combine(ViewerPaths.RootDirectory, "crash-reports");

        /// <summary>Tests write somewhere else.</summary>
        internal static string? DirectoryOverride
        {
            get => s_directoryOverride;
            set => s_directoryOverride = value;
        }

        /// <summary>
        /// A fatal report from an earlier run that <see cref="MarkSeen"/> has not acknowledged, found by
        /// <see cref="Install"/>; null when the last run ended normally.
        /// </summary>
        public static string? UnseenFatalReportPath { get; private set; }

        /// <summary>
        /// Hooks the process-wide exception events. Call first thing in <c>Main</c>; safe to call again. The dispatcher
        /// hook is separate (<see cref="HandleUiThreadException"/>) because the UI framework is not up yet.
        /// </summary>
        public static void Install()
        {
            if (Interlocked.Exchange(ref s_installed, 1) != 0)
            {
                return;
            }

            AppDomain.CurrentDomain.UnhandledException += static (_, e) =>
            {
                if (ReferenceEquals(e.ExceptionObject, Volatile.Read(ref s_reportedFatal)))
                {
                    return;
                }

                Report("fatal", e.ExceptionObject as Exception, e.IsTerminating, e.ExceptionObject is Exception ? null : $"Non-exception object thrown: {e.ExceptionObject}");
            };
            AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
            TaskScheduler.UnobservedTaskException += static (_, e) => NoteUnobserved(e.Exception);
            Trace.Listeners.Add(new BreadcrumbTraceListener());
            Breadcrumb("viewer", "Process started.");
            try
            {
                UnseenFatalReportPath = FindUnseenFatal();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                UnseenFatalReportPath = null;
            }
        }

        /// <summary>Call on the UI thread once it exists, so reports can say whether the failing thread was it.</summary>
        public static void MarkUiThread()
        {
            s_uiThreadId = Environment.CurrentManagedThreadId;
        }

        /// <summary>
        /// One line in the "what happened before" list. Cheap (a lock and a ring write) and always on; put one wherever
        /// the session or the renderer changes state, but not on anything that repeats while a region loads (that is
        /// <see cref="Activity"/>): the ring holds 256 lines and these are the ones that explain a failure. Never pass chat, names or other user text: the scrubber only
        /// knows the identifiers it was given. A repeat of the previous line is counted instead of stored.
        /// </summary>
        public static void Breadcrumb(string category, string text)
        {
            var now = Stopwatch.GetTimestamp();
            lock (s_gate)
            {
                if (s_breadcrumbCount > 0)
                {
                    ref var last = ref s_breadcrumbs[(s_breadcrumbCount - 1) % BreadcrumbCapacity];
                    if (string.Equals(last.Category, category, StringComparison.Ordinal) && string.Equals(last.Text, text, StringComparison.Ordinal))
                    {
                        last.Repeats++;
                        last.Timestamp = now;
                        return;
                    }
                }

                s_breadcrumbs[s_breadcrumbCount++ % BreadcrumbCapacity] = new Crumb { Timestamp = now, Category = category, Text = text };
            }
        }

        /// <summary>
        /// A diagnostics event (<see cref="DiagnosticsHub.Record"/>) for the report's "viewer activity" list. These
        /// come by the hundred while a region loads, so they have their own ring and cannot push the breadcrumbs
        /// out: one line at most every two seconds per category and message shape, the rest counted.
        /// </summary>
        public static void Activity(string category, string text)
        {
            var now = Stopwatch.GetTimestamp();
            var key = (category, MessageShape(text));
            lock (s_gate)
            {
                if (s_activityCounters.TryGetValue(key, out var counter) == false)
                {
                    if (s_activityCounters.Count >= 512)
                    {
                        s_activityCounters.Clear();
                    }

                    counter = new EventCounter();
                    s_activityCounters[key] = counter;
                }

                AddThrottled(s_activity, ref s_activityCount, counter, now, category, text);
            }
        }

        /// <summary>A line for this counter unless it had one within the last two seconds; then it is only counted.</summary>
        private static void AddThrottled(Crumb[] ring, ref long count, EventCounter counter, long now, string category, string text)
        {
            counter.Total++;
            if (counter.LastCrumb != 0 && Stopwatch.GetElapsedTime(counter.LastCrumb, now) < EventCrumbInterval)
            {
                counter.SinceCrumb++;
                return;
            }

            Settle(ring, count, counter);
            counter.Sequence = count;
            ring[count++ % ring.Length] = new Crumb { Timestamp = now, Category = category, Text = text };
            counter.SinceCrumb = 0;
            counter.LastCrumb = now;
        }

        /// <summary>Writes how many more came after a counter's newest line onto that line, while the ring still holds it.</summary>
        private static void Settle(Crumb[] ring, long count, EventCounter counter)
        {
            if (counter.Sequence >= 0 && counter.Sequence >= count - ring.Length)
            {
                ring[counter.Sequence % ring.Length].Repeats = (int)Math.Min(counter.SinceCrumb, int.MaxValue);
            }
        }

        /// <summary>
        /// Counts a client event by type, for the report's event timeline: totals per type, and a line at most every
        /// two seconds per type (with the number that followed), so rare events stay visible among streaming ones.
        /// Only the type name is kept.
        /// </summary>
        public static void CountEvent(Type type)
        {
            var now = Stopwatch.GetTimestamp();
            lock (s_gate)
            {
                if (s_eventCounters.TryGetValue(type, out var counter) == false)
                {
                    counter = new EventCounter();
                    s_eventCounters[type] = counter;
                }

                AddThrottled(s_eventCrumbs, ref s_eventCrumbCount, counter, now, type.Name, string.Empty);
            }
        }

        /// <summary>
        /// A value that identifies the person or the session (avatar name, agent identifier); every report replaces
        /// it by <c>&lt;label&gt;</c>. Values shorter than three characters are ignored.
        /// </summary>
        public static void RegisterSensitive(string? value, string label)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            lock (s_gate)
            {
                if (s_sensitive.Contains((value, label)) == false)
                {
                    s_sensitive.Add((value, label));
                }
            }
        }

        /// <summary>As <see cref="RegisterSensitive(string?, string)"/>, in both the dashed and the plain hexadecimal form.</summary>
        public static void RegisterSensitive(Guid value, string label)
        {
            if (value != Guid.Empty)
            {
                RegisterSensitive(value.ToString("D"), label);
                RegisterSensitive(value.ToString("N"), label);
            }
        }

        /// <summary>
        /// Adds a section whose text is asked for when a report is written. The provider runs on a helper thread while
        /// the failing thread waits (two seconds for all sections together), possibly with the UI thread dead: read
        /// plain fields, take no locks the UI thread may hold, and return no user text.
        /// </summary>
        public static void AddSection(string title, Func<string?> provider)
        {
            lock (s_gate)
            {
                s_sections.RemoveAll(section => string.Equals(section.Title, title, StringComparison.Ordinal));
                s_sections.Add((title, provider));
            }
        }

        /// <summary>
        /// An exception reached the dispatcher. Writes a report and says whether to carry on: true unless the
        /// exception is one nothing survives, <see cref="FatalEnvironmentVariable"/> is 1, or it is the fourth within a
        /// minute. Returning false lets it end the process (the report is then of kind <c>fatal</c>).
        /// </summary>
        public static bool HandleUiThreadException(Exception exception)
        {
            var carryOn = exception is not (OutOfMemoryException or StackOverflowException or AccessViolationException
                    or InvalidProgramException or BadImageFormatException or TypeInitializationException)
                && Environment.GetEnvironmentVariable(FatalEnvironmentVariable) != "1";
            var now = Stopwatch.GetTimestamp();
            lock (s_gate)
            {
                s_uiFaults.RemoveAll(time => Stopwatch.GetElapsedTime(time, now) > TimeSpan.FromMinutes(1));
                s_uiFaults.Add(now);
                if (s_uiFaults.Count > MaximumUiFaultsPerMinute)
                {
                    carryOn = false;
                }
            }

            if (carryOn == false)
            {
                Volatile.Write(ref s_reportedFatal, exception);
            }

            Report(carryOn ? "ui-thread" : "fatal", exception, terminating: carryOn == false);
            return carryOn;
        }

        /// <summary>
        /// Writes a report and returns its path, or null when it could not be written. A repeat of a fault the viewer
        /// survived (same exception type and throw site) is counted in the first report's breadcrumbs instead of
        /// written again, and at most twelve such reports are written per run.
        /// </summary>
        public static string? Report(string kind, Exception? exception, bool terminating, string? note = null)
        {
            if (t_busy == true)
            {
                return null;
            }

            t_busy = true;
            string? path = null;
            try
            {
                lock (s_reportGate)
                {
                    var continued = terminating == false && kind != "manual";
                    var signature = continued ? Signature(exception) : null;
                    if (signature is not null)
                    {
                        if (s_continued.TryGetValue(signature, out var earlier))
                        {
                            s_continued[signature] = (earlier.Path, earlier.Repeats + 1);
                            Breadcrumb("crash", $"The fault in {Path.GetFileName(earlier.Path)} happened again ({earlier.Repeats + 1} repeats).");
                            return earlier.Path;
                        }

                        if (s_continued.Count >= MaximumContinuedReports)
                        {
                            Breadcrumb("crash", $"Another fault was not reported (limit of {MaximumContinuedReports} a run): {exception?.GetType().FullName}.");
                            return null;
                        }
                    }

                    var now = DateTimeOffset.UtcNow;
                    var directory = DirectoryPath;
                    Directory.CreateDirectory(directory);
                    path = Path.Combine(directory, $"crash-{now:yyyyMMdd-HHmmss}-{kind}.txt");
                    for (var attempt = 2; File.Exists(path); attempt++)
                    {
                        path = Path.Combine(directory, $"crash-{now:yyyyMMdd-HHmmss}-{kind}-{attempt}.txt");
                    }

                    (string, string)[] sensitive;
                    lock (s_gate)
                    {
                        sensitive = [.. s_sensitive];
                    }

                    var scrubber = CrashReportScrubber.ForThisMachine(sensitive);
                    // The exception goes to disk before anything that could hang or fail is asked.
                    var head = BuildHead(kind, exception, terminating, note, now, scrubber);
                    File.WriteAllText(path, head + Environment.NewLine + "(the rest of this report was not written)" + Environment.NewLine);
                    var text = head + BuildBody(scrubber, RunSections());
                    File.WriteAllText(path, text);
                    Volatile.Write(ref s_latestPath, path);
                    if (signature is not null)
                    {
                        s_continued[signature] = (path, 0);
                    }

                    Prune(directory);
                }
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
            {
                WriteError($"The crash report could not be written: {failure.Message}");
                return null;
            }
            finally
            {
                t_busy = false;
            }

            WriteError($"Crash report ({kind}) written: {path}");
            Breadcrumb("crash", $"Report {Path.GetFileName(path)} written ({kind}).");
            try
            {
                Reported?.Invoke(kind, path);
            }
            catch (Exception)
            {
                // A subscriber that fails must not turn a survived fault into a fatal one.
            }

            return path;
        }

        /// <summary>The newest report in the folder (from this run or an earlier one), or null.</summary>
        public static string? LatestReportPath
        {
            get
            {
                if (Volatile.Read(ref s_latestPath) is { } latest && File.Exists(latest))
                {
                    return latest;
                }

                try
                {
                    return ReportFiles(DirectoryPath).FirstOrDefault();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return null;
                }
            }
        }

        /// <summary>The newest report's text, or null when there is none.</summary>
        public static string? ReadLatest(out string? path)
        {
            path = LatestReportPath;
            try
            {
                return path is null ? null : File.ReadAllText(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Remembers that the person has been told about the fatal report of the last run.</summary>
        public static void MarkSeen()
        {
            if (UnseenFatalReportPath is not { } unseen)
            {
                return;
            }

            UnseenFatalReportPath = null;
            try
            {
                File.WriteAllText(Path.Combine(DirectoryPath, "seen.txt"), Path.GetFileName(unseen));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Told again next time; nothing else depends on it.
            }
        }

        /// <summary>The report text up to and including the exception. Internal for tests.</summary>
        internal static string BuildHead(string kind, Exception? exception, bool terminating, string? note, DateTimeOffset now, CrashReportScrubber scrubber)
        {
            var text = new StringBuilder(4096);
            var assembly = typeof(CrashReporter).Assembly;
            var thread = Thread.CurrentThread;
            text.AppendLine("LibFopSLop viewer crash report");
            text.AppendLine("Scrubbed for sharing: no avatar or account name, agent or session identifier, capability URL, address, home");
            text.AppendLine("directory, chat or inventory text. UUIDs are numbered per report. Region names and positions are kept.");
            text.AppendLine();
            text.AppendLine("== Summary ==");
            text.AppendLine(kind switch
            {
                "fatal" => terminating ? "kind: fatal (unhandled exception, the process ended)" : "kind: fatal (unhandled exception)",
                "ui-thread" => "kind: ui-thread (an exception reached the dispatcher; the viewer kept running)",
                "manual" => "kind: manual (requested; nothing failed)",
                _ => $"kind: {kind}",
            });
            text.AppendLine(CultureInfo.InvariantCulture, $"time: {now:yyyy-MM-dd HH:mm:ss} UTC, {FormatDuration(Stopwatch.GetElapsedTime(s_started))} after start");
            var threadName = string.IsNullOrEmpty(thread.Name) ? "(unnamed)" : thread.Name;
            var role = thread.ManagedThreadId == s_uiThreadId ? "UI thread" : thread.IsThreadPoolThread ? "thread pool" : thread.IsBackground ? "background" : "foreground";
            text.AppendLine(CultureInfo.InvariantCulture, $"thread: {scrubber.Scrub(threadName)} #{thread.ManagedThreadId} ({role})");
            text.AppendLine(CultureInfo.InvariantCulture, $"viewer: {scrubber.Scrub(InformationalVersion(assembly))}, built {BuildTime(assembly)}, {Configuration}");
            text.AppendLine(CultureInfo.InvariantCulture, $"runtime: {RuntimeInformation.FrameworkDescription} {RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.OSDescription}");
            if (string.IsNullOrWhiteSpace(note) == false)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"note: {scrubber.Scrub(note)}");
            }

            text.AppendLine();
            text.AppendLine("== Exception ==");
            if (exception is null)
            {
                text.AppendLine("(none)");
            }
            else
            {
                AppendException(text, exception, scrubber, depth: 0, label: string.Empty);
            }

            return text.ToString();
        }

        /// <summary>The report text after the exception. Internal for tests.</summary>
        internal static string BuildBody(CrashReportScrubber scrubber, IReadOnlyList<(string Title, string Text)> sections)
        {
            var text = new StringBuilder(16384);
            foreach (var (title, body) in sections)
            {
                text.AppendLine();
                text.AppendLine(CultureInfo.InvariantCulture, $"== {title} ==");
                text.AppendLine(scrubber.Scrub(body).TrimEnd());
            }

            var now = Stopwatch.GetTimestamp();
            Crumb[] breadcrumbs;
            Crumb[] eventCrumbs;
            Crumb[] activity;
            (string Name, long Total)[] totals;
            EarlierException[] earlier;
            (long Timestamp, string Text)[] unobserved;
            lock (s_gate)
            {
                foreach (var counter in s_eventCounters.Values)
                {
                    Settle(s_eventCrumbs, s_eventCrumbCount, counter);
                }

                foreach (var counter in s_activityCounters.Values)
                {
                    Settle(s_activity, s_activityCount, counter);
                }

                breadcrumbs = Ordered(s_breadcrumbs, s_breadcrumbCount);
                eventCrumbs = Ordered(s_eventCrumbs, s_eventCrumbCount);
                activity = Ordered(s_activity, s_activityCount);
                totals = [.. s_eventCounters.Select(static pair => (pair.Key.Name, pair.Value.Total)).OrderByDescending(static item => item.Total)];
                earlier = [.. s_earlier.Values.OrderBy(static item => item.Last)];
                unobserved = [.. s_unobserved];
            }

            text.AppendLine();
            text.AppendLine("== Breadcrumbs (seconds before this report, oldest first) ==");
            if (breadcrumbs.Length == 0)
            {
                text.AppendLine("(none)");
            }

            if (breadcrumbs.Length > MaximumBreadcrumbsPrinted)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"({breadcrumbs.Length - MaximumBreadcrumbsPrinted} older ones left out)");
            }

            foreach (var crumb in breadcrumbs.TakeLast(MaximumBreadcrumbsPrinted))
            {
                var repeats = crumb.Repeats > 0 ? $" (x{crumb.Repeats + 1})" : string.Empty;
                text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{Age(crumb.Timestamp, now),10} [{crumb.Category}] {scrubber.Scrub(Truncate(crumb.Text, MaximumMessageLength))}{repeats}").TrimEnd());
            }

            text.AppendLine();
            text.AppendLine("== Viewer activity (diagnostics events; a kind is listed at most every 2 s, +n more came before its next line) ==");
            if (activity.Length == 0)
            {
                text.AppendLine("(none)");
            }

            foreach (var crumb in activity.TakeLast(MaximumActivityPrinted))
            {
                var between = crumb.Repeats > 0 ? $" +{crumb.Repeats}" : string.Empty;
                text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{Age(crumb.Timestamp, now),10} [{crumb.Category}] {scrubber.Scrub(Truncate(crumb.Text, 300))}").TrimEnd() + between);
            }

            text.AppendLine();
            text.AppendLine("== Client events (type names only; a type is listed at most every 2 s, +n more came before its next line) ==");
            if (eventCrumbs.Length == 0)
            {
                text.AppendLine("(none)");
            }

            foreach (var crumb in eventCrumbs.TakeLast(MaximumEventCrumbsPrinted))
            {
                var between = crumb.Repeats > 0 ? $" +{crumb.Repeats}" : string.Empty;
                text.AppendLine(CultureInfo.InvariantCulture, $"{Age(crumb.Timestamp, now),10} {crumb.Category}{between}");
            }

            if (totals.Length > 0)
            {
                text.AppendLine("totals: " + string.Join(", ", totals.Take(40).Select(static item => string.Create(CultureInfo.InvariantCulture, $"{item.Name} {item.Total}"))));
            }

            text.AppendLine();
            text.AppendLine("== Earlier exceptions (first chance, most of them handled; one entry per message shape, newest last) ==");
            if (earlier.Length == 0)
            {
                text.AppendLine("(none)");
            }

            foreach (var item in earlier)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"{Age(item.Last, now),10} {item.Type} x{item.Count} (first {Age(item.First, now).Trim()}): {scrubber.Scrub(Truncate(item.Message, 300))}");
                if (item.Stack is not null)
                {
                    AppendStack(text, item.Stack.ToString(), scrubber, "             ", EarlierStackLines, skipReporterFrames: true);
                }
            }

            if (unobserved.Length > 0)
            {
                text.AppendLine();
                text.AppendLine("== Unobserved task exceptions ==");
                foreach (var (timestamp, body) in unobserved)
                {
                    text.AppendLine(CultureInfo.InvariantCulture, $"{Age(timestamp, now),10} {scrubber.Scrub(body)}");
                }
            }

            text.AppendLine();
            text.AppendLine("== System ==");
            AppendSystem(text, scrubber);
            return text.ToString();
        }

        private static IReadOnlyList<(string Title, string Text)> RunSections()
        {
            (string Title, Func<string?> Provider)[] sections;
            lock (s_gate)
            {
                sections = [.. s_sections];
            }

            if (sections.Length == 0)
            {
                return [];
            }

            // On a helper thread with a deadline: a provider may wait on something the failing thread holds.
            var results = new string?[sections.Length];
            var worker = new Thread(() =>
            {
                for (var index = 0; index < sections.Length; index++)
                {
                    try
                    {
                        results[index] = sections[index].Provider() ?? "(nothing to report)";
                    }
                    catch (Exception exception)
                    {
                        results[index] = $"(this section failed: {exception.GetType().FullName}: {exception.Message})";
                    }
                }
            })
            {
                IsBackground = true,
                Name = "Crash report sections",
            };
            worker.Start();
            worker.Join(SectionBudgetMilliseconds);
            var output = new List<(string, string)>(sections.Length);
            for (var index = 0; index < sections.Length; index++)
            {
                output.Add((sections[index].Title, Volatile.Read(ref results[index]) ?? "(not available: the section did not answer in time)"));
            }

            return output;
        }

        private static void AppendException(StringBuilder text, Exception exception, CrashReportScrubber scrubber, int depth, string label)
        {
            var indent = new string(' ', depth * 2);
            text.AppendLine(CultureInfo.InvariantCulture, $"{indent}{label}{exception.GetType().FullName}: {scrubber.Scrub(Truncate(SafeMessage(exception), MaximumMessageLength))}");
            text.AppendLine(CultureInfo.InvariantCulture, $"{indent}  HResult 0x{exception.HResult:X8}{(exception.Source is { Length: > 0 } source ? $", source {scrubber.Scrub(source)}" : string.Empty)}");
            foreach (System.Collections.DictionaryEntry entry in exception.Data)
            {
                // Frameworks hang their own objects here under object keys; only named entries say anything.
                if (entry.Key is not string)
                {
                    continue;
                }

                text.AppendLine(CultureInfo.InvariantCulture, $"{indent}  data {scrubber.Scrub(Convert.ToString(entry.Key, CultureInfo.InvariantCulture))} = {scrubber.Scrub(Truncate(Convert.ToString(entry.Value, CultureInfo.InvariantCulture) ?? string.Empty, 200))}");
            }

            if (exception.StackTrace is { Length: > 0 } stack)
            {
                AppendStack(text, stack, scrubber, indent + "  ", MaximumStackLines, skipReporterFrames: false);
            }
            else
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"{indent}  (no stack: the exception was not thrown)");
            }

            if (depth >= 6)
            {
                return;
            }

            if (exception is AggregateException aggregate)
            {
                var index = 0;
                foreach (var inner in aggregate.InnerExceptions.Take(5))
                {
                    AppendException(text, inner, scrubber, depth + 1, $"inner {index++}: ");
                }

                if (aggregate.InnerExceptions.Count > 5)
                {
                    text.AppendLine(CultureInfo.InvariantCulture, $"{indent}  ({aggregate.InnerExceptions.Count - 5} more inner exceptions)");
                }
            }
            else if (exception.InnerException is { } inner)
            {
                AppendException(text, inner, scrubber, depth + 1, "inner: ");
            }
        }

        private static void AppendStack(StringBuilder text, string stack, CrashReportScrubber scrubber, string indent, int maximumLines, bool skipReporterFrames)
        {
            var written = 0;
            var skipped = 0;
            foreach (var raw in stack.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                if (skipReporterFrames
                    && (line.Contains(nameof(CrashReporter), StringComparison.Ordinal) || line.Contains("OnFirstChanceException", StringComparison.Ordinal)))
                {
                    continue;
                }

                if (written >= maximumLines)
                {
                    skipped++;
                    continue;
                }

                text.Append(indent).AppendLine(scrubber.Scrub(line));
                written++;
            }

            if (skipped > 0)
            {
                text.Append(indent).AppendLine(CultureInfo.InvariantCulture, $"({skipped} more frames)");
            }
        }

        private static void AppendSystem(StringBuilder text, CrashReportScrubber scrubber)
        {
            try
            {
                var memory = GC.GetGCMemoryInfo();
                using var process = Process.GetCurrentProcess();
                ThreadPool.GetAvailableThreads(out var workers, out var completion);
                ThreadPool.GetMaxThreads(out var maximumWorkers, out var maximumCompletion);
                text.AppendLine(CultureInfo.InvariantCulture, $"processors: {Environment.ProcessorCount}, memory {Megabytes(memory.TotalAvailableMemoryBytes)} MB total, load {Megabytes(memory.MemoryLoadBytes)} MB");
                text.AppendLine(CultureInfo.InvariantCulture, $"process: working set {Megabytes(process.WorkingSet64)} MB, private {Megabytes(process.PrivateMemorySize64)} MB, {process.Threads.Count} threads, {process.HandleCount} handles");
                text.AppendLine(CultureInfo.InvariantCulture, $"managed: heap {Megabytes(GC.GetTotalMemory(false))} MB, committed {Megabytes(memory.TotalCommittedBytes)} MB, collections {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}, pause {memory.PauseTimePercentage:0.0}%, server GC {System.Runtime.GCSettings.IsServerGC}");
                text.AppendLine(CultureInfo.InvariantCulture, $"thread pool: {ThreadPool.ThreadCount} threads, busy workers {maximumWorkers - workers}, busy completion ports {maximumCompletion - completion}, queued {ThreadPool.PendingWorkItemCount}");
                text.AppendLine(CultureInfo.InvariantCulture, $"culture: {CultureInfo.CurrentCulture.Name}, UI {CultureInfo.CurrentUICulture.Name}, debugger {(Debugger.IsAttached ? "attached" : "not attached")}");
            }
            catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"(process figures not available: {exception.GetType().Name})");
            }

            var variables = new List<string>();
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                if (entry.Key is string name && name.StartsWith("LIBFOPSLOP_", StringComparison.OrdinalIgnoreCase))
                {
                    variables.Add($"{name}={EnvironmentValue(name, entry.Value as string)}");
                }
            }

            variables.Sort(StringComparer.Ordinal);
            text.AppendLine(variables.Count == 0 ? "environment: no LIBFOPSLOP_ variables" : "environment: " + scrubber.Scrub(string.Join(' ', variables)));
        }

        /// <summary>Switch-like values are shown; anything that could be a name, path, location or token is not.</summary>
        internal static string EnvironmentValue(string name, string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "(empty)";
            }

            string[] withheld = ["TOKEN", "PASSWORD", "SECRET", "USER", "ACCOUNT", "LOGIN", "START", "LOCATION", "PATH", "LOG", "SETTINGS", "FILE", "DIR"];
            if (withheld.Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase))
                || value.Length > 24
                || value.Any(static character => (char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_' or ',') == false))
            {
                return "(set)";
            }

            return value;
        }

        /// <summary>The occurrence of a stackless (cancellation) entry at which its stack is taken after all.</summary>
        private const int RoutineStackCount = 200;

        private static void OnFirstChance(object? sender, FirstChanceExceptionEventArgs e)
        {
            if (t_busy == true)
            {
                return;
            }

            t_busy = true;
            try
            {
                var exception = e.Exception;
                if (exception is StackOverflowException or OutOfMemoryException or ThreadAbortException)
                {
                    return;
                }

                var type = exception.GetType();
                var message = SafeMessage(exception);
                var key = (type, MessageShape(message));
                var now = Stopwatch.GetTimestamp();
                // Cancellation is how most waits here end; it is counted, but its stack would say nothing.
                var routine = exception is OperationCanceledException;
                lock (s_gate)
                {
                    if (s_earlier.TryGetValue(key, out var known))
                    {
                        known.Count++;
                        known.Last = now;
                        known.Message = message;
                        if (known.Count == RoutineStackCount && known.Stack is null)
                        {
                            // Something cancels in a loop: one stack says what.
                            known.Stack = new StackTrace(1, fNeedFileInfo: false);
                        }

                        return;
                    }

                    if (s_earlier.Count >= MaximumEarlierExceptions)
                    {
                        var oldest = s_earlier.MinBy(static pair => pair.Value.Last);
                        s_earlier.Remove(oldest.Key);
                    }

                    // A capture costs tens of microseconds: at most twenty per ten seconds, so a storm of distinct
                    // messages cannot slow the frame.
                    if (Stopwatch.GetElapsedTime(s_stackWindowStart, now) > TimeSpan.FromSeconds(10))
                    {
                        s_stackWindowStart = now;
                        s_stackWindowCount = 0;
                    }

                    var capture = routine == false && s_stackWindowCount++ < 20;
                    s_earlier[key] = new EarlierException
                    {
                        Type = type.FullName ?? type.Name,
                        Message = message,
                        Stack = capture ? new StackTrace(1, fNeedFileInfo: false) : null,
                        Count = 1,
                        First = now,
                        Last = now,
                    };
                }
            }
            catch (Exception)
            {
                // Nothing may escape a first-chance handler.
            }
            finally
            {
                t_busy = false;
            }
        }

        /// <summary>
        /// A hash of the message without what varies from one occurrence to the next: quoted text (file names),
        /// digits and long hexadecimal runs. "Could not find file 'a1.asset'" and "... 'b2.asset'" are one entry
        /// with a count, not forty entries. Allocation-free.
        /// </summary>
        internal static int MessageShape(ReadOnlySpan<char> message)
        {
            var hash = new HashCode();
            var index = 0;
            while (index < message.Length)
            {
                var character = message[index];
                if (character is '\'' or '"')
                {
                    var close = message[(index + 1)..].IndexOf(character);
                    if (close >= 0)
                    {
                        hash.Add('\'');
                        index += close + 2;
                        continue;
                    }
                }

                if (char.IsAsciiHexDigit(character))
                {
                    var end = index;
                    var digits = false;
                    while (end < message.Length && char.IsAsciiHexDigit(message[end]))
                    {
                        digits |= char.IsAsciiDigit(message[end]);
                        end++;
                    }

                    // A run with a digit in it, or a long one, is a number or an identifier; "bad" and "added" are words.
                    if (digits || end - index >= 8)
                    {
                        hash.Add('#');
                        index = end;
                        continue;
                    }

                    while (index < end)
                    {
                        hash.Add(message[index++]);
                    }

                    continue;
                }

                hash.Add(character);
                index++;
            }

            return hash.ToHashCode();
        }

        private static void NoteUnobserved(AggregateException exception)
        {
            var inner = exception.InnerExceptions.Count == 1 ? exception.InnerExceptions[0] : exception;
            var text = new StringBuilder();
            text.Append(inner.GetType().FullName).Append(": ").AppendLine(Truncate(SafeMessage(inner), 300));
            if (inner.StackTrace is { Length: > 0 } stack)
            {
                foreach (var line in stack.Split('\n').Select(static line => line.Trim()).Where(static line => line.Length > 0).Take(12))
                {
                    text.Append("             ").AppendLine(line);
                }
            }

            lock (s_gate)
            {
                if (s_unobserved.Count >= MaximumUnobserved)
                {
                    s_unobserved.RemoveAt(0);
                }

                s_unobserved.Add((Stopwatch.GetTimestamp(), text.ToString().TrimEnd()));
            }

            Breadcrumb("task", $"Unobserved task exception: {inner.GetType().FullName}.");
        }

        private static string? FindUnseenFatal()
        {
            var directory = DirectoryPath;
            if (Directory.Exists(directory) == false)
            {
                return null;
            }

            var newest = ReportFiles(directory).FirstOrDefault(static file => Path.GetFileName(file).Contains("-fatal", StringComparison.Ordinal));
            if (newest is null)
            {
                return null;
            }

            var marker = Path.Combine(directory, "seen.txt");
            var seen = File.Exists(marker) ? File.ReadAllText(marker).Trim() : string.Empty;
            return string.Equals(seen, Path.GetFileName(newest), StringComparison.OrdinalIgnoreCase) ? null : newest;
        }

        /// <summary>Report files, newest first (the names sort by time).</summary>
        private static IEnumerable<string> ReportFiles(string directory)
        {
            return Directory.Exists(directory) == false
                ? []
                : Directory.EnumerateFiles(directory, "crash-*.txt").OrderByDescending(static file => Path.GetFileName(file), StringComparer.Ordinal);
        }

        private static void Prune(string directory)
        {
            try
            {
                foreach (var file in ReportFiles(directory).Skip(MaximumReportsKept).ToArray())
                {
                    File.Delete(file);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // An old report that stays is no harm.
            }
        }

        private static string? Signature(Exception? exception)
        {
            if (exception is null)
            {
                return null;
            }

            var site = exception.StackTrace?.Split('\n').Select(static line => line.Trim()).FirstOrDefault(static line => line.Length > 0);
            return $"{exception.GetType().FullName}|{site}";
        }

        private static Crumb[] Ordered(Crumb[] ring, long count)
        {
            var length = (int)Math.Min(count, ring.Length);
            var result = new Crumb[length];
            var start = count - length;
            for (var index = 0; index < length; index++)
            {
                result[index] = ring[(start + index) % ring.Length];
            }

            return result;
        }

        private static string SafeMessage(Exception exception)
        {
            try
            {
                return exception.Message ?? string.Empty;
            }
            catch (Exception)
            {
                return "(the message could not be read)";
            }
        }

        private static string Truncate(string text, int maximum)
        {
            var single = text.ReplaceLineEndings(" ");
            return single.Length <= maximum ? single : string.Concat(single.AsSpan(0, maximum), "…");
        }

        private static string Age(long timestamp, long now)
        {
            return string.Create(CultureInfo.InvariantCulture, $"-{Stopwatch.GetElapsedTime(timestamp, now).TotalSeconds:0.000} s");
        }

        private static string FormatDuration(TimeSpan duration)
        {
            return duration.TotalHours >= 1
                ? string.Create(CultureInfo.InvariantCulture, $"{(int)duration.TotalHours} h {duration.Minutes} min")
                : duration.TotalMinutes >= 1
                    ? string.Create(CultureInfo.InvariantCulture, $"{duration.Minutes} min {duration.Seconds} s")
                    : string.Create(CultureInfo.InvariantCulture, $"{duration.TotalSeconds:0.0} s");
        }

        private static long Megabytes(long bytes)
        {
            return bytes / (1024 * 1024);
        }

        private static string InformationalVersion(Assembly assembly)
        {
            return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? assembly.GetName().Version?.ToString()
                ?? "unknown version";
        }

        private static string BuildTime(Assembly assembly)
        {
            try
            {
                var location = assembly.Location;
                return string.IsNullOrEmpty(location)
                    ? "at an unknown time"
                    : File.GetLastWriteTimeUtc(location).ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return "at an unknown time";
            }
        }

#if DEBUG
        private const string Configuration = "Debug";
#else
        private const string Configuration = "Release";
#endif

        private static void WriteError(string line)
        {
            try
            {
                Console.Error.WriteLine(line);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                // No console to write to.
            }
        }

        /// <summary>Trace warnings and errors (shader fallbacks, renderer and framework warnings) become breadcrumbs.</summary>
        private sealed class BreadcrumbTraceListener : TraceListener
        {
            public override void Write(string? message)
            {
            }

            public override void WriteLine(string? message)
            {
            }

            public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
            {
                if (eventType is TraceEventType.Critical or TraceEventType.Error or TraceEventType.Warning && string.IsNullOrEmpty(message) == false)
                {
                    Breadcrumb("trace", $"{eventType} {source}: {Truncate(message!, 300)}");
                }
            }

            public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? format, params object?[]? args)
            {
                if (eventType is TraceEventType.Critical or TraceEventType.Error or TraceEventType.Warning && string.IsNullOrEmpty(format) == false)
                {
                    string message;
                    try
                    {
                        message = args is { Length: > 0 } ? string.Format(CultureInfo.InvariantCulture, format!, args) : format!;
                    }
                    catch (FormatException)
                    {
                        message = format!;
                    }

                    Breadcrumb("trace", $"{eventType} {source}: {Truncate(message, 300)}");
                }
            }
        }
    }
}
