using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record OfflineMessageReceivedEvent(OfflineMessage Message) : ClientEvent;

    internal sealed partial class ClientSession
    {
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
