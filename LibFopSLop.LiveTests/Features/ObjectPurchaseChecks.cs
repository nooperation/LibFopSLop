using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectPurchaseChecks
    {
        private const int Price = 1;

        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient buyer, Guid objectId, CancellationToken token)
        {
            var baseline = await owner.Objects.GetPropertiesAsync(objectId, token);
            if (baseline.SaleType != 0)
            {
                throw new LiveCheckException("ObjectSaleBaselineUnexpected");
            }

            using var buyerBalances = buyer.Subscribe<MoneyBalanceUpdatedEvent>();
            using var pumpStop = CancellationTokenSource.CreateLinkedTokenSource(token);
            var balancePump = Task.Run(async () =>
            {
                await foreach (var update in buyerBalances.ReadAllAsync(pumpStop.Token))
                {
                    var balance = update.Balance;
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "object-buy-trace",
                        code = "BuyerBalance",
                        success = balance.Success,
                        amount = balance.Amount,
                        type = balance.Transaction?.Type,
                        transferAmount = balance.Transaction?.Amount,
                        description = balance.Description,
                    }));
                }
            });

            var ownerBefore = (await owner.Money.GetBalanceAsync(token)).Amount;
            var buyerBefore = (await buyer.Money.GetBalanceAsync(token)).Amount;
            try
            {
                // The buyer must afford the price, so fund it from the owner and prove the credit arrived.
                await owner.Money.GiveAsync(buyer.Avatar.Id, 5, "LibFopSLop purchase funding", token)
                    .WaitAsync(TimeSpan.FromSeconds(30), token);
                var funded = (await buyer.Money.GetBalanceAsync(token)).Amount;
                if (funded < Price)
                {
                    throw new LiveCheckException("ObjectPurchaseBuyerUnfunded");
                }

                Write("BuyerFunded");
                await owner.Objects.SetSaleInfoAsync(objectId, new ObjectSale(ObjectSaleType.Original, Price), token);
                Write("SaleListed");
                var buyReply = await buyer.Objects.BuyAsync(objectId, ObjectSaleType.Original, Price, cancellationToken: token)
                    .WaitAsync(TimeSpan.FromSeconds(30), token);
                if (buyReply.Success == false)
                {
                    throw new LiveCheckException("ObjectPurchaseRejected:" + buyReply.Description);
                }

                Write("BuyReplyReceived");
                var buyerView = await WaitForOwnerAsync(buyer, objectId, buyer.Avatar.Id, token);
                var ownerView = await WaitForOwnerAsync(owner, objectId, buyer.Avatar.Id, token);
                if (buyerView.OwnerId != buyer.Avatar.Id || ownerView.OwnerId != buyer.Avatar.Id)
                {
                    throw new LiveCheckException("ObjectPurchaseOwnershipUnconfirmed");
                }

                Write("OwnershipTransferred");
                var buyBalance = (await buyer.Money.GetBalanceAsync(token)).Amount;
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-buy",
                    code = "ObjectPurchaseOwnershipConfirmed",
                    objectId,
                    price = Price,
                    transactionId = buyReply.TransactionId,
                    buyerBalanceBefore = buyerBefore,
                    buyerBalanceAfter = buyBalance,
                    ownerBalanceBefore = ownerBefore,
                    ownerBalanceAfter = (await owner.Money.GetBalanceAsync(token)).Amount,
                }));

                // The purchase moved ownership, so the buyer removes the test object; the harness then finds nothing to delete.
                await buyer.Objects.DeleteAsync(objectId, token);
                var removed = false;
                for (var attempt = 0; attempt < 10 && removed == false; attempt++)
                {
                    removed = buyer.Objects.GetObserved().Any(item => item.Id == objectId) == false;
                    if (removed == false)
                    {
                        await Task.Delay(1000, token);
                    }
                }

                if (removed == false)
                {
                    throw new LiveCheckException("ObjectPurchaseRemovalUnconfirmed");
                }

                Write("BoughtObjectRemovedByBuyer");
                if (buyBalance != buyerBefore - Price + 5)
                {
                    // The gift plus the purchase must account for the buyer balance exactly.
                    throw new LiveCheckException("ObjectPurchaseBalanceMismatch");
                }
            }
            finally
            {
                // If the purchase failed after the sale was listed, put the object back on the market as not for sale.
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try
                {
                    if (owner.Objects.GetObserved().Any(item => item.Id == objectId) == true)
                    {
                        await owner.Objects.SetSaleInfoAsync(objectId, new ObjectSale(ObjectSaleType.NotForSale, 0), cleanup.Token);
                    }
                }
                catch (Exception error) when (error is ObjectException or OperationCanceledException)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-buy-cleanup", code = "SaleStateResetFailed", reason = error.GetType().Name }));
                }

                await pumpStop.CancelAsync();
                try
                {
                    await balancePump;
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        private static void Write(string code)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-buy-stage", code }));
        }

        private static async Task<ObjectProperties> WaitForOwnerAsync(SecondLifeClient client, Guid objectId, Guid expectedOwner, CancellationToken token)
        {
            var properties = await client.Objects.GetPropertiesAsync(objectId, token);
            for (var attempt = 0; attempt < 10 && properties.OwnerId != expectedOwner; attempt++)
            {
                await Task.Delay(1000, token);
                properties = await client.Objects.GetPropertiesAsync(objectId, token);
            }

            return properties;
        }
    }
}
