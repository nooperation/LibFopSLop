using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly QuietReplyAccumulator<Guid, SimAvatarPickerName> _legacyPickerSearches;
        private static readonly TimeSpan s_legacyDisplayNameLifetime = TimeSpan.FromMinutes(20);

        internal AvatarDisplayName? FindDisplayName(Guid agentId) => _nameCache.FindDisplayName(agentId, evenOld: true);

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
                await SendRawAsync(MessageId.AvatarPickerRequest, SimMessages.AvatarPickerRequest(login.Agent, login.Session, queryId, query), true, false, token).ConfigureAwait(false);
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
            if (_nameCache.FindDisplayName(agentId) is { } cached)
            {
                return cached;
            }

            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var result = await _services.CapabilitiesHttp!.GetDisplayNameWithLifetimeAsync(context.Grants, agentId, stop.Token)
                .ConfigureAwait(false);
            _nameCache.Add(result.Name, result.CacheLifetime);
            return result.Name;
        }

        public async Task<IReadOnlyList<AvatarDisplayName>> GetResidentNamesAsync(IReadOnlyList<Guid> agentIds, CancellationToken token)
        {
            var unique = agentIds.Distinct().ToArray();
            var namesById = new Dictionary<Guid, AvatarDisplayName>(unique.Length);
            var missing = new List<Guid>();
            foreach (var id in unique)
            {
                if (_nameCache.FindDisplayName(id) is { } cached)
                {
                    namesById[id] = cached;
                }
                else
                {
                    missing.Add(id);
                }
            }

            if (missing.Count > 0)
            {
                var context = GetRegionContext();
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
                var lookup = await _services.CapabilitiesHttp!.GetDisplayNamesAsync(context.Grants, missing, stop.Token)
                    .ConfigureAwait(false);
                foreach (var name in lookup.Names)
                {
                    namesById[name.AgentId] = name;
                    _nameCache.Add(name, lookup.CacheLifetime);
                }

                if (lookup.BadIds.Count > 0)
                {
                    // bad_ids fall back to UUIDNameRequest, like LLAvatarNameCache (llavatarnamecache.cpp:250-301).
                    IReadOnlyList<CachedAgentName> legacy;
                    try
                    {
                        legacy = await ResolveAgentNamesAsync(lookup.BadIds, stop.Token).ConfigureAwait(false);
                    }
                    catch (RegionException) when (namesById.Count > 0)
                    {
                        legacy = [];
                    }

                    foreach (var name in legacy)
                    {
                        var displayName = new AvatarDisplayName(name.AgentId, (name.FirstName + "." + name.LastName).ToLowerInvariant(), name.FullName, null);
                        namesById[name.AgentId] = displayName;
                        _nameCache.Add(displayName, s_legacyDisplayNameLifetime);
                    }
                }
            }

            // Ids without a name are left out, so that one of them does not cost the names of all others
            return namesById.Count > 0
                ? [.. unique.Where(namesById.ContainsKey).Select(id => namesById[id])]
                : throw new GridException(GridErrorCode.InvalidCapabilityResponse);
        }

        public async Task<ResidentSearchResult> SearchResidentsAsync(string query, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            return await _services.CapabilitiesHttp!.SearchResidentsAsync(context.Grants, query, stop.Token).ConfigureAwait(false);
        }
    }
}
