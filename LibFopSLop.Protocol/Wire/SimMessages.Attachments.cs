using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        internal static byte[] ObjectAttach(Guid agent, Guid session, byte attachmentPoint, uint localId, Quaternion rotation)
        {
            var body = AgentBody(agent, session, sizeof(byte) + BlockCountSize + sizeof(uint) + 12);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt8(attachmentPoint); // AgentData.AttachmentPoint
            writer.BlockCount(1);
            writer.UInt32(localId);
            writer.Quaternion(rotation); // 12-byte packed quaternion, like the viewer
            return body;
        }

        internal static byte[] ObjectDrop(Guid agent, Guid session, uint localId)
        {
            var body = AgentBody(agent, session, BlockCountSize + sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(1);
            writer.UInt32(localId);
            return body;
        }
    }
}
