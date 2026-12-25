using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        // roles_constants.h: GP_LAND_RETURN_NON_GROUP.
        private const ulong GroupPowerLandReturnNonGroup = 1UL << 34;

        [Fact]
        public async Task ParcelReturnSelectAndCleanTimeSendTheViewerBodies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var owner = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);

                // Return owner objects: dummy null TaskID row and the null OwnerID placeholder.
                var returning = client.Parcels.ReturnObjectsAsync(1234, ParcelReturnType.Owner, cancellationToken: token);
                await ReplyParcelAsync(grid, token, 120);
                await returning;
                var returned = await grid.Simulator.ExpectAsync(MessageId.ParcelReturnObjects, token);
                Assert.Equal(74, returned.Body.Length);
                Assert.True(returned.Flags.HasFlag(PacketFlags.Reliable));
                Assert.True(returned.Flags.HasFlag(PacketFlags.ZeroCoded));
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(returned.Body.AsSpan(32)));
                Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(returned.Body.AsSpan(36)));
                Assert.Equal(1, returned.Body[40]);
                Assert.Equal(Guid.Empty, new Guid(returned.Body.AsSpan(41, 16), bigEndian: true));
                Assert.Equal(1, returned.Body[57]);
                Assert.Equal(Guid.Empty, new Guid(returned.Body.AsSpan(58, 16), bigEndian: true));

                // The list form carries the selected owners and the owner-list ReturnType.
                var owners = new[] { Guid.NewGuid(), Guid.NewGuid() };
                var returningList = client.Parcels.ReturnObjectsAsync(1234, ParcelReturnType.List, owners, cancellationToken: token);
                await ReplyParcelAsync(grid, token, 121);
                await returningList;
                var returnedList = await grid.Simulator.ExpectAsync(MessageId.ParcelReturnObjects, token);
                Assert.Equal(90, returnedList.Body.Length);
                Assert.Equal(16u, BinaryPrimitives.ReadUInt32LittleEndian(returnedList.Body.AsSpan(36)));
                Assert.Equal(2, returnedList.Body[57]);
                Assert.Equal(owners[0], new Guid(returnedList.Body.AsSpan(58, 16), bigEndian: true));
                Assert.Equal(owners[1], new Guid(returnedList.Body.AsSpan(74, 16), bigEndian: true));

                // Select other objects: one null ReturnID row.
                var selecting = client.Parcels.SelectObjectsAsync(1234, ParcelReturnType.Other, cancellationToken: token);
                await ReplyParcelAsync(grid, token, 122);
                await selecting;
                var selected = await grid.Simulator.ExpectAsync(MessageId.ParcelSelectObjects, token);
                Assert.Equal(57, selected.Body.Length);
                Assert.True(selected.Flags.HasFlag(PacketFlags.Reliable));
                Assert.True(selected.Flags.HasFlag(PacketFlags.ZeroCoded));
                Assert.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(selected.Body.AsSpan(36)));
                Assert.Equal(1, selected.Body[40]);
                Assert.Equal(Guid.Empty, new Guid(selected.Body.AsSpan(41, 16), bigEndian: true));

                var selectingList = client.Parcels.SelectObjectsAsync(1234, ParcelReturnType.List, [owner], cancellationToken: token);
                await ReplyParcelAsync(grid, token, 123);
                await selectingList;
                var selectedList = await grid.Simulator.ExpectAsync(MessageId.ParcelSelectObjects, token);
                Assert.Equal(57, selectedList.Body.Length);
                Assert.Equal(16u, BinaryPrimitives.ReadUInt32LittleEndian(selectedList.Body.AsSpan(36)));
                Assert.Equal(owner, new Guid(selectedList.Body.AsSpan(41, 16), bigEndian: true));

                // The clean-time commit sends only a value that differs from the parcel's 3600.
                var cleaning = client.Parcels.SetOtherCleanTimeAsync(1234, 120, cancellationToken: token);
                await ReplyParcelAsync(grid, token, 124);
                await cleaning;
                var clean = await grid.Simulator.ExpectAsync(MessageId.ParcelSetOtherCleanTime, token);
                Assert.Equal(40, clean.Body.Length);
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(clean.Body.AsSpan(32)));
                Assert.Equal(120, BinaryPrimitives.ReadInt32LittleEndian(clean.Body.AsSpan(36)));
                Assert.True(clean.Flags.HasFlag(PacketFlags.Reliable));

                var unchanged = client.Parcels.SetOtherCleanTimeAsync(1234, 3600, cancellationToken: token);
                await ReplyParcelAsync(grid, token, 125);
                await unchanged;
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelSetOtherCleanTime, TimeSpan.FromMilliseconds(200), token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void TheObjectsToOutlineAreReadWithTheirResetFlag()
        {
            Assert.True(SimMessages.TryReadForceObjectSelect([1, 2, 7, 0, 0, 0, 1, 1, 0, 0], out var reset, out var ids));
            Assert.True(reset);
            Assert.Equal([7u, 257u], ids);
            Assert.True(SimMessages.TryReadForceObjectSelect([0, 0], out reset, out ids));
            Assert.False(reset);
            Assert.Empty(ids);
            Assert.False(SimMessages.TryReadForceObjectSelect([1, 2, 7, 0, 0, 0], out _, out _));
        }

        [Fact]
        public async Task ParcelObjectActionsUseTheReturnPowersAndValidateLists()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);

                // A parcel owned by another agent is not modifiable.
                var denied = client.Parcels.ReturnObjectsAsync(1234, ParcelReturnType.Owner, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 105, ParcelPropertiesBody(-10000, ownerId: Guid.NewGuid(), status: 0, bitmap: new byte[512]));
                Assert.Equal("ParcelPermissionRequired", (await Assert.ThrowsAsync<ParcelException>(() => denied)).Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelReturnObjects, TimeSpan.FromMilliseconds(200), token));

                // An agent-owned parcel whose status is not OS_LEASED is not modifiable.
                var notLeased = client.Parcels.SelectObjectsAsync(1234, ParcelReturnType.Owner, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 106, ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, status: 1, bitmap: new byte[512]));
                Assert.Equal("ParcelPermissionRequired", (await Assert.ThrowsAsync<ParcelException>(() => notLeased)).Code);

                // A group parcel with only GP_LAND_RETURN_NON_GROUP allows other-object actions and the
                // clean-time control, but not the owner or group-set returns.
                var group = Guid.NewGuid();
                grid.Simulator.Send(MessageId.AgentGroupDataUpdate, 107, GroupPowersBody(group, GroupPowerLandReturnNonGroup));
                await WaitForAsync(() => client.Groups.Memberships.Any(item => item.GroupId == group), token);

                var returningOther = client.Parcels.ReturnObjectsAsync(1234, ParcelReturnType.Other, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 108, ParcelPropertiesBody(-10000, ownerId: group, isGroupOwned: true, status: 0, bitmap: new byte[512]));
                await returningOther;
                var returnedOther = await grid.Simulator.ExpectAsync(MessageId.ParcelReturnObjects, token);
                Assert.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(returnedOther.Body.AsSpan(36)));

                var deniedOwner = client.Parcels.ReturnObjectsAsync(1234, ParcelReturnType.Owner, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 109, ParcelPropertiesBody(-10000, ownerId: group, isGroupOwned: true, status: 0, bitmap: new byte[512]));
                Assert.Equal("ParcelPermissionRequired", (await Assert.ThrowsAsync<ParcelException>(() => deniedOwner)).Code);

                var cleaning = client.Parcels.SetOtherCleanTimeAsync(1234, 90, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 110, ParcelPropertiesBody(-10000, ownerId: group, isGroupOwned: true, status: 0, bitmap: new byte[512]));
                await cleaning;
                await grid.Simulator.ExpectAsync(MessageId.ParcelSetOtherCleanTime, token);

                // List validation happens before the parcel read.
                Assert.Equal("ParcelReturnListRequired",
                    (await Assert.ThrowsAsync<ParcelException>(() => client.Parcels.ReturnObjectsAsync(1234, ParcelReturnType.List, cancellationToken: token))).Code);
                Assert.Equal("ParcelReturnListNotAllowed",
                    (await Assert.ThrowsAsync<ParcelException>(() => client.Parcels.ReturnObjectsAsync(1234, ParcelReturnType.Owner, [Guid.NewGuid()], cancellationToken: token))).Code);
                Assert.Equal("ParcelReturnListNullEntry",
                    (await Assert.ThrowsAsync<ParcelException>(() => client.Parcels.SelectObjectsAsync(1234, ParcelReturnType.List, [Guid.Empty], cancellationToken: token))).Code);
                var tooMany = Enumerable.Range(0, 256).Select(index => new Guid(index + 1, 0, 0, new byte[8])).ToArray();
                Assert.Equal("ParcelReturnListFull",
                    (await Assert.ThrowsAsync<ParcelException>(() => client.Parcels.ReturnObjectsAsync(1234, ParcelReturnType.List, tooMany, cancellationToken: token))).Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelPropertiesRequestByID, TimeSpan.FromMilliseconds(200), token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static async Task ReplyParcelAsync(NameGrid grid, CancellationToken token, uint sequence)
        {
            await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
            grid.Simulator.Send(MessageId.ParcelProperties, sequence, ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, status: 0, bitmap: new byte[512]));
        }
    }
}
