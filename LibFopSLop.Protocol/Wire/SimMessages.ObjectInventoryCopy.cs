namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        internal static byte[] CopyTaskInventoryItem(Guid agent, Guid session, Guid folderId, uint localId, Guid itemId)
        {
            var body = AgentBody(agent, session, GuidSize + sizeof(uint) + GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(folderId);
            writer.UInt32(localId);
            writer.Guid(itemId);
            return body;
        }

        /// <summary>DeRezObject with the viewer AgentBlock plus up to 250 root local ids in one packet.</summary>
        internal static byte[] DeRezObject(Guid agent, Guid session, Guid groupId, byte destination, Guid destinationId, Guid transactionId,
            byte packetCount, byte packetNumber, ReadOnlySpan<uint> localIds)
        {
            var body = AgentBody(agent, session, 3 * GuidSize + 3 * sizeof(byte) + BlockCountSize + localIds.Length * sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(groupId);
            writer.UInt8(destination);
            writer.Guid(destinationId);
            writer.Guid(transactionId);
            writer.UInt8(packetCount);
            writer.UInt8(packetNumber);
            writer.BlockCount(checked((byte)localIds.Length));
            foreach (var localId in localIds)
            {
                writer.UInt32(localId);
            }

            return body;
        }

        internal static byte[] TakeObjectCopy(Guid agentId, Guid sessionId, Guid groupId, uint localId, Guid folderId, Guid transactionId)
        {
            const byte AcquireToAgentInventory = 1;
            const byte PacketCount = 1;
            const byte PacketNumber = 0;
            var body = AgentBody(agentId, sessionId, 3 * GuidSize + 3 * sizeof(byte) + BlockCountSize + sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(groupId);
            writer.UInt8(AcquireToAgentInventory);
            writer.Guid(folderId);
            writer.Guid(transactionId);
            writer.UInt8(PacketCount);
            writer.UInt8(PacketNumber);
            writer.BlockCount(1);
            writer.UInt32(localId);
            return body;
        }

        internal static bool TryReadObjectDerezAck(ReadOnlySpan<byte> body, out Guid transactionId, out bool success)
        {
            var reader = new FieldReader(body);
            success = false;
            return reader.TryGuid(out transactionId) && reader.TryBool(out success) && reader.AtEnd;
        }
    }
}
