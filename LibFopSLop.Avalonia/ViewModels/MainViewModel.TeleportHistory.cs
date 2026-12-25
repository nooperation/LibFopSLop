using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Teleport history (<c>LLTeleportHistory</c>/<c>LLTeleportHistoryStorage</c>): a row at login and at every
    /// teleport arrival (not walking crossings), titled "Parcel, Region" (<c>LOCATION_FORMAT_NORMAL</c>). Parcel
    /// properties arrive after the agent does, so an arrival waits for the region's parcel (at most 15 s, then the
    /// region name alone). The UI thread owns the store; saves write a serialized copy on the thread pool.
    /// </summary>
    public sealed partial class MainViewModel
    {
        // The agent-parcel request after an arrival has a 15 s timeout (RefreshParcelAsync); wait as long for its name.
        private static readonly TimeSpan TeleportHistoryTitleWait = TimeSpan.FromSeconds(15);
        private readonly TeleportHistoryStore _teleportHistory = new();
        private string? _teleportHistoryPath;
        private PendingHistoryArrival? _pendingHistoryArrival;
        private Task _teleportHistorySave = Task.CompletedTask;

        private bool _teleportHistoryLoaded;

        private ulong _currentParcelRegionHandle;

        private TeleportHistoryEntry? _teleportOrigin;

        /// <summary>The agent's place at the last world tick: at a region change the new one is known already.</summary>
        private AvatarLocation? _lastSeenLocation;

        private sealed record PendingHistoryArrival(ulong RegionHandle, string RegionName, DateTimeOffset Arrived)
        {
            /// <summary>The agent's position the first time it was seen in the arrival region.</summary>
            public Vector3? Position { get; set; }
        }

        public TeleportHistoryStore TeleportHistory => _teleportHistory;

        public event EventHandler? TeleportHistoryRequested;

        public void RequestTeleportHistory()
        {
            TeleportHistoryRequested?.Invoke(this, EventArgs.Empty);
        }

        private async Task LoadTeleportHistoryAsync()
        {
            _teleportOrigin = null;
            _lastSeenLocation = null;
            _teleportHistory.Clear();
            _teleportHistoryLoaded = false;
            var path = Path.Combine(ViewerPaths.AccountDirectory(_settings.PathAccountName), TeleportHistoryStore.FileName);
            _teleportHistoryPath = path;
            try
            {
                var lines = await Task.Run(() => File.Exists(path) ? File.ReadAllLines(path) : []).ConfigureAwait(true);
                if (_teleportHistoryPath == path)
                {
                    _teleportHistory.Load(lines);
                    _teleportHistoryLoaded = true;
                }

                DiagnosticsHub.Record("teleport-history", "Teleport history loaded.", new { rows = _teleportHistory.Count });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsHub.Record("teleport-history", "Teleport history unavailable.", new { error = exception.Message });
            }
        }

        /// <summary>Starts a pending row for an arrival (login or teleport) in <paramref name="regionHandle"/>.</summary>
        private void BeginTeleportHistoryArrival(ulong regionHandle, string regionName)
        {
            if (_teleportHistoryLoaded && _pendingHistoryArrival is { } unfinished)
            {
                // Another teleport began before the last arrival was named; keep that row with what is known.
                CommitTeleportHistoryArrival(unfinished, KnownParcelName(unfinished));
            }

            _pendingHistoryArrival = new PendingHistoryArrival(regionHandle, regionName, DateTimeOffset.UtcNow);
        }

        private string? KnownParcelName(PendingHistoryArrival pending)
        {
            return CurrentParcel is { } parcel && _currentParcelRegionHandle == pending.RegionHandle ? parcel.Name : null;
        }

        /// <summary>
        /// Called for every agent-parcel update with the region it describes; a parcel of the pending arrival's region
        /// completes the arrival with its name.
        /// </summary>
        private void OnParcelChangedForTeleportHistory(ulong regionHandle)
        {
            _currentParcelRegionHandle = regionHandle;
            if (_pendingHistoryArrival is { } waiting)
            {
                DiagnosticsHub.Record("teleport-history", "Parcel update while an arrival is pending.", new
                {
                    parcelRegion = regionHandle,
                    arrivalRegion = waiting.RegionHandle,
                    parcel = CurrentParcel?.Name,
                    loaded = _teleportHistoryLoaded,
                });
            }

            if (_teleportHistoryLoaded
                && _pendingHistoryArrival is { } pending
                && regionHandle == pending.RegionHandle
                && CurrentParcel is { } parcel)
            {
                CommitTeleportHistoryArrival(pending, parcel.Name);
            }
        }

        /// <summary>
        /// World-timer check: notes the arrival position once the agent is reported in the arrival region, and commits
        /// a pending arrival with the region name alone after the wait.
        /// </summary>
        private void TickTeleportHistory()
        {
            _lastSeenLocation = Client?.Avatar.Location ?? _lastSeenLocation;
            if (_pendingHistoryArrival is not { } pending)
            {
                return;
            }

            CaptureArrivalPosition(pending);
            if (_teleportHistoryLoaded == false || DateTimeOffset.UtcNow - pending.Arrived < TeleportHistoryTitleWait)
            {
                return;
            }

            // The region's parcel may have arrived before the arrival was noted (or, for a local teleport inside one
            // parcel, not changed at all); any parcel known to belong to the arrival region names it.
            CommitTeleportHistoryArrival(pending, KnownParcelName(pending));
        }

        private void CaptureArrivalPosition(PendingHistoryArrival pending)
        {
            if (pending.Position is null
                && Client?.Avatar.Location is { } location
                && location.RegionHandle == pending.RegionHandle)
            {
                pending.Position = location.Position;
            }
        }

        private void CommitTeleportHistoryArrival(PendingHistoryArrival pending, string? parcelName)
        {
            _pendingHistoryArrival = null;
            CaptureArrivalPosition(pending);
            if (_teleportHistoryPath is null || pending.Position is not { } position)
            {
                return;
            }

            // RLV @showloc: the arrival is not recorded (llteleporthistory.cpp stores a hidden, zeroed row that the
            // persistent list leaves out)
            if (_rlv is { Enabled: true } rlv && rlv.Permissions.CanShowLoc() == false)
            {
                DiagnosticsHub.Record("teleport-history", "Teleport history row skipped under @showloc.", new { rows = _teleportHistory.Count });
                return;
            }

            var regionName = string.IsNullOrWhiteSpace(pending.RegionName) ? RegionName : pending.RegionName;
            var title = string.IsNullOrWhiteSpace(parcelName) ? regionName : $"{parcelName}, {regionName}";
            var originX = (double)(pending.RegionHandle >> 32);
            var originY = (double)(pending.RegionHandle & 0xFFFFFFFFUL);
            _teleportHistory.Add(new TeleportHistoryEntry(
                title,
                originX + position.X,
                originY + position.Y,
                position.Z,
                pending.Arrived)
            {
                RegionName = regionName,
            });
            DiagnosticsHub.Record("teleport-history", "Teleport history row added.", new { title, rows = _teleportHistory.Count });
            SaveTeleportHistory();
        }

        public void RemoveTeleportHistoryEntry(TeleportHistoryEntry entry)
        {
            if (_teleportHistory.Remove(entry))
            {
                SaveTeleportHistory();
            }
        }

        public void ClearTeleportHistory()
        {
            _teleportHistory.Clear();
            SaveTeleportHistory();
        }

        public async Task TeleportToHistoryEntryAsync(TeleportHistoryEntry entry)
        {
            if (Client is not { } client)
            {
                return;
            }

            StopResidentPursuitForManualMovement();
            try
            {
                MovementStatus = $"Teleporting to {entry.Title}…";
                var entered = await client.Teleport
                    .ToRegionAsync(entry.RegionHandle, entry.LocalPosition, Vector3.UnitX, _sessionLifetime.Token)
                    .ConfigureAwait(true);
                MovementStatus = $"Arrived in {entered.Name}.";
                Announcer.Announce($"Arrived in {entered.Name}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>Whether there is a teleport to go back from.</summary>
        public bool CanTeleportBack => _teleportOrigin is not null && IsConnected;

        /// <summary>Goes back to the spot the last teleport left from. That is a teleport too, so doing it twice returns.</summary>
        public Task TeleportBackAsync()
        {
            return _teleportOrigin is { } origin ? TeleportToHistoryEntryAsync(origin) : Task.CompletedTask;
        }

        private void RememberTeleportOrigin(ulong regionHandle, Vector3 position)
        {
            // RLV @showloc: the name of the place stays out of sight, as in the history
            var title = _rlv is { Enabled: true } rlv && rlv.Permissions.CanShowLoc() == false ? "the last place" : RegionName;
            _teleportOrigin = new TeleportHistoryEntry(
                title,
                (double)(regionHandle >> 32) + position.X,
                (double)(regionHandle & 0xFFFFFFFFUL) + position.Y,
                position.Z,
                DateTimeOffset.UtcNow);
            TeleportBackCommand.RaiseCanExecuteChanged();
            DiagnosticsHub.Record("teleport-history", "Teleport origin kept.", new { title, x = position.X, y = position.Y, z = position.Z });
        }

        public void ShowTeleportHistoryEntryOnMap(TeleportHistoryEntry entry)
        {
            var handle = entry.RegionHandle;
            var (gridX, gridY) = RegionDistance.GridFromHandle(handle);
            var local = entry.LocalPosition;
            RequestMapFocus(new LandmarkTarget(entry.Title, entry.RegionName, handle, gridX, gridY, local.X, local.Y, local.Z)
            {
                MarkerLabel = entry.Title,
            });
        }

        /// <summary>The SLurl for a row whose region name is known; empty otherwise.</summary>
        public static string TeleportHistorySlurl(TeleportHistoryEntry entry)
        {
            if (entry.RegionName.Length == 0)
            {
                return string.Empty;
            }

            var local = entry.LocalPosition;
            return $"https://maps.secondlife.com/secondlife/{Uri.EscapeDataString(entry.RegionName)}/{(int)local.X}/{(int)local.Y}/{(int)local.Z}";
        }

        private void SaveTeleportHistory()
        {
            if (_teleportHistoryPath is not { } path)
            {
                return;
            }

            var lines = _teleportHistory.Serialize();
            var previous = _teleportHistorySave;
            _teleportHistorySave = Task.Run(async () =>
            {
                await previous.ConfigureAwait(false);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var temporary = path + ".tmp";
                    await File.WriteAllLinesAsync(temporary, lines).ConfigureAwait(false);
                    File.Move(temporary, path, overwrite: true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    DiagnosticsHub.Record("teleport-history", "Teleport history save failed.", new { error = exception.Message });
                }
            });
        }
    }
}
