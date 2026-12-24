using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private readonly Dictionary<Guid, int> _objectPayPrices = [];
        private string _worldTimeText = "SLT —";
        private string _simStatsText = "No statistics received.";
        private string _regionEconomyText = string.Empty;
        private uint _regionObjectCapacity;

        public string WorldTimeText
        {
            get => _worldTimeText;
            private set => SetProperty(ref _worldTimeText, value);
        }

        public string SimStatsText
        {
            get => _simStatsText;
            private set => SetProperty(ref _simStatsText, value);
        }

        public string RegionEconomyText
        {
            get => _regionEconomyText;
            private set => SetProperty(ref _regionEconomyText, value);
        }

        public uint RegionObjectCapacity
        {
            get => _regionObjectCapacity;
            private set => SetProperty(ref _regionObjectCapacity, value);
        }

        public int GetObjectPayPrice(Guid objectId)
        {
            return _objectPayPrices.TryGetValue(objectId, out var price) ? price : 0;
        }

        private void HandleWorldTime(WorldTimeReceivedEvent worldTime)
        {
            var secondsPerDay = worldTime.Time.SecPerDay == 0 ? 14400u : worldTime.Time.SecPerDay;
            var seconds = worldTime.Time.UsecSinceStart / 1_000_000.0 % secondsPerDay;
            var totalMinutes = seconds / secondsPerDay * 24 * 60;
            var hours = (int)(totalMinutes / 60) % 24;
            var minutes = (int)totalMinutes % 60;
            WorldTimeText = $"SLT {hours:00}:{minutes:00}";
        }

        private void HandleSimStats(SimStatsReceivedEvent stats)
        {
            RegionObjectCapacity = stats.Stats.ObjectCapacity;
            SetAgentRegionFlags(stats.Stats.RegionFlagsExtended ?? stats.Stats.RegionFlags);
            _lastSimStats = stats.Stats.Stats;
            var extra = stats.Stats.RegionFlags != 0 ? $" Region flags {stats.Stats.RegionFlags:X}." : string.Empty;
            SimStatsText = $"{stats.Stats.Stats.Count} statistics received. Object capacity {stats.Stats.ObjectCapacity:N0}.{extra}";
        }

        private void HandleRegionEconomy(RegionEconomyEvent economy)
        {
            var value = economy.Economy;
            RegionEconomyText = $"Upload L${value.PriceUpload:N0}; group creation L${value.PriceGroupCreate:N0}; objects {value.ObjectCount:N0} of {value.ObjectCapacity:N0}.";
        }

        private void HandleObjectPayPrice(ObjectPayPriceEvent payPrice)
        {
            _objectPayPrices[payPrice.Price.ObjectId] = payPrice.Price.DefaultPayPrice;
        }

        private void HandleTeleportProgress(TeleportProgressEvent progress)
        {
            if (!string.IsNullOrWhiteSpace(progress.Message))
            {
                StatusDetail = progress.Message;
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
            StatusDetail = $"Teleport accepted to {accepted.Position.X:0}, {accepted.Position.Y:0}, {accepted.Position.Z:0}.";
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

            switch (message.Kind)
            {
                case TeleportMessageKind.Offer:
                    TrackTeleportOffer(message);
                    var destination = message.RegionPosition is { } position
                        ? $" at {position.X:0}, {position.Y:0}, {position.Z:0}"
                        : string.Empty;
                    var text = $"{message.SenderName} offers you a teleport{destination}."
                        + (string.IsNullOrWhiteSpace(message.Text) ? string.Empty : $" {message.Text}")
                        + (message.RequiresMaturityIncrease ? " This destination requires raising your maturity preference." : string.Empty);
                    AddSystemMessage(text, ChatMessageKind.Notice);
                    Announcer.Announce(text, AnnouncementPriority.Polite);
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
