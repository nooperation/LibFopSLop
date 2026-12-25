using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// The strip shown while a teleport to another region is under way: how far it is, and a way to call it off. The
    /// official viewer covers the screen (display_startup teleport states, llviewerdisplay.cpp:315-409); here the world
    /// and the chat stay usable.
    /// </summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Longer than the 45 s a teleport may take, so a strip nobody takes down does not stay.</summary>
        private static readonly TimeSpan s_teleportStripLimit = TimeSpan.FromSeconds(60);

        private static readonly TimeSpan s_teleportCalledOffQuiet = TimeSpan.FromSeconds(10);

        private bool _isTeleporting;
        private bool _teleportCancelAllowed;
        private string _teleportStripName = string.Empty;
        private string _teleportStage = string.Empty;
        private int _teleportStripVersion;
        private DateTimeOffset _teleportCalledOffAt;

        public bool IsTeleporting
        {
            get => _isTeleporting;
            private set
            {
                if (SetProperty(ref _isTeleporting, value))
                {
                    OnPropertyChanged(nameof(IsTeleportRetryShown));
                }
            }
        }

        public string TeleportText => _teleportStripName.Length == 0
            ? $"Teleporting: {_teleportStage}"
            : $"Teleporting to {RlvLocationText(_teleportStripName)}: {_teleportStage}";

        /// <summary>
        /// False once the teleport may not be called off: the simulator says so (TELEPORT_FLAGS_DISABLE_CANCEL), or an RLV
        /// script forced it.
        /// </summary>
        public bool CanCancelTeleport => _isTeleporting && _teleportCancelAllowed && Client?.Teleport.IsForced != true;

        /// <summary>
        /// Whether the user has just called a teleport off. The simulator still sends the stages it had under way and then
        /// TeleportFailed (live, 2026-12-24), none of which is news.
        /// </summary>
        private bool IsTeleportCalledOff => DateTimeOffset.UtcNow - _teleportCalledOffAt < s_teleportCalledOffQuiet;

        public async Task CancelTeleportAsync()
        {
            if (Client is not { } client || CanCancelTeleport == false)
            {
                return;
            }

            try
            {
                await client.Teleport.CancelAsync(_sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (InvalidOperationException)
            {
                // It finished first
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>The official text for a progress message, which arrives as a name (teleport_strings.xml "progress").</summary>
        internal static string DescribeTeleportStage(string message)
        {
            return message.Trim() switch
            {
                "sending_dest" => "Sending to destination.",
                "redirecting" => "Redirecting to a different location.",
                "relaying" => "Relaying to destination.",
                "sending_home" => "Sending home location request.",
                "sending_landmark" => "Sending landmark location request.",
                "completing" => "Completing teleport.",
                "resolving" => "Resolving destination.",
                "contacting" => "Contacting new region.",
                "arriving" => "Arriving…",
                "requesting" => "Requesting teleport…",
                "pending" => "Pending teleport…",
                var other => other,
            };
        }

        /// <param name="stage">What is happening now.</param>
        /// <param name="flags">The simulator's teleport flags, or null when it has not spoken yet.</param>
        /// <param name="regionHandle">The destination, when it is known.</param>
        private void ShowTeleportStage(string stage, uint? flags, ulong regionHandle = 0)
        {
            if (flags is null)
            {
                // A new request of ours
                _teleportCalledOffAt = default;
            }
            else if (IsTeleportCalledOff || (flags & TeleportFlags.WithinRegion) != 0)
            {
                // Called off, or a hop inside the region, which is over at once (TELEPORT_LOCAL shows no progress either)
                return;
            }

            if (IsTeleporting == false)
            {
                _teleportStripName = string.Empty;
                _teleportCancelAllowed = true;
            }

            if (regionHandle != 0)
            {
                _teleportStripName = _neighborRegionNames.GetValueOrDefault(regionHandle, string.Empty);
                if (_teleportStripName.Length == 0)
                {
                    _ = NameTeleportDestinationAsync(regionHandle);
                }
            }

            if (flags is { } known)
            {
                _teleportCancelAllowed = (known & TeleportFlags.DisableCancel) == 0;
            }

            _teleportStage = stage;
            IsTeleporting = true;
            RaiseTeleportStrip();
            DiagnosticsHub.Record("teleport", "Teleport stage.", new { stage, flags, text = TeleportText, canCancel = CanCancelTeleport });
            _ = HideStaleTeleportStripAsync(++_teleportStripVersion);
        }

        private async Task NameTeleportDestinationAsync(ulong regionHandle)
        {
            try
            {
                if (Client is { } client
                    && await client.Map.GetRegionByHandleAsync(regionHandle, _sessionLifetime.Token).ConfigureAwait(true) is { } region
                    && IsTeleporting && _teleportStripName.Length == 0)
                {
                    _teleportStripName = region.Name;
                    RaiseTeleportStrip();
                }
            }
            catch (Exception)
            {
                // The strip does without the name
            }
        }

        private void HandleRemoteTeleportCancelled(RemoteTeleportCancelledEvent cancelled)
        {
            _nextRegionEntryIsTeleport = false;
            HideTeleportStrip();
            if (cancelled.Code == "TeleportCancelledByCaller")
            {
                _teleportCalledOffAt = DateTimeOffset.UtcNow;
            }
            else if (IsTeleportCalledOff || (IsRetryingTeleport && cancelled.Code == "TeleportFailed"))
            {
                return;
            }

            StatusDetail = cancelled.Code switch
            {
                "TeleportCancelledByCaller" => "Teleport cancelled.",
                "TeleportFailed" => "The teleport failed.",
                _ => "The teleport did not finish in time.",
            };
            if (MovementStatus.StartsWith("Teleporting to", StringComparison.Ordinal))
            {
                MovementStatus = StatusDetail;
            }

            Announcer.Announce(StatusDetail, AnnouncementPriority.Polite);
        }

        private void HideTeleportStrip()
        {
            if (IsTeleporting == false)
            {
                return;
            }

            _teleportStripVersion++;
            IsTeleporting = false;
            RaiseTeleportStrip();
        }

        private async Task HideStaleTeleportStripAsync(int version)
        {
            await Task.Delay(s_teleportStripLimit).ConfigureAwait(true);
            if (version == _teleportStripVersion)
            {
                HideTeleportStrip();
            }
        }

        private void RaiseTeleportStrip()
        {
            OnPropertyChanged(nameof(TeleportText));
            OnPropertyChanged(nameof(CanCancelTeleport));
        }
    }
}
