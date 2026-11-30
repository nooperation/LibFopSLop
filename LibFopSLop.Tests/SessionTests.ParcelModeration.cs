using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        // roles_constants.h: GP_LAND_MANAGE_BANNED and GP_LAND_ADMIN.
        private const ulong GroupPowerLandManageBanned = 1UL << 30;
        private const ulong GroupPowerLandAdmin = 1UL << 32;

        [Fact]
        public async Task FreezeAndEjectFollowTheViewerParcelGatesAndBodies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var target = Guid.NewGuid();
            var position = new Vector3(120, 130, 25);
            try
            {
                await grid.ConnectAsync(client, token);
                using var avatars = client.Subscribe<AvatarChangedEvent>();
                await using var avatarReader = avatars.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(47, target, position, ObjectFlags.None, pcode: 47));
                var avatar = await ExpectEventAsync<AvatarChangedEvent>(avatarReader, item => item.Entity.Id == target);
                Assert.Equal(position, avatar.Entity.Position);

                // The overlay cell is owned by this agent, so the menu gate grants control without a parcel read.
                var chunk = new byte[1024];
                var cell = 32 * 64 + 30 - 2 * 1024;
                chunk[cell] = (byte)ParcelOwnershipCell.Self;
                grid.Simulator.Send(MessageId.ParcelOverlay, 105, ParcelOverlayBody(2, chunk), PacketFlags.None);
                await WaitForAsync(() => client.Parcels.CurrentOverlay?.IsOwnedSelf(position) == true, token);

                await client.Parcels.FreezeAvatarAsync(target, cancellationToken: token);
                var freeze = await grid.Simulator.ExpectAsync(MessageId.FreezeUser, token);
                Assert.Equal(52, freeze.Body.Length);
                Assert.True(freeze.Flags.HasFlag(PacketFlags.Reliable));
                Assert.False(freeze.Flags.HasFlag(PacketFlags.ZeroCoded));
                Assert.Equal(GridFixture.Agent, new Guid(freeze.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(freeze.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(target, new Guid(freeze.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(freeze.Body.AsSpan(48)));

                await client.Parcels.FreezeAvatarAsync(target, unfreeze: true, cancellationToken: token);
                var unfreeze = await grid.Simulator.ExpectAsync(MessageId.FreezeUser, token);
                Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(unfreeze.Body.AsSpan(48)));

                await client.Parcels.EjectAvatarAsync(target, cancellationToken: token);
                var eject = await grid.Simulator.ExpectAsync(MessageId.EjectUser, token);
                Assert.Equal(52, eject.Body.Length);
                Assert.True(eject.Flags.HasFlag(PacketFlags.Reliable));
                Assert.False(eject.Flags.HasFlag(PacketFlags.ZeroCoded));
                Assert.Equal(target, new Guid(eject.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(eject.Body.AsSpan(48)));

                // A cell owned by someone else needs the parcel reply, where this agent is the direct owner.
                chunk[cell] = (byte)ParcelOwnershipCell.Owned;
                grid.Simulator.Send(MessageId.ParcelOverlay, 106, ParcelOverlayBody(2, chunk), PacketFlags.None);
                await WaitForAsync(() => client.Parcels.CurrentOverlay?.IsOwnedSelf(position) == false, token);
                var freezingOwner = client.Parcels.FreezeAvatarAsync(target, cancellationToken: token);
                var parcelRequest = await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                Assert.Equal(-10000, BinaryPrimitives.ReadInt32LittleEndian(parcelRequest.Body.AsSpan(32)));
                Assert.Equal(120f, BinaryPrimitives.ReadSingleLittleEndian(parcelRequest.Body.AsSpan(36)));
                Assert.Equal(128f, BinaryPrimitives.ReadSingleLittleEndian(parcelRequest.Body.AsSpan(40)));
                grid.Simulator.Send(MessageId.ParcelProperties, 107,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, bitmap: new byte[512]));
                await freezingOwner;
                await grid.Simulator.ExpectAsync(MessageId.FreezeUser, token);

                // A group parcel needs GP_LAND_ADMIN from the cached membership; ban additionally needs
                // GP_LAND_MANAGE_BANNED, and the refusal happens before any EjectUser is queued.
                var group = Guid.NewGuid();
                grid.Simulator.Send(MessageId.AgentGroupDataUpdate, 108, GroupPowersBody(group, GroupPowerLandAdmin));
                await WaitForAsync(() => client.Groups.Memberships.Any(item => item.GroupId == group), token);

                var freezingGroup = client.Parcels.FreezeAvatarAsync(target, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 109,
                    ParcelPropertiesBody(-10000, ownerId: group, isGroupOwned: true, groupId: group,
                        bitmap: new byte[512]));
                await freezingGroup;
                await grid.Simulator.ExpectAsync(MessageId.FreezeUser, token);

                var banning = client.Parcels.EjectAvatarAsync(target, ban: true, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 110,
                    ParcelPropertiesBody(-10000, ownerId: group, isGroupOwned: true, groupId: group,
                        bitmap: new byte[512]));
                var denied = await Assert.ThrowsAsync<ParcelException>(() => banning);
                Assert.Equal("ParcelPermissionRequired", denied.Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.EjectUser, TimeSpan.FromMilliseconds(200), token));

                grid.Simulator.Send(MessageId.AgentGroupDataUpdate, 111,
                    GroupPowersBody(group, GroupPowerLandAdmin | GroupPowerLandManageBanned));
                await WaitForAsync(() => client.Groups.Memberships.Any(item =>
                    item.GroupId == group && (item.GroupPowers & GroupPowerLandManageBanned) != 0), token);
                var banningAllowed = client.Parcels.EjectAvatarAsync(target, ban: true, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 112,
                    ParcelPropertiesBody(-10000, ownerId: group, isGroupOwned: true, groupId: group,
                        bitmap: new byte[512]));
                await banningAllowed;
                var ejectBan = await grid.Simulator.ExpectAsync(MessageId.EjectUser, token);
                Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(ejectBan.Body.AsSpan(48)));

                // Public land and unknown targets are refused before a send.
                var publicFreeze = client.Parcels.FreezeAvatarAsync(target, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 113,
                    ParcelPropertiesBody(-10000, ownerId: Guid.Empty, bitmap: new byte[512]));
                Assert.Equal("ParcelPermissionRequired", (await Assert.ThrowsAsync<ParcelException>(() => publicFreeze)).Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.FreezeUser, TimeSpan.FromMilliseconds(200), token));

                Assert.Equal("ParcelModerationTargetNotObserved",
                    (await Assert.ThrowsAsync<ParcelException>(() => client.Parcels.FreezeAvatarAsync(Guid.NewGuid(), cancellationToken: token))).Code);
                Assert.Equal("ParcelModerationSelf",
                    (await Assert.ThrowsAsync<ParcelException>(() => client.Parcels.FreezeAvatarAsync(GridFixture.Agent, cancellationToken: token))).Code);
                var prim = Guid.NewGuid();
                grid.Simulator.Send(MessageId.ObjectUpdate, 114, ObjectFull(43, prim, position, ObjectFlags.None));
                await WaitForAsync(() => client.Objects.GetObserved().Any(item => item.Id == prim), token);
                Assert.Equal("ParcelModerationTargetNotObserved",
                    (await Assert.ThrowsAsync<ParcelException>(() => client.Parcels.EjectAvatarAsync(prim, cancellationToken: token))).Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task FreezeForANeighbourAvatarUsesTheNeighbourCircuit()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var target = Guid.NewGuid();
            var position = new Vector3(40, 52, 25);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 120, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 121, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                var chunk = new byte[1024];
                var cell = 13 * 64 + 10;
                chunk[cell] = (byte)ParcelOwnershipCell.Self;
                grid.Neighbor.Send(MessageId.ParcelOverlay, 122, ParcelOverlayBody(0, chunk), PacketFlags.None);
                await WaitForAsync(() => client.Parcels.GetOverlay(NeighborHandle)?.IsOwnedSelf(position) == true, token);

                using var avatars = client.Subscribe<AvatarChangedEvent>();
                await using var avatarReader = avatars.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Neighbor.Send(MessageId.ObjectUpdate, 123,
                    ObjectFull(47, target, position, ObjectFlags.None, regionHandle: NeighborHandle, pcode: 47), PacketFlags.None);
                var avatar = await ExpectEventAsync<AvatarChangedEvent>(avatarReader, item =>
                    item.Entity.Id == target && item.Entity.RegionHandle == NeighborHandle);
                Assert.Equal(position, avatar.Entity.Position);

                await client.Parcels.FreezeAvatarAsync(target, cancellationToken: token);
                var freeze = await grid.Neighbor.ExpectAsync(MessageId.FreezeUser, token);
                Assert.Equal(target, new Guid(freeze.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.FreezeUser, TimeSpan.FromMilliseconds(200), token));
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] GroupPowersBody(Guid groupId, ulong powers)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write((byte)1);
            writer.Write(groupId.ToByteArray(bigEndian: true));
            writer.Write(powers);
            writer.Write((byte)1);
            writer.Write(Guid.Empty.ToByteArray(bigEndian: true));
            writer.Write(0);
            var name = Encoding.UTF8.GetBytes("Fixture Group");
            writer.Write((byte)(name.Length + 1));
            writer.Write(name);
            writer.Write((byte)0);
            return stream.ToArray();
        }
    }
}
