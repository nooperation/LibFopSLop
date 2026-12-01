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
                await RunInventoryCommandAsync(client, input, source, token);
            }
            catch (GridException error)
            {
                Console.Error.WriteLine($"Inventory request failed: {error.Code}.");
            }
            catch (InvalidOperationException error)
            {
                Console.Error.WriteLine($"Inventory operation stopped: {error.Message}");
            }
            catch (ArgumentException error)
            {
                Console.Error.WriteLine($"Invalid inventory input: {error.Message}");
            }
            catch (TimeoutException)
            {
                Console.Error.WriteLine("Inventory operation timed out before it could be confirmed. Recheck inventory before retrying.");
            }

            return true;
        }

        private static async Task RunInventoryCommandAsync(SecondLifeClient client, string input, InventorySource source, CancellationToken token)
        {
            var parts = input.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1 && client.Inventory.GetSkeleton(source)?.RootId is { } root && root != Guid.Empty)
            {
                PrintInventory(await client.Inventory.FetchFolderAsync(root, source, token));
                return;
            }

            if (parts.Length == 2 && TryParseInventoryId(parts[1], out var folder))
            {
                PrintInventory(await client.Inventory.FetchFolderAsync(folder, source, token));
                return;
            }

            var operation = parts.Length > 1 ? parts[1].ToLowerInvariant() : "help";
            if (operation == "purge-trash" && source == InventorySource.Personal && parts.Length == 2)
            {
                Console.Write("Permanently remove ALL items and folders in Trash? Type PURGE to confirm: ");
                if (await ReadLineAsync(token) != "PURGE")
                {
                    Console.WriteLine("Trash purge canceled.");
                    return;
                }

                await client.Inventory.PurgeTrashAsync(token);
                Console.WriteLine("Trash emptied.");
                return;
            }

            if (parts.Length < 3 || TryParseInventoryId(parts[2], out var itemId) == false)
            {
                PrintInventoryHelp(source);
                return;
            }

            var argument = parts.Length == 4 ? parts[3] : null;
            var hasDestination = TryParseInventoryId(argument, out var destination);
            switch (operation)
            {
                case "details" when argument is null:
                    PrintInventoryDetails(await client.Inventory.FetchItemDetailsAsync(itemId, source, token));
                    return;
                case "copy" when hasDestination:
                    PrintInventoryItemResult("Copied item", await client.Inventory.CopyItemAsync(itemId, destination, source, token));
                    return;
                case "wear" when hasDestination && source == InventorySource.Library:
                    var (item, outfit) = await client.Appearance.WearLibraryItemAsync(itemId, destination, token);
                    PrintInventoryItemResult("Copied Library item to wear", item);
                    Console.WriteLine($"Outfit links changed: {outfit.LinksChanged}. Bake: {outfit.BakeStage}. Simulator requests queued: {outfit.SimulatorRequestsQueued}.");
                    return;
            }

            if (source == InventorySource.Library)
            {
                PrintInventoryHelp(source);
                return;
            }

            switch (operation)
            {
                case "edit-name" when string.IsNullOrWhiteSpace(argument) == false:
                    PrintInventoryItemResult("Updated item", await client.Inventory.UpdateItemMetadataAsync(itemId, name: argument, cancellationToken: token));
                    return;
                case "edit-description":
                    PrintInventoryItemResult("Updated item", await client.Inventory.UpdateItemMetadataAsync(itemId, description: argument ?? "", cancellationToken: token));
                    return;
                case "add-link" when hasDestination:
                    var link = await client.Inventory.CreateItemLinkAsync(destination, itemId, token);
                    Console.WriteLine($"Created link: {link.Id:D} -> {link.TargetId:D} (folder {link.ParentId:D}).");
                    return;
                case "delete-link" when hasDestination:
                    await client.Inventory.RemoveItemLinkAsync(destination, itemId, token);
                    Console.WriteLine($"Deleted link: {itemId:D}. Its target was not deleted.");
                    return;
                case "move" or "restore" when hasDestination:
                    PrintInventoryItemResult("Moved item", await client.Inventory.MoveItemAsync(itemId, destination, token));
                    return;
                case "trash" or "delete" when argument is null:
                    PrintInventoryItemResult("Moved item to Trash", await client.Inventory.TrashItemAsync(itemId, token));
                    return;
                default:
                    PrintInventoryHelp(source);
                    return;
            }
        }

        private static bool TryParseInventoryId(string? value, out Guid id)
        {
            return Guid.TryParse(value, out id) && id != Guid.Empty;
        }

        private static void PrintInventoryItemResult(string operation, InventoryItem item)
        {
            Console.WriteLine($"{operation}: {DisplayText(item.Name, "(unnamed)")} ({item.Id:D}, folder {item.ParentId:D}).");
        }

        private static void PrintInventoryDetails(InventoryItemDetails details)
        {
            var item = details.Item;
            PrintInventoryItemResult("Item", item);
            Console.WriteLine($"Description: {DisplayText(item.Description, "(empty)")}");
            Console.WriteLine($"Asset: {details.AssetId:D} ({DisplayText(details.AssetTypeName ?? item.AssetType?.ToString() ?? "unknown")})");
            Console.WriteLine($"Inventory type: {DisplayText(details.InventoryTypeName ?? item.InventoryType?.ToString() ?? "unknown")}; flags: {item.Flags:X8}");
            Console.WriteLine($"Creator: {details.CreatorId:D}; Owner: {details.OwnerId:D}; Last owner: {details.LastOwnerId:D}; Group: {details.GroupId:D}; Group owned: {details.IsGroupOwned}");
            Console.WriteLine($"Permissions (hex): base {details.BaseMask:X8}; owner {details.OwnerMask:X8}; group {details.GroupMask:X8}; everyone {details.EveryoneMask:X8}; next owner {details.NextOwnerMask:X8}");
            Console.WriteLine($"Sale: {DisplayText(details.SaleType ?? "(unknown)")}; Price: {details.SalePrice}; Created: {details.CreatedAt:O}; Thumbnail: {details.ThumbnailId:D}");
        }

        private static void PrintInventoryHelp(InventorySource source)
        {
            if (source == InventorySource.Library)
            {
                Console.Error.WriteLine("Use /library [folder-id], /library details <item-id>, or /library copy|wear <item-id> <personal-folder-id>.");
                return;
            }

            Console.Error.WriteLine("Use /inventory [folder-id], /inventory details <item-id>, or /inventory copy|move|restore <item-id> <folder-id>.");
            Console.Error.WriteLine("Use /inventory edit-name <item-id> <name> or /inventory edit-description <item-id> [description] (omit the description to clear it).");
            Console.Error.WriteLine("Use /inventory add-link <item-id> <folder-id> or /inventory delete-link <link-id> <folder-id>.");
            Console.Error.WriteLine("Use /inventory trash|delete <item-id> to move an item to Trash, or /inventory purge-trash to permanently empty all of Trash after confirmation.");
        }

        private static async Task RunOutfitCommandAsync(SecondLifeClient client, string[] parts, CancellationToken token)
        {
            if (parts.Length == 1)
            {
                PrintInventory(await client.Appearance.FetchCurrentOutfitAsync(token));
                return;
            }

            var operation = parts[1].ToLowerInvariant();
            if (operation == "save" && parts.Length == 2)
            {
                var saved = await client.Appearance.SaveCurrentOutfitAsync(token);
                Console.WriteLine($"Saved outfit: {saved.SavedOutfit.Folder.Id:D}");
                return;
            }
            if (operation == "save-as" && parts.Length >= 3)
            {
                var name = string.Join(' ', parts.Skip(2));
                try
                {
                    var saved = await client.Appearance.SaveCurrentOutfitAsAsync(name, token);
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
                "replace-folder" when parts.Length == 3 => client.Appearance.ApplyFolderAsync(id, OutfitFolderMode.Replace, token),
                "add-folder" when parts.Length == 3 => client.Appearance.ApplyFolderAsync(id, OutfitFolderMode.Add, token),
                "add-item" when parts.Length == 3 => client.Appearance.AddItemAsync(id, cancellationToken: token),
                "remove-item" when parts.Length == 3 => client.Appearance.RemoveItemAsync(id, token),
                "replace-item" when parts.Length == 4 && Guid.TryParse(parts[3], out var target) && target != Guid.Empty => client.Appearance.ReplaceItemAsync(id, target, token),
                "move-layer" when parts.Length == 4 && int.TryParse(parts[3], out var layer) && layer >= 0 => client.Appearance.MoveClothingLayerAsync(id, layer, token),
                "activate-gesture" when parts.Length == 3 => client.Appearance.SetGestureActiveAsync(id, true, token),
                "deactivate-gesture" when parts.Length == 3 => client.Appearance.SetGestureActiveAsync(id, false, token),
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
