using LibFopSLop.Avalonia.Audio;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Asks the map about the watched regions once a minute and says when one goes down or comes back.</summary>
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan s_regionWatchInterval = TimeSpan.FromMinutes(1);
        private RegionWatch? _regionWatch;
        private DateTimeOffset _nextRegionWatch;
        private bool _regionWatchRunning;

        public event EventHandler? RegionWatchChanged;

        public RegionWatch RegionWatch
        {
            get
            {
                if (_regionWatch is null)
                {
                    _regionWatch = new RegionWatch();
                    foreach (var name in _settings.WatchedRegions)
                    {
                        _regionWatch.Add(name, DateTimeOffset.Now);
                    }
                }

                return _regionWatch;
            }
        }

        /// <summary>Watches a region the map knows. Returns what went wrong, or null.</summary>
        public async Task<string?> WatchRegionAsync(string name)
        {
            name = name.Trim();
            if (_session.Client is not { } client)
            {
                return "Sign in first.";
            }

            if (name.Length == 0)
            {
                return "Type the name of a region.";
            }

            if (RegionWatch.Contains(name))
            {
                return $"{name} is on the list already.";
            }

            if (RegionWatch.Regions.Count >= RegionWatch.Largest)
            {
                return $"The list is full: {RegionWatch.Largest} regions.";
            }

            try
            {
                var region = await client.Map.GetRegionAsync(name, _sessionLifetime.Token).ConfigureAwait(true);
                if (RegionWatch.Add(region.Name, DateTimeOffset.Now))
                {
                    RegionWatch.Report(region.Name, region, DateTimeOffset.Now);
                    SaveRegionWatch();
                }

                return null;
            }
            catch (Exception exception) when (exception is MapException or ArgumentException or InvalidOperationException)
            {
                return $"The map does not know a region named {name}.";
            }
            catch (OperationCanceledException)
            {
                return "The search was cancelled.";
            }
        }

        public void StopWatchingRegion(string name)
        {
            if (RegionWatch.Remove(name))
            {
                SaveRegionWatch();
            }
        }

        private void SaveRegionWatch()
        {
            _settings.WatchedRegions = [.. RegionWatch.Regions.Select(static region => region.Name)];
            _settings.Save();
            RegionWatchChanged?.Invoke(this, EventArgs.Empty);
        }

        private void TickRegionWatch()
        {
            if (_regionWatchRunning || RegionWatch.Regions.Count == 0 || DateTimeOffset.UtcNow < _nextRegionWatch)
            {
                return;
            }

            _ = CheckWatchedRegionsAsync();
        }

        /// <summary>Asks about every watched region, one after the other.</summary>
        public async Task CheckWatchedRegionsAsync()
        {
            if (_regionWatchRunning || _session.Client is not { } client)
            {
                return;
            }

            _regionWatchRunning = true;
            try
            {
                foreach (var name in RegionWatch.Regions.Select(static region => region.Name).ToArray())
                {
                    MapRegion region;
                    try
                    {
                        region = await client.Map.GetRegionAsync(name, _sessionLifetime.Token).ConfigureAwait(true);
                    }
                    catch (MapException exception)
                    {
                        // No answer says nothing about the region
                        DiagnosticsHub.Record("region-watch", "No answer about a region.", new { name, exception.Code });
                        continue;
                    }

                    if (ReferenceEquals(client, _session.Client) == false)
                    {
                        return;
                    }

                    ReportWatchedRegion(name, region);
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException or ObjectDisposedException)
            {
                // Signed out or between regions; the next round asks again
            }
            finally
            {
                _regionWatchRunning = false;
                _nextRegionWatch = DateTimeOffset.UtcNow + s_regionWatchInterval;
            }

            RegionWatchChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Also the diagnostics' way to act out a region going down.</summary>
        internal void ReportWatchedRegion(string name, MapRegion region)
        {
            if (RegionWatch.Report(name, region, DateTimeOffset.Now) == false)
            {
                return;
            }

            var isOnline = RegionWatch.StateOf(region) == RegionState.Online;
            var text = isOnline ? $"{region.Name} is back online." : $"{region.Name} is offline.";
            AddSystemMessage(text, ChatMessageKind.Notice);
            Announcer.Announce(text, AnnouncementPriority.Polite);
            RequestAttention("region watch");
            if (IsDoNotDisturbOn() == false)
            {
                PlayUiSoundEvent(SoundIds.UiAlert, "regionWatch");
            }

            DiagnosticsHub.Record("region-watch", text, new { region.Name, isOnline });
            RegionWatchChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ForgetRegionWatch()
        {
            _nextRegionWatch = default;
            _regionWatch?.Forget(DateTimeOffset.Now);
            RegionWatchChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
