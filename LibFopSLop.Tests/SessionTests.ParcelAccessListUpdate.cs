using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ParcelAccessListUpdateChunksWithOneTransactionAndViewerHeaders()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var entries = Enumerable.Range(0, 49).Select(index => AccessEntry(index)).ToArray();
            try
            {
                await grid.ConnectAsync(client, token);
                var updating = client.Parcels.UpdateAccessListAsync(1234, ParcelAccessListKind.Access, entries,
                    cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                Assert.Equal(-10000, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(32)));
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(36)));
                grid.Simulator.Send(MessageId.ParcelProperties, 105,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, allowAccess: 1, status: 0,
                        bitmap: new byte[64 * 64 / 8]));
                await updating;

                var first = await grid.Simulator.ExpectAsync(MessageId.ParcelAccessListUpdate, token);
                var second = await grid.Simulator.ExpectAsync(MessageId.ParcelAccessListUpdate, token);
                var transaction = new Guid(first.Body.AsSpan(40, 16), bigEndian: true);
                AssertAccessListHeader(first, 1, 1234, transaction, sequence: 1, sections: 2, rows: 48);
                AssertAccessListHeader(second, 1, 1234, transaction, sequence: 2, sections: 2, rows: 1);
                AssertAccessListRow(first, 0, entries[0]);
                AssertAccessListRow(first, 47, entries[47]);
                AssertAccessListRow(second, 0, entries[48]);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelAccessListUpdateGatesAndEmptyPlaceholderMatchTheViewer()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var entry = AccessEntry(0);
            try
            {
                await grid.ConnectAsync(client, token);

                // An empty section still sends one packet with the null placeholder row and Sections=0.
                var clearing = client.Parcels.UpdateAccessListAsync(1234, ParcelAccessListKind.Access, [],
                    cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 105,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, allowAccess: 1, status: 0,
                        bitmap: new byte[64 * 64 / 8]));
                await clearing;
                var placeholder = await grid.Simulator.ExpectAsync(MessageId.ParcelAccessListUpdate, token);
                AssertAccessListHeader(placeholder, 1, 1234,
                    new Guid(placeholder.Body.AsSpan(40, 16), bigEndian: true), sequence: 1, sections: 0, rows: 1);
                Assert.True(placeholder.Body.AsSpan(65, 24).SequenceEqual(new byte[24]));

                // The estate can disable the access list even for an otherwise modifiable parcel.
                var deniedOverride = client.Parcels.UpdateAccessListAsync(1234, ParcelAccessListKind.Access, [entry],
                    cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 106,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, allowAccess: 0, status: 0,
                        bitmap: new byte[64 * 64 / 8]));
                Assert.Equal("ParcelAccessListOverrideDisabled",
                    (await Assert.ThrowsAsync<ParcelException>(() => deniedOverride)).Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelAccessListUpdate,
                    TimeSpan.FromMilliseconds(200), token));

                // The owner cannot appear in an access or ban list (LLParcel::addToAccessList).
                var ownerEntry = new ParcelAccessEntry(GridFixture.Agent, 0, 0);
                var deniedOwner = client.Parcels.UpdateAccessListAsync(1234, ParcelAccessListKind.Access, [ownerEntry],
                    cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 107,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, allowAccess: 1, status: 0,
                        bitmap: new byte[64 * 64 / 8]));
                Assert.Equal("ParcelAccessListOwnerDisallowed",
                    (await Assert.ThrowsAsync<ParcelException>(() => deniedOwner)).Code);

                // Validation happens before the parcel read: no request is queued for these calls.
                Assert.Equal("ParcelAccessListDuplicateEntry",
                    (await Assert.ThrowsAsync<ParcelException>(() => client.Parcels.UpdateAccessListAsync(1234,
                        ParcelAccessListKind.Access, [entry, entry], cancellationToken: token))).Code);
                Assert.Equal("ParcelAccessListNullEntry",
                    (await Assert.ThrowsAsync<ParcelException>(() => client.Parcels.UpdateAccessListAsync(1234,
                        ParcelAccessListKind.Access, [new ParcelAccessEntry(Guid.Empty, 0, 0)],
                        cancellationToken: token))).Code);
                var tooMany = Enumerable.Range(0, 301).Select(index => AccessEntry(index)).ToArray();
                Assert.Equal("ParcelAccessListFull",
                    (await Assert.ThrowsAsync<ParcelException>(() => client.Parcels.UpdateAccessListAsync(1234,
                        ParcelAccessListKind.Access, tooMany, cancellationToken: token))).Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelPropertiesRequestByID,
                    TimeSpan.FromMilliseconds(200), token));

                // A group parcel needs GP_LAND_MANAGE_BANNED; the ban section uses AL_BAN (2).
                var group = Guid.NewGuid();
                grid.Simulator.Send(MessageId.AgentGroupDataUpdate, 108, GroupPowersBody(group, GroupPowerLandManageBanned));
                await WaitForAsync(() => client.Groups.Memberships.Any(item => item.GroupId == group), token);
                var banning = client.Parcels.UpdateAccessListAsync(1234, ParcelAccessListKind.Ban, [entry],
                    cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 109,
                    ParcelPropertiesBody(-10000, ownerId: group, isGroupOwned: true, status: 0,
                        bitmap: new byte[64 * 64 / 8]));
                await banning;
                var ban = await grid.Simulator.ExpectAsync(MessageId.ParcelAccessListUpdate, token);
                AssertAccessListHeader(ban, 2, 1234,
                    new Guid(ban.Body.AsSpan(40, 16), bigEndian: true), sequence: 1, sections: 1, rows: 1);
                AssertAccessListRow(ban, 0, entry);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static ParcelAccessEntry AccessEntry(int index)
        {
            return new ParcelAccessEntry(new Guid(index + 1, 0, 0, new byte[8]), index, (uint)(index + 1));
        }

        private static void AssertAccessListHeader(Packet packet, uint flags, int localId, Guid transaction,
            int sequence, int sections, int rows)
        {
            Assert.Equal(65 + rows * 24, packet.Body.Length);
            Assert.True(packet.Flags.HasFlag(PacketFlags.Reliable));
            Assert.True(packet.Flags.HasFlag(PacketFlags.ZeroCoded));
            Assert.Equal(flags, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(32)));
            Assert.Equal(localId, BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(36)));
            Assert.Equal(transaction, new Guid(packet.Body.AsSpan(40, 16), bigEndian: true));
            Assert.Equal(sequence, BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(56)));
            Assert.Equal(sections, BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(60)));
            Assert.Equal(rows, packet.Body[64]);
        }

        private static void AssertAccessListRow(Packet packet, int row, ParcelAccessEntry entry)
        {
            var offset = 65 + row * 24;
            Assert.Equal(entry.Id, new Guid(packet.Body.AsSpan(offset, 16), bigEndian: true));
            Assert.Equal(entry.Time, BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(offset + 16)));
            Assert.Equal(entry.Flags, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(offset + 20)));
        }
    }
}
