using System.Numerics;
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
            await VerifyBatchedEditsAsync(owner, observer, objectId, token);
        }

        /// <summary>One packed ObjectSaleInfo/ObjectClickAction/ObjectIncludeInSearch for two roots, read back by both bots.</summary>
        private static async Task VerifyBatchedEditsAsync(SecondLifeClient owner, SecondLifeClient observer, Guid firstId, CancellationToken token)
        {
            var first = await owner.Objects.GetStateAsync(firstId, token);
            if (first.Position is not { } position || first.ClickAction is not { } originalClick)
            {
                throw new LiveCheckException("BatchEditBaselineUnavailable");
            }

            Guid? secondId = null;
            try
            {
                var near = position + new Vector3(1, 0, 0);
                var second = await owner.Objects.CreateAsync(new ObjectCreation(near - new Vector3(0, 0, 10))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = near + new Vector3(0, 0, 2),
                }, token);
                secondId = second.Id;
                Guid[] ids = [firstId, second.Id];

                var sale = new ObjectSale(ObjectSaleType.Copy, 15);
                var saleReadback = await owner.Objects.SetSaleInfosAsync(ids, sale, token);
                if (saleReadback.Count != 2 || saleReadback.Any(row => row.SaleType != (byte)sale.Type || row.SalePrice != sale.Price))
                {
                    throw new LiveCheckException("BatchSaleOwnerReadbackMismatch");
                }

                foreach (var id in ids)
                {
                    var peer = await observer.Objects.GetPropertiesAsync(id, token);
                    if (peer.SaleType != (byte)sale.Type || peer.SalePrice != sale.Price)
                    {
                        throw new LiveCheckException("BatchSaleObserverReadbackMismatch");
                    }
                }

                var clickReadback = await owner.Objects.SetClickActionsAsync(ids, ObjectClickAction.Sit, token);
                if (clickReadback.Count != 2 || clickReadback.Any(row => row.ClickAction != ObjectClickAction.Sit))
                {
                    throw new LiveCheckException("BatchClickOwnerReadbackMismatch");
                }

                foreach (var id in ids)
                {
                    var peer = await observer.Objects.GetStateAsync(id, token);
                    if (peer.ClickAction != ObjectClickAction.Sit)
                    {
                        throw new LiveCheckException("BatchClickObserverReadbackMismatch");
                    }
                }

                var searchReadback = await owner.Objects.SetIncludeInSearchAsync(ids, true, token);
                if (searchReadback.Count != 2 || searchReadback.Any(row => (row.Flags & ObjectFlags.IncludeInSearch) == 0))
                {
                    throw new LiveCheckException("BatchSearchOwnerReadbackMismatch");
                }

                foreach (var id in ids)
                {
                    var peer = await observer.Objects.GetStateAsync(id, token);
                    if ((peer.Flags & ObjectFlags.IncludeInSearch) == 0)
                    {
                        throw new LiveCheckException("BatchSearchObserverReadbackMismatch");
                    }
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-sale-info",
                    code = "BatchedSaleClickAndSearchConfirmedByBothBots",
                    objects = ids,
                    salePrice = sale.Price,
                    clickAction = ObjectClickAction.Sit.ToString(),
                }));

                await owner.Objects.SetSaleInfosAsync(ids, new ObjectSale(ObjectSaleType.NotForSale, 0), token);
                await owner.Objects.SetClickActionsAsync(ids, originalClick, token);
                await owner.Objects.SetIncludeInSearchAsync(ids, false, token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-sale-info", code = "BatchedEditsRestored", objects = ids }));
            }
            finally
            {
                if (secondId is { } id)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    await owner.Objects.DeleteAsync(id, cleanup.Token);
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-sale-info", code = "BatchTestObjectRemoved", objectId = id }));
                }
            }
        }
    }
}
