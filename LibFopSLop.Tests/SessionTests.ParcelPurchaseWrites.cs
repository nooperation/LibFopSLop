using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ParcelClaimSendsThePublicRectangleAndGroupGate()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);

                var claiming = client.Parcels.ClaimParcelAsync(100, 100, 108, 108, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                Assert.Equal(-10000, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(32)));
                Assert.Equal(0, request.Body[52]); // snapSelection false: the claim rectangle is explicit.
                grid.Simulator.Send(MessageId.ParcelProperties, 180,
                    ParcelPropertiesBody(-10000, requestResult: 0, ownerId: Guid.Empty, status: 0,
                        bitmap: new byte[512]));
                await claiming;
                var claim = await grid.Simulator.ExpectAsync(MessageId.ParcelClaim, token);
                Assert.Equal(67, claim.Body.Length);
                Assert.True(claim.Flags.HasFlag(PacketFlags.Reliable));
                Assert.True(claim.Flags.HasFlag(PacketFlags.ZeroCoded));
                Assert.Equal(Guid.Empty, new Guid(claim.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(0, claim.Body[48]); // IsGroupOwned
                Assert.Equal(1, claim.Body[49]); // Final
                Assert.Equal(1, claim.Body[50]); // one ParcelData row
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(claim.Body.AsSpan(51)));
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(claim.Body.AsSpan(55)));
                Assert.Equal(108f, BinaryPrimitives.ReadSingleLittleEndian(claim.Body.AsSpan(59)));
                Assert.Equal(108f, BinaryPrimitives.ReadSingleLittleEndian(claim.Body.AsSpan(63)));

                // Owned land and a multiple-parcel selection are refused before a claim is sent.
                var owned = client.Parcels.ClaimParcelAsync(100, 100, 108, 108, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 181,
                    ParcelPropertiesBody(-10000, requestResult: 0, ownerId: GridFixture.Session, status: 0,
                        bitmap: new byte[512]));
                Assert.Equal("ParcelClaimRequiresPublicLand",
                    (await Assert.ThrowsAsync<ParcelException>(() => owned)).Code);

                var multiple = client.Parcels.ClaimParcelAsync(100, 100, 108, 108, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 182,
                    ParcelPropertiesBody(-10000, requestResult: 1, ownerId: Guid.Empty, status: 0,
                        bitmap: new byte[512]));
                Assert.Equal("ParcelClaimRequiresPublicLand",
                    (await Assert.ThrowsAsync<ParcelException>(() => multiple)).Code);

                // A group claim needs GP_LAND_DEED in the active group; this fixture has no active group.
                var groupClaim = client.Parcels.ClaimParcelAsync(100, 100, 108, 108, forGroup: true,
                    cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 183,
                    ParcelPropertiesBody(-10000, requestResult: 0, ownerId: Guid.Empty, status: 0,
                        bitmap: new byte[512]));
                Assert.Equal("ParcelPermissionRequired",
                    (await Assert.ThrowsAsync<ParcelException>(() => groupClaim)).Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelClaim,
                    TimeSpan.FromMilliseconds(200), token));

                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Parcels.ClaimParcelAsync(108, 100, 100, 108, cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelBuySendsTheSalePriceAndAreaBehindTheBuyGate()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);

                // Public sale to this agent: for-sale flag, positive price and no authorized buyer.
                var buying = client.Parcels.BuyParcelAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 184,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Session, parcelFlags: 1u << 2, salePrice: 500,
                        status: 0, bitmap: new byte[512]));
                await buying;
                var buy = await grid.Simulator.ExpectAsync(MessageId.ParcelBuy, token);
                Assert.Equal(63, buy.Body.Length);
                Assert.True(buy.Flags.HasFlag(PacketFlags.Reliable));
                Assert.True(buy.Flags.HasFlag(PacketFlags.ZeroCoded));
                Assert.Equal(Guid.Empty, new Guid(buy.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(0, buy.Body[48]); // IsGroupOwned
                Assert.Equal(0, buy.Body[49]); // RemoveContribution
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(buy.Body.AsSpan(50)));
                Assert.Equal(1, buy.Body[54]); // Final
                Assert.Equal(500, BinaryPrimitives.ReadInt32LittleEndian(buy.Body.AsSpan(55)));
                Assert.Equal(128, BinaryPrimitives.ReadInt32LittleEndian(buy.Body.AsSpan(59)));

                // Not for sale, already owned by this agent, or reserved for someone else: no buy.
                var notForSale = client.Parcels.BuyParcelAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 185,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Session, parcelFlags: 0, salePrice: 500,
                        status: 0, bitmap: new byte[512]));
                Assert.Equal("ParcelPurchaseNotAllowed",
                    (await Assert.ThrowsAsync<ParcelException>(() => notForSale)).Code);

                var selfOwned = client.Parcels.BuyParcelAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 186,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, parcelFlags: 1u << 2, salePrice: 500,
                        status: 0, bitmap: new byte[512]));
                Assert.Equal("ParcelPurchaseNotAllowed",
                    (await Assert.ThrowsAsync<ParcelException>(() => selfOwned)).Code);

                var reserved = client.Parcels.BuyParcelAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 187,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Session, parcelFlags: 1u << 2, salePrice: 500,
                        authBuyerId: Guid.NewGuid(), status: 0, bitmap: new byte[512]));
                Assert.Equal("ParcelPurchaseNotAllowed",
                    (await Assert.ThrowsAsync<ParcelException>(() => reserved)).Code);

                // A group purchase needs GP_LAND_DEED in the active group.
                var groupBuy = client.Parcels.BuyParcelAsync(1234, forGroup: true, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 188,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Session, parcelFlags: 1u << 2, salePrice: 500,
                        status: 0, bitmap: new byte[512]));
                Assert.Equal("ParcelPurchaseNotAllowed",
                    (await Assert.ThrowsAsync<ParcelException>(() => groupBuy)).Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelBuy,
                    TimeSpan.FromMilliseconds(200), token));

                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Parcels.BuyParcelAsync(0, cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
