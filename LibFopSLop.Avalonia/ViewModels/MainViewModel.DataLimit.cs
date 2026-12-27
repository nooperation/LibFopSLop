using System.Diagnostics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Tells when the data the user allows for a month runs out (Preferences).</summary>
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan s_dataCheckInterval = TimeSpan.FromSeconds(30);
        private long _dataCheckedAt;

        private void TickDataLimit()
        {
            if (_settings.MonthlyDataLimitGigabytes <= 0 || (_dataCheckedAt != 0 && Stopwatch.GetElapsedTime(_dataCheckedAt) < s_dataCheckInterval))
            {
                return;
            }

            _dataCheckedAt = Stopwatch.GetTimestamp();
            if (DataUse.Current is { } data)
            {
                CheckDataLimit(data.ThisMonth.Total);
            }
        }

        /// <summary>Diagnostics can pretend an amount with it.</summary>
        internal void CheckDataLimit(long used)
        {
            var warned = _settings.DataLimitWarned;
            if (DataLimit.Warn(used, _settings.MonthlyDataLimitGigabytes, DateOnly.FromDateTime(TrueTime.Now.LocalDateTime), ref warned) is not { } text)
            {
                return;
            }

            _settings.DataLimitWarned = warned;
            _settings.Save();
            AddSystemMessage(text, ChatMessageKind.Notice);
            Announcer.Announce(text, AnnouncementPriority.Polite);
            DiagnosticsHub.Record("data-limit", text, new { used, limit = _settings.MonthlyDataLimitGigabytes });
        }

        /// <summary>Puts on one of the saved outfits, a favourite if there are several.</summary>
        public async Task WearRandomOutfitAsync()
        {
            using var outfits = new OutfitsViewModel(this);
            await outfits.LoadAsync().ConfigureAwait(true);
            await outfits.WearRandomAsync(preferFavorites: true).ConfigureAwait(true);
            AddSystemMessage(outfits.Status, ChatMessageKind.System);
        }
    }
}
