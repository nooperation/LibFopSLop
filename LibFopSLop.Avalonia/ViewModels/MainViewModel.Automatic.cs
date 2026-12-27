using System.Globalization;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What the viewer does by itself: Do Not Disturb at set hours, signing out when nobody comes back, a word when the scripts of a region jump.</summary>
    public sealed partial class MainViewModel
    {
        private readonly QuietHours _quietHours = new();
        private readonly ScriptCountWatch _scriptCount = new();

        /// <summary>How long the avatar may be away before the viewer signs out; zero is for ever.</summary>
        public TimeSpan SignOutAfterAway => TimeSpan.FromMinutes(_settings.SignOutAfterAwayMinutes);

        internal QuietHours QuietHours => _quietHours;

        /// <summary>Signs out like the menu does, but keeps the chats on screen and offers to sign in again.</summary>
        internal Task SignOutWhileAwayAsync(TimeSpan away)
        {
            var reason = $"You were away for {away.TotalMinutes:0} minutes, so the viewer signed out.";
            DiagnosticsHub.Record("away", reason, new { minutes = away.TotalMinutes });
            return DisconnectAsync(reason);
        }

        private void TickQuietHours()
        {
            // Between two regions nothing can be sent; the next second will do
            if (State == SessionState.Connected && IsTeleporting == false)
            {
                FollowQuietHours(TimeOnly.FromDateTime(TrueTime.Now.LocalDateTime));
            }
        }

        /// <summary>Also the diagnostics' way to act out a time of the day.</summary>
        internal void FollowQuietHours(TimeOnly now)
        {
            if (_quietHours.Next(_settings.QuietHours, now, TimeOnly.MinValue.AddMinutes(_settings.QuietFromMinutes), TimeOnly.MinValue.AddMinutes(_settings.QuietToMinutes), IsDoNotDisturb) is not { } turnOn)
            {
                return;
            }

            DiagnosticsHub.Record("quiet-hours", turnOn ? "Do Not Disturb begins by the clock." : "Do Not Disturb ends by the clock.", new { now = now.ToString("HH:mm", CultureInfo.InvariantCulture) });
            _ = SetDoNotDisturbAsync(turnOn);
        }

        internal void NoteScriptCount(SimStats stats)
        {
            if (stats.Stats.TryGetValue(ScriptCountWatch.StatId, out var scripts) == false
                || _scriptCount.Note(stats.RegionX, stats.RegionY, scripts, _settings.ScriptCountJump) is not { } jump)
            {
                return;
            }

            var difference = jump.Now - jump.Before;
            AddSystemMessage($"Running scripts in this region: {jump.Now:N0}, {Math.Abs(difference):N0} {(difference > 0 ? "more" : "fewer")} than before.", ChatMessageKind.System);
            DiagnosticsHub.Record("script-count", "The scripts of the region jumped.", new { before = jump.Before, now = jump.Now });
        }
    }
}
