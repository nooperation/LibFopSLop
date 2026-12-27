namespace LibFopSLop.Client
{
    /// <summary>The folder a taken object goes to when the caller names none.</summary>
    internal static class TakeDestination
    {
        private const int ObjectsFolderType = 6;
        private const int TrashFolderType = 14;
        private const int InboxFolderType = 50;

        /// <summary>
        /// The folder the objects were rezzed from, as long as they agree on one that still exists outside Trash and Received
        /// Items; otherwise Objects (handle_take, llviewermenu.cpp:5369-5455). Null when the inventory has no Objects folder.
        /// </summary>
        public static Guid? ForTaking(IEnumerable<Guid> sourceFolders, InventorySkeleton inventory)
        {
            var sources = sourceFolders.Where(static id => id != Guid.Empty).Distinct().Take(2).ToArray();
            return sources is [var source] && IsUsable(source, inventory) ? source : FindSystemFolder(ObjectsFolderType, inventory);
        }

        /// <summary>Objects, whatever the object came from (handle_take_copy, llviewermenu.cpp:5238).</summary>
        public static Guid? ForCopies(InventorySkeleton inventory) => FindSystemFolder(ObjectsFolderType, inventory);

        public static Guid? ForDeleting(InventorySkeleton inventory) => FindSystemFolder(TrashFolderType, inventory);

        private static Guid? FindSystemFolder(int type, InventorySkeleton inventory)
        {
            return inventory.Folders.FirstOrDefault(folder => folder.PreferredType == type && folder.ParentId == inventory.RootId)?.Id;
        }

        private static bool IsUsable(Guid folderId, InventorySkeleton inventory)
        {
            var folders = new Dictionary<Guid, InventoryFolder>();
            foreach (var folder in inventory.Folders)
            {
                folders[folder.Id] = folder;
            }

            // The skeleton has the agent's own folders only, so one of the Library is not found. The root itself may do.
            var current = folderId;
            for (var depth = 0; depth <= folders.Count && current != inventory.RootId; depth++)
            {
                if (folders.TryGetValue(current, out var folder) == false || folder.PreferredType is TrashFolderType or InboxFolderType)
                {
                    return false;
                }

                current = folder.ParentId;
            }

            return current == inventory.RootId;
        }
    }
}
