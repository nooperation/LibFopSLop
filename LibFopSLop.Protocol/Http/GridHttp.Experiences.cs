namespace LibFopSLop.Protocol.Http
{
    /// <summary>
    /// One experience row as the experience services return it. Only <c>public_id</c> is required; the remaining fields are
    /// exposed raw because the viewer hands the whole row to its cache and UI.
    /// </summary>
    public sealed record ExperienceRow(Guid PublicId, string Name, string Description, bool? Mature, LlsdXml.Map Fields);

    public sealed partial class GridHttp
    {
        /// <summary>The page size the viewer requests from the experience search (llexperiencecache.cpp:641).</summary>
        public const int ExperienceSearchPageSize = 30;

        /// <summary>Reads one experience by id with GetExperienceInfo (llmessage/llexperiencecache.cpp:328-380).</summary>
        public async Task<ExperienceRow?> GetExperienceAsync(RegionCapabilities grants, Guid experienceId, CancellationToken token)
        {
            if (experienceId == Guid.Empty)
            {
                throw new ArgumentException("An experience id is required.", nameof(experienceId));
            }

            var resource = "id/?page_size=1&public_id=" + experienceId.ToString("D");
            var rows = await ReadExperienceRowsAsync(grants, "GetExperienceInfo", resource, token).ConfigureAwait(false);
            return rows.FirstOrDefault(row => row.PublicId == experienceId);
        }

        /// <summary>Reads up to 81 experiences per request, matching the viewer's batched public_id query.</summary>
        public async Task<IReadOnlyList<ExperienceRow>> GetExperiencesAsync(RegionCapabilities grants, IReadOnlyList<Guid> experienceIds, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(experienceIds);
            var ids = experienceIds.Distinct().ToArray();
            if (ids.Length == 0 || ids.Contains(Guid.Empty))
            {
                throw new ArgumentException("At least one non-empty experience id is required.", nameof(experienceIds));
            }

            var rows = new List<ExperienceRow>(ids.Length);
            foreach (var chunk in ids.Chunk(81))
            {
                var query = "id/?page_size=" + chunk.Length + "&" + string.Join("&", chunk.Select(id => "public_id=" + id.ToString("D")));
                rows.AddRange(await ReadExperienceRowsAsync(grants, "GetExperienceInfo", query, token).ConfigureAwait(false));
            }

            return rows;
        }

        /// <summary>Search experiences by name with FindExperienceByName (llexperiencecache.cpp:635-663).</summary>
        public async Task<IReadOnlyList<ExperienceRow>> FindExperiencesAsync(RegionCapabilities grants, string query, int page, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(query);
            ArgumentOutOfRangeException.ThrowIfNegative(page);
            var resource = $"?page={page}&page_size={ExperienceSearchPageSize}&query={Uri.EscapeDataString(query.Trim())}";
            return await ReadExperienceRowsAsync(grants, "FindExperienceByName", resource, token).ConfigureAwait(false);
        }

        /// <summary>The three id lists GetExperiences answers with: allowed, blocked and owned experiences.</summary>
        public sealed record ExperienceIdLists(IReadOnlyList<Guid> Experiences, IReadOnlyList<Guid> Blocked, IReadOnlyList<Guid> Owned);

        /// <summary>
        /// Posts the experience profile package to UpdateExperience and returns the server's updated map, including any
        /// <c>removed</c> fields (llexperiencecache.cpp:884-913; llfloaterexperienceprofile.cpp:779-830).
        /// </summary>
        public async Task<LlsdXml.Map> UpdateExperienceAsync(RegionCapabilities grants, Guid experienceId, IReadOnlyDictionary<string, LlsdXml.Value> fields, CancellationToken token)
        {
            if (experienceId == Guid.Empty)
            {
                throw new ArgumentException("An experience id is required.", nameof(experienceId));
            }

            ArgumentNullException.ThrowIfNull(fields);
            var body = new Dictionary<string, LlsdXml.Value>(fields, StringComparer.Ordinal)
            {
                ["public_id"] = new LlsdXml.Scalar<Guid>(experienceId),
            };
            var response = await SendCapabilityAsync(grants, "UpdateExperience", HttpMethod.Post, token, Body(body), LlsdXml.MediaType).ConfigureAwait(false);
            return response.ReadLlsdXml() as LlsdXml.Map ?? throw InvalidCapability(response.Status);
        }

        /// <summary>Reads the allowed, blocked and owned experience lists (llfloaterexperiences.cpp:135-158).</summary>
        public async Task<ExperienceIdLists> GetAllowedExperiencesAsync(RegionCapabilities grants, CancellationToken token)
        {
            var map = await ReadExperienceListMapAsync(grants, "GetExperiences", null, token).ConfigureAwait(false);
            return new ExperienceIdLists(Ids(map, "experiences"), Ids(map, "blocked"), Ids(map, "experience_ids"));
        }

        /// <summary>Reads the experiences this agent owns or contributes to (AgentExperiences).</summary>
        public Task<IReadOnlyList<Guid>> GetAgentExperiencesAsync(RegionCapabilities grants, CancellationToken token)
        {
            return ReadExperienceIdsAsync(grants, "AgentExperiences", token);
        }

        /// <summary>
        /// Reads AgentExperiences with its <c>purchase</c> key: the Owned tab enables Acquire only when the service
        /// offers one (LLFloaterExperiences::checkPurchaseInfo, llfloaterexperiences.cpp:239-241).
        /// </summary>
        public async Task<AgentExperienceAcquireResult> GetAgentExperienceStateAsync(RegionCapabilities grants, CancellationToken token)
        {
            var map = await ReadExperienceListMapAsync(grants, "AgentExperiences", null, token).ConfigureAwait(false);
            return new AgentExperienceAcquireResult(Ids(map, "experience_ids"), map.Entries.ContainsKey("purchase"));
        }

        /// <summary>Reads the experiences this agent administers (GetAdminExperiences).</summary>
        public Task<IReadOnlyList<Guid>> GetAdminExperiencesAsync(RegionCapabilities grants, CancellationToken token)
        {
            return ReadExperienceIdsAsync(grants, "GetAdminExperiences", token);
        }

        /// <summary>Reads the experiences this agent contributes to (GetCreatorExperiences).</summary>
        public Task<IReadOnlyList<Guid>> GetCreatorExperiencesAsync(RegionCapabilities grants, CancellationToken token)
        {
            return ReadExperienceIdsAsync(grants, "GetCreatorExperiences", token);
        }

        /// <summary>The estate experience lists RegionExperiences reads and writes (llfloaterregioninfo.cpp:3121-3143).</summary>
        public sealed record RegionExperienceSettings(IReadOnlyList<Guid> Allowed, IReadOnlyList<Guid> Blocked, IReadOnlyList<Guid> Trusted, Guid? Default, LlsdXml.Map Fields);

        /// <summary>Reads the estate experience lists (RegionExperiences, no body).</summary>
        public async Task<RegionExperienceSettings> GetRegionExperiencesAsync(RegionCapabilities grants, CancellationToken token)
        {
            var map = await ReadExperienceListMapAsync(grants, "RegionExperiences", null, token).ConfigureAwait(false);
            return ReadRegionExperienceSettings(map);
        }

        /// <summary>
        /// Replaces the estate experience lists (RegionExperiences POST). The body carries allowed, blocked and trusted
        /// id arrays, exactly as LLPanelRegionExperiences::sendUpdate builds it; the answer is the same document the GET
        /// returns, and an empty answer means the lists were cleared.
        /// </summary>
        public async Task<RegionExperienceSettings> UpdateRegionExperiencesAsync(RegionCapabilities grants,
            IReadOnlyList<Guid> allowed, IReadOnlyList<Guid> blocked, IReadOnlyList<Guid> trusted, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(allowed);
            ArgumentNullException.ThrowIfNull(blocked);
            ArgumentNullException.ThrowIfNull(trusted);
            var body = Body(new Dictionary<string, LlsdXml.Value>
            {
                ["allowed"] = IdArray(allowed),
                ["blocked"] = IdArray(blocked),
                ["trusted"] = IdArray(trusted),
            });
            var response = await SendCapabilityAsync(grants, "RegionExperiences", HttpMethod.Post, token, body, LlsdXml.MediaType).ConfigureAwait(false);
            if (response.Body.Length == 0)
            {
                return new RegionExperienceSettings(Array.Empty<Guid>(), Array.Empty<Guid>(), Array.Empty<Guid>(), null, new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>()));
            }

            return response.ReadLlsdXml() is LlsdXml.Map map
                ? ReadRegionExperienceSettings(map)
                : throw InvalidCapability(response.Status);
        }

        /// <summary>Reads the experiences a group owns (GroupExperiences, query is the bare group id).</summary>
        public Task<IReadOnlyList<Guid>> GetGroupExperiencesAsync(RegionCapabilities grants, Guid groupId, CancellationToken token)
        {
            if (groupId == Guid.Empty)
            {
                throw new ArgumentException("A group id is required.", nameof(groupId));
            }

            return GetExperienceIdsAsync(grants, "GroupExperiences", "?" + groupId.ToString("D"), token);
        }

        private static RegionExperienceSettings ReadRegionExperienceSettings(LlsdXml.Map map)
        {
            return new RegionExperienceSettings(Ids(map, "allowed"), Ids(map, "blocked"), Ids(map, "trusted"), Uuid(map, "default"), map);
        }

        private static LlsdXml.Array IdArray(IReadOnlyList<Guid> ids)
        {
            return new LlsdXml.Array(ids.Select(id => (LlsdXml.Value)new LlsdXml.Scalar<Guid>(id)).ToArray());
        }

        private static Guid? Uuid(LlsdXml.Map map, string key)
        {
            return Field(map, key) switch
            {
                LlsdXml.Scalar<Guid> uuid when uuid.Data != Guid.Empty => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) && parsed != Guid.Empty => parsed,
                _ => null,
            };
        }

        /// <summary>
        /// Reads this agent's preference for one experience. The service answers with the same allowed/blocked id lists the
        /// list endpoints use, so the preference is derived from membership: allowed, blocked, or no stored preference.
        /// </summary>
        public async Task<string?> GetExperiencePreferenceAsync(RegionCapabilities grants, Guid experienceId, CancellationToken token)
        {
            var map = await ReadExperienceListMapAsync(grants, "ExperiencePreferences", "?" + experienceId.ToString("D"), token).ConfigureAwait(false);
            if (Ids(map, "experiences").Contains(experienceId))
            {
                return "Allow";
            }

            return Ids(map, "blocked").Contains(experienceId) ? "Block" : null;
        }
        /// <summary>
        /// Writes this agent's preference for one experience (ExperiencePreferences PUT) and applies the reply the way
        /// LLFloaterExperienceProfile::experiencePermissionResults does: Allow when the id is in <c>experiences</c>,
        /// Block when it is in <c>blocked</c>, otherwise Forget.
        /// </summary>
        public async Task<string> SetExperiencePreferenceAsync(RegionCapabilities grants, Guid experienceId, string permission, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(permission);
            var body = Body(new Dictionary<string, LlsdXml.Value>
            {
                [experienceId.ToString("D")] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["permission"] = new LlsdXml.Scalar<string>(permission.Trim()),
                }),
            });
            var response = await SendCapabilityAsync(grants, "ExperiencePreferences", HttpMethod.Put, token, body, LlsdXml.MediaType).ConfigureAwait(false);
            return ReadPreferencePermission(response, experienceId);
        }

        /// <summary>Forgets this agent's preference for one experience (ExperiencePreferences DELETE) and applies the reply.</summary>
        public async Task<string> ForgetExperiencePreferenceAsync(RegionCapabilities grants, Guid experienceId, CancellationToken token)
        {
            var response = await SendCapabilityAsync(grants, "ExperiencePreferences", HttpMethod.Delete, token, null, null, "?" + experienceId.ToString("D")).ConfigureAwait(false);
            return ReadPreferencePermission(response, experienceId);
        }

        private static string ReadPreferencePermission(CapabilityResponse response, Guid experienceId)
        {
            if (response.Body.Length == 0 || response.ReadLlsdXml() is not LlsdXml.Map map)
            {
                return "Forget";
            }

            if (Ids(map, "experiences").Contains(experienceId))
            {
                return "Allow";
            }

            return Ids(map, "blocked").Contains(experienceId) ? "Block" : "Forget";
        }

        /// <summary>The answer to acquiring an experience: the owned id list and whether a purchase is offered.</summary>
        public sealed record AgentExperienceAcquireResult(IReadOnlyList<Guid> Experiences, bool CanPurchase);

        /// <summary>
        /// Acquires (creates) a new experience with an empty POST to AgentExperiences, as
        /// LLFloaterExperiences::sendPurchaseRequest does, and reports the updated owned list plus the presence of the
        /// <c>purchase</c> key. The service may charge for the acquisition.
        /// </summary>
        public async Task<AgentExperienceAcquireResult> AcquireAgentExperienceAsync(RegionCapabilities grants, CancellationToken token)
        {
            var body = System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Undefined()));
            var response = await SendCapabilityAsync(grants, "AgentExperiences", HttpMethod.Post, token, body, LlsdXml.MediaType).ConfigureAwait(false);
            if (response.Body.Length == 0 || response.ReadLlsdXml() is not LlsdXml.Map map)
            {
                return new AgentExperienceAcquireResult(Array.Empty<Guid>(), false);
            }

            return new AgentExperienceAcquireResult(Ids(map, "experience_ids"), map.Entries.ContainsKey("purchase"));
        }

        /// <summary>Reads whether this agent administers an experience (IsExperienceAdmin).</summary>
        public async Task<bool> IsExperienceAdminAsync(RegionCapabilities grants, Guid experienceId, CancellationToken token)
        {
            var map = await ReadExperienceListMapAsync(grants, "IsExperienceAdmin", "?experience_id=" + experienceId.ToString("D"), token).ConfigureAwait(false);
            return Field(map, "status") switch
            {
                LlsdXml.Scalar<bool> flag => flag.Data,
                LlsdXml.Scalar<string> text => string.Equals(text.Data, "true", StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
        }

        /// <summary>Reads whether this agent contributes to an experience (IsExperienceContributor).</summary>
        public async Task<bool> IsExperienceContributorAsync(RegionCapabilities grants, Guid experienceId, CancellationToken token)
        {
            var map = await ReadExperienceListMapAsync(grants, "IsExperienceContributor", "?experience_id=" + experienceId.ToString("D"), token).ConfigureAwait(false);
            return Field(map, "contributor") switch
            {
                LlsdXml.Scalar<bool> flag => flag.Data,
                LlsdXml.Scalar<string> text => string.Equals(text.Data, "true", StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
        }
        private async Task<IReadOnlyList<Guid>> ReadExperienceIdsAsync(RegionCapabilities grants, string capability, CancellationToken token)
        {
            return await GetExperienceIdsAsync(grants, capability, null, token).ConfigureAwait(false);
        }

        private async Task<IReadOnlyList<Guid>> GetExperienceIdsAsync(RegionCapabilities grants, string capability, string? resource, CancellationToken token)
        {
            var map = await ReadExperienceListMapAsync(grants, capability, resource, token).ConfigureAwait(false);
            return Ids(map, "experience_ids");
        }

        private async Task<LlsdXml.Map> ReadExperienceListMapAsync(RegionCapabilities grants, string capability, string? resource, CancellationToken token)
        {
            var response = await SendCapabilityAsync(grants, capability, HttpMethod.Get, token, null, null, resource).ConfigureAwait(false);
            return response.ReadLlsdXml() is LlsdXml.Map map
                ? map
                : throw InvalidCapability(response.Status);
        }

        private static IReadOnlyList<Guid> Ids(LlsdXml.Map map, string key)
        {
            if (Field(map, key) is not LlsdXml.Array rows)
            {
                return Array.Empty<Guid>();
            }

            var ids = new List<Guid>(rows.Items.Count);
            foreach (var item in rows.Items)
            {
                if (item is LlsdXml.Scalar<Guid> uuid)
                {
                    ids.Add(uuid.Data);
                }
                else if (item is LlsdXml.Scalar<string> text && Guid.TryParseExact(text.Data, "D", out var parsed))
                {
                    ids.Add(parsed);
                }
            }

            return ids.AsReadOnly();
        }
        private async Task<IReadOnlyList<ExperienceRow>> ReadExperienceRowsAsync(RegionCapabilities grants, string capability, string resource, CancellationToken token)
        {
            var response = await SendCapabilityAsync(grants, capability, HttpMethod.Get, token, null, null, resource).ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Map map || Field(map, "experience_keys") is not LlsdXml.Array rows)
            {
                throw InvalidCapability(response.Status);
            }

            var results = new List<ExperienceRow>(rows.Items.Count);
            foreach (var item in rows.Items)
            {
                if (item is not LlsdXml.Map row
                    || Field(row, "public_id") is not LlsdXml.Scalar<Guid> publicId)
                {
                    throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
                }

                results.Add(new ExperienceRow(publicId.Data, TextOrEmpty(row, "name"), TextOrEmpty(row, "description"), Field(row, "mature") is LlsdXml.Scalar<bool> mature ? mature.Data : null, row));
            }

            return results;
        }

        private static string TextOrEmpty(LlsdXml.Map map, string key)
        {
            return Field(map, key) is LlsdXml.Scalar<string> text ? text.Data : string.Empty;
        }
    }
}
