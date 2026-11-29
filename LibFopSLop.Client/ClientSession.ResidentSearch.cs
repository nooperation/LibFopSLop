using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, TaskCompletionSource<IReadOnlyList<SimAvatarPickerName>>> _legacyPickerSearches = new();

        public async Task<IReadOnlyList<SimAvatarPickerName>> SearchResidentsLegacyAsync(string query, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(query);
            var queryId = Guid.NewGuid();
            var completion = new TaskCompletionSource<IReadOnlyList<SimAvatarPickerName>>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_legacyPickerSearches.TryAdd(queryId, completion) == false)
            {
                throw new InvalidOperationException("The legacy picker query id is already in use.");
            }

            try
            {
                var login = _login!;
                await SendRawAsync(MessageId.AvatarPickerRequest, SimMessages.AvatarPickerRequest(login.Agent, login.Session, queryId, query),
                    true, false, token).ConfigureAwait(false);
                return await completion.Task.WaitAsync(TimeSpan.FromSeconds(20), _services.Time, token).ConfigureAwait(false);
            }
            finally
            {
                _legacyPickerSearches.TryRemove(queryId, out _);
            }
        }

        private void ObserveLegacyPickerReply(Packet packet)
        {
            if (SimMessages.TryReadAvatarPickerReply(packet.Body, AgentId, out var queryId, out var names) == true
                && _legacyPickerSearches.TryGetValue(queryId, out var completion) == true)
            {
                completion.TrySetResult(names.Where(name => name.AgentId != Guid.Empty).ToArray());
            }
        }
        public async Task<AvatarDisplayName> GetResidentNameAsync(Guid agentId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            return await _services.CapabilitiesHttp!.GetDisplayNameAsync(context.Grants, agentId, stop.Token).ConfigureAwait(false);
        }

        public async Task<IReadOnlyList<AvatarDisplayName>> GetResidentNamesAsync(IReadOnlyList<Guid> agentIds, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            return await _services.CapabilitiesHttp!.GetDisplayNamesAsync(context.Grants, agentIds, stop.Token).ConfigureAwait(false);
        }

        public async Task<ResidentSearchResult> SearchResidentsAsync(string query, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            return await _services.CapabilitiesHttp!.SearchResidentsAsync(context.Grants, query, stop.Token).ConfigureAwait(false);
        }
    }
}
