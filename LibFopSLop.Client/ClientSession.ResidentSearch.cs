using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly QuietReplyAccumulator<Guid, SimAvatarPickerName> _legacyPickerSearches;

        public async Task<IReadOnlyList<SimAvatarPickerName>> SearchResidentsLegacyAsync(string query, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(query);
            var queryId = Guid.NewGuid();
            var completion = new TaskCompletionSource<IReadOnlyList<SimAvatarPickerName>>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_legacyPickerSearches.Begin(queryId, completion) == false)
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
                _legacyPickerSearches.Cancel(queryId);
            }
        }

        private void ObserveLegacyPickerReply(Packet packet)
        {
            if (SimMessages.TryReadAvatarPickerReply(packet.Body, AgentId, out var queryId, out var names) == true)
            {
                _legacyPickerSearches.Add(queryId, names.Where(name => name.AgentId != Guid.Empty));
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
            var lookup = await _services.CapabilitiesHttp!.GetDisplayNamesAsync(context.Grants, agentIds, stop.Token).ConfigureAwait(false);
            if (lookup.BadIds.Count == 0)
            {
                return lookup.Names;
            }

            // bad_ids fall back to UUIDNameRequest, like LLAvatarNameCache (llavatarnamecache.cpp:250-301).
            var legacy = await ResolveAgentNamesAsync(lookup.BadIds, stop.Token).ConfigureAwait(false);
            var names = new List<AvatarDisplayName>(lookup.Names.Count + legacy.Count);
            names.AddRange(lookup.Names);
            names.AddRange(legacy.Select(name => new AvatarDisplayName(name.AgentId,
                (name.FirstName + "." + name.LastName).ToLowerInvariant(), name.FullName, null)));
            return names;
        }

        public async Task<ResidentSearchResult> SearchResidentsAsync(string query, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            return await _services.CapabilitiesHttp!.SearchResidentsAsync(context.Grants, query, stop.Token).ConfigureAwait(false);
        }
    }
}
