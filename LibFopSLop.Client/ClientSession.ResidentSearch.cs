using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly QuietReplyAccumulator<Guid, SimAvatarPickerName> _legacyPickerSearches;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DisplayNameCacheEntry> _displayNameCache = new();
        private static readonly TimeSpan s_legacyDisplayNameLifetime = TimeSpan.FromMinutes(20);

        private sealed record DisplayNameCacheEntry(AvatarDisplayName Name, TimeSpan ExpiresAt);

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
            if (_displayNameCache.TryGetValue(agentId, out var cached) == true && cached.ExpiresAt > Now)
            {
                return cached.Name;
            }

            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var result = await _services.CapabilitiesHttp!.GetDisplayNameWithLifetimeAsync(context.Grants, agentId, stop.Token)
                .ConfigureAwait(false);
            _displayNameCache[agentId] = new DisplayNameCacheEntry(result.Name, Now + result.CacheLifetime);
            return result.Name;
        }

        public async Task<IReadOnlyList<AvatarDisplayName>> GetResidentNamesAsync(IReadOnlyList<Guid> agentIds, CancellationToken token)
        {
            var unique = agentIds.Distinct().ToArray();
            var namesById = new Dictionary<Guid, AvatarDisplayName>(unique.Length);
            var missing = new List<Guid>();
            foreach (var id in unique)
            {
                if (_displayNameCache.TryGetValue(id, out var cached) == true && cached.ExpiresAt > Now)
                {
                    namesById[id] = cached.Name;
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
                    _displayNameCache[name.AgentId] = new DisplayNameCacheEntry(name, Now + lookup.CacheLifetime);
                }

                if (lookup.BadIds.Count > 0)
                {
                    // bad_ids fall back to UUIDNameRequest, like LLAvatarNameCache (llavatarnamecache.cpp:250-301).
                    var legacy = await ResolveAgentNamesAsync(lookup.BadIds, stop.Token).ConfigureAwait(false);
                    foreach (var name in legacy)
                    {
                        var displayName = new AvatarDisplayName(name.AgentId,
                            (name.FirstName + "." + name.LastName).ToLowerInvariant(), name.FullName, null);
                        namesById[name.AgentId] = displayName;
                        _displayNameCache[name.AgentId] = new DisplayNameCacheEntry(displayName,
                            Now + s_legacyDisplayNameLifetime);
                    }
                }
            }

            return unique.Select(id => namesById.TryGetValue(id, out var name)
                ? name
                : throw new GridException(GridErrorCode.InvalidCapabilityResponse)).ToArray();
        }

        public async Task<ResidentSearchResult> SearchResidentsAsync(string query, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            return await _services.CapabilitiesHttp!.SearchResidentsAsync(context.Grants, query, stop.Token).ConfigureAwait(false);
        }
    }
}
