using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>Lists the account's persistent-chat conversations through PersistentChatConversationsRequest.</summary>
        public async Task<IReadOnlyList<PersistentChatConversation>> GetPersistentChatConversationsAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var rows = await _services.CapabilitiesHttp!.GetPersistentChatConversationsAsync(context.Grants, AgentId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return rows;
        }

        /// <summary>Reads one page of service-side direct-message history through PersistentChatHistoryRequest.</summary>
        public async Task<PersistentChatPage> GetPersistentChatHistoryAsync(Guid residentId, string? beforeMessageId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(residentId, AgentId);
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var page = await _services.CapabilitiesHttp!.GetPersistentChatHistoryAsync(context.Grants, AgentId, residentId, beforeMessageId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return page;
        }
    }
}
