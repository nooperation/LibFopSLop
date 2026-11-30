using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task BulkInventoryUpdateWearsWearablesForTheRequestedTransaction()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var wear = client.Subscribe<WearNewClothingArrivedEvent>();
            await using var reader = wear.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var transaction = Guid.NewGuid();
                var first = Guid.NewGuid();
                var second = Guid.NewGuid();
                var otherTransaction = Guid.NewGuid();
                var foreign = Guid.NewGuid();

                client.Objects.RequestWearNewClothingOnNextInventoryUpdate();
                grid.Simulator.Send(MessageId.BulkUpdateInventory, 110,
                    InventoryCopyCallback(0, bulk: true, first, 18, transaction));
                var firstEvent = await ExpectEventAsync<WearNewClothingArrivedEvent>(reader, item => item.ItemIds.Contains(first));
                Assert.Equal(new[] { first }, firstEvent.ItemIds);

                // Another packet in the same purchase transaction still wears its wearable.
                grid.Simulator.Send(MessageId.BulkUpdateInventory, 111,
                    InventoryCopyCallback(0, bulk: true, second, 18, transaction));
                var secondEvent = await ExpectEventAsync<WearNewClothingArrivedEvent>(reader, item => item.ItemIds.Contains(second));
                Assert.Equal(new[] { second }, secondEvent.ItemIds);

                // A different transaction and a non-wearable row do nothing.
                await AssertNoWearEventAsync(client, () =>
                {
                    grid.Simulator.Send(MessageId.BulkUpdateInventory, 112,
                        InventoryCopyCallback(0, bulk: true, foreign, 18, otherTransaction));
                    grid.Simulator.Send(MessageId.BulkUpdateInventory, 113,
                        InventoryCopyCallback(0, bulk: true, foreign, 0, transaction));
                }, token);

                // Re-arming records the next transaction even when it arrives alongside other rows.
                var nextTransaction = Guid.NewGuid();
                var third = Guid.NewGuid();
                client.Objects.RequestWearNewClothingOnNextInventoryUpdate();
                grid.Simulator.Send(MessageId.BulkUpdateInventory, 114,
                    InventoryCopyCallback(0, bulk: true, third, 18, nextTransaction));
                var thirdEvent = await ExpectEventAsync<WearNewClothingArrivedEvent>(reader, item => item.ItemIds.Contains(third));
                Assert.Equal(new[] { third }, thirdEvent.ItemIds);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SingleInventoryUpdateKeepsWearNewClothingUntilAWearableArrives()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var wear = client.Subscribe<WearNewClothingArrivedEvent>();
            await using var reader = wear.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var nonWearable = Guid.NewGuid();
                var wearable = Guid.NewGuid();
                client.Objects.RequestWearNewClothingOnNextInventoryUpdate();
                await AssertNoWearEventAsync(client, () =>
                    grid.Simulator.Send(MessageId.UpdateCreateInventoryItem, 120,
                        InventoryCopyCallback(0, bulk: false, nonWearable, 0)), token);

                // The flag is only consumed by a single update that actually contains a wearable.
                grid.Simulator.Send(MessageId.UpdateCreateInventoryItem, 121,
                    InventoryCopyCallback(0, bulk: false, wearable, 18));
                var arrived = await ExpectEventAsync<WearNewClothingArrivedEvent>(reader, item => item.ItemIds.Contains(wearable));
                Assert.Equal(new[] { wearable }, arrived.ItemIds);

                await AssertNoWearEventAsync(client, () =>
                    grid.Simulator.Send(MessageId.UpdateCreateInventoryItem, 122,
                        InventoryCopyCallback(0, bulk: false, Guid.NewGuid(), 18)), token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static async Task AssertNoWearEventAsync(SecondLifeClient client, Action send, CancellationToken token)
        {
            using var subscription = client.Subscribe<WearNewClothingArrivedEvent>();
            send();
            using var quiet = CancellationTokenSource.CreateLinkedTokenSource(token);
            quiet.CancelAfter(TimeSpan.FromMilliseconds(300));
            await using var enumerator = subscription.ReadAllAsync(quiet.Token).GetAsyncEnumerator(quiet.Token);
            try
            {
                Assert.False(await enumerator.MoveNextAsync());
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
}
