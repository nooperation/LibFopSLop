namespace LibFopSLop.Protocol.Http
{
    public sealed partial class GridHttp
    {
        private static readonly TimeSpan s_defaultNameLifetime = TimeSpan.FromHours(1);

        /// <summary>One display name plus the server Cache-Control max-age (default one hour, llavatarnamecache.cpp:760-812).</summary>
        public sealed record AvatarDisplayNameResult(AvatarDisplayName Name, TimeSpan CacheLifetime);

        public async Task<AvatarDisplayName> GetDisplayNameAsync(RegionCapabilities grants, Guid agent, CancellationToken ct)
        {
            return (await GetDisplayNameWithLifetimeAsync(grants, agent, ct).ConfigureAwait(false)).Name;
        }

        public async Task<AvatarDisplayNameResult> GetDisplayNameWithLifetimeAsync(RegionCapabilities grants, Guid agent,
            CancellationToken ct)
        {
            var endpoint = grants.Find("GetDisplayNames") ?? throw new GridException(GridErrorCode.CapabilityNotGranted);
            var uri = new UriBuilder(endpoint);
            var query = $"ids={agent:D}";
            if (!string.IsNullOrEmpty(uri.Query))
            {
                query = $"{uri.Query.TrimStart('?')}&{query}";
            }

            uri.Query = query;
            using var request = new HttpRequestMessage(HttpMethod.Get, uri.Uri);
            var (document, status, lifetime) = await SendXmlWithLifetimeAsync(request, LlsdXml.MediaType,
                GridErrorCode.InvalidCapabilityResponse, ct).ConfigureAwait(false);
            if (ReadCapability(document!, status) is LlsdXml.Map map && Field(map, "agents") is LlsdXml.Array agents)
            {
                foreach (var item in agents.Items)
                {
                    if (item is LlsdXml.Map row && AgentId(row, "id") == agent && ReadName(row, agent) is { } name)
                    {
                        return new AvatarDisplayNameResult(name, lifetime ?? s_defaultNameLifetime);
                    }
                }
            }

            throw InvalidCapability(status);
        }

        /// <summary>Display names plus the ids the service reported unresolved in <c>bad_ids</c>.</summary>
        public sealed record DisplayNameLookup(IReadOnlyList<AvatarDisplayName> Names, IReadOnlyList<Guid> BadIds)
        {
            /// <summary>The server Cache-Control max-age, defaulting to the viewer's one hour.</summary>
            public TimeSpan CacheLifetime { get; init; } = TimeSpan.FromHours(1);
        }

        /// <summary>Reads several display names, splitting ids into requests whose query stays under 4096 characters.</summary>
        public async Task<DisplayNameLookup> GetDisplayNamesAsync(RegionCapabilities grants, IReadOnlyList<Guid> agents, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(agents);
            var ids = agents.Distinct().ToArray();
            if (ids.Length == 0 || ids.Contains(Guid.Empty))
            {
                throw new ArgumentException("At least one non-empty agent id is required.", nameof(agents));
            }

            var endpoint = grants.Find("GetDisplayNames") ?? throw new GridException(GridErrorCode.CapabilityNotGranted);
            var baseQuery = new UriBuilder(endpoint).Query.TrimStart('?');
            var batches = new List<List<Guid>>();
            var current = new List<Guid>();
            var length = baseQuery.Length;
            foreach (var id in ids)
            {
                var addition = (current.Count == 0 ? 0 : 1) + 4 + 36;
                if (current.Count > 0 && length + addition > 4096)
                {
                    batches.Add(current);
                    current = [];
                    length = baseQuery.Length;
                }

                current.Add(id);
                length += addition;
            }

            if (current.Count > 0)
            {
                batches.Add(current);
            }

            var names = new List<AvatarDisplayName>(ids.Length);
            var badIds = new List<Guid>();
            var cacheLifetime = s_defaultNameLifetime;
            foreach (var batch in batches)
            {
                var uri = new UriBuilder(endpoint);
                var query = string.Join("&", batch.Select(id => "ids=" + id.ToString("D")));
                uri.Query = baseQuery.Length == 0 ? query : baseQuery + "&" + query;
                using var request = new HttpRequestMessage(HttpMethod.Get, uri.Uri);
                var (document, status, lifetime) = await SendXmlWithLifetimeAsync(request, LlsdXml.MediaType,
                    GridErrorCode.InvalidCapabilityResponse, ct).ConfigureAwait(false);
                cacheLifetime = lifetime ?? s_defaultNameLifetime;
                if (ReadCapability(document!, status) is LlsdXml.Map map)
                {
                    if (Field(map, "agents") is LlsdXml.Array rows)
                    {
                        foreach (var item in rows.Items)
                        {
                            if (item is LlsdXml.Map row && AgentId(row, "id") is { } id && ReadName(row, id) is { } name)
                            {
                                names.Add(name);
                            }
                        }
                    }

                    // LLAvatarNameCache falls back to the legacy name cache for bad_ids (llavatarnamecache.cpp:250-301).
                    if (Field(map, "bad_ids") is LlsdXml.Array bad)
                    {
                        foreach (var item in bad.Items)
                        {
                            if (item switch
                                {
                                    LlsdXml.Scalar<Guid> uuid => uuid.Data,
                                    LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) => parsed,
                                    _ => Guid.Empty,
                                } is var id && id != Guid.Empty)
                            {
                                badIds.Add(id);
                            }
                        }
                    }
                }
            }

            return new DisplayNameLookup(names, badIds)
            {
                CacheLifetime = cacheLifetime,
            };
        }

        public async Task PostDisplayNameAsync(RegionCapabilities grants, string oldName, string newName, CancellationToken ct,
            string acceptLanguage = "en")
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(acceptLanguage);
            var endpoint = grants.Find("SetDisplayName") ?? throw new GridException(GridErrorCode.CapabilityNotGranted);
            var body = WriteMap("display_name", new LlsdXml.Array([new LlsdXml.Scalar<string>(oldName), new LlsdXml.Scalar<string>(newName)]));
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, LlsdXml.MediaType),
            };
            request.Headers.AcceptLanguage.ParseAdd(acceptLanguage);
            await SendXmlAsync(request, LlsdXml.MediaType, GridErrorCode.InvalidCapabilityResponse, ct, headersOnly: true).ConfigureAwait(false);
        }

        public static AvatarDisplayNameUpdate? ReadDisplayNameUpdate(SimulatorQueueMessage message)
        {
            if (message.Body is not LlsdXml.Map data
                || AgentId(data, "agent_id") is not { } agent
                || Text(data, "old_display_name") is not { } oldName
                || Field(data, "agent") is not LlsdXml.Map row
                || ReadName(row, agent) is not { } name)
            {
                return null;
            }

            return new AvatarDisplayNameUpdate(oldName, name);
        }

        public static AvatarDisplayNameReply? ReadDisplayNameReply(SimulatorQueueMessage message)
        {
            if (message.Body is LlsdXml.Map reply && Field(reply, "status") is LlsdXml.Scalar<int> code && code.Data is >= 100 and <= 599)
            {
                return new AvatarDisplayNameReply(code.Data, Text(reply, "reason") ?? string.Empty, Field(reply, "content"));
            }

            return null;
        }

        private static AvatarDisplayName? ReadName(LlsdXml.Map row, Guid agent)
        {
            var username = Text(row, "username") ?? Text(row, "sl_id");
            var displayName = Text(row, "display_name");
            if (string.IsNullOrWhiteSpace(displayName) == true)
            {
                displayName = username;
            }

            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(displayName))
            {
                return null;
            }

            var nextUpdate = (Field(row, "display_name_next_update") as LlsdXml.Scalar<DateTimeOffset>)?.Data;
            return new AvatarDisplayName(agent, username, displayName, nextUpdate);
        }

        private static Guid? AgentId(LlsdXml.Map row, string key)
        {
            Guid id;
            if (Field(row, key) is LlsdXml.Scalar<Guid> uuid)
            {
                id = uuid.Data;
            }
            else if (!Guid.TryParse(Text(row, key), out id))
            {
                return null;
            }

            return id == Guid.Empty ? null : id;
        }
    }

    public sealed record AvatarDisplayName(Guid AgentId, string Username, string DisplayName, DateTimeOffset? NextUpdate);

    public sealed record AvatarDisplayNameUpdate(string OldDisplayName, AvatarDisplayName Name);

    /// <summary>The SetDisplayNameReply event-queue body: status, localized reason and optional content.</summary>
    public sealed record AvatarDisplayNameReply(int Status, string Reason, LlsdXml.Value? Content);

}
