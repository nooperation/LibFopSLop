using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        internal static byte[] ObjectAttach(Guid agent, Guid session, byte attachmentPoint, uint localId, Quaternion rotation)
        {
            return ObjectAttach(agent, session, attachmentPoint, [(localId, rotation)]);
        }

        /// <summary>
        /// ObjectAttach packs every selected root into one message per region with a shared AttachmentPoint and each
        /// root's own packed rotation (llselectmgr.cpp:5129-5136, SEND_ONLY_ROOTS).
        /// </summary>
        internal static byte[] ObjectAttach(Guid agent, Guid session, byte attachmentPoint, IReadOnlyList<(uint LocalId, Quaternion Rotation)> rows)
        {
            ArgumentNullException.ThrowIfNull(rows);
            if (rows.Count is 0 or > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(rows), "ObjectAttach requires 1-255 roots.");
            }

            var body = AgentBody(agent, session, sizeof(byte) + BlockCountSize + rows.Count * (sizeof(uint) + 12));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt8(attachmentPoint); // AgentData.AttachmentPoint
            writer.BlockCount(checked((byte)rows.Count));
            foreach (var (localId, rotation) in rows)
            {
                writer.UInt32(localId);
                writer.Quaternion(rotation); // 12-byte packed quaternion, like the viewer
            }

            return body;
        }

        internal static byte[] ObjectDrop(Guid agent, Guid session, uint localId)
        {
            return ObjectDrop(agent, session, [localId]);
        }

        internal static byte[] ObjectDrop(Guid agent, Guid session, IReadOnlyList<uint> localIds)
        {
            ArgumentNullException.ThrowIfNull(localIds);
            if (localIds.Count is 0 or > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(localIds), "Supply 1-255 local ids.");
            }

            var body = AgentBody(agent, session, BlockCountSize + sizeof(uint) * localIds.Count);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(checked((byte)localIds.Count));
            foreach (var localId in localIds)
            {
                writer.UInt32(localId);
            }

            return body;
        }
    }
}
