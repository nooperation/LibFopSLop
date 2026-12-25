using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia;

/// <summary>The inventory in the quick switcher: outfits are worn, landmarks teleport, anything else is shown in its folder.</summary>
public partial class MainWindow
{
    // Below people, places and commands that match as well
    private const int InventoryBoost = -250;
    private const int MostInventoryMatches = 8;
    private const int LandmarkAsset = 3;
    private const int TrashFolderType = 14;

    /// <summary>What of the inventory has every typed letter together in its name, best first.</summary>
    private List<QuickSwitchEntry> FindInventoryEntries(MainViewModel model, string typed)
    {
        var found = new List<(int Score, QuickSwitchEntry Entry)>();
        if (model.Client is not { } client || model.State != SessionState.Connected || model.RlvAllowsInventory == false)
        {
            return [];
        }

        void Add(string name, string kind, Action open)
        {
            var score = QuickMatch.Score(typed, name);
            if (score > QuickMatch.Initials + 90)
            {
                found.Add((score, new QuickSwitchEntry(name, kind, open, InventoryBoost)));
            }
        }

        var folders = client.Inventory.GetSkeleton()?.Folders ?? [];
        var trash = folders.FirstOrDefault(static folder => folder.PreferredType == TrashFolderType)?.Id ?? Guid.Empty;
        foreach (var outfit in OutfitList.Find(folders))
        {
            Add(outfit.Name, "Wear this outfit", () => RunInBackground(() => WearOutfitAsync(model, outfit.Id, outfit.Name)));
        }

        foreach (var item in model.InventoryCache.FindItems(InventorySource.Personal, item => item.ParentId != trash && item.Name.Contains(typed, StringComparison.CurrentCultureIgnoreCase)))
        {
            if (item.AssetType == LandmarkAsset)
            {
                if (model.RlvAllowsTeleportToLandmark)
                {
                    Add(item.Name, "Landmark, teleport there", () => _ = model.TeleportToLandmarkAsync(item.Id, InventorySource.Personal, item.Name));
                }

                continue;
            }

            Add(item.Name, $"{InventoryText.AssetKind(item.AssetType, item.InventoryType)}, show in inventory", () => RunInBackground(() => ShowItemInInventoryAsync(item.Id)));
        }

        return [.. found.OrderByDescending(static match => match.Score).DistinctBy(static match => (match.Entry.Name, match.Entry.Kind)).Take(MostInventoryMatches).Select(static match => match.Entry)];
    }

    private static async Task WearOutfitAsync(MainViewModel model, Guid folderId, string name)
    {
        if (model.Client is not { } client)
        {
            return;
        }

        await client.Appearance.ApplyFolderAsync(folderId, OutfitFolderMode.Replace, model.SessionToken).ConfigureAwait(true);
        model.Announcer.Announce($"Wearing {name}.", AnnouncementPriority.Polite);
        DiagnosticsHub.Record("quick-switch", "Outfit worn.", new { folderId, name });
    }

    private async Task ShowItemInInventoryAsync(Guid itemId)
    {
        if (await OpenInventoryViewModelAsync().ConfigureAwait(true) is { } inventory)
        {
            var shown = await inventory.ShowItemAsync(itemId).ConfigureAwait(true);
            _inventoryWindow?.ShowSelectedInTree();
            DiagnosticsHub.Record("quick-switch", "Item shown in the inventory.", new { itemId, shown });
        }
    }

    private async Task ShowFolderInInventoryAsync(Guid folderId)
    {
        if (await OpenInventoryViewModelAsync().ConfigureAwait(true) is { } inventory)
        {
            await inventory.ShowFolderAsync(folderId).ConfigureAwait(true);
            _inventoryWindow?.ShowSelectedInTree();
        }
    }
}
