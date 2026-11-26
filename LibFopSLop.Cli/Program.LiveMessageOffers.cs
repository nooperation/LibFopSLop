using System.Diagnostics;
using LibFopSLop.Client;

namespace LibFopSLop.Cli
{
    internal static partial class Program
    {
        private static async Task<bool> VerifyResidentInventoryOfferAsync(SecondLifeClient sender, SecondLifeClient recipient, ChatProbe inbound, Stopwatch timer, CancellationToken token)
        {
            var senderRoot = sender.Inventory.GetSkeleton()?.RootId ?? throw new InvalidOperationException("Missing sender inventory root.");
            var recipientRoot = recipient.Inventory.GetSkeleton()?.RootId ?? throw new InvalidOperationException("Missing recipient inventory root.");
            var name = $"LibFopSLop IM smoke {ProbeText()}";
            InventoryItem? copy = null;
            InventoryOfferEvent? offer = null;
            try
            {
                copy = await sender.Inventory.CopyItemAsync(s_libraryTorch, senderRoot, InventorySource.Library, token);
                await sender.Inventory.UpdateItemMetadataAsync(copy.Id, name: name, cancellationToken: token);
                var transaction = await sender.Inventory.OfferItemAsync(recipient.Avatar.Id, copy.Id, token);
                var delivered = await ObserveDeliveryAsync(inbound, "InventoryOffer", 1, timer, token, update =>
                {
                    if (update is InventoryOfferEvent { Source: InventoryOfferSource.Resident, ItemId: not null } received
                        && received.SenderId == sender.Avatar.Id && received.TransactionId == transaction)
                    {
                        offer = received;
                        return true;
                    }

                    return false;
                });
                if (delivered == false || offer?.ItemId is not { } itemId || itemId == copy.Id || itemId == s_libraryTorch)
                {
                    return false;
                }

                await recipient.Inventory.RespondToOfferAsync(transaction, recipientRoot, token);
                var receivedItem = await recipient.Inventory.FetchItemDetailsAsync(itemId, cancellationToken: token);
                var confirmed = receivedItem.OwnerId == recipient.Avatar.Id && receivedItem.Item.Name == name && receivedItem.Item.Id == itemId;
                WriteSmokeEvent("messaging", confirmed ? "InventoryOfferItemVerified" : "InventoryOfferItemMismatch", elapsedMs: timer.ElapsedMilliseconds);
                return confirmed;
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try
                {
                    if (offer?.ItemId is { } item && item != copy?.Id && item != s_libraryTorch)
                    {
                        var received = await recipient.Inventory.FetchItemDetailsAsync(item, cancellationToken: cleanup.Token);
                        if (received.OwnerId == recipient.Avatar.Id && received.Item.Name == name)
                        {
                            await recipient.Inventory.TrashItemAsync(item, cleanup.Token);
                        }
                    }
                }
                finally
                {
                    if (copy is not null)
                    {
                        await sender.Inventory.TrashItemAsync(copy.Id, cleanup.Token);
                    }
                }
            }
        }
    }
}
