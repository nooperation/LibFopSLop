using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Cli
{
    internal static partial class Program
    {
        private static async Task<bool> TryRunInventoryCommandAsync(SecondLifeClient client, string input, CancellationToken token)
        {
            var parts = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var command = parts[0].ToLowerInvariant();
            if (command is not ("/inventory" or "/library" or "/outfit"))
            {
                return false;
            }

            try
            {
                if (command == "/outfit")
                {
                    await RunOutfitCommandAsync(client, parts, token);
                    return true;
                }

                var source = command == "/library" ? InventorySource.Library : InventorySource.Personal;
                var id = parts.Length == 1 ? client.GetInventorySkeleton(source)?.RootId : null;
                if (parts.Length == 2 && Guid.TryParse(parts[1], out var parsed) && parsed != Guid.Empty)
                {
                    id = parsed;
                }

                if (id is { } folder)
                {
                    PrintInventory(await client.FetchInventoryFolderAsync(folder, source, token));
                }
                else
                {
                    Console.Error.WriteLine("Use /inventory [folder-id] or /library [folder-id]. A missing root ID must be supplied explicitly.");
                }
            }
            catch (GridException error)
            {
                Console.Error.WriteLine($"Inventory request failed: {error.Code}.");
            }
            catch (InvalidOperationException error)
            {
                Console.Error.WriteLine($"Inventory operation stopped: {error.Message}");
            }

            return true;
        }

        private static async Task RunOutfitCommandAsync(SecondLifeClient client, string[] parts, CancellationToken token)
        {
            if (parts.Length == 1)
            {
                PrintInventory(await client.FetchCurrentOutfitAsync(token));
                return;
            }

            var operation = parts[1].ToLowerInvariant();
            if (operation == "save" && parts.Length == 2)
            {
                var saved = await client.SaveCurrentOutfitAsync(token);
                Console.WriteLine($"Saved outfit: {saved.SavedOutfit.Folder.Id:D}");
                return;
            }
            if (operation == "save-as" && parts.Length >= 3)
            {
                var name = string.Join(' ', parts.Skip(2));
                try
                {
                    var saved = await client.SaveCurrentOutfitAsAsync(name, token);
                    Console.WriteLine($"Saved outfit: {saved.SavedOutfit.Folder.Id:D}. Bake: {saved.CurrentOutfit.BakeStage}.");
                }
                catch (ArgumentException error)
                {
                    Console.Error.WriteLine(error.Message);
                }

                return;
            }
            if (parts.Length is < 3 or > 4 || Guid.TryParse(parts[2], out var id) == false || id == Guid.Empty)
            {
                PrintOutfitHelp();
                return;
            }

            var request = operation switch
            {
                "replace-folder" when parts.Length == 3 => client.ApplyOutfitFolderAsync(id, OutfitFolderMode.Replace, token),
                "add-folder" when parts.Length == 3 => client.ApplyOutfitFolderAsync(id, OutfitFolderMode.Add, token),
                "add-item" when parts.Length == 3 => client.AddOutfitItemAsync(id, cancellationToken: token),
                "remove-item" when parts.Length == 3 => client.RemoveOutfitItemAsync(id, token),
                "replace-item" when parts.Length == 4 && Guid.TryParse(parts[3], out var target) && target != Guid.Empty => client.ReplaceOutfitItemAsync(id, target, token),
                "move-layer" when parts.Length == 4 && int.TryParse(parts[3], out var layer) && layer >= 0 => client.MoveOutfitClothingLayerAsync(id, layer, token),
                "activate-gesture" when parts.Length == 3 => client.SetOutfitGestureActiveAsync(id, true, token),
                "deactivate-gesture" when parts.Length == 3 => client.SetOutfitGestureActiveAsync(id, false, token),
                _ => null,
            };
            if (request is null)
            {
                PrintOutfitHelp();
                return;
            }

            var result = await request;
            if (result.LinksChanged == false)
            {
                Console.WriteLine("Outfit links were already up to date.");
                return;
            }

            Console.WriteLine($"Outfit links updated and read back. Bake: {result.BakeStage}. Simulator requests queued: {result.SimulatorRequestsQueued}.");
        }

        private static void PrintOutfitHelp()
        {
            Console.Error.WriteLine("Use /outfit, /outfit replace-folder|add-folder <folder-id>, /outfit add-item <item-id>, or /outfit remove-item <link-id>.");
            Console.Error.WriteLine("Also: /outfit replace-item <link-id> <item-id>, or /outfit activate-gesture|deactivate-gesture <item-id>.");
            Console.Error.WriteLine("Use /outfit move-layer <link-id> <zero-based-index> to reorder clothing of the same type.");
            Console.Error.WriteLine("Use /outfit save or /outfit save-as <name> to save outfit links in My Outfits.");
        }

        private static void PrintInventory(InventoryContents snapshot)
        {
            Console.WriteLine($"{DisplayText(snapshot.Folder.Name, "(unnamed)")} (version {snapshot.Folder.Version})");
            foreach (var folder in snapshot.Folders)
            {
                Console.WriteLine($"  Folder  {folder.Id:D}  {DisplayText(folder.Name, "(unnamed)")}");
            }
            foreach (var item in snapshot.Items)
            {
                Console.WriteLine($"  Item    {item.Id:D}  {DisplayText(item.Name, "(unnamed)")}");
            }
            foreach (var link in snapshot.Links)
            {
                Console.WriteLine($"  Link    {link.Id:D}  {DisplayText(link.Name, "(unnamed)")} -> {link.TargetId:D}");
            }
        }
    }
}