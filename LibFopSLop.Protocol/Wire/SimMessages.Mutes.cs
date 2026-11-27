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

        internal static byte[] UpdateMuteListEntry(Guid agent, Guid session, Guid muteId, string muteName, int muteType, uint muteFlags)
        {
            var nameBytes = Encoding.UTF8.GetBytes(muteName);
            var body = AgentBody(agent, session, GuidSize + sizeof(byte) + nameBytes.Length + sizeof(int) + sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(muteId);
            writer.UInt8(checked((byte)nameBytes.Length));
            nameBytes.CopyTo(body.AsSpan(AgentDataSize + GuidSize + sizeof(byte)));
            var typeOffset = AgentDataSize + GuidSize + sizeof(byte) + nameBytes.Length;
            writer = new FieldWriter(body.AsSpan(typeOffset));
            writer.Int32(muteType);
            writer.UInt32(muteFlags);
            return body;
        }

        internal static byte[] RemoveMuteListEntry(Guid agent, Guid session, Guid muteId, string muteName)
        {
            var nameBytes = Encoding.UTF8.GetBytes(muteName);
            var body = AgentBody(agent, session, GuidSize + sizeof(byte) + nameBytes.Length);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(muteId);
            writer.UInt8(checked((byte)nameBytes.Length));
            nameBytes.CopyTo(body.AsSpan(AgentDataSize + GuidSize + sizeof(byte)));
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
