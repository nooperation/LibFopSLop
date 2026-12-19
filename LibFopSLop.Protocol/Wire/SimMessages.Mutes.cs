using System.Text;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        internal static byte[] MuteListRequest(Guid agent, Guid session, uint muteCrc)
        {
            var body = AgentBody(agent, session, sizeof(uint));
            new FieldWriter(body.AsSpan(AgentDataSize)).UInt32(muteCrc);
            return body;
        }

        // MuteName goes out through addStringFast (llmutelist.cpp updateAdd/updateRemove), which counts and sends the NUL
        // terminator. The simulator drops the field's last byte, so a bare name was stored one character short.
        internal static byte[] UpdateMuteListEntry(Guid agent, Guid session, Guid muteId, string muteName, int muteType, uint muteFlags)
        {
            var body = AgentBody(agent, session, GuidSize + sizeof(byte) + StringPayloadSize(muteName) + sizeof(int) + sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(muteId);
            writer.String8(muteName);
            writer.Int32(muteType);
            writer.UInt32(muteFlags);
            return body;
        }

        internal static byte[] RemoveMuteListEntry(Guid agent, Guid session, Guid muteId, string muteName)
        {
            var body = AgentBody(agent, session, GuidSize + sizeof(byte) + StringPayloadSize(muteName));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(muteId);
            writer.String8(muteName);
            return body;
        }

        internal static bool TryReadMuteListUpdate(ReadOnlySpan<byte> body, out Guid agentId, out string fileName)
        {
            agentId = Guid.Empty;
            fileName = string.Empty;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var value) == false || reader.TryString8(out var name) == false || reader.Remaining != 0)
            {
                return false;
            }

            agentId = value;
            fileName = name;
            return true;
        }

        internal static bool TryReadUseCachedMuteList(ReadOnlySpan<byte> body, out Guid agentId)
        {
            agentId = Guid.Empty;
            var reader = new FieldReader(body);
            return reader.TryGuid(out agentId) && reader.Remaining == 0;
        }
    }
}
