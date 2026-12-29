using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private uint _regionObjectCapacity;

        public uint RegionObjectCapacity
        {
            get => _regionObjectCapacity;
            private set => SetProperty(ref _regionObjectCapacity, value);
        }

        private void HandleSimStats(SimStatsReceivedEvent stats)
        {
            RegionObjectCapacity = stats.Stats.ObjectCapacity;
            SetAgentRegionFlags(stats.Stats.RegionFlagsExtended ?? stats.Stats.RegionFlags);
            _lastSimStats = stats.Stats.Stats;
            NoteScriptCount(stats.Stats);
        }

        private void HandleTeleportProgress(TeleportProgressEvent progress)
        {
            if (!string.IsNullOrWhiteSpace(progress.Message) && IsTeleportCalledOff == false)
            {
                var stage = DescribeTeleportStage(progress.Message);
                StatusDetail = stage;
                if (IsTeleporting)
                {
                    ShowTeleportStage(stage, progress.Flags);
                }

                if (progress.Message.Contains("fail", StringComparison.OrdinalIgnoreCase)
                    || progress.Message.Contains("cancel", StringComparison.OrdinalIgnoreCase)
                    || progress.Message.Contains("denied", StringComparison.OrdinalIgnoreCase))
                {
                    Announcer.Announce(progress.Message, AnnouncementPriority.Assertive);
                }
            }
        }

        private void HandleRemoteTeleportAccepted(RemoteTeleportAcceptedEvent accepted)
        {
            StatusDetail = "Requesting teleport…";
            if (accepted.DestinationHandle != Client?.Regions.Current?.Handle)
            {
                // One inside the region is over at once (TELEPORT_LOCAL shows no progress either)
                ShowTeleportStage(StatusDetail, null, accepted.DestinationHandle);
            }
        }

        /// <summary>
        /// The object's texture-entry count from its ObjectProperties (one texture id per TE, the simulator's
        /// getNumTEs), or 0 before properties arrive. Feeds Select Next/Previous Face.
        /// </summary>
        public int ResolveObjectFaceCount(Guid objectId)
        {
            return _session.Client?.Objects.TryGetObservedById(objectId, out var snapshot) == true
                ? snapshot.Properties?.TextureIds.Count ?? 0
                : 0;
        }

        /// <summary>
        /// LLAgent::handleTeleportFinished (llagent.cpp:4215-4219), signalled for region and local teleports alike
        /// (LLViewerParcelMgr::onTeleportFinished, llviewerparcelmgr.cpp:2739-2749): with SwitchToSharedEnvAfterTeleport the
        /// personal environment is cleared (LLEnvironment::setSharedEnvironment).
        /// </summary>
        private void SwitchToSharedEnvironmentAfterTeleport()
        {
            // A sky forced under @setenv stays (the reference keeps it in its locked environment)
            if (_settings.SwitchToSharedEnvironmentAfterTeleport && RlvEnvironmentLocked == false)
            {
                ResetPersonalLighting();
            }
        }

        private void HandleLocalTeleportCompleted(LocalTeleportCompletedEvent local)
        {
            StatusDetail = $"Local teleport completed to {local.Teleport.Position.X:0}, {local.Teleport.Position.Y:0}, {local.Teleport.Position.Z:0}.";
            if (local.Teleport.Origin is { } origin)
            {
                RememberTeleportOrigin(local.Teleport.RegionHandle, origin);
            }

            BeginTeleportHistoryArrival(local.Teleport.RegionHandle, RegionName);
            ForceParcelRefresh();
            SwitchToSharedEnvironmentAfterTeleport();
            Announcer.Announce(
                $"Teleported within the region to {local.Teleport.Position.X:0}, {local.Teleport.Position.Y:0}, {local.Teleport.Position.Z:0}.",
                AnnouncementPriority.Polite);
        }

        private void HandleTeleportMessage(TeleportMessageEvent message)
        {
            if (HandleRlvTeleportMessage(message) == true)
            {
                return;
            }

            if (message.Kind == TeleportMessageKind.Offer && AutoDeclines(message) == true)
            {
                return;
            }

            message = message with { SenderName = RlvContactName(message.SenderId, message.SenderName) };
            if (message.Kind is TeleportMessageKind.Offer or TeleportMessageKind.Request
                && message.Godlike == false
                && IsFlood(FloodKind.Request, message.SenderId, message.SenderName))
            {
                return;
            }

            if (HoldsBack(message))
            {
                return;
            }

            switch (message.Kind)
            {
                case TeleportMessageKind.Offer when GoesAlong(message):
                    break;
                case TeleportMessageKind.Offer:
                    TrackTeleportOffer(message);
                    // The sender's place is hidden with the user's own (@showloc), also where the message names it
                    message = message with { Text = RlvFilterText(message.Text, filterNames: false) };
                    var destination = message.RegionPosition is { } position && RlvHidesLocation == false
                        ? $" at {position.X:0}, {position.Y:0}, {position.Z:0}"
                        : string.Empty;
                    var text = $"{message.SenderName} offers you a teleport{destination}."
                        + (string.IsNullOrWhiteSpace(message.Text) ? string.Empty : $" {message.Text}")
                        + (message.RequiresMaturityIncrease ? " This destination requires raising your maturity preference." : string.Empty);
                    AddSystemMessage(text, ChatMessageKind.Notice);
                    Announcer.Announce(text, AnnouncementPriority.Polite);
                    PlayMessageSound(MessageSounds.TeleportOffer);
                    TeleportOfferReceived?.Invoke(this, message);
                    break;
                case TeleportMessageKind.Request:
                    AddSystemMessage($"{message.SenderName} requests a teleport to you. {message.Text}", ChatMessageKind.Notice);
                    Announcer.Announce($"{message.SenderName} requests a teleport to you.", AnnouncementPriority.Polite);
                    TeleportOfferReceived?.Invoke(this, message);
                    break;
                case TeleportMessageKind.Accepted:
                    AddSystemMessage($"{message.SenderName} accepted your teleport offer.", ChatMessageKind.Notice);
                    Announcer.Announce($"{message.SenderName} accepted your teleport offer.", AnnouncementPriority.Polite);
                    break;
                case TeleportMessageKind.Declined:
                    AddSystemMessage($"{message.SenderName} declined your teleport offer.", ChatMessageKind.Notice);
                    break;
            }
        }

        private void HandleTeleportLureBlocked(TeleportLureBlockedEvent blocked)
        {
            var text = $"A teleport lure from {blocked.SenderName} was declined because this avatar's access cannot enter that region.";
            AddSystemMessage(text, ChatMessageKind.Error);
            Announcer.Announce(text, AnnouncementPriority.Assertive);
        }
    }
}
