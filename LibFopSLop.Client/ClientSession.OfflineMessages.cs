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
            }

            return messages;
        }

        public Task RequestLegacyOfflineMessagesAsync(CancellationToken token)
        {
            var login = _login!;
            return Objects.SendAsync(MessageId.RetrieveInstantMessages, SimMessages.RetrieveInstantMessages(login.Agent, login.Session), token);
        }
    }
}
