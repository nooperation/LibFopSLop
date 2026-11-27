using System.Buffers.Binary;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        internal static byte[] RemoveTaskInventory(Guid agent, Guid session, uint localId, Guid itemId)
        {
            var body = AgentBody(agent, session, sizeof(uint) + GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(localId);
            writer.Guid(itemId);
            return body;
        }

        internal static byte[] SetScriptRunning(Guid agent, Guid session, Guid objectId, Guid itemId, bool running)
        {
            var body = AgentBody(agent, session, 2 * GuidSize + sizeof(byte));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(objectId);
            writer.Guid(itemId);
            writer.Bool(running);
            return body;
        }

        internal static byte[] ScriptReset(Guid agent, Guid session, Guid objectId, Guid itemId)
        {
            var body = AgentBody(agent, session, 2 * GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(objectId);
            writer.Guid(itemId);
            return body;
        }

        internal static byte[] GetScriptRunning(Guid objectId, Guid itemId)
        {
            var body = new byte[2 * GuidSize];
            var writer = new FieldWriter(body);
            writer.Guid(objectId);
            writer.Guid(itemId);
            return body;
        }

        internal static byte[] RezScript(Guid agent, Guid session, Guid objectId, uint localId, string name, string description, bool enabled, int creationDate)
        {
            const uint AllPermissions = 0x7fffffff;
            const uint NextOwnerPermissions = (1u << 13) | (1u << 14) | (1u << 15) | (1u << 19);
            const byte LslTextAssetType = 10;
            const byte ScriptInventoryType = 10;
            const uint LslSubtypeFlags = 0;
            const byte NotForSale = 0;
            const int NoSalePrice = 0;
            const byte NoTemplateBlocks = 0;
            var stringFieldsSize = 2 * sizeof(byte) + StringPayloadSize(name, true) + StringPayloadSize(description, true);
            var inventoryFieldsSize = 7 * GuidSize + 10 * sizeof(uint) + 6 * sizeof(byte) + stringFieldsSize;
            var body = AgentBody(agent, session, inventoryFieldsSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(Guid.Empty); // No active group association.
            writer.UInt32(localId);
            writer.Bool(enabled);
            writer.Guid(Guid.Empty); // The simulator assigns the new item ID.
            writer.Guid(objectId);
            writer.Guid(agent);
            writer.Guid(agent);
            writer.Guid(Guid.Empty);
            writer.UInt32(AllPermissions);
            writer.UInt32(AllPermissions);
            writer.UInt32(0); // Group permissions.
            writer.UInt32(0); // Everyone permissions.
            writer.UInt32(NextOwnerPermissions);
            writer.Bool(false); // Not group-owned.
            writer.Guid(Guid.Empty); // No uploaded asset transaction; request the default script.
            writer.UInt8(LslTextAssetType);
            writer.UInt8(ScriptInventoryType);
            writer.UInt32(LslSubtypeFlags);
            writer.UInt8(NotForSale);
            writer.Int32(NoSalePrice);
            writer.String8(name, true);
            writer.String8(description, true);
            writer.Int32(creationDate);
            // Viewer inventory checksum excludes next-owner permissions, names and descriptions.
            var checksum = unchecked(GuidChecksum(objectId) + 2 * GuidChecksum(agent) + 2 * AllPermissions + LslTextAssetType + ScriptInventoryType + (uint)creationDate);
            writer.UInt32(checksum);
            writer.BlockCount(NoTemplateBlocks);
            return body;
        }

        private static uint GuidChecksum(Guid id)
        {
            Span<byte> bytes = stackalloc byte[GuidSize];
            WriteGuid(bytes, id);
            var sum = 0u;
            for (var offset = 0; offset < bytes.Length; offset += sizeof(uint))
            {
                sum = unchecked(sum + BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]));
            }

            return sum;
        }
    }
}
