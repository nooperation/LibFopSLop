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

        internal static byte[] RezScript(
            Guid agent,
            Guid session,
            Guid objectId,
            Guid groupId,
            uint localId,
            string name,
            string description,
            bool enabled,
            int creationDate,
            int subtype = 0,
            Guid templateItemId = default)
        {
            const uint AllPermissions = 0x7fffffff;
            const uint NextOwnerPermissions = (1u << 13) | (1u << 14) | (1u << 15) | (1u << 19);
            const sbyte LslTextAssetType = 10;
            const sbyte ScriptInventoryType = 10;
            const byte NotForSale = 0;
            const int NoSalePrice = 0;
            var item = new SimInventoryItem(
                Guid.Empty, objectId, agent, agent, Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty,
                AllPermissions, AllPermissions, 0, 0, NextOwnerPermissions, unchecked((uint)subtype), NotForSale,
                NoSalePrice, creationDate, name, description, LslTextAssetType, ScriptInventoryType);
            return RezScript(agent, session, groupId, localId, enabled, item, templateItemId);
        }

        internal static byte[] RezScript(Guid agent, Guid session, Guid groupId, uint localId, bool enabled, SimInventoryItem item, Guid templateItemId = default)
        {
            var templateBlocks = item.AssetId == Guid.Empty && templateItemId != Guid.Empty ? 1 : 0;
            var strings = StringPayloadSize(item.Name, true) + StringPayloadSize(item.Description, true);
            var inventoryFieldsSize = GuidSize + sizeof(uint) + 2 * sizeof(byte) + InventoryItemDataSize + strings
                + templateBlocks * GuidSize;
            var body = AgentBody(agent, session, inventoryFieldsSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(groupId);
            writer.UInt32(localId);
            writer.Bool(enabled);
            WriteInventoryItem(ref writer, item);
            writer.BlockCount(checked((byte)templateBlocks));
            if (templateBlocks == 1)
            {
                writer.Guid(templateItemId);
            }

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
