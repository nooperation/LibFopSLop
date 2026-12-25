using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record OfflineMessageReceivedEvent(OfflineMessage Message) : ClientEvent;

    /// <summary>How the viewer-equivalent offline-message request was resolved.</summary>
    public sealed record OfflineMessageRetrieval(string Method, IReadOnlyList<OfflineMessage> Messages, string? FallbackReason)
    {
        public override string ToString()
        {
            return nameof(OfflineMessageRetrieval);
        }
    }

    internal sealed partial class ClientSession
    {
        private int _offlineMessagesChosen;
        private int _offlineAutoRequestStarted;

        /// <summary>
        /// Matches the idle poll of LLIMProcessing::requestOfflineMessages (llimprocessing.cpp:1540-1571): once the region
        /// has capabilities and the mute list finished loading (or gave up), request offline messages automatically.
        /// </summary>
        internal void TryAutoRequestOfflineMessages()
        {
            if (_ready == false || _closing == true || _regionContext is null || _muteListSatisfied == false)
            {
                return;
            }

            if (Interlocked.Exchange(ref _offlineAutoRequestStarted, 1) != 0)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await RetrieveOfflineMessagesAsync(allowLegacyFallback: true, _stopToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is GridException or ObjectException or OperationCanceledException)
                {
                    // The viewer only logs a failed offline retrieval; the caller can still request it manually.
                }
            });
        }

        /// <summary>
        /// Matches LLIMProcessing::requestOfflineMessages: use ReadOfflineMsgs only when AcceptFriendship and
        /// AcceptGroupInvite are also present, otherwise send the legacy request. A capability failure falls back to
        /// the legacy request. The choice is made once per session; later calls report AlreadyRequested.
        /// </summary>
        public async Task<OfflineMessageRetrieval> RetrieveOfflineMessagesAsync(bool allowLegacyFallback, CancellationToken token)
        {
            if (Interlocked.Exchange(ref _offlineMessagesChosen, 1) != 0)
            {
                return new OfflineMessageRetrieval("AlreadyRequested", Array.Empty<OfflineMessage>(), null);
            }

            var grants = GetRegionContext().Grants;
            if (grants.Contains("ReadOfflineMsgs") == false || grants.Contains("AcceptFriendship") == false
                || grants.Contains("AcceptGroupInvite") == false)
            {
                await RequestLegacyOfflineMessagesAsync(token).ConfigureAwait(false);
                return new OfflineMessageRetrieval("Legacy", Array.Empty<OfflineMessage>(), "MissingOfflineCapability");
            }

            try
            {
                var messages = await FetchOfflineMessagesAsync(token).ConfigureAwait(false);
                return new OfflineMessageRetrieval("Capability", messages, null);
            }
            catch (GridException error) when (allowLegacyFallback == true)
            {
                await RequestLegacyOfflineMessagesAsync(token).ConfigureAwait(false);
                return new OfflineMessageRetrieval("LegacyFallback", Array.Empty<OfflineMessage>(), error.Code.ToString());
            }
        }

        public async Task<IReadOnlyList<OfflineMessage>> FetchOfflineMessagesAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var messages = await WithCapabilityRefreshAsync(context,
                (grants, ct) => (_services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured."))
                    .GetOfflineMessagesAsync(grants, ct),
                linked.Token).ConfigureAwait(false);
            foreach (var message in messages)
            {
                _events.TryWrite(new OfflineMessageReceivedEvent(message));
                DeliverOfflineMessage(message);
            }

            return messages;
        }

        /// <summary>
        /// Feeds a capability row through the same ImprovedInstantMessage pipeline as live traffic, so offline
        /// friendship, inventory, group-invite and lure offers can be answered through the normal offer APIs
        /// (llimprocessing.cpp:1680-1708).
        /// </summary>
        private void DeliverOfflineMessage(OfflineMessage message)
        {
            if (_login is not { } login || message.Dialog is < 0 or > byte.MaxValue)
            {
                return;
            }

            var bucket = message.BinaryBucket.Length == 0 ? new byte[] { 0 } : message.BinaryBucket.ToArray();
            var instant = new SimInstantMessage(
                message.FromAgentId,
                message.ToAgentId,
                message.SessionId,
                (InstantDialog)(byte)message.Dialog,
                message.FromAgentName,
                message.Message,
                message.FromGroup)
            {
                IsOffline = message.Offline != 0,
            };
            var body = SimMessages.OfflineInstantMessageBody(instant, bucket, unchecked((uint)message.ParentEstateId), message.RegionId, message.Position, message.Timestamp);
            PublishInstantMessage(body, login.Agent, login.RegionHandle, message.AssetId, message.Metadata);
        }

        public Task RequestLegacyOfflineMessagesAsync(CancellationToken token)
        {
            var login = _login!;
            return Objects.SendAsync(MessageId.RetrieveInstantMessages, SimMessages.RetrieveInstantMessages(login.Agent, login.Session), token);
        }
    }
}
