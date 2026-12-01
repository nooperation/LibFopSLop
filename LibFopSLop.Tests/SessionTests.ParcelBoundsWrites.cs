using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        // llregionflags.h: REGION_FLAGS_ALLOW_PARCEL_CHANGES.
        private const uint RegionFlagAllowParcelChanges = 1u << 26;

        [Fact]
        public async Task DivideParcelUsesTheMainlandFlagAndSendsTheViewerBounds()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token, regionFlags: RegionFlagAllowParcelChanges);
                var dividing = client.Parcels.DivideParcelAsync(100, 100, 104, 104, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                Assert.Equal(-10000, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(32)));
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(36)));
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(40)));
                Assert.Equal(104f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(44)));
                Assert.Equal(104f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(48)));
                Assert.Equal(0, request.Body[52]); // snapSelection false: a partial selection.
                grid.Simulator.Send(MessageId.ParcelProperties, 150,
                    ParcelPropertiesBody(-10000, requestResult: 0, ownerId: GridFixture.Agent, status: 0,
                        bitmap: new byte[512]));
                await dividing;
                var divide = await grid.Simulator.ExpectAsync(MessageId.ParcelDivide, token);
                Assert.Equal(48, divide.Body.Length);
                Assert.True(divide.Flags.HasFlag(PacketFlags.Reliable));
                Assert.False(divide.Flags.HasFlag(PacketFlags.ZeroCoded));
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(divide.Body.AsSpan(32)));
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(divide.Body.AsSpan(36)));
                Assert.Equal(104f, BinaryPrimitives.ReadSingleLittleEndian(divide.Body.AsSpan(40)));
                Assert.Equal(104f, BinaryPrimitives.ReadSingleLittleEndian(divide.Body.AsSpan(44)));

                // A selection that resolves to multiple parcels cannot be divided out of one parcel.
                var multiple = client.Parcels.DivideParcelAsync(100, 100, 108, 108, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 151,
                    ParcelPropertiesBody(-10000, requestResult: 1, ownerId: GridFixture.Agent, status: 0,
                        bitmap: new byte[512]));
                Assert.Equal("ParcelDivideRequiresSingleParcel",
                    (await Assert.ThrowsAsync<ParcelException>(() => multiple)).Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelDivide,
                    TimeSpan.FromMilliseconds(200), token));

                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Parcels.DivideParcelAsync(104, 100, 100, 104, cancellationToken: token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Parcels.DivideParcelAsync(100, 100, 300, 104, cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DivideParcelRequiresTheParcelChangesFlagOrAnEstateManager()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;

            using (var grid = new NameGrid(GridFixture.Agent, "fixturebot"))
            {
                await using var client = grid.CreateClient(enableDisplayNames: false);
                try
                {
                    // No ALLOW_PARCEL_CHANGES flag and no estate rights: the owner path is disabled.
                    await grid.ConnectAsync(client, token);
                    var denied = client.Parcels.DivideParcelAsync(100, 100, 104, 104, cancellationToken: token);
                    await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                    grid.Simulator.Send(MessageId.ParcelProperties, 152,
                        ParcelPropertiesBody(-10000, requestResult: 0, ownerId: GridFixture.Agent, status: 0,
                            bitmap: new byte[512]));
                    Assert.Equal("ParcelPermissionRequired", (await Assert.ThrowsAsync<ParcelException>(() => denied)).Code);
                    Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelDivide,
                        TimeSpan.FromMilliseconds(200), token));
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
                    // An estate manager may divide the region owner's parcel without the mainland flag.
                    await grid.ConnectAsync(client, token, estateManager: true, simOwner: GridFixture.Session);
                    var dividing = client.Parcels.DivideParcelAsync(100, 100, 104, 104, cancellationToken: token);
                    await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                    grid.Simulator.Send(MessageId.ParcelProperties, 153,
                        ParcelPropertiesBody(-10000, requestResult: 0, ownerId: GridFixture.Session, status: 0,
                            bitmap: new byte[512]));
                    await dividing;
                    await grid.Simulator.ExpectAsync(MessageId.ParcelDivide, token);
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }
        }

        [Fact]
        public async Task JoinParcelsRequiresMultipleOwnersAndTheViewerAreaThreshold()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var joining = client.Parcels.JoinParcelsAsync(100, 100, 108, 104, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                Assert.Equal(-10000, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(32)));
                Assert.Equal(0, request.Body[52]); // snapSelection false.
                grid.Simulator.Send(MessageId.ParcelProperties, 160,
                    ParcelPropertiesBody(-10000, requestResult: 1, ownerId: GridFixture.Session, status: 0,
                        bitmap: new byte[512]));
                await joining;
                var join = await grid.Simulator.ExpectAsync(MessageId.ParcelJoin, token);
                Assert.Equal(48, join.Body.Length);
                Assert.True(join.Flags.HasFlag(PacketFlags.Reliable));
                Assert.False(join.Flags.HasFlag(PacketFlags.ZeroCoded));
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(join.Body.AsSpan(32)));
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(join.Body.AsSpan(36)));
                Assert.Equal(108f, BinaryPrimitives.ReadSingleLittleEndian(join.Body.AsSpan(40)));
                Assert.Equal(104f, BinaryPrimitives.ReadSingleLittleEndian(join.Body.AsSpan(44)));

                // A selection that resolves to one parcel does not match startJoinLand's multiple-owner state.
                var single = client.Parcels.JoinParcelsAsync(100, 100, 108, 104, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 161,
                    ParcelPropertiesBody(-10000, requestResult: 0, ownerId: GridFixture.Agent, status: 0,
                        bitmap: new byte[512]));
                Assert.Equal("ParcelJoinRequiresMultipleOwners",
                    (await Assert.ThrowsAsync<ParcelException>(() => single)).Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelJoin,
                    TimeSpan.FromMilliseconds(200), token));

                // PARCEL_UNIT_AREA is 16 m²; the Join button needs a strictly larger selection.
                await Assert.ThrowsAsync<ParcelException>(() =>
                    client.Parcels.JoinParcelsAsync(100, 100, 104, 104, cancellationToken: token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Parcels.JoinParcelsAsync(100, 100, 100, 104, cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
