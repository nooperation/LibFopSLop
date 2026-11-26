using System.Diagnostics;
using LibFopSLop.Client;

namespace LibFopSLop.Cli
{
    internal static partial class Program
    {
        private static async Task<bool> VerifyResidentInventoryOfferAsync(SecondLifeClient sender, SecondLifeClient recipient, ChatProbe inbound, Stopwatch timer, CancellationToken token)
        {
            var senderRoot = sender.GetInventorySkeleton()?.RootId ?? throw new InvalidOperationException("Missing sender inventory root.");
            var recipientRoot = recipient.GetInventorySkeleton()?.RootId ?? throw new InvalidOperationException("Missing recipient inventory root.");
            var name = $"LibFopSLop IM smoke {ProbeText()}";
            InventoryItem? copy = null;
            InventoryOfferEvent? offer = null;
            try
            {
                copy = await sender.CopyInventoryItemAsync(s_libraryTorch, senderRoot, InventorySource.Library, token);
                await sender.UpdateInventoryItemMetadataAsync(copy.Id, name: name, cancellationToken: token);
                var transaction = await sender.OfferInventoryItemAsync(recipient.GetAgentId(), copy.Id, token);
                var delivered = await ObserveDeliveryAsync(inbound, "InventoryOffer", 1, timer, token, update =>
                {
                    if (update is InventoryOfferEvent { Source: InventoryOfferSource.Resident, ItemId: not null } received
                        && received.SenderId == sender.GetAgentId() && received.TransactionId == transaction)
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

                await recipient.RespondToInventoryOfferAsync(transaction, recipientRoot, token);
                var receivedItem = await recipient.FetchInventoryItemDetailsAsync(itemId, cancellationToken: token);
                var confirmed = receivedItem.OwnerId == recipient.GetAgentId() && receivedItem.Item.Name == name && receivedItem.Item.Id == itemId;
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
                        var received = await recipient.FetchInventoryItemDetailsAsync(item, cancellationToken: cleanup.Token);
                        if (received.OwnerId == recipient.GetAgentId() && received.Item.Name == name)
                        {
                            await recipient.TrashInventoryItemAsync(item, cleanup.Token);
                        }
                    }
                }
                finally
                {
                    if (copy is not null)
                    {
                        await sender.TrashInventoryItemAsync(copy.Id, cleanup.Token);
                    }
                }
            }
        }
    }
}
