using LibFopSLop.Avalonia.Audio;
using System.Globalization;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Region restart countdown (<c>llviewermessage.cpp:5160-5190</c>, <c>llfloaterregionrestarting.cpp</c>): the
    /// simulator's RegionRestartMinutes/RegionRestartSeconds alerts open one countdown window, shake the camera and
    /// play UISndRestart; a newer warning re-arms the countdown; a region change or the system message "Region restart
    /// cancelled." closes it.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const string RegionRestartCancelledText = "Region restart cancelled.";

        private RegionRestartWarning? _regionRestart;

        /// <summary>The active warning, or null when no restart is pending in the agent's region.</summary>
        public RegionRestartWarning? RegionRestart
        {
            get => _regionRestart;
            private set
            {
                if (Equals(_regionRestart, value))
                {
                    return;
                }

                _regionRestart = value;
                OnPropertyChanged();
            }
        }

        /// <summary>Raised for every warning (first and re-armed), after <see cref="RegionRestart"/> is set.</summary>
        public event EventHandler<RegionRestartWarning>? RegionRestartWarned;

        /// <summary>
        /// Handles the restart-related alerts. Returns true when the alert was a restart warning, so the caller shows the
        /// official notification text instead of the raw alert message.
        /// </summary>
        private bool HandleRegionRestartAlert(SimulatorAlertEvent alert)
        {
            var text = alert.Message.StartsWith('/') ? alert.Message[1..] : alert.Message;
            if (text.StartsWith(RegionRestartCancelledText, StringComparison.Ordinal))
            {
                EndRegionRestart("cancelled");
                return false;
            }

            foreach (var info in alert.Information)
            {
                var minutes = info.Name == "RegionRestartMinutes";
                if (minutes == false && info.Name != "RegionRestartSeconds")
                {
                    continue;
                }

                var key = minutes ? "MINUTES" : "SECONDS";
                var amount = info.Parameters.TryGetValue(key, out var raw)
                    && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                    && double.IsFinite(parsed)
                    ? (int)Math.Clamp(parsed, 0, 100000)
                    : 0;
                var seconds = minutes ? amount * 60 : amount;
                var name = info.Parameters.TryGetValue("NAME", out var regionName) && string.IsNullOrWhiteSpace(regionName) == false
                    ? regionName
                    : RegionName;
                ShowRegionRestart(name, seconds, minutes ? amount : null);
                return true;
            }

            return false;
        }

        /// <summary>Opens or re-arms the countdown; also used by the <c>regionRestart</c> diagnostics action.</summary>
        internal void ShowRegionRestart(string regionName, int seconds, int? minutes = null)
        {
            seconds = Math.Max(0, seconds);
            regionName = RlvLocationText(regionName);
            var warning = new RegionRestartWarning(regionName, seconds, DateTimeOffset.UtcNow.AddSeconds(seconds), _renderRegionHandle);
            RegionRestart = warning;
            PlanRestartEscape(warning);
            var notice = minutes is { } wholeMinutes
                ? $"The region \"{regionName}\" will restart in {wholeMinutes} minutes. If you stay in this region you will be logged out."
                : $"The region \"{regionName}\" will restart in {seconds} seconds. If you stay in this region you will be logged out.";
            AddSystemMessage(notice, ChatMessageKind.Error);
            Announcer.Announce(notice, AnnouncementPriority.Assertive);
            RenderCamera.StartShake();
            // process_alert_core plays UISndRestart with every restart warning (llviewermessage.cpp:5191).
            PlayUiSoundEvent(SoundIds.UiRestart, "regionRestart");
            RegionRestartWarned?.Invoke(this, warning);
            DiagnosticsHub.Record("region-restart", "Region restart warning.", new { regionName, seconds, warning.RegionHandle });
        }

        internal void EndRegionRestart(string reason)
        {
            if (RegionRestart is null)
            {
                return;
            }

            RegionRestart = null;
            EndRestartEscape();
            DiagnosticsHub.Record("region-restart", "Region restart warning closed.", new { reason });
        }

        private void EndRegionRestartOnRegionChange(ulong regionHandle)
        {
            if (RegionRestart is { } warning && warning.RegionHandle != regionHandle)
            {
                EndRegionRestart("region changed");
            }
        }

    }

    /// <summary>A pending restart of the region the agent was in when the warning arrived.</summary>
    public sealed record RegionRestartWarning(string RegionName, int Seconds, DateTimeOffset DeadlineUtc, ulong RegionHandle)
    {
        public int RemainingSeconds(DateTimeOffset now)
        {
            return (int)Math.Max(0, Math.Ceiling((DeadlineUtc - now).TotalSeconds));
        }
    }
}
