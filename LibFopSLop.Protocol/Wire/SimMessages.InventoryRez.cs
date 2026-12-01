using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    internal sealed record SimInventoryItem(
        Guid ItemId,
        Guid FolderId,
        Guid CreatorId,
        Guid OwnerId,
        Guid GroupId,
        Guid LastOwnerId,
        Guid AssetId,
        Guid ThumbnailId,
        uint BaseMask,
        uint OwnerMask,
        uint GroupMask,
        uint EveryoneMask,
        uint NextOwnerMask,
        uint Flags,
        byte SaleType,
        int SalePrice,
        int CreationDate,
        string Name,
        string Description,
        sbyte AssetType,
        sbyte InventoryType);

    public static partial class SimMessages
    {
        private const int InventoryItemDataSize = 6 * GuidSize + 5 * sizeof(uint) + 6 * sizeof(byte) + sizeof(uint) + 3 * sizeof(int);

        internal static byte[] RezInventoryObject(
            Guid agentId,
            Guid sessionId,
            Guid groupId,
            Vector3 rayStart,
            Vector3 rayEnd,
            bool bypassRaycast,
            SimInventoryItem item,
            Guid rayTargetId = default,
            bool removeItem = false,
            bool rezSelected = false,
            Guid fromTaskId = default)
        {
            const int RezDataSize = 2 * GuidSize + 2 * VectorSize + 4 * sizeof(byte) + 4 * sizeof(uint);
            var strings = StringPayloadSize(item.Name, terminateEmpty: true) + StringPayloadSize(item.Description, terminateEmpty: true);
            var body = AgentBody(agentId, sessionId, GuidSize + RezDataSize + InventoryItemDataSize + strings);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(groupId);

            // Object inventory rezzes set FromTaskID so the simulator saves the copy back into the task inventory.
            writer.Guid(fromTaskId);
            writer.Bool(bypassRaycast);
            writer.Vector(rayStart);
            writer.Vector(rayEnd);
            writer.Guid(rayTargetId);
            writer.Bool(false); // The viewer's inventory drop does not mark a precise intersection.
            writer.Bool(rezSelected); // True only in edit mode, when the viewer tracks the incoming selected root.
            writer.Bool(removeItem); // The viewer sets this for non-copyable and Trash items.
            writer.UInt32(item.Flags);
            writer.UInt32(item.GroupMask);
            writer.UInt32(item.EveryoneMask);
            writer.UInt32(item.NextOwnerMask);
            WriteInventoryItem(ref writer, item);
            return body;
        }

        /// <summary>
        /// RezObjectFromNotecard packs RezData from the embedded item's permissions, then NotecardData (notecard item and
        /// containing object) and the InventoryData row naming the embedded item (message_template.msg Low 294;
        /// lltooldraganddrop.cpp:1925-1978).
        /// </summary>
        internal static byte[] RezObjectFromNotecard(
            Guid agentId,
            Guid sessionId,
            Guid groupId,
            Vector3 rayStart,
            Vector3 rayEnd,
            bool bypassRaycast,
            bool rezSelected,
            bool removeItem,
            Guid notecardItemId,
            Guid objectId,
            Guid itemId,
            uint itemFlags,
            uint groupMask,
            uint everyoneMask,
            uint nextOwnerMask,
            Guid rayTargetId = default)
        {
            const int RezDataSize = 2 * GuidSize + 2 * VectorSize + 4 * sizeof(byte) + 4 * sizeof(uint);
            var body = AgentBody(agentId, sessionId, GuidSize + RezDataSize + 2 * GuidSize + BlockCountSize + GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(groupId);
            writer.Guid(Guid.Empty); // FromTaskID: the notecard source is identified by NotecardData instead.
            writer.Bool(bypassRaycast);
            writer.Vector(rayStart);
            writer.Vector(rayEnd);
            writer.Guid(rayTargetId);
            writer.Bool(false); // RayEndIsIntersection
            writer.Bool(rezSelected);
            writer.Bool(removeItem);
            writer.UInt32(itemFlags);
            writer.UInt32(groupMask);
            writer.UInt32(everyoneMask);
            writer.UInt32(nextOwnerMask);
            writer.Guid(notecardItemId);
            writer.Guid(objectId);
            writer.BlockCount(1);
            writer.Guid(itemId);
            return body;
        }

        internal static byte[] UpdateTaskInventory(Guid agentId, Guid sessionId, uint localId, SimInventoryItem item, Guid assetTransactionId = default)
        {
            const byte InventoryItemKey = 0;
            var strings = StringPayloadSize(item.Name, terminateEmpty: true) + StringPayloadSize(item.Description, terminateEmpty: true);
            var body = AgentBody(agentId, sessionId, sizeof(uint) + sizeof(byte) + InventoryItemDataSize + strings);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(localId);
            writer.UInt8(InventoryItemKey);
            WriteInventoryItem(ref writer, item, assetTransactionId);
            return body;
        }

        private static void WriteInventoryItem(ref FieldWriter writer, SimInventoryItem item, Guid assetTransactionId = default)
        {
            writer.Guid(item.ItemId);
            writer.Guid(item.FolderId);
            writer.Guid(item.CreatorId);
            writer.Guid(item.OwnerId);
            writer.Guid(item.GroupId);
            writer.UInt32(item.BaseMask);
            writer.UInt32(item.OwnerMask);
            writer.UInt32(item.GroupMask);
            writer.UInt32(item.EveryoneMask);
            writer.UInt32(item.NextOwnerMask);
            writer.Bool(false); // Individual ownership, not group ownership.
            writer.Guid(assetTransactionId); // Newly uploaded asset transaction, or null for an unchanged asset.
            writer.UInt8(unchecked((byte)item.AssetType));
            writer.UInt8(unchecked((byte)item.InventoryType));
            writer.UInt32(item.Flags);
            writer.UInt8(item.SaleType);
            writer.Int32(item.SalePrice);
            writer.String8(item.Name, terminateEmpty: true);
            writer.String8(item.Description, terminateEmpty: true);
            writer.Int32(item.CreationDate);
            var checksum = unchecked(GuidChecksum(item.ItemId) + GuidChecksum(item.FolderId) + GuidChecksum(item.CreatorId)
                + GuidChecksum(item.OwnerId) + GuidChecksum(item.LastOwnerId) + GuidChecksum(item.GroupId)
                + GuidChecksum(item.AssetId) + GuidChecksum(item.ThumbnailId) + item.BaseMask + item.OwnerMask + item.GroupMask + item.EveryoneMask
                + (uint)item.AssetType + (uint)item.InventoryType + item.Flags + (uint)item.SalePrice + item.SaleType * 0x07073096u + (uint)item.CreationDate);
            writer.UInt32(checksum);
        }
    }
}
