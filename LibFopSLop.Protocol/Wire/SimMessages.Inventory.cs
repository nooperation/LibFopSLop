namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        internal static byte[] CopyInventoryItem(Guid agent, Guid session, uint callback, Guid owner, Guid item, Guid destination)
        {
            var body = AgentBody(agent, session, BlockCountSize + sizeof(uint) + 3 * GuidSize + sizeof(byte));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(1); // InventoryData
            writer.UInt32(callback);
            writer.Guid(owner);
            writer.Guid(item);
            writer.Guid(destination);
            writer.String8(string.Empty); // NewName: keep the original name.
            return body;
        }

        internal static byte[] MoveInventoryItem(Guid agent, Guid session, Guid item, Guid destination, bool stamp)
        {
            var body = AgentBody(agent, session, sizeof(byte) + BlockCountSize + 2 * GuidSize + sizeof(byte));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Bool(stamp);
            writer.BlockCount(1); // InventoryData
            writer.Guid(item);
            writer.Guid(destination);
            writer.String8(string.Empty); // NewName: keep the original name.
            return body;
        }

        internal static bool TryReadInventoryCopyReplies(ReadOnlySpan<byte> body, Guid agent, bool bulk, out InventoryCopyReply[] replies)
        {
            return TryReadInventoryCopyReplies(body, agent, bulk, out replies, out _);
        }

        internal static bool TryReadInventoryCopyReplies(ReadOnlySpan<byte> body, Guid agent, bool bulk, out InventoryCopyReply[] replies, out Guid transactionId)
        {
            replies = [];
            transactionId = Guid.Empty;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false || agentId != agent)
            {
                return false;
            }

            if (bulk == false && (reader.TryUInt8(out var approved) == false || approved != 1))
            {
                return false;
            }
            if (reader.TryGuid(out transactionId) == false)
            {
                return false;
            }
            if (bulk == true)
            {
                if (reader.TryBlockCount(out var folderCount) == false)
                {
                    return false;
                }
                for (var index = 0; index < folderCount; index++)
                {
                    if (reader.TryGuid(out var ignoredFolderId) == false
                        || reader.TryGuid(out var ignoredParentId) == false
                        || reader.TryUInt8(out var ignoredFolderType) == false
                        || reader.TryString8(out var ignoredFolderName) == false)
                    {
                        return false;
                    }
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
                if (TryReadIgnoredInventoryReplyFields(ref reader, out var assetId) == false)
                {
                    return false;
                }

                entries[index] = new InventoryCopyReply(callback, itemId, folderId, assetId);
            }
            if (reader.AtEnd == false)
            {
                return false;
            }

            replies = entries;
            return true;
        }

        private static bool TryReadIgnoredInventoryReplyFields(ref FieldReader reader, out Guid assetId)
        {
            assetId = Guid.Empty;
            return reader.TryGuid(out var ignoredCreatorId)
                && reader.TryGuid(out var ignoredOwnerId)
                && reader.TryGuid(out var ignoredGroupId)
                && reader.TryUInt32(out var ignoredBaseMask)
                && reader.TryUInt32(out var ignoredOwnerMask)
                && reader.TryUInt32(out var ignoredGroupMask)
                && reader.TryUInt32(out var ignoredEveryoneMask)
                && reader.TryUInt32(out var ignoredNextOwnerMask)
                && reader.TryBool(out var ignoredGroupOwned)
                && reader.TryGuid(out assetId)
                && reader.TryUInt8(out var ignoredAssetType)
                && reader.TryUInt8(out var ignoredInventoryType)
                && reader.TryUInt32(out var ignoredFlags)
                && reader.TryUInt8(out var ignoredSaleType)
                && reader.TryInt32(out var ignoredSalePrice)
                && reader.TryString8(out var ignoredName)
                && reader.TryString8(out var ignoredDescription)
                && reader.TryInt32(out var ignoredCreationDate)
                && reader.TryUInt32(out var ignoredChecksum);
        }

        internal static byte[] CreateInventoryItem(Guid agentId, Guid sessionId, uint callback, Guid folderId, string name, string description, byte assetType, byte inventoryType)
        {
            const uint NextOwnerAllPermissions = 0x7FFFFFFF;
            const byte NoInventorySubtype = 0;
            var strings = 2 * sizeof(byte) + StringPayloadSize(name, terminateEmpty: true) + StringPayloadSize(description, terminateEmpty: true);
            var body = AgentBody(agentId, sessionId, 2 * sizeof(uint) + 2 * GuidSize + 3 * sizeof(byte) + strings);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(callback);
            writer.Guid(folderId);
            writer.Guid(Guid.Empty);
            writer.UInt32(NextOwnerAllPermissions);
            writer.UInt8(assetType);
            writer.UInt8(inventoryType);
            writer.UInt8(NoInventorySubtype);
            writer.String8(name, terminateEmpty: true);
            writer.String8(description, terminateEmpty: true);
            return body;
        }
    }

    internal readonly record struct InventoryCopyReply(uint Callback, Guid ItemId, Guid FolderId, Guid AssetId = default);
}
