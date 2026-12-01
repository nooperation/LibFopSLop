using System.Buffers.Binary;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        internal static byte[] CopyInventoryItem(Guid agent, Guid session, uint callback, Guid owner, Guid item, Guid destination, string newName = "")
        {
            ArgumentNullException.ThrowIfNull(newName);
            var nameSize = StringPayloadSize(newName);
            if (nameSize > byte.MaxValue)
            {
                throw new ArgumentException("NewName must fit in one byte length prefix.", nameof(newName));
            }

            var body = AgentBody(agent, session, BlockCountSize + sizeof(uint) + 3 * GuidSize + 1 + nameSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(1); // InventoryData
            writer.UInt32(callback);
            writer.Guid(owner);
            writer.Guid(item);
            writer.Guid(destination);
            writer.String8(newName); // Empty keeps the original name.
            return body;
        }

        internal static byte[] MoveInventoryItem(Guid agent, Guid session, Guid item, Guid destination, bool stamp)
        {
            return MoveInventoryItems(agent, session, [(item, destination, string.Empty)], stamp);
        }

        internal static byte[] MoveInventoryItems(Guid agent, Guid session, IReadOnlyList<(Guid ItemId, Guid FolderId, string NewName)> rows, bool stamp)
        {
            ArgumentNullException.ThrowIfNull(rows);
            if (rows.Count is 0 or > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(rows), "MoveInventoryItem requires 1-255 rows.");
            }

            var rowSize = 0;
            foreach (var row in rows)
            {
                ArgumentOutOfRangeException.ThrowIfEqual(row.ItemId, Guid.Empty);
                ArgumentOutOfRangeException.ThrowIfEqual(row.FolderId, Guid.Empty);
                ArgumentNullException.ThrowIfNull(row.NewName);
                var nameSize = StringPayloadSize(row.NewName);
                if (nameSize > byte.MaxValue)
                {
                    throw new ArgumentException("NewName must fit in one byte length prefix.", nameof(rows));
                }

                rowSize += 2 * GuidSize + sizeof(byte) + nameSize;
            }

            var body = AgentBody(agent, session, sizeof(byte) + BlockCountSize + rowSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Bool(stamp);
            writer.BlockCount(checked((byte)rows.Count)); // InventoryData
            foreach (var row in rows)
            {
                writer.Guid(row.ItemId);
                writer.Guid(row.FolderId);
                writer.String8(row.NewName);
            }

            return body;
        }

        internal static bool TryReadMoveInventoryItems(ReadOnlySpan<byte> body, Guid agent, out SimInventoryMove[] moves)
        {
            moves = [];
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false || agentId != agent
                || reader.TryGuid(out _) == false
                || reader.TryBool(out _) == false
                || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimInventoryMove[count];
            for (var index = 0; index < rows.Length; index++)
            {
                if (reader.TryGuid(out var itemId) == false
                    || reader.TryGuid(out var folderId) == false
                    || reader.TryString8(out var newName) == false)
                {
                    return false;
                }

                rows[index] = new SimInventoryMove(itemId, folderId, newName);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            moves = rows;
            return true;
        }

        internal static bool TryReadInventoryCopyBatch(ReadOnlySpan<byte> body, Guid agent, bool bulk, out InventoryCopyBatch batch)
        {
            batch = default!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false || agentId != agent)
            {
                return false;
            }

            var approved = true;
            if (bulk == false && (reader.TryBool(out approved) == false))
            {
                return false;
            }
            if (reader.TryGuid(out var transactionId) == false)
            {
                return false;
            }

            var folders = Array.Empty<InventoryFolderReply>();
            if (bulk == true)
            {
                if (reader.TryBlockCount(out var folderCount) == false)
                {
                    return false;
                }

                folders = new InventoryFolderReply[folderCount];
                for (var index = 0; index < folders.Length; index++)
                {
                    if (reader.TryGuid(out var folderId) == false
                        || reader.TryGuid(out var parentId) == false
                        || reader.TryInt8(out var folderType) == false
                        || reader.TryString8(out var folderName) == false)
                    {
                        return false;
                    }

                    folders[index] = new InventoryFolderReply(folderId, parentId, folderType, folderName);
                }
            }

            if (reader.TryBlockCount(out var itemCount) == false)
            {
                return false;
            }

            var entries = new InventoryCopyReply[itemCount];
            for (var index = 0; index < entries.Length; index++)
            {
                if (reader.TryGuid(out var itemId) == false)
                {
                    return false;
                }
                uint callback;
                Guid folderId;
                if (bulk == true)
                {
                    if (reader.TryUInt32(out callback) == false || reader.TryGuid(out folderId) == false)
                    {
                        return false;
                    }
                }
                else if (reader.TryGuid(out folderId) == false || reader.TryUInt32(out callback) == false)
                {
                    return false;
                }

                if (reader.TryGuid(out var creatorId) == false
                    || reader.TryGuid(out var ownerId) == false
                    || reader.TryGuid(out var groupId) == false
                    || reader.TryUInt32(out var baseMask) == false
                    || reader.TryUInt32(out var ownerMask) == false
                    || reader.TryUInt32(out var groupMask) == false
                    || reader.TryUInt32(out var everyoneMask) == false
                    || reader.TryUInt32(out var nextOwnerMask) == false
                    || reader.TryBool(out var groupOwned) == false
                    || reader.TryGuid(out var assetId) == false
                    || reader.TryInt8(out var assetType) == false
                    || reader.TryInt8(out var inventoryType) == false
                    || reader.TryUInt32(out var flags) == false
                    || reader.TryUInt8(out var saleType) == false
                    || reader.TryInt32(out var salePrice) == false
                    || reader.TryString8(out var name) == false
                    || reader.TryString8(out var description) == false
                    || reader.TryInt32(out var creationDate) == false
                    || reader.TryUInt32(out var checksum) == false)
                {
                    return false;
                }

                entries[index] = new InventoryCopyReply(
                    callback,
                    itemId,
                    folderId,
                    assetId,
                    creatorId,
                    ownerId,
                    groupId,
                    baseMask,
                    ownerMask,
                    groupMask,
                    everyoneMask,
                    nextOwnerMask,
                    groupOwned,
                    assetType,
                    inventoryType,
                    flags,
                    saleType,
                    salePrice,
                    name,
                    description,
                    creationDate,
                    checksum);
            }
            if (reader.AtEnd == false)
            {
                return false;
            }

            batch = new InventoryCopyBatch(approved, transactionId, folders, entries);
            return true;
        }

        internal static byte[] CreateInventoryItem(
            Guid agentId,
            Guid sessionId,
            uint callback,
            Guid folderId,
            string name,
            string description,
            byte assetType,
            byte inventoryType,
            Guid? transactionId = null,
            uint nextOwnerMask = 0x7FFFFFFF,
            byte inventorySubtype = 0)
        {
            var strings = 2 * sizeof(byte) + StringPayloadSize(name, terminateEmpty: true) + StringPayloadSize(description, terminateEmpty: true);
            var body = AgentBody(agentId, sessionId, 2 * sizeof(uint) + 2 * GuidSize + 3 * sizeof(byte) + strings);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(callback);
            writer.Guid(folderId);
            writer.Guid(transactionId ?? Guid.Empty);
            writer.UInt32(nextOwnerMask);
            writer.UInt8(assetType);
            writer.UInt8(inventoryType);
            writer.UInt8(inventorySubtype);
            writer.String8(name, terminateEmpty: true);
            writer.String8(description, terminateEmpty: true);
            return body;
        }

        /// <summary>RequestTaskInventory (Low 289) for the legacy UDP task-inventory path.</summary>
        internal static byte[] RequestTaskInventory(Guid agentId, Guid sessionId, uint localId)
        {
            var body = AgentBody(agentId, sessionId, sizeof(uint));
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(AgentDataSize), localId);
            return body;
        }

        /// <summary>
        /// ReplyTaskInventory (Low 290): the simulator announces a task inventory serial and, on the legacy path, a
        /// filename served by xfer. The viewer reads only the serial when the RequestTaskInventory capability exists
        /// and refetches the inventory over HTTP (llviewerobject.cpp:3363-3389). InventoryData is a Single block, so
        /// the body starts with TaskID, not a block count.
        /// </summary>
        internal static bool TryReadReplyTaskInventory(ReadOnlySpan<byte> body, out SimReplyTaskInventory reply)
        {
            reply = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var taskId) == false
                || reader.TryInt16(out var serial) == false
                || reader.TryString8(out var filename) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            reply = new SimReplyTaskInventory(taskId, serial, filename);
            return true;
        }
    }

    /// <summary>One ReplyTaskInventory announcement.</summary>
    public sealed record SimReplyTaskInventory(Guid TaskId, short Serial, string Filename)
    {
        public override string ToString()
        {
            return nameof(SimReplyTaskInventory);
        }
    }

    internal readonly record struct InventoryCopyReply(
        uint Callback,
        Guid ItemId,
        Guid FolderId,
        Guid AssetId,
        Guid CreatorId,
        Guid OwnerId,
        Guid GroupId,
        uint BaseMask,
        uint OwnerMask,
        uint GroupMask,
        uint EveryoneMask,
        uint NextOwnerMask,
        bool GroupOwned,
        sbyte AssetType,
        sbyte InventoryType,
        uint Flags,
        byte SaleType,
        int SalePrice,
        string Name,
        string Description,
        int CreationDate,
        uint Checksum);

    internal readonly record struct InventoryFolderReply(Guid FolderId, Guid ParentId, sbyte PreferredType, string Name);

    public sealed record SimInventoryMove(Guid ItemId, Guid FolderId, string NewName);

    internal sealed record InventoryCopyBatch(bool SimApproved, Guid TransactionId, IReadOnlyList<InventoryFolderReply> Folders, IReadOnlyList<InventoryCopyReply> Items);
}
