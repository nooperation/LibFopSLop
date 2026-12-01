using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task SelectSellObjectsUsesTheResaleAndSaleInfoGates()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);

                // The owner may highlight transferable objects when the region allows resale.
                var selecting = client.Parcels.SelectObjectsAsync(1234, ParcelReturnType.Sell,
                    cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 170,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, status: 0, bitmap: new byte[512]));
                await selecting;
                var selected = await grid.Simulator.ExpectAsync(MessageId.ParcelSelectObjects, token);
                Assert.Equal(57, selected.Body.Length);
                Assert.Equal(32u, BinaryPrimitives.ReadUInt32LittleEndian(selected.Body.AsSpan(36)));
                Assert.Equal(1, selected.Body[40]);
                Assert.Equal(Guid.Empty, new Guid(selected.Body.AsSpan(41, 16), bigEndian: true));

                // An auctioned parcel has no sell-objects highlight even for its owner.
                var auctioned = client.Parcels.SelectObjectsAsync(1234, ParcelReturnType.Sell,
                    cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 171,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, status: 0, bitmap: new byte[512],
                        auctionId: 7));
                Assert.Equal("ParcelPermissionRequired",
                    (await Assert.ThrowsAsync<ParcelException>(() => auctioned)).Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelSelectObjects,
                    TimeSpan.FromMilliseconds(200), token));

                // A group-owned parcel without GP_LAND_SET_SALE_INFO is not sellable by the owner path.
                var groupParcel = client.Parcels.SelectObjectsAsync(1234, ParcelReturnType.Sell,
                    cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 172,
                    ParcelPropertiesBody(-10000, ownerId: Guid.NewGuid(), isGroupOwned: true, status: 0,
                        bitmap: new byte[512]));
                Assert.Equal("ParcelPermissionRequired",
                    (await Assert.ThrowsAsync<ParcelException>(() => groupParcel)).Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SelectSellObjectsUsesTheResaleFlagOrEstateManagerRights()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;

            using (var grid = new NameGrid(GridFixture.Agent, "fixturebot"))
            {
                await using var client = grid.CreateClient(enableDisplayNames: false);
                try
                {
                    // REGION_FLAGS_BLOCK_LAND_RESELL disables the owner path.
                    await grid.ConnectAsync(client, token, regionFlags: 1u << 7);
                    var denied = client.Parcels.SelectObjectsAsync(1234, ParcelReturnType.Sell,
                        cancellationToken: token);
                    await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                    grid.Simulator.Send(MessageId.ParcelProperties, 173,
                        ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, status: 0, bitmap: new byte[512]));
                    Assert.Equal("ParcelPermissionRequired",
                        (await Assert.ThrowsAsync<ParcelException>(() => denied)).Code);
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }

            using (var grid = new NameGrid(GridFixture.Agent, "fixturebot"))
            {
                await using var client = grid.CreateClient(enableDisplayNames: false);
                try
                {
                    // An estate manager may highlight the region owner's parcel even when resale is blocked.
                    await grid.ConnectAsync(client, token, regionFlags: 1u << 7, estateManager: true,
                        simOwner: GridFixture.Session);
                    var selecting = client.Parcels.SelectObjectsAsync(1234, ParcelReturnType.Sell,
                        cancellationToken: token);
                    await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                    grid.Simulator.Send(MessageId.ParcelProperties, 174,
                        ParcelPropertiesBody(-10000, ownerId: GridFixture.Session, status: 0,
                            bitmap: new byte[512]));
                    await selecting;
                    var selected = await grid.Simulator.ExpectAsync(MessageId.ParcelSelectObjects, token);
                    Assert.Equal(32u, BinaryPrimitives.ReadUInt32LittleEndian(selected.Body.AsSpan(36)));
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }
        }
    }
}
