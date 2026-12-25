using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Avatar, Favourites to wear: the clothes and attachments with a star in the inventory, on and off with one click.</summary>
    public sealed partial class MainViewModel
    {
        private const int BodyPartAssetType = 13;

        /// <summary>What can be worn and has the star, outside Trash, by name.</summary>
        public IReadOnlyList<InventoryItem> ListFavoriteWear()
        {
            if (_session.Client is not { } client || client.Inventory.GetSkeleton() is not { } skeleton)
            {
                return [];
            }

            var folders = skeleton.Folders.ToDictionary(static folder => folder.Id);
            return InventoryCache.FindItems(InventorySource.Personal, static item => item is { Favorite: true, AssetType: 5 or ObjectAssetType or BodyPartAssetType })
                .Where(item => IsBelow(folders, item.ParentId, static folder => folder.PreferredType == TrashFolderType) == false)
                .OrderBy(static item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }

        /// <summary>The inventory items worn now.</summary>
        public HashSet<Guid> ListWornItemIds()
        {
            var worn = WornWearables.Select(static wearable => wearable.ItemId).ToHashSet();
            if (_session.Client is { } client)
            {
                foreach (var attachment in client.Appearance.Self?.Attachments ?? [])
                {
                    if (client.Objects.TryGetObservedById(attachment.ObjectId, out var observed) && observed.AttachmentItemId != Guid.Empty)
                    {
                        worn.Add(observed.AttachmentItemId);
                    }
                }
            }

            return worn;
        }

        /// <summary>
        /// Takes the item off, or wears it with what is on already; a body part takes the place of the one worn, since there is
        /// always exactly one of each.
        /// </summary>
        public async Task ToggleFavoriteWearAsync(InventoryItem item)
        {
            if (_session.Client is not { } client)
            {
                return;
            }

            if (ListWornItemIds().Contains(item.Id))
            {
                if (item.AssetType == BodyPartAssetType)
                {
                    StatusDetail = $"{item.Name} is worn. Wear another one to change it.";
                    return;
                }

                var itemIds = new List<Guid> { item.Id };
                await KeepLockedAsync(itemIds).ConfigureAwait(true);
                await RemoveOutfitItemsAsync(client, itemIds, "favourite").ConfigureAwait(true);
                return;
            }

            try
            {
                if (item.AssetType == ObjectAssetType)
                {
                    await client.Appearance.AttachItemAsync(item.Id, AttachmentPoint.Default, add: true, _sessionLifetime.Token).ConfigureAwait(true);
                }
                else
                {
                    await client.Appearance.AddItemAsync(item.Id, replace: item.AssetType == BodyPartAssetType, _sessionLifetime.Token).ConfigureAwait(true);
                    await RecomposeSelfFromOutfitAsync().ConfigureAwait(true);
                }

                Announcer.Announce($"Wearing {item.Name}.", AnnouncementPriority.Polite);
                DiagnosticsHub.Record("favourite-wear", "Favourite worn.", new { item.Id, item.Name, item.AssetType });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ReportError(exception);
            }
        }
    }
}
