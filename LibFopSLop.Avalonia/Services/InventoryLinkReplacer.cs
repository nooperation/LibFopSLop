using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    public sealed record LinkReplaceResult(int Found, int Replaced, int Skipped, int Failed);

    /// <summary>
    /// Replace Links (llfloaterlinkreplace.cpp:132-391): re-points every inventory link to one item at another item.
    /// Links go in batches of 25 a second (LinkReplaceBatchSize, LinkReplaceBatchPauseTime); each new link is created in
    /// the same folder before the old one is removed. Links in the Current Outfit folder are skipped (processBatch). In
    /// My Outfits the new link's description is fixed as in linkCreatedCallback: a same-type clothing replacement keeps
    /// the old ordering description, and body part, object and gesture links get an empty description.
    /// Links are found in the inventory cache; <see cref="ScanAsync"/> first loads folders the cache does not have at
    /// their current version, which stands in for the official full inventory fetch.
    /// </summary>
    public static class InventoryLinkReplacer
    {
        public const int BatchSize = 25;
        public static readonly TimeSpan BatchPause = TimeSpan.FromSeconds(1);

        internal const int CurrentOutfitFolderType = 46;
        internal const int MyOutfitsFolderType = 48;
        internal const int ClothingAssetType = 5;
        internal const int ObjectAssetType = 6;
        internal const int BodyPartAssetType = 13;
        internal const int GestureAssetType = 21;

        /// <summary>Links to an item in the cached personal inventory.</summary>
        public static IReadOnlyList<InventoryLink> FindLinks(InventoryCacheService cache, Guid itemId) =>
            itemId == Guid.Empty ? [] : cache.FindLinksTo(itemId, false, InventorySource.Personal);

        /// <summary>
        /// Loads every personal folder whose cached copy is missing or older than the login skeleton version, so links
        /// in folders never opened are found. Returns the number of folders fetched.
        /// </summary>
        public static async Task<int> ScanAsync(SecondLifeClient client, InventoryCacheService cache, IProgress<int>? fetched, CancellationToken token)
        {
            var skeleton = client.Inventory.GetSkeleton(InventorySource.Personal);
            if (skeleton is null)
            {
                return 0;
            }

            var count = 0;
            foreach (var folder in skeleton.Folders)
            {
                if (cache.IsCurrent(folder, InventorySource.Personal))
                {
                    continue;
                }

                try
                {
                    var contents = await client.Inventory.FetchFolderAsync(folder.Id, InventorySource.Personal, token).ConfigureAwait(false);
                    cache.Store(contents, InventorySource.Personal);
                    fetched?.Report(++count);
                }
                catch (Exception exception) when (exception is GridException or HttpRequestException)
                {
                    DiagnosticsHub.Record("inventory", "Link scan could not load a folder.", new { folder.Id, exception.Message });
                }
            }

            return count;
        }

        /// <summary>
        /// ConfirmReplaceLink: replacing a body part link (wearable types shape to eyes) with anything other than the
        /// same wearable type asks first.
        /// </summary>
        public static bool NeedsConfirmation(InventoryItem? source, InventoryItem? target) =>
            source?.AssetType == BodyPartAssetType
            && (target?.AssetType != BodyPartAssetType || WearableType(source) != WearableType(target!));

        /// <summary>
        /// The description a replacement link in an outfit folder must get, or null to leave the created link as is
        /// (linkCreatedCallback).
        /// </summary>
        public static string? OutfitLinkDescription(InventoryItem? oldTarget, string oldLinkDescription, InventoryItem? newTarget, string newLinkDescription)
        {
            if (oldTarget?.AssetType == ClothingAssetType && newTarget?.AssetType == ClothingAssetType
                && WearableType(oldTarget) == WearableType(newTarget))
            {
                return oldLinkDescription == newLinkDescription ? null : oldLinkDescription;
            }

            return newTarget?.AssetType is BodyPartAssetType or ObjectAssetType or GestureAssetType
                && newLinkDescription.Length > 0
                ? string.Empty
                : null;
        }

        internal static int WearableType(InventoryItem item) => (item.Flags ?? 0) & 0xFF;

        public static async Task<LinkReplaceResult> ReplaceAsync(
            SecondLifeClient client,
            InventoryCacheService cache,
            Guid sourceItemId,
            Guid targetItemId,
            IProgress<int>? remaining,
            CancellationToken token)
        {
            if (sourceItemId == Guid.Empty || targetItemId == Guid.Empty)
            {
                throw new ArgumentException("Both the item to replace and the replacement are needed.");
            }

            if (sourceItemId == targetItemId)
            {
                throw new InvalidOperationException("The two items are the same.");
            }

            var links = FindLinks(cache, sourceItemId);
            cache.TryGetItem(InventorySource.Personal, sourceItemId, out var source);
            if (cache.TryGetItem(InventorySource.Personal, targetItemId, out var target) == false)
            {
                target = await client.Inventory.FetchItemAsync(targetItemId, token).ConfigureAwait(false);
            }

            var folders = BuildFolderIndex(client);
            var currentOutfit = FindFolderOfType(folders, CurrentOutfitFolderType);
            var myOutfits = FindFolderOfType(folders, MyOutfitsFolderType);
            int replaced = 0, skipped = 0, failed = 0, left = links.Count;
            remaining?.Report(left);
            for (var index = 0; index < links.Count; index++)
            {
                if (index > 0 && index % BatchSize == 0)
                {
                    await Task.Delay(BatchPause, token).ConfigureAwait(false);
                }

                var link = links[index];
                if (link.ParentId == currentOutfit)
                {
                    skipped++;
                    remaining?.Report(--left);
                    continue;
                }

                try
                {
                    var created = await client.Inventory.CreateItemLinkAsync(link.ParentId, targetItemId, token).ConfigureAwait(false);
                    if (myOutfits != Guid.Empty && IsInside(folders, link.ParentId, myOutfits)
                        && OutfitLinkDescription(link.Item ?? source, link.Description, target, created.Description) is { } description)
                    {
                        await client.Inventory.UpdateItemMetadataAsync(created.Id, description: description, cancellationToken: token).ConfigureAwait(false);
                    }

                    await client.Inventory.RemoveItemLinkAsync(link.ParentId, link.Id, token).ConfigureAwait(false);
                    replaced++;
                }
                catch (Exception exception) when (exception is GridException or InvalidOperationException or HttpRequestException)
                {
                    failed++;
                    DiagnosticsHub.Record("inventory", "Link replace failed for one link.", new { link.Id, link.ParentId, exception.Message });
                }

                remaining?.Report(--left);
            }

            var result = new LinkReplaceResult(links.Count, replaced, skipped, failed);
            DiagnosticsHub.Record("link-replace", "Replaced inventory links.", new
            {
                sourceItemId,
                targetItemId,
                result.Found,
                result.Replaced,
                result.Skipped,
                result.Failed,
            });
            return result;
        }

        private static Dictionary<Guid, InventoryFolder> BuildFolderIndex(SecondLifeClient client)
        {
            var skeleton = client.Inventory.GetSkeleton(InventorySource.Personal);
            var index = new Dictionary<Guid, InventoryFolder>(skeleton?.Folders.Count ?? 0);
            if (skeleton is not null)
            {
                foreach (var folder in skeleton.Folders)
                {
                    index[folder.Id] = folder;
                }
            }

            return index;
        }

        private static Guid FindFolderOfType(Dictionary<Guid, InventoryFolder> folders, int preferredType)
        {
            foreach (var folder in folders.Values)
            {
                if (folder.PreferredType == preferredType)
                {
                    return folder.Id;
                }
            }

            return Guid.Empty;
        }

        internal static bool IsInside(IReadOnlyDictionary<Guid, InventoryFolder> folders, Guid folderId, Guid ancestorId)
        {
            for (var depth = 0; depth < SessionDepthLimit && folderId != Guid.Empty; depth++)
            {
                if (folderId == ancestorId)
                {
                    return true;
                }

                if (folders.TryGetValue(folderId, out var folder) == false)
                {
                    return false;
                }

                folderId = folder.ParentId;
            }

            return false;
        }

        private const int SessionDepthLimit = 64;
    }
}
