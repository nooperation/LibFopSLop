using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>How much lies in Trash, folders within it included (LLInventoryModel::checkTrashOverflow).</summary>
    /// <param name="IsComplete">False when a folder in it was not read yet; there is more then.</param>
    public sealed record TrashContents(int Items, int Folders, bool IsComplete)
    {
        /// <summary>InventoryTrashMaxCapacity: from here on it may cause problems signing in.</summary>
        public const int Limit = 5000;

        private const int TrashFolderType = 14;

        public int Total => Items + Folders;

        public bool IsOverfull => Total >= Limit;

        /// <param name="countItems">The items and links directly in a folder, or null when it was not read yet.</param>
        public static TrashContents Count(InventorySkeleton skeleton, Func<Guid, int?> countItems)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            var trash = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == TrashFolderType && folder.ParentId == skeleton.RootId);
            return trash is null ? new TrashContents(0, 0, true) : CountIn(skeleton, trash.Id, countItems);
        }

        /// <summary>The same for any folder; the folder itself does not count.</summary>
        public static TrashContents CountIn(InventorySkeleton skeleton, Guid within, Func<Guid, int?> countItems)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            ArgumentNullException.ThrowIfNull(countItems);
            var children = skeleton.Folders.ToLookup(static folder => folder.ParentId, static folder => folder.Id);
            // A damaged inventory may hold a circle
            var seen = new HashSet<Guid> { within };
            var open = new Queue<Guid>(seen);
            var items = 0;
            var isComplete = true;
            while (open.TryDequeue(out var folderId))
            {
                if (countItems(folderId) is { } count)
                {
                    items += count;
                }
                else
                {
                    isComplete = false;
                }

                foreach (var child in children[folderId])
                {
                    if (seen.Add(child))
                    {
                        open.Enqueue(child);
                    }
                }
            }

            return new TrashContents(items, seen.Count - 1, isComplete);
        }

        /// <summary>"3 items and 1 folder", or null when there is nothing or nothing known.</summary>
        public string? Describe()
        {
            var parts = new List<string>(2);
            if (Items > 0)
            {
                parts.Add(Items == 1 ? "1 item" : $"{Items:N0} items");
            }

            if (Folders > 0)
            {
                parts.Add(Folders == 1 ? "1 folder" : $"{Folders:N0} folders");
            }

            return parts.Count == 0 ? null : (IsComplete ? string.Empty : "at least ") + string.Join(" and ", parts);
        }
    }
}
