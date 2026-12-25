using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// After a region was full: an offer to keep trying, and the tries. Each asks the simulator again, there is no
    /// message that tells of a free place. A teleport the user starts meanwhile ends the tries.
    /// </summary>
    public sealed partial class MainViewModel
    {
        /// <summary>The grid allows six teleports a minute; this leaves room for the user's own.</summary>
        internal static readonly TimeSpan TeleportRetryPause = TimeSpan.FromSeconds(30);

        private static readonly TimeSpan s_teleportRetryLimit = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan s_teleportRetryOfferLife = TimeSpan.FromMinutes(1);

        private string _fullRegionName = string.Empty;
        private string _teleportRetryText = string.Empty;
        private int _fullRegionRequest;
        private int _teleportRetryVersion;
        private bool _isRetryingTeleport;

        /// <summary>What the strip says; empty hides it.</summary>
        public string TeleportRetryText
        {
            get => _teleportRetryText;
            private set
            {
                if (SetProperty(ref _teleportRetryText, value))
                {
                    OnPropertyChanged(nameof(IsTeleportRetryShown));
                }
            }
        }

        public bool IsTeleportRetryShown => _teleportRetryText.Length > 0 && IsTeleporting == false;

        public bool IsRetryingTeleport
        {
            get => _isRetryingTeleport;
            private set
            {
                if (SetProperty(ref _isRetryingTeleport, value))
                {
                    OnPropertyChanged(nameof(TeleportRetryDismissText));
                }
            }
        }

        public string TeleportRetryDismissText => _isRetryingTeleport ? "Stop trying" : "Dismiss";

        internal void OfferTeleportRetry(TeleportRegionFullEvent full)
        {
            if (IsRetryingTeleport || Client is not { } client || client.Teleport.CanTryAgain == false)
            {
                return;
            }

            var name = full.RegionName ?? _neighborRegionNames.GetValueOrDefault(full.DestinationHandle, string.Empty);
            _fullRegionName = name.Length == 0 ? "The region" : RlvLocationText(name);
            _fullRegionRequest = client.Teleport.RequestCount;
            TeleportRetryText = $"{_fullRegionName} is full.";
            DiagnosticsHub.Record("teleport-retry", "Region full.", new { full.DestinationHandle, full.RegionName });
            _ = DropStaleTeleportRetryOfferAsync(++_teleportRetryVersion);
        }

        private async Task DropStaleTeleportRetryOfferAsync(int version)
        {
            await Task.Delay(s_teleportRetryOfferLife).ConfigureAwait(true);
            if (version == _teleportRetryVersion && IsRetryingTeleport == false)
            {
                TeleportRetryText = string.Empty;
            }
        }

        /// <summary>Ends the tries, or takes the offer away.</summary>
        public void StopTeleportRetry()
        {
            _teleportRetryVersion++;
            IsRetryingTeleport = false;
            TeleportRetryText = string.Empty;
        }

        /// <summary>Repeats the refused teleport until it works, fails for another reason, or is stopped.</summary>
        public async Task KeepTryingTeleportAsync(TimeSpan pause)
        {
            if (IsRetryingTeleport || TeleportRetryText.Length == 0)
            {
                return;
            }

            var version = ++_teleportRetryVersion;
            IsRetryingTeleport = true;
            var giveUp = DateTimeOffset.UtcNow + s_teleportRetryLimit;
            for (var attempt = 1; ; attempt++)
            {
                for (var next = DateTimeOffset.UtcNow + pause; next > DateTimeOffset.UtcNow;)
                {
                    var seconds = Math.Ceiling((next - DateTimeOffset.UtcNow).TotalSeconds);
                    TeleportRetryText = $"{_fullRegionName} is full. Try {attempt} in {seconds:0} s.";
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(1, pause.TotalSeconds))).ConfigureAwait(true);
                    if (version != _teleportRetryVersion)
                    {
                        return;
                    }
                }

                if (Client is not { } client || State != SessionState.Connected || client.Teleport.RequestCount != _fullRegionRequest)
                {
                    // Signed out, or on the way elsewhere
                    StopTeleportRetry();
                    return;
                }

                if (await TryTeleportAgainAsync(client, attempt).ConfigureAwait(true) == false || version != _teleportRetryVersion)
                {
                    if (version == _teleportRetryVersion)
                    {
                        StopTeleportRetry();
                    }

                    return;
                }

                if (DateTimeOffset.UtcNow >= giveUp)
                {
                    StopTeleportRetry();
                    AddSystemMessage($"{_fullRegionName} is still full. No longer trying.", ChatMessageKind.System);
                    return;
                }
            }
        }

        /// <returns>True when it is worth another try.</returns>
        private async Task<bool> TryTeleportAgainAsync(SecondLifeClient client, int attempt)
        {
            try
            {
                var entered = await client.Teleport.TryAgainAsync(_sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("teleport-retry", "Arrived.", new { attempt, entered.Name });
                MovementStatus = $"Arrived in {RlvLocationText(entered.Name)}.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Assertive);
                return false;
            }
            catch (RemoteTeleportException exception) when (exception.IsRegionFull || exception.Code == RemoteTeleportException.RateLimited)
            {
                DiagnosticsHub.Record("teleport-retry", "Still full.", new { attempt, exception.Code, exception.Detail });
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("teleport-retry", "Stopped by an error.", new { attempt, error = exception.Message });
                ReportError(exception);
                return false;
            }
        }
    }
}
