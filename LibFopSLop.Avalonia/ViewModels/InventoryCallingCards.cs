namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Calling-card rules of the inventory menu: LLCallingCardBridge (llinventorybridge.cpp:6638-6680, 6719-6777) and
    /// LLInventoryPanel::beginIMSession (llinventorypanel.cpp:1753-1838). A calling card names its resident by the
    /// item's creator.
    /// </summary>
    public static class InventoryCallingCards
    {
        /// <summary>
        /// The card's resident when it is a "good card" (a creator that is not this agent); otherwise empty.
        /// </summary>
        public static Guid Resident(InventoryTreeNodeViewModel node, Guid selfId)
        {
            if (node.IsCallingCard == false || node.Item?.CreatorId is not { } creator || creator == Guid.Empty || creator == selfId)
            {
                return Guid.Empty;
            }

            return creator;
        }

        /// <summary>
        /// LLFolderType::lookupIsProtectedType: every default folder type is protected except outfits and the unused
        /// ensemble range; ordinary folders (below zero) are not.
        /// </summary>
        public static bool IsProtectedFolderType(int preferredType)
        {
            return preferredType >= 0 && preferredType != 47 && preferredType is < 26 or > 45;
        }

        /// <summary>
        /// LLFolderBridge's "Conference Chat Folder" entry (llinventorybridge.cpp:4818-4827): a personal, non-system
        /// folder with a calling card somewhere among its loaded descendants.
        /// </summary>
        public static bool FolderOffersConference(InventoryTreeNodeViewModel folder)
        {
            if (folder.IsFolder == false || folder.IsFolderLink || folder.Source != LibFopSLop.Client.InventorySource.Personal
                || folder.IsInTrash || IsProtectedFolderType(folder.PreferredType))
            {
                return false;
            }

            return ContainsCallingCard(folder);
        }

        /// <summary>
        /// The conference members beginIMSession collects: for a folder, the unique friend creators of its calling
        /// cards (LLUniqueBuddyCollector), for a calling card its creator; either way only friends who are online.
        /// The agent and empty creators never join.
        /// </summary>
        public static IReadOnlyList<Guid> ConferenceMembers(
            IEnumerable<InventoryTreeNodeViewModel> selection,
            Guid selfId,
            Func<Guid, bool> isFriendOnline)
        {
            var members = new List<Guid>();
            var seen = new HashSet<Guid>();
            foreach (var node in selection)
            {
                if (node.IsFolder)
                {
                    CollectFolder(node, selfId, isFriendOnline, members, seen);
                }
                else if (node.IsCallingCard && node.Item?.CreatorId is { } creator)
                {
                    Add(creator, selfId, isFriendOnline, members, seen);
                }
            }

            return members;
        }

        private static void CollectFolder(
            InventoryTreeNodeViewModel folder,
            Guid selfId,
            Func<Guid, bool> isFriendOnline,
            List<Guid> members,
            HashSet<Guid> seen)
        {
            if (folder.IsTrash)
            {
                return;
            }

            foreach (var item in folder.AllItems)
            {
                if (item.AssetType == 2 && item.CreatorId is { } creator)
                {
                    Add(creator, selfId, isFriendOnline, members, seen);
                }
            }

            foreach (var child in folder.Subfolders)
            {
                CollectFolder(child, selfId, isFriendOnline, members, seen);
            }
        }

        private static void Add(Guid creator, Guid selfId, Func<Guid, bool> isFriendOnline, List<Guid> members, HashSet<Guid> seen)
        {
            if (creator != Guid.Empty && creator != selfId && isFriendOnline(creator) && seen.Add(creator))
            {
                members.Add(creator);
            }
        }

        private static bool ContainsCallingCard(InventoryTreeNodeViewModel folder)
        {
            foreach (var item in folder.AllItems)
            {
                if (item.AssetType == 2)
                {
                    return true;
                }
            }

            foreach (var child in folder.Subfolders)
            {
                if (ContainsCallingCard(child))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
