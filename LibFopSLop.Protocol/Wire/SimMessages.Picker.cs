namespace LibFopSLop.Protocol.Wire
{
    public sealed record SimAvatarPickerName(Guid AgentId, string FirstName, string LastName);

    public static partial class SimMessages
    {
        /// <summary>AvatarPickerRequest: agent/session plus the legacy name query.</summary>
        internal static byte[] AvatarPickerRequest(Guid agent, Guid session, Guid queryId, string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            var nameSize = StringPayloadSize(name);
            if (nameSize > byte.MaxValue)
            {
                throw new ArgumentException("The picker query must fit in one byte length prefix.", nameof(name));
            }

            var body = AgentBody(agent, session, GuidSize + 1 + nameSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(queryId);
            writer.String8(name);
            return body;
        }

        /// <summary>AvatarPickerReply: AgentData(AgentID, QueryID) plus Data rows of id/first/last.</summary>
        internal static bool TryReadAvatarPickerReply(ReadOnlySpan<byte> body, Guid agent, out Guid queryId,
            out IReadOnlyList<SimAvatarPickerName> names)
        {
            queryId = Guid.Empty;
            names = Array.Empty<SimAvatarPickerName>();
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var recipient) == false
                || recipient != agent
                || reader.TryGuid(out var query) == false
                || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimAvatarPickerName[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var id) == false
                    || reader.TryString8(out var first) == false
                    || reader.TryString8(out var last) == false)
                {
                    return false;
                }

                rows[index] = new SimAvatarPickerName(id, first, last);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            queryId = query;
            names = Array.AsReadOnly(rows);
            return true;
        }
    }
}
