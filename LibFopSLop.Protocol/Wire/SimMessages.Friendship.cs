namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        /// <summary>TerminateFriendship (Low 300): the viewer ends a friendship for both sides with the other resident's id.</summary>
        internal static byte[] TerminateFriendship(Guid agent, Guid session, Guid otherId)
        {
            var body = AgentBody(agent, session, GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(otherId);
            return body;
        }

        /// <summary>OnlineNotification and OfflineNotification share the same variable AgentBlock of agent ids.</summary>
        internal static bool TryReadPresenceNotification(ReadOnlySpan<byte> body, out IReadOnlyList<Guid> agentIds)
        {
            agentIds = Array.Empty<Guid>();
            var reader = new FieldReader(body);
            if (reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var ids = new Guid[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var agentId) == false)
                {
                    return false;
                }

                ids[index] = agentId;
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            agentIds = Array.AsReadOnly(ids);
            return true;
        }

        /// <summary>TerminateFriendship (Low 300) carries ExBlock.OtherID; the viewer removes the buddy id when it is not null.</summary>
        internal static bool TryReadTerminateFriendship(ReadOnlySpan<byte> body, out Guid otherId)
        {
            otherId = Guid.Empty;
            // AgentData is a fixed block and ExBlock holds a single OtherID, so the body is exactly three ids.
            var reader = new FieldReader(body);
            if (reader.TryGuid(out _) == false || reader.TryGuid(out _) == false)
            {
                return false;
            }

            if (reader.TryGuid(out var value) == false || reader.AtEnd == false)
            {
                return false;
            }

            otherId = value;
            return otherId != Guid.Empty;
        }

        /// <summary>ChangeUserRights (Low 321) carries AgentData.AgentID and a variable Rights block of AgentRelated/RelatedRights.</summary>
        internal static bool TryReadChangeUserRights(ReadOnlySpan<byte> body, out Guid agentId, out IReadOnlyList<(Guid RelatedId, uint Rights)> rights)
        {
            agentId = Guid.Empty;
            rights = Array.Empty<(Guid, uint)>();
            // AgentData is a single block holding only the related resident's id; the server never sends SessionID here.
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agent) == false)
            {
                return false;
            }

            if (reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new (Guid RelatedId, uint Rights)[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var related) == false || reader.TryUInt32(out var value) == false)
                {
                    return false;
                }

                rows[index] = (related, value);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            agentId = agent;
            rights = Array.AsReadOnly(rows);
            return agentId != Guid.Empty;
        }
    }
}
