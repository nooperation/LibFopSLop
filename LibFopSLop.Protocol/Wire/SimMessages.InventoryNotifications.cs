namespace LibFopSLop.Protocol.Wire
{
    /// <summary>SaveAssetIntoInventory (Low 272): the simulator stored a new asset id for an existing inventory item.</summary>
    public sealed record SimInventoryAssetSaved(Guid AgentId, Guid ItemId, Guid NewAssetId)
    {
        public override string ToString()
        {
            return nameof(SimInventoryAssetSaved);
        }
    }

    /// <summary>DerezContainer (Low 104): an object whose contents were taken into inventory.</summary>
    public sealed record SimContainerDerezed(Guid ObjectId, bool Delete)
    {
        public override string ToString()
        {
            return nameof(SimContainerDerezed);
        }
    }

    /// <summary>RemoveInventoryObjects (Low 284): item ids and folder ids the dataserver removed.</summary>
    public sealed record SimInventoryRemoved(IReadOnlyList<Guid> FolderIds, IReadOnlyList<Guid> ItemIds)
    {
        public override string ToString()
        {
            return nameof(SimInventoryRemoved);
        }
    }

    public static partial class SimMessages
    {
        internal static bool TryReadSaveAssetIntoInventory(ReadOnlySpan<byte> body, out SimInventoryAssetSaved saved)
        {
            saved = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false
                || reader.TryGuid(out var itemId) == false
                || reader.TryGuid(out var newAssetId) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            saved = new SimInventoryAssetSaved(agentId, itemId, newAssetId);
            return true;
        }

        internal static bool TryReadDerezContainer(ReadOnlySpan<byte> body, out SimContainerDerezed derezzed)
        {
            derezzed = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var objectId) == false || reader.TryBool(out var delete) == false || reader.AtEnd == false)
            {
                return false;
            }

            derezzed = new SimContainerDerezed(objectId, delete);
            return true;
        }

        internal static bool TryReadRemoveInventoryFolder(ReadOnlySpan<byte> body, out Guid agentId, out IReadOnlyList<Guid> folderIds)
        {
            agentId = default;
            folderIds = Array.Empty<Guid>();
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readAgent) == false
                || reader.TryGuid(out var ignoredSession) == false
                || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var folders = new Guid[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var folderId) == false)
                {
                    return false;
                }

                folders[index] = folderId;
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            agentId = readAgent;
            folderIds = Array.AsReadOnly(folders);
            return true;
        }

        internal static bool TryReadRemoveInventoryObjects(ReadOnlySpan<byte> body, out Guid agentId, out SimInventoryRemoved removed)
        {
            agentId = default;
            removed = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readAgent) == false
                || reader.TryGuid(out var ignoredSession) == false
                || reader.TryBlockCount(out var folderCount) == false)
            {
                return false;
            }

            var folders = new Guid[folderCount];
            for (var index = 0; index < folderCount; index++)
            {
                if (reader.TryGuid(out var folderId) == false)
                {
                    return false;
                }

                folders[index] = folderId;
            }

            if (reader.TryBlockCount(out var itemCount) == false)
            {
                return false;
            }

            var items = new Guid[itemCount];
            for (var index = 0; index < itemCount; index++)
            {
                if (reader.TryGuid(out var itemId) == false)
                {
                    return false;
                }

                items[index] = itemId;
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            agentId = readAgent;
            removed = new SimInventoryRemoved(Array.AsReadOnly(folders), Array.AsReadOnly(items));
            return true;
        }
        /// <summary>
        /// ChangeInventoryItemFlags: one flags row per item, Unencoded and Low frequency. The viewer sends it unconditionally
        /// from <c>LLTracker::setLandmarkVisited</c> when a tracked landmark is first visited.
        /// </summary>
        internal static byte[] ChangeInventoryItemFlags(Guid agent, Guid session, IReadOnlyList<(Guid ItemId, uint Flags)> items)
        {
            ArgumentNullException.ThrowIfNull(items);
            if (items.Count is <= 0 or > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(items));
            }

            var body = AgentBody(agent, session, 1 + items.Count * (GuidSize + sizeof(uint)));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(checked((byte)items.Count));
            foreach (var item in items)
            {
                writer.Guid(item.ItemId);
                writer.UInt32(item.Flags);
            }

            return body;
        }

        /// <summary>
        /// MoveInventoryFolder: the viewer's folder move with the re-timestamp stamp. <c>LLViewerInventoryCategory::
        /// updateParentOnServer</c> sends it unconditionally, so current servers still receive it.
        /// </summary>
        internal static byte[] MoveInventoryFolder(Guid agent, Guid session, bool stamp, IReadOnlyList<(Guid FolderId, Guid ParentId)> folders)
        {
            ArgumentNullException.ThrowIfNull(folders);
            if (folders.Count is <= 0 or > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(folders));
            }

            var body = AgentBody(agent, session, sizeof(byte) + 1 + folders.Count * (2 * GuidSize));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Bool(stamp);
            writer.BlockCount(checked((byte)folders.Count));
            foreach (var folder in folders)
            {
                writer.Guid(folder.FolderId);
                writer.Guid(folder.ParentId);
            }

            return body;
        }
    }
}
