namespace LibFopSLop.Client
{
    public sealed record SavedOutfitResult(InventoryContents SavedOutfit, OutfitChangeResult CurrentOutfit);

    internal sealed partial class ClientSession
    {
        private const int MyOutfitsFolder = 48;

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
