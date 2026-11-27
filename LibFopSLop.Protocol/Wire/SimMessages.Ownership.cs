using System.Buffers.Binary;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        internal static byte[] ObjectOwner(Guid agent, Guid session, uint localId, Guid ownerId, Guid groupId, bool bypassPermissions)
        {
            const int HeaderDataSize = sizeof(byte) + 2 * GuidSize;
            var body = AgentBody(agent, session, HeaderDataSize + BlockCountSize + sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Bool(bypassPermissions); // HeaderData.Override, the viewer's god bit
            writer.Guid(ownerId);
            writer.Guid(groupId);
            writer.BlockCount(1);
            writer.UInt32(localId);
            return body;
        }

        internal static byte[] ObjectGroup(Guid agent, Guid session, Guid groupId, uint localId)
        {
            var body = AgentBody(agent, session, GuidSize + BlockCountSize + sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(groupId); // AgentData.GroupID
            writer.BlockCount(1);
            writer.UInt32(localId);
            return body;
        }


        internal static byte[] ObjectIncludeInSearch(Guid agent, Guid session, uint localId, bool includeInSearch)
        {
            var body = AgentBody(agent, session, BlockCountSize + sizeof(uint) + sizeof(byte));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(1);
            writer.UInt32(localId);
            writer.Bool(includeInSearch);
            return body;
        }

        internal static bool HasFlag(uint updateFlags, int bit)
        {
            return (updateFlags & (1u << bit)) != 0;
        }
    }
}
