using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed class NamesClient
    {
        private readonly SecondLifeClient _client;

        internal NamesClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        /// <summary>Searches account/display names through AvatarPickerSearch, returning up to 100 matches. Does not require display-name change support.</summary>
        public Task<ResidentSearchResult> SearchAsync(string query, CancellationToken cancellationToken = default)
        {
            GridHttp.ValidateResidentSearchQuery(query);
            return GetConnectedSession().SearchResidentsAsync(query, cancellationToken);
        }

        public Task<AvatarDisplayName> GetAsync(Guid agentId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            return GetConnectedSession().GetResidentNameAsync(agentId, cancellationToken);
        }

        /// <summary>Searches names through the legacy AvatarPickerRequest path used when AvatarPickerSearch is absent.</summary>
        public Task<IReadOnlyList<Protocol.Wire.SimAvatarPickerName>> SearchLegacyAsync(string query, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(query);
            return GetConnectedSession().SearchResidentsLegacyAsync(query, cancellationToken);
        }

        /// <summary>Reads several display names, batching ids under the viewer's 4096-character URL limit.</summary>
        public Task<IReadOnlyList<AvatarDisplayName>> GetManyAsync(IReadOnlyList<Guid> agentIds, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(agentIds);
            return GetConnectedSession().GetResidentNamesAsync(agentIds, cancellationToken);
        }

        /// <summary>
        /// Resolves an agent id to its legacy first/last name through UUIDNameRequest, the cache the viewer uses for
        /// every name it does not already have. Cached results return without a round trip.
        /// </summary>
        public async Task<CachedAgentName> ResolveAgentNameAsync(Guid agentId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            var names = await GetConnectedSession().ResolveAgentNamesAsync([agentId], cancellationToken).ConfigureAwait(false);
            return names[0];
        }

        /// <summary>Resolves several agent names in one or more viewer-sized UUIDNameRequest batches.</summary>
        public Task<IReadOnlyList<CachedAgentName>> ResolveAgentNamesAsync(IReadOnlyList<Guid> agentIds, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(agentIds);
            return GetConnectedSession().ResolveAgentNamesAsync(agentIds, cancellationToken);
        }

        /// <summary>Resolves a group id to its name through UUIDGroupNameRequest.</summary>
        public async Task<CachedGroupName> ResolveGroupNameAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            var names = await GetConnectedSession().ResolveGroupNamesAsync([groupId], cancellationToken).ConfigureAwait(false);
            return names[0];
        }

        /// <summary>Resolves several group names in one or more viewer-sized UUIDGroupNameRequest batches.</summary>
        public Task<IReadOnlyList<CachedGroupName>> ResolveGroupNamesAsync(IReadOnlyList<Guid> groupIds, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(groupIds);
            return GetConnectedSession().ResolveGroupNamesAsync(groupIds, cancellationToken);
        }

        /// <summary>The cached agent name, or null when it is not known. Names from earlier sessions count for a week.</summary>
        public CachedAgentName? FindCachedAgentName(Guid agentId)
        {
            return GetConnectedSession().FindAgentName(agentId);
        }

        /// <summary>The state of the name cache, for diagnostics.</summary>
        public NameCacheState DescribeCache(Guid agentId = default) => GetConnectedSession().DescribeNameCache(agentId);

        /// <summary>
        /// The display name last heard of, perhaps in an earlier session, or null. It may have changed since: good to show
        /// until <see cref="GetManyAsync"/> has answered.
        /// </summary>
        public AvatarDisplayName? FindLastDisplayName(Guid agentId)
        {
            return GetConnectedSession().FindDisplayName(agentId);
        }

        /// <summary>The cached group name, or null when this session never resolved that id.</summary>
        public CachedGroupName? FindCachedGroupName(Guid groupId)
        {
            return GetConnectedSession().FindGroupName(groupId);
        }

        /// <summary>Waits for a valid event queue batch and looks up the connected account''s current name.</summary>
        public Task<DisplayNameSessionInfo> GetOwnAsync(CancellationToken cancellationToken = default)
        {
            return DisplayNameSession().GetOwnDisplayNameAsync(cancellationToken);
        }

        /// <summary>Submits at most one name change per circuit and waits for the simulator's separate reply.</summary>
        public Task<DisplayNameChangeResult> SetOwnAsync(string newName, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(newName);
            if (newName != newName.Trim() || newName.EnumerateRunes().Count() > 31 || newName.Any(char.IsControl))
            {
                throw new ArgumentException("Use 1 to 31 characters without surrounding whitespace or control characters.", nameof(newName));
            }

            return DisplayNameSession().SetDisplayNameAsync(newName, cancellationToken);
        }

        /// <summary>
        /// Resets the display name to the username: the viewer posts an empty new name when the typed name equals the
        /// username (<c>LLFloaterDisplayName::onSave</c>, llfloaterdisplayname.cpp). Same one-change-per-circuit rule.
        /// </summary>
        public Task<DisplayNameChangeResult> ResetOwnAsync(CancellationToken cancellationToken = default)
        {
            return DisplayNameSession().SetDisplayNameAsync(string.Empty, cancellationToken);
        }

        private ClientSession DisplayNameSession()
        {
            if (!_client.DisplayNamesEnabled)
            {
                throw new InvalidOperationException("Display names are not enabled.");
            }

            return GetConnectedSession();
        }
    }
}
