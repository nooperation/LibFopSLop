using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>The inventory for a small screen: what can be read or looked at first, the folders as they are after that.</summary>
    public static class OwnThings
    {
        public const int Texture = 0;
        public const int CallingCard = 2;
        public const int Landmark = 3;
        public const int Clothing = 5;
        public const int Attachment = 6;
        public const int Notecard = 7;
        public const int BodyPart = 13;
        public const int Gesture = 21;
        private const int Trash = 14;
        private const uint ModifyRight = 0x4000;
        private const int Snapshot = 15;
        private const int CurrentOutfit = 46;
        private const int OrdinaryFolder = -1;
        private const int SavedOutfit = 47;
        private const int DeepestFolder = 64;

        private static readonly int[] s_firstTypes = [Notecard, Landmark, Texture, Snapshot];

        /// <summary>Whether there is a page or a card for it: a text, a place or a picture.</summary>
        public static bool CanOpen(int? assetType) => assetType is Texture or Landmark or Notecard;

        /// <summary>What somebody wrote about an item; empty for what stands there when nobody did.</summary>
        public static string DescriptionOf(string? description)
        {
            var text = description?.Trim() ?? string.Empty;
            return text.Trim('(', ')').ToUpperInvariant() is "NO DESCRIPTION" or "NONE" ? string.Empty : text;
        }

        /// <summary>Whether it can have another name: the right to change it, and no calling card (LLItemBridge::isItemRenameable, llinventorybridge.cpp:2159).</summary>
        public static bool CanRename(InventoryItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            return item.AssetType != CallingCard && CanModify(item);
        }

        /// <summary>Unknown counts as allowed: the grid has the last word.</summary>
        public static bool CanModify(InventoryItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            return item.OwnerMask is not { } mask || (mask & ModifyRight) != 0;
        }

        /// <summary>The folders new notecards, landmarks and pictures go to.</summary>
        public static IReadOnlyList<InventoryFolder> FirstFolders(InventorySkeleton skeleton)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            return [.. s_firstTypes.Select(type => skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == type && folder.ParentId == skeleton.RootId)).OfType<InventoryFolder>()];
        }

        public static InventoryFolder? TrashOf(InventorySkeleton skeleton)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            return skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == Trash && folder.ParentId == skeleton.RootId);
        }

        public static IReadOnlyList<InventoryFolder> FoldersIn(InventorySkeleton skeleton, Guid parentId)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            return [.. skeleton.Folders.Where(folder => folder.ParentId == parentId && folder.Id != parentId).OrderBy(static folder => folder.Name, StringComparer.CurrentCultureIgnoreCase)];
        }

        /// <summary>The folders at any depth whose name holds the text, each with the one it lies in; those that begin with it first. What is in the Trash is left out.</summary>
        public static IReadOnlyList<(InventoryFolder Folder, string Within)> FindFolders(InventorySkeleton skeleton, string wanted)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            var folders = FoldersById(skeleton);
            return
            [
                .. skeleton.Folders
                    .Where(folder => folder.Id != skeleton.RootId && folder.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase) && IsInTrash(folders, folder.ParentId) == false)
                    .OrderByDescending(folder => folder.Name.StartsWith(wanted, StringComparison.CurrentCultureIgnoreCase))
                    .ThenBy(static folder => folder.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(folder => (folder, folder.ParentId != skeleton.RootId && folders.TryGetValue(folder.ParentId, out var within) ? within.Name : string.Empty)),
            ];
        }

        /// <summary>
        /// The items in all folders that hold every word, each with the folder it lies in: those named so before those only
        /// described so, then the newest first. What is in the Trash is left out.
        /// </summary>
        public static IReadOnlyList<(InventoryItem Item, string Within)> FindItems(InventorySkeleton skeleton, InventoryCacheService cache, string wanted)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            ArgumentNullException.ThrowIfNull(cache);
            var search = new InventorySearch(wanted, 0, null);
            if (search.IsEmpty)
            {
                return [];
            }

            var folders = FoldersById(skeleton);
            return
            [
                .. cache.FindItems(InventorySource.Personal, search.Matches)
                    .Where(item => IsInTrash(folders, item.ParentId) == false)
                    .OrderByDescending(item => search.HasWords(item.Name, string.Empty))
                    .ThenByDescending(static item => item.CreatedAt ?? 0)
                    .ThenBy(static item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(item => (item, item.ParentId != skeleton.RootId && folders.TryGetValue(item.ParentId, out var folder) ? folder.Name : string.Empty)),
            ];
        }

        /// <summary>A folder as it was read last, with what its links lead to; null when it has changed since or was never read.</summary>
        public static InventoryContents? KnownContents(InventoryCacheService cache, InventoryFolder folder)
        {
            ArgumentNullException.ThrowIfNull(cache);
            ArgumentNullException.ThrowIfNull(folder);
            if (cache.TryGetCachedFolder(folder.Id, InventorySource.Personal, folder.Version, out var items, out var links) == false)
            {
                return null;
            }

            return new InventoryContents(folder, [], items,
                [.. links.Select(link => link.Item is null && link.IsFolderLink == false && cache.TryGetItem(link.TargetId, out var target) ? link with { Item = target } : link)]);
        }

        public static bool IsInTrash(InventorySkeleton skeleton, Guid folderId) => IsIn(skeleton, folderId, static folder => folder.PreferredType == Trash);

        /// <summary>Whether the folder, or one around it, passes the test.</summary>
        internal static bool IsIn(InventorySkeleton skeleton, Guid folderId, Func<InventoryFolder, bool> test)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            return IsIn(FoldersById(skeleton), folderId, test);
        }

        /// <summary>The names of the folders with a link to the item, as far as they were read, one for each link. The Trash does not count, nor does what is worn or in use just now.</summary>
        public static IReadOnlyList<string> FoldersLinkingTo(InventorySkeleton skeleton, InventoryCacheService cache, Guid itemId)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            ArgumentNullException.ThrowIfNull(cache);
            var folders = FoldersById(skeleton);
            return
            [
                .. cache.FindLinksTo(itemId, isFolderLink: false, InventorySource.Personal)
                    .Where(link => IsIn(folders, link.ParentId, static folder => folder.PreferredType is Trash or CurrentOutfit) == false)
                    .Select(link => folders.TryGetValue(link.ParentId, out var folder) ? folder.Name : string.Empty),
            ];
        }

        /// <summary>The names of the folders outside a folder with a link to something in it, one for each link, as <see cref="FoldersLinkingTo"/>.</summary>
        public static IReadOnlyList<string> FoldersLinkingInto(InventorySkeleton skeleton, InventoryCacheService cache, Guid folderId)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            ArgumentNullException.ThrowIfNull(cache);
            var folders = FoldersById(skeleton);
            var names = new List<string>();
            foreach (var folder in folders.Values)
            {
                if (cache.FindFolderLinks(folder.Id, InventorySource.Personal) is not { Count: > 0 } links
                    || IsIn(folders, folder.Id, around => around.Id == folderId || around.PreferredType is Trash or CurrentOutfit))
                {
                    continue;
                }

                var leading = links.Count(link => IsIn(folders, link.IsFolderLink ? link.TargetId : cache.TryGetItem(link.TargetId, out var item) ? item.ParentId : Guid.Empty, around => around.Id == folderId));
                names.AddRange(Enumerable.Repeat(folder.Name, leading));
            }

            return names;
        }

        /// <summary>Whether a folder is one of these, lies in one or has one in it. Those in the Trash do not count.</summary>
        public static bool HoldsOrIsHeldBy(InventorySkeleton skeleton, Guid folderId, IReadOnlyCollection<Guid> others)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            ArgumentNullException.ThrowIfNull(others);
            if (others.Count == 0)
            {
                return false;
            }

            var folders = FoldersById(skeleton);
            return IsIn(folders, folderId, folder => others.Contains(folder.Id))
                || others.Any(other => IsInTrash(folders, other) == false && IsIn(folders, other, folder => folder.Id == folderId));
        }

        /// <summary>A folder somebody made, or a saved outfit; those of the system keep their name and place.</summary>
        public static bool CanChange(InventoryFolder folder)
        {
            ArgumentNullException.ThrowIfNull(folder);
            return folder.PreferredType is OrdinaryFolder or SavedOutfit;
        }

        /// <summary>What came in last, from all folders but the Trash, the newest first.</summary>
        public static IReadOnlyList<InventoryItem> Newest(InventorySkeleton skeleton, InventoryCacheService cache, int count)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            ArgumentNullException.ThrowIfNull(cache);
            var folders = FoldersById(skeleton);
            return
            [
                .. cache.FindItems(InventorySource.Personal, static item => item.CreatedAt > 0)
                    .OrderByDescending(static item => item.CreatedAt)
                    .ThenBy(static item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Where(item => folders.ContainsKey(item.ParentId) && IsInTrash(folders, item.ParentId) == false)
                    .Take(count),
            ];
        }

        private static Dictionary<Guid, InventoryFolder> FoldersById(InventorySkeleton skeleton) =>
            skeleton.Folders.DistinctBy(static folder => folder.Id).ToDictionary(static folder => folder.Id);

        private static bool IsInTrash(Dictionary<Guid, InventoryFolder> folders, Guid folderId) => IsIn(folders, folderId, static folder => folder.PreferredType == Trash);

        private static bool IsIn(Dictionary<Guid, InventoryFolder> folders, Guid folderId, Func<InventoryFolder, bool> test)
        {
            // A damaged inventory may have folders that lie in each other
            for (var depth = 0; depth < DeepestFolder && folders.TryGetValue(folderId, out var folder); depth++)
            {
                if (test(folder))
                {
                    return true;
                }

                folderId = folder.ParentId;
            }

            return false;
        }

        /// <summary>The items whose name or description holds the text, the newest first; links as what they lead to.</summary>
        public static IReadOnlyList<InventoryItem> ItemsOf(InventoryContents contents, string wanted)
        {
            ArgumentNullException.ThrowIfNull(contents);
            return
            [
                .. contents.Items.Concat(contents.Links.Select(static link => link.Item).OfType<InventoryItem>())
                    .Where(item => item.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase) || item.Description.Contains(wanted, StringComparison.CurrentCultureIgnoreCase))
                    .DistinctBy(static item => item.Id)
                    .OrderByDescending(static item => item.CreatedAt ?? 0)
                    .ThenBy(static item => item.Name, StringComparer.CurrentCultureIgnoreCase),
            ];
        }

        /// <summary>The item of a link such as secondlife:///app/inventory/(id)/select, which stands in the chat after accepting something.</summary>
        public static Guid? ItemOf(string url)
        {
            var link = SlUrl.Parse(url);
            var isItem = link.Type == SlUrlType.App && string.Equals(link.AppCommand, "inventory", StringComparison.OrdinalIgnoreCase);
            return isItem && link.AppPath.Count > 1 && string.Equals(link.AppPath[1], "select", StringComparison.OrdinalIgnoreCase)
                && Guid.TryParse(link.AppPath[0], out var id) && id != Guid.Empty ? id : null;
        }
    }
}
