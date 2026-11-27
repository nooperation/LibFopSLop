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
            const sbyte LslTextAssetType = 10;
            const sbyte ScriptInventoryType = 10;
            const uint LslSubtypeFlags = 0;
            const byte NotForSale = 0;
            const int NoSalePrice = 0;
            var item = new SimInventoryItem(
                Guid.Empty, objectId, agent, agent, Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty,
                AllPermissions, AllPermissions, 0, 0, NextOwnerPermissions, LslSubtypeFlags, NotForSale, NoSalePrice,
                creationDate, name, description, LslTextAssetType, ScriptInventoryType);
            return RezScript(agent, session, localId, enabled, item);
        }

        internal static byte[] RezScript(Guid agent, Guid session, uint localId, bool enabled, SimInventoryItem item)
        {
            const byte NoTemplateBlocks = 0;
            var strings = StringPayloadSize(item.Name, true) + StringPayloadSize(item.Description, true);
            var inventoryFieldsSize = GuidSize + sizeof(uint) + 2 * sizeof(byte) + InventoryItemDataSize + strings;
            var body = AgentBody(agent, session, inventoryFieldsSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(Guid.Empty); // No active group association.
            writer.UInt32(localId);
            writer.Bool(enabled);
            WriteInventoryItem(ref writer, item);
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
