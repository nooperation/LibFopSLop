using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task BuyPassSendsTheParcelIdBehindThePassAndCollisionGates()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var collisions = client.Subscribe<ParcelCollisionReceivedEvent>();
                await using var collisionReader = collisions.ReadAllAsync(token).GetAsyncEnumerator(token);

                // A pass-enabled parcel owned by someone else is purchasable.
                var buying = client.Parcels.BuyPassAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 190,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Session, parcelFlags: 1u << 11, status: 0,
                        bitmap: new byte[512]));
                await buying;
                var pass = await grid.Simulator.ExpectAsync(MessageId.ParcelBuyPass, token);
                Assert.Equal(36, pass.Body.Length);
                Assert.True(pass.Flags.HasFlag(PacketFlags.Reliable));
                Assert.False(pass.Flags.HasFlag(PacketFlags.ZeroCoded));
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(pass.Body.AsSpan(32)));

                // Owning the parcel or lacking PF_USE_PASS_LIST disables the button.
                var selfOwned = client.Parcels.BuyPassAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 191,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, parcelFlags: 1u << 11, status: 0,
                        bitmap: new byte[512]));
                Assert.Equal("ParcelPermissionRequired",
                    (await Assert.ThrowsAsync<ParcelException>(() => selfOwned)).Code);

                var noPassList = client.Parcels.BuyPassAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 192,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Session, parcelFlags: 0, status: 0,
                        bitmap: new byte[512]));
                Assert.Equal("ParcelPermissionRequired",
                    (await Assert.ThrowsAsync<ParcelException>(() => noPassList)).Code);

                // A collision reply with the banned sequence disables the button until a non-banned reply.
                grid.Simulator.Send(MessageId.ParcelProperties, 193,
                    ParcelPropertiesBody(-30000, ownerId: GridFixture.Session, parcelFlags: 1u << 11, status: 0,
                        bitmap: new byte[512]));
                await ExpectEventAsync<ParcelCollisionReceivedEvent>(collisionReader,
                    item => item.Parcel.SequenceId == -30000);
                var banned = client.Parcels.BuyPassAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 194,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Session, parcelFlags: 1u << 11, status: 0,
                        bitmap: new byte[512]));
                Assert.Equal("ParcelPermissionRequired",
                    (await Assert.ThrowsAsync<ParcelException>(() => banned)).Code);

                grid.Simulator.Send(MessageId.ParcelProperties, 195,
                    ParcelPropertiesBody(-40000, ownerId: GridFixture.Session, parcelFlags: 1u << 11, status: 0,
                        bitmap: new byte[512]));
                await ExpectEventAsync<ParcelCollisionReceivedEvent>(collisionReader,
                    item => item.Parcel.SequenceId == -40000);
                var allowedAgain = client.Parcels.BuyPassAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 196,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Session, parcelFlags: 1u << 11, status: 0,
                        bitmap: new byte[512]));
                await allowedAgain;
                await grid.Simulator.ExpectAsync(MessageId.ParcelBuyPass, token);

                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Parcels.BuyPassAsync(0, cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ReclaimParcelRequiresTheRegionOwnerAndANonPublicParcel()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;

            using (var grid = new NameGrid(GridFixture.Agent, "fixturebot"))
            {
                await using var client = grid.CreateClient(enableDisplayNames: false);
                try
                {
                    await grid.ConnectAsync(client, token, simOwner: GridFixture.Agent);
                    var reclaiming = client.Parcels.ReclaimParcelAsync(1234, cancellationToken: token);
                    await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                    grid.Simulator.Send(MessageId.ParcelProperties, 197,
                        ParcelPropertiesBody(-10000, ownerId: GridFixture.Session, status: 0, bitmap: new byte[512]));
                    await reclaiming;
                    var reclaim = await grid.Simulator.ExpectAsync(MessageId.ParcelReclaim, token);
                    Assert.Equal(36, reclaim.Body.Length);
                    Assert.True(reclaim.Flags.HasFlag(PacketFlags.Reliable));
                    Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(reclaim.Body.AsSpan(32)));

                    // Public and already-owned parcels are not reclaimable even for the region owner.
                    var publicParcel = client.Parcels.ReclaimParcelAsync(1234, cancellationToken: token);
                    await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                    grid.Simulator.Send(MessageId.ParcelProperties, 198,
                        ParcelPropertiesBody(-10000, ownerId: Guid.Empty, status: 0, bitmap: new byte[512]));
                    Assert.Equal("ParcelPermissionRequired",
                        (await Assert.ThrowsAsync<ParcelException>(() => publicParcel)).Code);

                    var selfOwned = client.Parcels.ReclaimParcelAsync(1234, cancellationToken: token);
                    await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                    grid.Simulator.Send(MessageId.ParcelProperties, 199,
                        ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, status: 0, bitmap: new byte[512]));
                    Assert.Equal("ParcelPermissionRequired",
                        (await Assert.ThrowsAsync<ParcelException>(() => selfOwned)).Code);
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
                    // A non-owner cannot reclaim even a non-public parcel.
                    await grid.ConnectAsync(client, token);
                    var denied = client.Parcels.ReclaimParcelAsync(1234, cancellationToken: token);
                    await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                    grid.Simulator.Send(MessageId.ParcelProperties, 200,
                        ParcelPropertiesBody(-10000, ownerId: GridFixture.Session, status: 0, bitmap: new byte[512]));
                    Assert.Equal("ParcelPermissionRequired",
                        (await Assert.ThrowsAsync<ParcelException>(() => denied)).Code);
                    Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelReclaim,
                        TimeSpan.FromMilliseconds(200), token));
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }
        }
    }
}
