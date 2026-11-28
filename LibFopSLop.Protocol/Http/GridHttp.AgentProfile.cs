namespace LibFopSLop.Protocol.Http
{
    /// <summary>One group row from the AgentProfile document.</summary>
    public sealed record AgentProfileGroup(Guid GroupId, string Name, Guid InsigniaId);

    /// <summary>One pick row from the AgentProfile document.</summary>
    public sealed record AgentProfilePick(Guid PickId, string Name);

    /// <summary>
    /// The modern resident profile document served by the AgentProfile capability. The viewer reads this instead of
    /// sending the legacy AvatarPropertiesRequest (llavatarpropertiesprocessor.cpp:119-132,266-377).
    /// </summary>
    public sealed record AgentProfileDocument(
        Guid AgentId,
        Guid SlImageId,
        Guid FlImageId,
        Guid PartnerId,
        string SlAboutText,
        string FlAboutText,
        string MemberSince,
        bool? HideAge,
        string CustomerType,
        string Notes,
        bool Online,
        bool AllowPublish,
        bool Identified,
        bool Transacted,
        string CaptionText,
        bool HasCharterMember,
        IReadOnlyList<AgentProfileGroup> Groups,
        IReadOnlyList<AgentProfilePick> Picks);

    public sealed partial class GridHttp
    {
        /// <summary>Reads a resident profile document with the AgentProfile capability (<c>&lt;cap&gt;/&lt;agent uuid&gt;</c>).</summary>
        public async Task<AgentProfileDocument> GetAgentProfileAsync(RegionCapabilities grants, Guid agentId, CancellationToken token)
        {
            if (agentId == Guid.Empty)
            {
                throw new ArgumentException("A resident id is required.", nameof(agentId));
            }

            var resource = agentId.ToString("D");
            var response = await SendCapabilityAsync(grants, "AgentProfile", HttpMethod.Get, token, null, null, resource).ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Map map)
            {
                throw InvalidCapability(response.Status);
            }

            if (Field(map, "id") is not LlsdXml.Scalar<Guid> id || id.Data != agentId)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }

            var groups = new List<AgentProfileGroup>();
            if (Field(map, "groups") is LlsdXml.Array groupRows)
            {
                foreach (var item in groupRows.Items)
                {
                    if (item is not LlsdXml.Map group)
                    {
                        throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
                    }

                    groups.Add(new AgentProfileGroup(Uuid(group, "id", response.Status), Text(group, "name", response.Status),
                        Uuid(group, "image_id", response.Status)));
                }
            }

            var picks = new List<AgentProfilePick>();
            if (Field(map, "picks") is LlsdXml.Array pickRows)
            {
                foreach (var item in pickRows.Items)
                {
                    if (item is not LlsdXml.Map pick)
                    {
                        throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
                    }

                    picks.Add(new AgentProfilePick(Uuid(pick, "id", response.Status), Text(pick, "name", response.Status)));
                }
            }

            // Only the echoed id is required: the grid omits notes, caption and hide_age from other residents' documents.
            return new AgentProfileDocument(
                agentId,
                Uuid(map, "sl_image_id", response.Status),
                Uuid(map, "fl_image_id", response.Status),
                Uuid(map, "partner_id", response.Status),
                OptionalText(map, "sl_about_text"),
                OptionalText(map, "fl_about_text"),
                OptionalText(map, "member_since"),
                Field(map, "hide_age") is LlsdXml.Scalar<bool> hideAge ? hideAge.Data : null,
                OptionalText(map, "customer_type"),
                OptionalText(map, "notes"),
                Flag(map, "online"),
                Flag(map, "allow_publish"),
                Flag(map, "identified"),
                Flag(map, "transacted"),
                OptionalText(map, "caption"),
                Field(map, "charter_member") is LlsdXml.Scalar<int>,
                groups,
                picks);
        }

        private static string OptionalText(LlsdXml.Map map, string key)
        {
            return Field(map, key) switch
            {
                LlsdXml.Scalar<string> text => text.Data,
                LlsdXml.Scalar<DateTimeOffset> date => date.Data.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
                LlsdXml.Scalar<Guid> uuid => uuid.Data.ToString("D"),
                _ => string.Empty,
            };
        }

        private static bool Flag(LlsdXml.Map map, string key)
        {
            return Field(map, key) switch
            {
                LlsdXml.Scalar<bool> flag => flag.Data,
                LlsdXml.Scalar<int> number => number.Data != 0,
                _ => false,
            };
        }
    }
}