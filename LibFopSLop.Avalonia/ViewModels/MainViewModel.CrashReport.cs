using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    // What the session contributes to a crash report (CrashReporter). Everything here is read while a thread has
    // failed, possibly the UI thread: plain field reads only, no locks, and nothing that names a person.
    public sealed partial class MainViewModel
    {
        private long _crashStateTimestamp = Stopwatch.GetTimestamp();

        /// <summary>The report's "Session" section: where the session stands, the region and the agent.</summary>
        internal string DescribeSessionForCrashReport()
        {
            var text = new StringBuilder();
            var invariant = CultureInfo.InvariantCulture;
            text.AppendLine(invariant, $"state: {_state} for {Stopwatch.GetElapsedTime(Volatile.Read(ref _crashStateTimestamp)).TotalSeconds:0.0} s");
            var client = _session.Client;
            if (client is null)
            {
                text.AppendLine("client: none");
                return text.ToString();
            }

            var session = client.Diagnostics.GetSessionState();
            text.AppendLine(invariant, $"session: active {session.Active}, connected {session.Connected}, ready {session.Ready}, ever ready {session.EverReady}, closing {session.Closing}");
            text.AppendLine(invariant, $"teleport: pending {session.TeleportPending}, moving {session.TeleportMoving}, next region entry is a teleport {_nextRegionEntryIsTeleport}");
            var changed = session.SecondsSinceRegionChange is { } seconds ? string.Create(invariant, $"last {seconds:0.000} s ago") : "none yet";
            text.AppendLine(invariant, $"region: \"{RegionName}\" {DescribeRegionHandle(session.RegionHandle)}, {session.NeighborRegions} neighbour links, {session.RegionChanges} region changes ({changed})");
            text.AppendLine(invariant, $"render region: {DescribeRegionHandle(_renderRegionHandle)}");
            if (client.Avatar.Location is { } location)
            {
                text.AppendLine(invariant, $"agent: position ({location.Position.X:0.0}, {location.Position.Y:0.0}, {location.Position.Z:0.0}) in {DescribeRegionHandle(location.RegionHandle)}, flying {_isFlying}, seated {_isSeated}, mouselook {_isMouselook}");
            }
            else
            {
                text.AppendLine("agent: no location");
            }

            try
            {
                var health = client.Diagnostics.GetCircuitHealth();
                text.AppendLine(invariant, $"circuit: ping {health.PingMilliseconds?.ToString("0", invariant) ?? "?"} ms (average {health.AveragedPingMilliseconds:0}), loss {health.PacketLossPercent:0.0}%, packets in {health.TotalPacketsIn}, out {health.TotalPacketsOut}");
            }
            catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException)
            {
                text.AppendLine(invariant, $"circuit: not available ({exception.GetType().Name})");
            }

            text.AppendLine(invariant, $"look-at: target {client.Effects.LookAtTarget}, hints {_settings.WorldLookAtHints}");
            return text.ToString();
        }

        /// <summary>
        /// The report's "Settings" section: every switch and number that differs from a fresh install. Text settings
        /// (names, paths, lists) are left out whole, so nothing a person typed gets in.
        /// </summary>
        internal string DescribeSettingsForCrashReport()
        {
            return DescribeChangedSettings(_settings, new ViewerSettings());
        }

        internal static string DescribeChangedSettings(ViewerSettings current, ViewerSettings defaults)
        {
            var changed = new List<string>();
            foreach (var property in typeof(ViewerSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                if (property.CanRead == false
                    || property.GetIndexParameters().Length != 0
                    || (type.IsEnum == false && type != typeof(bool) && type != typeof(int) && type != typeof(long)
                        && type != typeof(float) && type != typeof(double)))
                {
                    continue;
                }

                var value = property.GetValue(current);
                if (Equals(value, property.GetValue(defaults)) == false)
                {
                    changed.Add(string.Create(CultureInfo.InvariantCulture, $"{property.Name}={value ?? "null"}"));
                }
            }

            changed.Sort(StringComparer.Ordinal);
            return changed.Count == 0
                ? "all switches and numbers are at their defaults"
                : "changed from the defaults: " + string.Join(", ", changed);
        }

        /// <summary>A region handle as grid coordinates (the handle is the south-west corner in metres).</summary>
        internal static string DescribeRegionHandle(ulong handle)
        {
            return handle == 0
                ? "(no region)"
                : string.Create(CultureInfo.InvariantCulture, $"grid ({(handle >> 32) / 256}, {(handle & 0xFFFF_FFFF) / 256})");
        }

        /// <summary>Tells the person a report exists; called on the UI thread.</summary>
        internal void NoteCrashReport(string kind, string path)
        {
            var text = kind switch
            {
                "previous" => "The viewer closed unexpectedly last time. Help > Copy last crash report puts the report on the clipboard.",
                "ui-thread" => "An internal error was caught and the viewer carried on. Help > Copy last crash report puts the report on the clipboard.",
                "manual" => $"Diagnostic report saved: {path}",
                _ => null,
            };
            if (text is null)
            {
                return;
            }

            StatusDetail = text;
            if (kind != "manual")
            {
                NoteViewerProblem("ViewerCrashReport", "Crash report", text);
            }
        }

        // Problems found before sign-in, held until the account's notifications are restored (sign-in clears the list).
        private readonly List<NotificationHistoryEntry> _heldViewerProblems = [];

        /// <summary>
        /// Puts a problem of the viewer itself in the notification list: the status bar shows it only until the next
        /// status, which during sign-in is at once.
        /// </summary>
        private void NoteViewerProblem(string name, string title, string text)
        {
            var entry = new NotificationHistoryEntry(NotificationHistoryTab.System, name, title, text, string.Empty, TrueTime.UtcNow, isCaution: true);
            if (State == SessionState.Connected && _notificationStorePath is not null)
            {
                Notifications.Add(entry);
                return;
            }

            _heldViewerProblems.Add(entry);
        }

        /// <summary>Adds what <see cref="NoteViewerProblem"/> held; called once the account's notifications are in.</summary>
        private void AddHeldViewerProblems()
        {
            foreach (var entry in _heldViewerProblems)
            {
                Notifications.Add(entry);
            }

            _heldViewerProblems.Clear();
        }

        /// <summary>Tells the person their settings could not be read and where the file is now.</summary>
        internal void NoteUnreadableSettings(string path)
        {
            StatusDetail = $"The settings file could not be read, so defaults are in use. The old file is kept as {path}";
            NoteViewerProblem("ViewerSettingsUnreadable", "Settings not read", StatusDetail);
            DiagnosticsHub.Record("settings", "The settings file could not be read and was moved aside.", new { path });
        }

        internal void NoteNotCopied(int files)
        {
            StatusDetail = $"{(files == 1 ? "1 file" : $"{files:N0} files")} could not be copied to {PortableData.Folder}. The old ones are still in {PortableData.UsualRoot}";
            NoteViewerProblem("PortableCopyIncomplete", "Not everything was copied", StatusDetail);
        }

        /// <summary>The names and identifier that reports must never show. Called when they become known or change.</summary>
        private void RegisterCrashReportIdentity(string? accountName = null)
        {
            RegisterCrashReportName(accountName);
            RegisterCrashReportName(SelfUsername);
            RegisterCrashReportName(_selfLegacyName);
            RegisterCrashReportName(_selfDisplayName);
            CrashReporter.RegisterSensitive(_selfId, "agent-id");
        }

        private static void RegisterCrashReportName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            CrashReporter.RegisterSensitive(name, "avatar-name");
            CrashReporter.RegisterSensitive(ViewerPaths.AccountFolderName(name), "avatar-name");
            // Parts of four letters and more also on their own ("First" of "First Last"); shorter ones would hit
            // ordinary words, and "Resident" is every new account's last name.
            foreach (var part in name.Split([' ', '.', '_'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Length >= 4 && string.Equals(part, "Resident", StringComparison.OrdinalIgnoreCase) == false)
                {
                    CrashReporter.RegisterSensitive(part, "avatar-name");
                }
            }
        }

        /// <summary>The event timeline, and a line with the detail for the two events a crossing is made of.</summary>
        private static void NoteCrashReportEvent(ClientEvent clientEvent)
        {
            CrashReporter.CountEvent(clientEvent.GetType());
            switch (clientEvent)
            {
                case RegionTransitionStartedEvent transition:
                    CrashReporter.Breadcrumb("region", $"Transition started: {transition.Kind} to {DescribeRegionHandle(transition.RegionHandle)}.");
                    break;
                case RegionTransitionFailedEvent failed:
                    CrashReporter.Breadcrumb("region", $"Transition failed: {failed.Kind} ({failed.Code}).");
                    break;
                case RegionEnteredEvent entered:
                    CrashReporter.Breadcrumb("region", $"Entered \"{entered.Name}\" {DescribeRegionHandle(entered.RegionHandle)}.");
                    break;
                case ConnectionFailureEvent failure:
                    CrashReporter.Breadcrumb("session", $"Connection failed during {failure.Stage} ({failure.Code}).");
                    break;
            }
        }
    }
}
