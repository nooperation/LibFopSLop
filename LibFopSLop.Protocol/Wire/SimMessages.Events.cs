namespace LibFopSLop.Protocol.Wire
{
    /// <summary>One EventInfoReply row: the legacy event directory record the viewer's event panel reads.</summary>
    public sealed record SimEventInfo(
        uint EventId,
        string Creator,
        string Name,
        string Category,
        string Description,
        string Date,
        uint DateUtc,
        uint Duration,
        uint Cover,
        uint Amount,
        string SimName,
        double GlobalX,
        double GlobalY,
        double GlobalZ,
        uint EventFlags)
    {
        public override string ToString()
        {
            return nameof(SimEventInfo);
        }
    }

    public static partial class SimMessages
    {
        /// <summary>EventInfoRequest (Low 179): the agent, session and the event id being inspected.</summary>
        internal static byte[] EventInfoRequest(Guid agent, Guid session, uint eventId)
        {
            var body = AgentBody(agent, session, sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(eventId);
            return body;
        }

        /// <summary>EventNotificationAddRequest/EventNotificationRemoveRequest (Low 181/182): same body as the info request.</summary>
        internal static byte[] EventNotificationRequest(Guid agent, Guid session, uint eventId)
        {
            return EventInfoRequest(agent, session, eventId);
        }

        /// <summary>EventInfoReply (Low 180): AgentData plus the full EventData record.</summary>
        internal static bool TryReadEventInfoReply(ReadOnlySpan<byte> body, out Guid agentId, out SimEventInfo info)
        {
            agentId = default;
            info = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readAgent) == false
                || reader.TryUInt32(out var eventId) == false
                || reader.TryString8(out var creator) == false
                || reader.TryString8(out var name) == false
                || reader.TryString8(out var category) == false
                || reader.TryString16(out var description) == false
                || reader.TryString8(out var date) == false
                || reader.TryUInt32(out var dateUtc) == false
                || reader.TryUInt32(out var duration) == false
                || reader.TryUInt32(out var cover) == false
                || reader.TryUInt32(out var amount) == false
                || reader.TryString8(out var simName) == false
                || reader.TryVector3d(out var globalX, out var globalY, out var globalZ) == false
                || reader.TryUInt32(out var eventFlags) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            agentId = readAgent;
            info = new SimEventInfo(eventId, creator, name, category, description, date, dateUtc, duration, cover, amount, simName, globalX, globalY, globalZ, eventFlags);
            return true;
        }
    }
}
