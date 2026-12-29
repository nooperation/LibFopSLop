using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Applies the grid's inventory notices to the cached item index and names the folders they concern.</summary>
    internal static class InventoryChanges
    {
        /// <returns>The folders whose contents are different now.</returns>
        public static IReadOnlyCollection<Guid> Apply(ClientEvent change, InventoryCacheService cache)
        {
            var folders = new HashSet<Guid>();
            switch (change)
            {
                case InventoryItemNotifiedEvent notified:
                    Place(notified.ItemId, notified.FolderId, item => Merge(item, notified));
                    break;
                case InventoryItemRefreshedEvent { Item: var details }:
                    var fetched = Complete(details);
                    if (cache.TryGetItem(InventorySource.Personal, fetched.Id, out var cached) == false || cached != fetched)
                    {
                        Place(fetched.Id, fetched.ParentId, _ => fetched);
                    }

                    break;
                case InventoryItemsMovedEvent moved:
                    foreach (var move in moved.Moves)
                    {
                        Place(move.ItemId, move.FolderId, item => item is null
                            ? null
                            : item with { ParentId = move.FolderId, Name = move.NewName.Length > 0 ? move.NewName : item.Name });
                    }

                    break;
                case InventoryItemRemovedEvent removed:
                    folders.Add(cache.ForgetItem(removed.ItemId));
                    break;
                case InventoryObjectsRemovedEvent removed:
                    folders.UnionWith(removed.ItemIds.Select(cache.ForgetItem));
                    break;
                case InventoryAisDeltaEvent changed:
                    folders.UnionWith(changed.Delta.RemovedIds.Select(cache.ForgetItem));
                    // A window that reads a folder again right after its own change is often done before this notice.
                    folders.UnionWith(changed.Delta.UpdatedCategoryVersions
                        .Where(entry => cache.HasVersion(entry.Key, entry.Value) == false)
                        .Select(static entry => entry.Key));
                    break;
                case InventoryFolderNotifiedEvent notified:
                    folders.Add(notified.FolderId);
                    folders.Add(notified.ParentId);
                    break;
            }

            folders.Remove(Guid.Empty);
            return folders;

            void Place(Guid itemId, Guid folderId, Func<InventoryItem?, InventoryItem?> update)
            {
                var known = cache.TryGetItem(InventorySource.Personal, itemId, out var item) ? item : null;
                folders.Add(folderId);
                if (known is not null)
                {
                    folders.Add(known.ParentId);
                }

                if (update(known) is { } current)
                {
                    // Into the folder's own list as well: Search goes through that for folders the window has not opened
                    cache.RememberItemInFolder(current.ParentId, current, InventorySource.Personal);
                }
            }
        }

        private static InventoryItem Complete(InventoryItemDetails details)
        {
            return details.Item with
            {
                AssetId = details.AssetId,
                CreatedAt = details.CreatedAt is { } created ? (uint)created.ToUnixTimeSeconds() : details.Item.CreatedAt,
                CreatorId = details.CreatorId,
                OwnerId = details.OwnerId,
                GroupId = details.GroupId,
                BaseMask = details.BaseMask,
                OwnerMask = details.OwnerMask,
                GroupMask = details.GroupMask,
                EveryoneMask = details.EveryoneMask,
                NextOwnerMask = details.NextOwnerMask,
                IsGroupOwned = details.IsGroupOwned,
            };
        }

        // The notice has no picture, favourite flag or last owner; what is known of those stays.
        private static InventoryItem Merge(InventoryItem? known, InventoryItemNotifiedEvent notified)
        {
            return new InventoryItem(
                notified.ItemId,
                notified.FolderId,
                notified.Name,
                notified.Description,
                notified.AssetType,
                notified.InventoryType,
                unchecked((int)notified.Flags),
                known?.ThumbnailId,
                known?.Favorite ?? false)
            {
                AssetId = notified.AssetId,
                CreatedAt = notified.CreationDate is { } created ? (uint)created.ToUnixTimeSeconds() : known?.CreatedAt,
                CreatorId = notified.CreatorId,
                OwnerId = notified.OwnerId,
                GroupId = notified.GroupId,
                BaseMask = notified.BaseMask,
                OwnerMask = notified.OwnerMask,
                GroupMask = notified.GroupMask,
                EveryoneMask = notified.EveryoneMask,
                NextOwnerMask = notified.NextOwnerMask,
                IsGroupOwned = notified.GroupOwned,
            };
        }
    }
}
