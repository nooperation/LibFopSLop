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

        /// <summary>Reads the experiences the current region allows (RegionExperiences, no body).</summary>
        public Task<IReadOnlyList<Guid>> GetRegionExperiencesAsync(RegionCapabilities grants, CancellationToken token)
        {
            return ReadExperienceIdsAsync(grants, "RegionExperiences", token);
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
        /// <summary>Writes this agent's preference for one experience (ExperiencePreferences PUT).</summary>
        public async Task SetExperiencePreferenceAsync(RegionCapabilities grants, Guid experienceId, string permission, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(permission);
            var body = Body(new Dictionary<string, LlsdXml.Value>
            {
                [experienceId.ToString("D")] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["permission"] = new LlsdXml.Scalar<string>(permission.Trim()),
                }),
            });
            await SendCapabilityAsync(grants, "ExperiencePreferences", HttpMethod.Put, token, body, LlsdXml.MediaType).ConfigureAwait(false);
        }

        /// <summary>Forgets this agent's preference for one experience (ExperiencePreferences DELETE).</summary>
        public async Task ForgetExperiencePreferenceAsync(RegionCapabilities grants, Guid experienceId, CancellationToken token)
        {
            await SendCapabilityAsync(grants, "ExperiencePreferences", HttpMethod.Delete, token, null, null, "?" + experienceId.ToString("D")).ConfigureAwait(false);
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
            var map = await ReadExperienceListMapAsync(grants, capability, null, token).ConfigureAwait(false);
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

                results.Add(new ExperienceRow(publicId.Data, TextOrEmpty(row, "name"), TextOrEmpty(row, "description"),
                    Field(row, "mature") is LlsdXml.Scalar<bool> mature ? mature.Data : null, row));
            }

            return results;
        }

        private static string TextOrEmpty(LlsdXml.Map map, string key)
        {
            return Field(map, key) is LlsdXml.Scalar<string> text ? text.Data : string.Empty;
        }
    }
}