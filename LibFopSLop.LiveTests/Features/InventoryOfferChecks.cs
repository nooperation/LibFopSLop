using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class InventoryOfferChecks
    {
        public static async Task RunAsync(SecondLifeClient sender, SecondLifeClient recipient, CancellationToken token)
        {
            var senderFolder = NotecardFolder(sender);
            var recipientFolder = NotecardFolder(recipient);
            using var offers = recipient.Subscribe<InventoryOfferEvent>();
            using var handled = recipient.Subscribe<InventoryOfferHandledEvent>();
            var nonce = Guid.NewGuid().ToString("N");
            var text = "LibFopSLop inventory offer " + nonce + "\nUnicode: \u20AC and +";
            var original = await sender.Inventory.CreateNotecardAsync(senderFolder, "LibFopSLop offer " + nonce, "Temporary transfer check", token);
            var copies = new HashSet<Guid>();
            try
            {
                var assetId = await sender.Inventory.SaveNotecardAsync(original.Id, text, token);
                foreach (var accept in new[] { true, false })
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                    var ct = stop.Token;
                    var transaction = await sender.Inventory.OfferItemAsync(recipient.Avatar.Id, original.Id, ct);
                    InventoryOfferEvent? offered = null;
                    await foreach (var candidate in offers.ReadAllAsync(ct))
                    {
                        if (candidate.Source == InventoryOfferSource.Resident && candidate.SenderId == sender.Avatar.Id && candidate.TransactionId == transaction)
                        {
                            offered = candidate;
                            break;
                        }
                    }
                    if (offered?.ItemId is not { } copyId || copyId == Guid.Empty || copyId == original.Id || offered.AssetType != 7 || copies.Add(copyId) == false)
                    {
                        throw new LiveCheckException("InventoryOfferDeliveredCopyIdentityUnconfirmed");
                    }

                    var note = await recipient.Inventory.GetNotecardAsync(copyId, ct);
                    if (note.AssetId != assetId || note.Text != text)
                    {
                        throw new LiveCheckException("InventoryOfferExactContentUnconfirmed");
                    }
                    await recipient.Inventory.RespondToOfferAsync(transaction, accept == true ? recipientFolder : null, ct);
                    var expectedParent = accept == true ? recipientFolder : TrashFolder(recipient);
                    var item = await recipient.Inventory.FetchItemAsync(copyId, cancellationToken: ct);
                    if (item.ParentId != expectedParent)
                    {
                        throw new LiveCheckException("InventoryOfferDecisionParentUnconfirmed");
                    }
                    var confirmed = false;
                    await foreach (var decision in handled.ReadAllAsync(ct))
                    {
                        if (decision.TransactionId == transaction && decision.ItemId == copyId && decision.Accepted == accept && decision.ParentFolderId == expectedParent)
                        {
                            confirmed = true;
                            break;
                        }
                    }
                    if (confirmed == false)
                    {
                        throw new LiveCheckException("InventoryOfferDecisionEventUnconfirmed");
                    }
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "inventory-offers",
                        code = accept == true ? "DeliveredCopyExactContentAndAcceptanceConfirmed" : "DeliveredCopyExactContentAndScopedDeclineConfirmed",
                    }));
                }
                var preserved = await sender.Inventory.GetNotecardAsync(original.Id, token);
                if (preserved.AssetId != assetId || preserved.Text != text)
                {
                    throw new LiveCheckException("InventoryOfferOriginalPreservationUnconfirmed");
                }
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "inventory-offers", code = "SenderOriginalPreserved" }));
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                foreach (var copyId in copies)
                {
                    await recipient.Inventory.TrashItemAsync(copyId, cleanup.Token);
                    await recipient.Inventory.DeleteTrashedItemAsync(copyId, cleanup.Token);
                }
                await sender.Inventory.TrashItemAsync(original.Id, cleanup.Token);
                await sender.Inventory.DeleteTrashedItemAsync(original.Id, cleanup.Token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "inventory-offers", code = "OnlyNewOriginalAndDeliveredCopiesRemoved" }));
            }
        }

        private static Guid NotecardFolder(SecondLifeClient client)
        {
            return client.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 7)?.Id
                ?? throw new LiveCheckException("NotecardFolderMissing");
        }

        private static Guid TrashFolder(SecondLifeClient client)
        {
            var inventory = client.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            return inventory.Folders.Single(folder => folder.PreferredType == 14 && folder.ParentId == inventory.RootId).Id;
        }
    }
}
