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

            var containers = _login?.Inventory?.Folders.Where(folder => folder.PreferredType == MyOutfitsFolder).Take(2).ToArray();
            if (containers is not { Length: 1 })
            {
                throw new InvalidOperationException("The login skeleton did not identify a single My Outfits folder.");
            }

            var parent = await FetchInventoryFolderAsync(containers[0].Id, InventorySource.Personal, token).ConfigureAwait(false);
            if (parent.Folder.PreferredType != MyOutfitsFolder)
            {
                throw new InvalidOperationException("My Outfits could not be verified.");
            }

            return await CreateInventoryCategoryAsync(parent.Folder.Id, newName, InventoryAis.SavedOutfit, token).ConfigureAwait(false);
        }
    }
}
