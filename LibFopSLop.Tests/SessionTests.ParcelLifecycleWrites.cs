using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        // roles_constants.h: GP_LAND_DEED and GP_LAND_RELEASE.
        private const ulong GroupPowerLandDeed = 1UL << 12;
        private const ulong GroupPowerLandRelease = 1UL << 13;

        [Fact]
        public async Task ParcelReleaseSendsTheWholeParcelIdBehindTheReleasePower()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);

                var releasing = client.Parcels.ReleaseParcelAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 130,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, status: 0, bitmap: new byte[512]));
                await releasing;
                var release = await grid.Simulator.ExpectAsync(MessageId.ParcelRelease, token);
                Assert.Equal(36, release.Body.Length);
                Assert.True(release.Flags.HasFlag(PacketFlags.Reliable));
                Assert.False(release.Flags.HasFlag(PacketFlags.ZeroCoded));
                Assert.Equal(GridFixture.Agent, new Guid(release.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(release.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(release.Body.AsSpan(32)));

                // A parcel owned by someone else is refused before the packet.
                var denied = client.Parcels.ReleaseParcelAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 131,
                    ParcelPropertiesBody(-10000, ownerId: Guid.NewGuid(), status: 0, bitmap: new byte[512]));
                Assert.Equal("ParcelPermissionRequired", (await Assert.ThrowsAsync<ParcelException>(() => denied)).Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelRelease,
                    TimeSpan.FromMilliseconds(200), token));

                // A group parcel with GP_LAND_RELEASE is releasable through the group power.
                var group = Guid.NewGuid();
                grid.Simulator.Send(MessageId.AgentGroupDataUpdate, 132, GroupPowersBody(group, GroupPowerLandRelease));
                await WaitForAsync(() => client.Groups.Memberships.Any(item => item.GroupId == group), token);
                var groupRelease = client.Parcels.ReleaseParcelAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 133,
                    ParcelPropertiesBody(-10000, ownerId: group, isGroupOwned: true, status: 0,
                        bitmap: new byte[512]));
                await groupRelease;
                await grid.Simulator.ExpectAsync(MessageId.ParcelRelease, token);

                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Parcels.ReleaseParcelAsync(0, cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelDeedToGroupRequiresTheAllowDeedFlagAndDeedPower()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var group = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.AgentGroupDataUpdate, 140, GroupPowersBody(group, GroupPowerLandDeed));
                await WaitForAsync(() => client.Groups.Memberships.Any(item => item.GroupId == group), token);

                var deeding = client.Parcels.DeedParcelToGroupAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 141,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, isGroupOwned: false, groupId: group,
                        parcelFlags: 1u << 13, status: 0, bitmap: new byte[512]));
                await deeding;
                var deed = await grid.Simulator.ExpectAsync(MessageId.ParcelDeedToGroup, token);
                Assert.Equal(52, deed.Body.Length);
                Assert.True(deed.Flags.HasFlag(PacketFlags.Reliable));
                Assert.False(deed.Flags.HasFlag(PacketFlags.ZeroCoded));
                Assert.Equal(group, new Guid(deed.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(deed.Body.AsSpan(48)));

                // Without PF_ALLOW_DEED_TO_GROUP the Deed button stays disabled.
                var noFlag = client.Parcels.DeedParcelToGroupAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 142,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, isGroupOwned: false, groupId: group,
                        parcelFlags: 0, status: 0, bitmap: new byte[512]));
                Assert.Equal("ParcelPermissionRequired", (await Assert.ThrowsAsync<ParcelException>(() => noFlag)).Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelDeedToGroup,
                    TimeSpan.FromMilliseconds(200), token));

                // Without GP_LAND_DEED in the parcel group the deed is refused.
                var noPower = client.Parcels.DeedParcelToGroupAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 143,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, isGroupOwned: false, groupId: Guid.NewGuid(),
                        parcelFlags: 1u << 13, status: 0, bitmap: new byte[512]));
                Assert.Equal("ParcelPermissionRequired", (await Assert.ThrowsAsync<ParcelException>(() => noPower)).Code);

                // An already group-owned parcel is refused.
                var alreadyGroup = client.Parcels.DeedParcelToGroupAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 144,
                    ParcelPropertiesBody(-10000, ownerId: group, isGroupOwned: true, groupId: group,
                        parcelFlags: 1u << 13, status: 0, bitmap: new byte[512]));
                Assert.Equal("ParcelPermissionRequired", (await Assert.ThrowsAsync<ParcelException>(() => alreadyGroup)).Code);

                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Parcels.DeedParcelToGroupAsync(0, cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
