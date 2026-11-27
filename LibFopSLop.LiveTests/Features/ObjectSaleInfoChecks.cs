using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectSaleInfoChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var baseline = await owner.Objects.GetPropertiesAsync(objectId, token);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-sale-info-baseline", saleType = baseline.SaleType, salePrice = baseline.SalePrice }));
            if (baseline.SaleType != 0)
            {
                throw new LiveCheckException("SaleInfoBaselineUnexpected");
            }

            using var events = owner.Subscribe<ObjectSaleUpdatedEvent>();
            foreach (var sale in new[]
            {
                new ObjectSale(ObjectSaleType.Copy, 10),
                new ObjectSale(ObjectSaleType.Original, 25),
                new ObjectSale(ObjectSaleType.NotForSale, 0),
            })
            {
                var confirmed = await owner.Objects.SetSaleInfoAsync(objectId, sale, token);
                if (confirmed.SaleType != (byte)sale.Type || confirmed.SalePrice != sale.Price)
                {
                    throw new LiveCheckException("SaleInfoOwnerReadbackMismatch");
                }

                using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
                {
                    await using var reader = events.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    if (await reader.MoveNextAsync() != true || reader.Current.ObjectId != objectId || reader.Current.Sale != sale)
                    {
                        throw new LiveCheckException("SaleInfoEventUnconfirmed");
                    }
                }

                var observed = await observer.Objects.GetPropertiesAsync(objectId, token);
                if (observed.SaleType != (byte)sale.Type || observed.SalePrice != sale.Price)
                {
                    throw new LiveCheckException("SaleInfoObserverReadbackMismatch");
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-sale-info", code = "SaleTypesPricesAndReadbackConfirmedByBothBots", objectId }));
        }
    }
}
