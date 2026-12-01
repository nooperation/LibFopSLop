using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ModifyLandSendsThePointAndSelectionBodiesBehindTheTerraformGates()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);

                // Point mode: a 4 m cell probe, LocalID -1 and a degenerate ParcelData row.
                var raising = client.Parcels.ModifyLandAsync(ParcelTerrainAction.Raise, 2f, 1.5f, 25f,
                    100, 100, 100, 100, cancellationToken: token);
                var probe = await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                Assert.Equal(-10000, BinaryPrimitives.ReadInt32LittleEndian(probe.Body.AsSpan(32)));
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(probe.Body.AsSpan(36)));
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(probe.Body.AsSpan(40)));
                Assert.Equal(104f, BinaryPrimitives.ReadSingleLittleEndian(probe.Body.AsSpan(44)));
                Assert.Equal(104f, BinaryPrimitives.ReadSingleLittleEndian(probe.Body.AsSpan(48)));
                grid.Simulator.Send(MessageId.ParcelProperties, 210,
                    ParcelPropertiesBody(-10000, requestResult: 0, ownerId: GridFixture.Agent, status: 0,
                        bitmap: new byte[512]));
                await raising;
                var modify = await grid.Simulator.ExpectAsync(MessageId.ModifyLand, token);
                Assert.Equal(68, modify.Body.Length);
                Assert.False(modify.Flags.HasFlag(PacketFlags.Reliable));
                Assert.Equal(1, modify.Body[32]); // Raise
                Assert.Equal(0, modify.Body[33]); // deprecated brush index: the last 1/2/4 size below 2 m
                Assert.Equal(1.5f, BinaryPrimitives.ReadSingleLittleEndian(modify.Body.AsSpan(34)));
                Assert.Equal(25f, BinaryPrimitives.ReadSingleLittleEndian(modify.Body.AsSpan(38)));
                Assert.Equal(1, modify.Body[42]); // one ParcelData row
                Assert.Equal(-1, BinaryPrimitives.ReadInt32LittleEndian(modify.Body.AsSpan(43)));
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(modify.Body.AsSpan(47)));
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(modify.Body.AsSpan(51)));
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(modify.Body.AsSpan(55)));
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(modify.Body.AsSpan(59)));
                Assert.Equal(1, modify.Body[63]); // one ModifyBlockExtended row
                Assert.Equal(2f, BinaryPrimitives.ReadSingleLittleEndian(modify.Body.AsSpan(64)));

                // Selection mode: the selection rectangle and the selected parcel id.
                var smoothing = client.Parcels.ModifyLandAsync(ParcelTerrainAction.Smooth, 4f, 1f, 20f,
                    100, 100, 108, 108, parcelLocalId: 1234, cancellationToken: token);
                var selectionProbe = await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(selectionProbe.Body.AsSpan(36)));
                Assert.Equal(108f, BinaryPrimitives.ReadSingleLittleEndian(selectionProbe.Body.AsSpan(44)));
                grid.Simulator.Send(MessageId.ParcelProperties, 211,
                    ParcelPropertiesBody(-10000, requestResult: 0, ownerId: GridFixture.Agent, status: 0,
                        bitmap: new byte[512]));
                await smoothing;
                var selectionModify = await grid.Simulator.ExpectAsync(MessageId.ModifyLand, token);
                Assert.Equal(3, selectionModify.Body[32]); // Smooth
                Assert.Equal(1, selectionModify.Body[33]); // deprecated brush index for 4 m
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(selectionModify.Body.AsSpan(43)));
                Assert.Equal(108f, BinaryPrimitives.ReadSingleLittleEndian(selectionModify.Body.AsSpan(59)));
                Assert.Equal(4f, BinaryPrimitives.ReadSingleLittleEndian(selectionModify.Body.AsSpan(64)));

                // Parcel ownership, GP_LAND_ALLOW_EDIT_LAND or PF_ALLOW_TERRAFORM must allow the brush.
                var denied = client.Parcels.ModifyLandAsync(ParcelTerrainAction.Lower, 1f, 1f, 20f,
                    100, 100, 100, 100, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 212,
                    ParcelPropertiesBody(-10000, requestResult: 0, ownerId: Guid.NewGuid(), parcelFlags: 0,
                        status: 0, bitmap: new byte[512]));
                Assert.Equal("ParcelPermissionRequired",
                    (await Assert.ThrowsAsync<ParcelException>(() => denied)).Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ModifyLand,
                    TimeSpan.FromMilliseconds(200), token));

                var allowedByFlag = client.Parcels.ModifyLandAsync(ParcelTerrainAction.Noise, 1f, 1f, 20f,
                    100, 100, 100, 100, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 213,
                    ParcelPropertiesBody(-10000, requestResult: 0, ownerId: Guid.NewGuid(), parcelFlags: 1u << 4,
                        status: 0, bitmap: new byte[512]));
                await allowedByFlag;
                await grid.Simulator.ExpectAsync(MessageId.ModifyLand, token);

                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Parcels.ModifyLandAsync(ParcelTerrainAction.Level, 0f, 1f, 20f, 100, 100, 100, 100,
                        cancellationToken: token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Parcels.ModifyLandAsync((ParcelTerrainAction)9, 1f, 1f, 20f, 100, 100, 100, 100,
                        cancellationToken: token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Parcels.ModifyLandAsync(ParcelTerrainAction.Level, 1f, 1f, 20f, 108, 100, 100, 100,
                        cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ModifyLandIsBlockedByTheRegionFlagAndUndoLandSendsTheAgentBody()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;

            using (var grid = new NameGrid(GridFixture.Agent, "fixturebot"))
            {
                await using var client = grid.CreateClient(enableDisplayNames: false);
                try
                {
                    // REGION_FLAGS_BLOCK_TERRAFORM stops the brush before any parcel probe.
                    await grid.ConnectAsync(client, token, regionFlags: 1u << 6);
                    await Assert.ThrowsAsync<ParcelException>(() =>
                        client.Parcels.ModifyLandAsync(ParcelTerrainAction.Raise, 1f, 1f, 20f, 100, 100, 100, 100,
                            cancellationToken: token));
                    Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelPropertiesRequest,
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
                    await grid.ConnectAsync(client, token);
                    await client.Parcels.UndoLandAsync(cancellationToken: token);
                    var undo = await grid.Simulator.ExpectAsync(MessageId.UndoLand, token);
                    Assert.Equal(32, undo.Body.Length);
                    Assert.False(undo.Flags.HasFlag(PacketFlags.Reliable));
                    Assert.False(undo.Flags.HasFlag(PacketFlags.ZeroCoded));
                    Assert.Equal(GridFixture.Agent, new Guid(undo.Body.AsSpan(0, 16), bigEndian: true));
                    Assert.Equal(GridFixture.Session, new Guid(undo.Body.AsSpan(16, 16), bigEndian: true));
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }
        }
    }
}
