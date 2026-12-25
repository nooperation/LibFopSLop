namespace LibFopSLop.Client
{
    public sealed record SavedOutfitResult(InventoryContents SavedOutfit, OutfitChangeResult CurrentOutfit);

    internal sealed partial class ClientSession
    {
        private const int MyOutfitsFolder = 48;
        // WearFolderLimit (settings.xml:16099).
        private const int MaxFolderOutfitItems = 125;

        public async Task<SavedOutfitResult> SaveOutfitAsync(string? newName, CancellationToken token)
        {
            InventoryContents? saved = null;
            var result = await EditOutfitAsync(async (_, current, ct) =>
            {
                var items = OutfitComposition.Normalize(current).Where(entry => entry.IsFolder == false).ToArray();
                var folder = await GetSaveTargetAsync(newName, current, ct).ConfigureAwait(false);
                var existing = await FetchInventoryFolderAsync(folder.Id, InventorySource.Personal, ct).ConfigureAwait(false);
                if (existing.Folder.PreferredType != InventoryAis.SavedOutfit || existing.Items.Count != 0 || existing.Folders.Count != 0)
                {
                    throw new InvalidOperationException("Only link-only saved outfits can be overwritten.");
                }

                saved = existing;
                if (MatchesOutfit(existing, items) == false)
                {
                    await WriteOutfitLinksAsync(folder.Id, items, ct).ConfigureAwait(false);
                    saved = await FetchInventoryFolderAsync(folder.Id, InventorySource.Personal, ct).ConfigureAwait(false);
                    if (saved.Folder.Version <= existing.Folder.Version || MatchesOutfit(saved, items) == false)
                    {
                        throw InventoryAis.Invalid();
                    }
                }
                if (newName is null)
                {
                    return current;
                }

                return [.. items, new OutfitEntry(folder.Id, folder.Name, string.Empty, OutfitEntry.FolderLink, null)];
            }, token).ConfigureAwait(false);

            return new SavedOutfitResult(saved!, result);
        }

        private async Task<InventoryFolder> GetSaveTargetAsync(string? newName, IReadOnlyList<OutfitEntry> current, CancellationToken token)
        {
            if (newName is null)
            {
                var bases = current.Where(entry => entry.IsFolder).Take(2).ToArray();
                if (bases.Length != 1)
                {
                    throw new InvalidOperationException("The Current Outfit Folder does not have a single base outfit. Save as a new outfit instead.");
                }

                var target = await FetchInventoryFolderAsync(bases[0].TargetId, InventorySource.Personal, token).ConfigureAwait(false);
                return target.Folder;
            }

            var parent = await GetMyOutfitsFolderAsync(token).ConfigureAwait(false);
            return await CreateInventoryCategoryAsync(parent.Id, newName, InventoryAis.SavedOutfit, token).ConfigureAwait(false);
        }

        /// <summary>
        /// An empty outfit folder in My Outfits: the inventory menu's New Outfit (menu_inventory.xml "New Outfit",
        /// menu_create_inventory_item "outfit", llviewerinventory.cpp:1894-1935).
        /// </summary>
        public async Task<InventoryFolder> CreateOutfitFolderAsync(string name, CancellationToken token)
        {
            var parent = await GetMyOutfitsFolderAsync(token).ConfigureAwait(false);
            return await CreateInventoryCategoryAsync(parent.Id, name, InventoryAis.SavedOutfit, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Makes an outfit of links to what a folder holds and leaves the folder alone, as a drop on My Outfits does
        /// (LLFolderBridge::dropToMyOutfits, llinventorybridge.cpp:5612-5684, with the gates of
        /// can_move_to_my_outfits_as_outfit, llinventoryfunctions.cpp:2324-2361).
        /// </summary>
        public async Task<InventoryContents> CreateOutfitFromFolderAsync(Guid sourceId, Guid parentId, CancellationToken token)
        {
            var source = await FetchInventoryFolderAsync(sourceId, InventorySource.Personal, token).ConfigureAwait(false);
            if (source.Folders.Count != 0 || source.Links.Any(link => link.IsFolderLink == true))
            {
                throw new InvalidOperationException("An outfit cannot be made from a folder that holds other folders.");
            }

            var items = source.Items.Concat(source.Links.Select(link => link.Item)).ToArray();
            if (items.Length == 0)
            {
                throw new InvalidOperationException("The folder is empty, so there is nothing to make an outfit from.");
            }

            if (items.Length > MaxFolderOutfitItems)
            {
                throw new InvalidOperationException($"An outfit can hold {MaxFolderOutfitItems} items at most; the folder holds {items.Length}.");
            }

            var entries = new List<OutfitEntry>();
            foreach (var item in items)
            {
                if (item is null || MayJoinOutfit(item) == false)
                {
                    throw new InvalidOperationException(
                        $"{item?.Name ?? "A broken link"} cannot be part of an outfit. Only clothing, body parts, objects, gestures and pictures can.");
                }

                entries.Add(new OutfitEntry(item.Id, item.Name, item.Description, item.AssetType ?? 0, null));
            }

            var parent = await FetchInventoryFolderAsync(parentId, InventorySource.Personal, token).ConfigureAwait(false);
            if (parent.Folder.PreferredType is not (MyOutfitsFolder or InventoryAis.OrdinaryFolder))
            {
                throw new InvalidOperationException("An outfit cannot be made inside this folder.");
            }

            var created = await CreateInventoryCategoryAsync(parentId, source.Folder.Name, InventoryAis.SavedOutfit, token).ConfigureAwait(false);
            var links = entries.DistinctBy(entry => entry.TargetId).ToArray();
            await WriteOutfitLinksAsync(created.Id, links, token).ConfigureAwait(false);
            var saved = await FetchInventoryFolderAsync(created.Id, InventorySource.Personal, token).ConfigureAwait(false);
            return MatchesOutfit(saved, links) == true ? saved : throw InventoryAis.Invalid();
        }

        /// <summary>can_move_to_outfit for a saved outfit (llinventoryfunctions.cpp:2273-2303).</summary>
        internal static bool MayJoinOutfit(InventoryItem item)
        {
            const int CoalescedObject = 0x200000;
            const int Texture = 0;
            return item.AssetType is InventoryAis.Clothing or InventoryAis.BodyPart or InventoryAis.Object or InventoryAis.Gesture or Texture
                && (item.Flags & CoalescedObject) == 0;
        }

        private async Task<InventoryFolder> GetMyOutfitsFolderAsync(CancellationToken token)
        {
            var containers = _login?.Inventory?.Folders.Where(folder => folder.PreferredType == MyOutfitsFolder).Take(2).ToArray();
            if (containers is not { Length: 1 })
            {
                throw new InvalidOperationException("The login skeleton did not identify a single My Outfits folder.");
            }

            var parent = await FetchInventoryFolderAsync(containers[0].Id, InventorySource.Personal, token).ConfigureAwait(false);
            return parent.Folder.PreferredType == MyOutfitsFolder
                ? parent.Folder
                : throw new InvalidOperationException("My Outfits could not be verified.");
        }
    }
}
