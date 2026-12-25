using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// A resident's folder offers: accepted, declined, and named for <c>#RLV</c>; then what a locked <c>#RLV</c> folder
    /// allows. Everything made here is purged from both accounts.
    /// </summary>
    internal static class FolderOfferChecks
    {
        private const string FolderPrefix = "~lfs";

        public static async Task RunAsync(SecondLifeClient sender, SecondLifeClient recipient, CancellationToken token)
        {
            var root = Root(recipient);
            var senderObject = Guid.NewGuid();
            var marker = FolderPrefix + Guid.NewGuid().ToString("N")[..8];
            recipient.Rlv.Enabled = true;
            await PurgeAsync(sender, token);
            await PurgeAsync(recipient, token);
            try
            {
                using var offers = recipient.Subscribe<InventoryOfferEvent>(64).BufferOnOverflow();
                var plain = await MakeFolderAsync(sender, marker + "a", token);
                var destination = await recipient.Inventory.CreateFolderAsync(root, marker + "in", token);

                var accepted = await OfferAsync(sender, recipient, offers, plain, token);
                await recipient.Inventory.RespondToOfferAsync(accepted.TransactionId, destination.Id, token);
                await RequireParentAsync(recipient, accepted.ItemId!.Value, destination.Id, "FolderOfferNotAccepted", token);
                Report("FolderOfferAccepted");

                var declined = await OfferAsync(sender, recipient, offers, plain, token);
                await recipient.Inventory.RespondToOfferAsync(declined.TransactionId, null, token);
                await RequireParentAsync(recipient, declined.ItemId!.Value, Trash(recipient), "FolderOfferNotDeclined", token);
                Report("FolderOfferDeclined");

                var forRlv = await MakeFolderAsync(sender, $"#RLV/{marker}b", token);
                var given = await OfferAsync(sender, recipient, offers, forRlv, token);
                // The RLV client files the offer as it arrives
                await Task.Delay(1000, token);
                await recipient.Inventory.RespondToOfferAsync(given.TransactionId, root, token);
                var shared = await SharedFolderAsync(recipient, token);
                await RequireParentAsync(recipient, given.ItemId!.Value, shared, "FolderOfferNotPutUnderRlv", token);
                var placed = await recipient.Inventory.FetchFolderAsync(given.ItemId.Value, InventorySource.Personal, token);
                Require(placed.Folder.Name == marker + "b" && placed.Items.Count == 1, "FolderOfferRlvNameWrong", placed.Folder.Name);
                Report("FolderOfferPutUnderRlv");

                await CheckLocksAsync(recipient, senderObject, placed, destination.Id, token);
            }
            finally
            {
                await recipient.Rlv.ClearAllRestrictionsAsync(CancellationToken.None);
                await PurgeAsync(sender, CancellationToken.None);
                await PurgeAsync(recipient, CancellationToken.None);
            }
        }

        private static async Task CheckLocksAsync(SecondLifeClient client, Guid senderObject, InventoryContents folder, Guid outside, CancellationToken token)
        {
            client.Rlv.InvalidateInventory();
            var item = folder.Items[0];
            Require(await client.Rlv.ProcessCommandAsync($"@detachallthis:{folder.Folder.Name}=n", senderObject, "Folder check", token), "FolderLockRefused", string.Empty);
            await RequireBlockedAsync(() => client.Inventory.MoveFolderAsync(folder.Folder.Id, outside, false, token), "LockedFolderMoved");
            await RequireBlockedAsync(() => client.Inventory.MoveFolderAsync(folder.Folder.Id, Trash(client), false, token), "LockedFolderTrashed");
            await RequireBlockedAsync(() => client.Inventory.RenameFolderAsync(folder.Folder.Id, folder.Folder.Name + "x", token), "LockedFolderRenamed");
            await RequireBlockedAsync(() => client.Inventory.MoveItemAsync(item.Id, outside, token), "LockedItemMoved");
            await RequireBlockedAsync(() => client.Inventory.TrashItemAsync(item.Id, token), "LockedItemTrashed");
            await client.Rlv.ProcessCommandAsync($"@detachallthis:{folder.Folder.Name}=y", senderObject, "Folder check", token);

            // The Library shirt is refused before it is copied
            Require(await client.Rlv.ProcessCommandAsync("@addoutfit=n", senderObject, "Folder check", token), "LayerLockRefused", string.Empty);
            var before = (await client.Inventory.FetchFolderAsync(outside, InventorySource.Personal, token)).Items.Count;
            var clothing = await FindLibraryClothingAsync(client, token);
            await RequireBlockedAsync(() => client.Appearance.WearLibraryItemAsync(clothing, outside, token), "LockedLibraryItemWorn");
            var after = (await client.Inventory.FetchFolderAsync(outside, InventorySource.Personal, token)).Items.Count;
            Require(before == after, "LockedLibraryItemCopied", $"{before} {after}");

            // A folder of clothing is refused while the layer is locked
            var copy = await client.Inventory.CopyItemAsync(clothing, outside, InventorySource.Library, token);
            await RequireBlockedAsync(() => client.Appearance.ApplyFolderAsync(outside, OutfitFolderMode.Add, token), "LockedFolderWorn");
            await client.Rlv.ProcessCommandAsync("@addoutfit=y", senderObject, "Folder check", token);

            // Free again: the same move goes through
            await client.Inventory.MoveItemAsync(item.Id, outside, token);
            Require((await client.Inventory.FetchItemAsync(item.Id, cancellationToken: token)).ParentId == outside, "UnlockedItemNotMoved", copy.Name);
            Report("FolderLocksHeld");
        }

        private static async Task<Guid> FindLibraryClothingAsync(SecondLifeClient client, CancellationToken token)
        {
            var library = client.Inventory.GetSkeleton(InventorySource.Library) ?? throw new LiveCheckException("LibraryUnavailable");
            foreach (var folder in library.Folders.Where(folder => folder.Name.Contains("outfit", StringComparison.OrdinalIgnoreCase)
                || folder.Name.Contains("Clothing", StringComparison.OrdinalIgnoreCase) || folder.Name.Contains("Male", StringComparison.OrdinalIgnoreCase)))
            {
                var contents = await client.Inventory.FetchFolderAsync(folder.Id, InventorySource.Library, token);
                if (contents.Items.FirstOrDefault(item => item.AssetType == 5) is { } found)
                {
                    return found.Id;
                }
            }

            throw new LiveCheckException("LibraryClothingMissing");
        }

        private static async Task<InventoryFolder> MakeFolderAsync(SecondLifeClient client, string name, CancellationToken token)
        {
            var folder = await client.Inventory.CreateFolderAsync(Root(client), name, token);
            await client.Inventory.CreateNotecardAsync(folder.Id, "Folder offer check", "Temporary", token);
            return folder;
        }

        private static async Task<InventoryOfferEvent> OfferAsync(
            SecondLifeClient sender, SecondLifeClient recipient, EventSubscription<InventoryOfferEvent> offers, InventoryFolder folder, CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            var transaction = await sender.Inventory.OfferFolderAsync(recipient.Avatar.Id, folder.Id, null, deadline.Token);
            await foreach (var offer in offers.ReadAllAsync(deadline.Token))
            {
                if (offer.TransactionId == transaction)
                {
                    Require(offer.AssetType == 8 && offer.ItemId is { } id && id != folder.Id, "FolderOfferShape", $"{offer.AssetType} {offer.Text}");
                    return offer;
                }
            }

            throw new LiveCheckException("FolderOfferNotReceived");
        }

        private static async Task RequireParentAsync(SecondLifeClient client, Guid folderId, Guid parentId, string code, CancellationToken token)
        {
            var actual = Guid.Empty;
            for (var attempt = 0; attempt < 30; attempt++)
            {
                actual = (await client.Inventory.FetchFolderAsync(folderId, InventorySource.Personal, token)).Folder.ParentId;
                if (actual == parentId)
                {
                    return;
                }

                await Task.Delay(1000, token);
            }

            throw new LiveCheckException(code);
        }

        private static async Task RequireBlockedAsync(Func<Task> action, string code)
        {
            try
            {
                await action();
            }
            catch (RlvRestrictedException)
            {
                return;
            }

            throw new LiveCheckException(code);
        }

        private static async Task<Guid> SharedFolderAsync(SecondLifeClient client, CancellationToken token)
        {
            for (var attempt = 0; attempt < 30; attempt++)
            {
                var contents = await client.Inventory.FetchFolderAsync(Root(client), InventorySource.Personal, token);
                if (contents.Folders.FirstOrDefault(folder => folder.Name == "#RLV") is { } shared)
                {
                    return shared.Id;
                }

                await Task.Delay(1000, token);
            }

            throw new LiveCheckException("SharedFolderMissing");
        }

        private static async Task PurgeAsync(SecondLifeClient client, CancellationToken token)
        {
            var trash = Trash(client);
            var root = await client.Inventory.FetchFolderAsync(Root(client), InventorySource.Personal, token);
            var found = root.Folders.Where(IsOurs).ToList();
            foreach (var parent in root.Folders.Where(folder => folder.Name == "#RLV").Select(folder => folder.Id).Append(trash))
            {
                found.AddRange((await client.Inventory.FetchFolderAsync(parent, InventorySource.Personal, token)).Folders.Where(IsOurs));
            }

            foreach (var folder in found)
            {
                if (folder.ParentId != trash)
                {
                    await client.Inventory.MoveFolderAsync(folder.Id, trash, false, token);
                    await RequireParentAsync(client, folder.Id, trash, "FolderCheckNotCleaned", token);
                }

                await client.Inventory.DeleteTrashedFolderAsync(folder.Id, token);
            }
        }

        private static bool IsOurs(InventoryFolder folder)
        {
            return folder.Name.StartsWith(FolderPrefix, StringComparison.Ordinal) || folder.Name.StartsWith("#RLV/" + FolderPrefix, StringComparison.Ordinal);
        }

        private static Guid Root(SecondLifeClient client)
        {
            return client.Inventory.GetSkeleton()?.RootId ?? throw new LiveCheckException("InventoryRootMissing");
        }

        private static Guid Trash(SecondLifeClient client)
        {
            return client.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 14)?.Id ?? throw new LiveCheckException("TrashMissing");
        }

        private static void Require(bool condition, string code, string detail)
        {
            if (condition == false)
            {
                Console.Error.WriteLine($"{code}: {detail}");
                throw new LiveCheckException(code);
            }
        }

        private static void Report(string code)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "inventory-folder-offers", code }));
        }
    }
}
