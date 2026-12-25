using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task DeRezSendsTheViewerBlockWithSharedTransactionAndDestination()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            using var requested = client.Subscribe<ObjectDeRezRequestedEvent>();
            await using var changeReader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var requestedReader = requested.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 120, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                await ExpectEventAsync<ObjectChangedEvent>(changeReader, item => item.Object.Id == s_objectId);
                var destinationId = Guid.Parse("abcdabcd-1111-2222-3333-444444444444");
                var deleting = client.Objects.DeRezAsync([s_objectId], ObjectDeRezDestination.Trash, destinationId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 121, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.ObjectDeselect, token);
                var packet = await grid.Simulator.ExpectAsync(MessageId.DeRezObject, token);
                Assert.Equal(88, packet.Body.Length);
                Assert.Equal(Guid.Empty, new Guid(packet.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal((byte)ObjectDeRezDestination.Trash, packet.Body[48]);
                Assert.Equal(destinationId, new Guid(packet.Body.AsSpan(49, 16), bigEndian: true));
                var transaction = new Guid(packet.Body.AsSpan(65, 16), bigEndian: true);
                Assert.NotEqual(Guid.Empty, transaction);
                Assert.Equal((byte)1, packet.Body[81]);
                Assert.Equal((byte)0, packet.Body[82]);
                Assert.Equal((byte)1, packet.Body[83]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(84)));
                var requestedEvent = await ExpectEventAsync<ObjectDeRezRequestedEvent>(requestedReader, _ => true);
                Assert.Equal(transaction, requestedEvent.TransactionId);
                Assert.Equal(ObjectDeRezDestination.Trash, requestedEvent.Destination);
                Assert.Equal([s_objectId], requestedEvent.ObjectIds);
                await deleting;
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DeleteDerezzesTheRootToTrashLikeTheViewerDeleteKey()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var root = Guid.Parse("dddd0000-0000-0000-0000-000000000001");
            var trash = Guid.Parse("dddd0000-0000-0000-0000-0000000000ff");
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode, GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                Inventory = new LoginInventory(root, [new LoginInventoryFolder(trash, root, "Trash", 14, 1)]),
            };
            await using var client = grid.CreateClient(enableDisplayNames: false, login: login);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            using var requested = client.Subscribe<ObjectDeRezRequestedEvent>();
            await using var changeReader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var requestedReader = requested.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 120, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                await ExpectEventAsync<ObjectChangedEvent>(changeReader, item => item.Object.Id == s_objectId);
                var deleting = client.Objects.DeleteAsync(s_objectId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 121, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.ObjectDeselect, token);
                var packet = await grid.Simulator.ExpectAsync(MessageId.DeRezObject, token);
                Assert.Equal(88, packet.Body.Length);
                Assert.Equal(Guid.Empty, new Guid(packet.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal((byte)ObjectDeRezDestination.Trash, packet.Body[48]);
                Assert.Equal(trash, new Guid(packet.Body.AsSpan(49, 16), bigEndian: true));
                var transaction = new Guid(packet.Body.AsSpan(65, 16), bigEndian: true);
                Assert.NotEqual(Guid.Empty, transaction);
                // packDeRezHeader writes PacketCount=1 and PacketNumber=1 (llselectmgr.cpp:5582-5584).
                Assert.Equal((byte)1, packet.Body[81]);
                Assert.Equal((byte)1, packet.Body[82]);
                Assert.Equal((byte)1, packet.Body[83]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(84)));
                var requestedEvent = await ExpectEventAsync<ObjectDeRezRequestedEvent>(requestedReader, _ => true);
                Assert.Equal((transaction, ObjectDeRezDestination.Trash), (requestedEvent.TransactionId, requestedEvent.Destination));
                Assert.Equal([s_objectId], requestedEvent.ObjectIds);

                grid.Simulator.Send(MessageId.KillObject, 122, [1, 43, 0, 0, 0], PacketFlags.None);
                await deleting;
                Assert.Empty(client.Objects.GetObserved());
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DeRezRejectsChildObjectsAndObjectsInDifferentRegions()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var root = Guid.Parse("bbbb1111-2222-3333-4444-555555555555");
                var child = Guid.Parse("bbbb6666-7777-8888-9999-aaaaaaaaaaaa");
                var neighbor = Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
                grid.Simulator.Send(MessageId.ObjectUpdate, 120, ObjectFull(10, root, new Vector3(10, 10, 10), ObjectFlags.None));
                grid.Simulator.Send(MessageId.ObjectUpdate, 121, ObjectFull(11, child, new Vector3(10, 10, 10), ObjectFlags.None, parentLocalId: 10));
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == child);
                var childError = await Assert.ThrowsAsync<ObjectException>(() =>
                    client.Objects.DeRezAsync([child], ObjectDeRezDestination.Trash, cancellationToken: token));
                Assert.Equal("ObjectDeRezRequiresRoots", childError.Code);

                grid.Simulator.Send(MessageId.EnableSimulator, 122, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.ObjectUpdate, 123, ObjectFull(12, neighbor, new Vector3(10, 10, 10), ObjectFlags.None, regionHandle: NeighborHandle), PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == neighbor);
                var crossError = await Assert.ThrowsAsync<ObjectException>(() =>
                    client.Objects.DeRezAsync([root, neighbor], ObjectDeRezDestination.Trash, cancellationToken: token));
                Assert.Equal("ObjectDeRezCrossRegion", crossError.Code);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DeRezReturnToOwnerAllowsAnotherResidentsNonAttachmentObject()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 120, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId);

                var returning = client.Objects.DeRezAsync([s_objectId], ObjectDeRezDestination.ReturnToOwner, cancellationToken: token);
                var packet = await grid.Simulator.ExpectAsync(MessageId.DeRezObject, token);
                Assert.Equal((byte)ObjectDeRezDestination.ReturnToOwner, packet.Body[48]);
                // Return-to-owner needs no property read and no ownership check in the viewer.
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ObjectSelect, TimeSpan.FromMilliseconds(250), token));
                await returning;
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, false)]
        [InlineData(true, true)]
        [InlineData(false, true)]
        public async Task DeRezTrashAllowsGroupOwnedObjectsOnlyWithObjectManipulatePower(bool hasPower, bool viaDelete)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var root = Guid.Parse("dddd0000-0000-0000-0000-000000000001");
            var trash = Guid.Parse("dddd0000-0000-0000-0000-0000000000ff");
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode, GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                Inventory = new LoginInventory(root, [new LoginInventoryFolder(trash, root, "Trash", 14, 1)]),
            };
            await using var client = grid.CreateClient(enableDisplayNames: false, login: login);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var group = Guid.Parse("eeee0000-0000-0000-0000-000000000002");
            try
            {
                await grid.ConnectAsync(client, token);
                using (var stream = new MemoryStream())
                using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
                    writer.Write((byte)1);
                    writer.Write(group.ToByteArray(bigEndian: true));
                    writer.Write(hasPower == true ? 1UL << 38 : 0UL);
                    writer.Write((byte)0);
                    writer.Write(Guid.Empty.ToByteArray(bigEndian: true));
                    writer.Write(0);
                    writer.Write((byte)0);
                    grid.Simulator.Send(MessageId.AgentGroupDataUpdate, 121, stream.ToArray());
                }

                grid.Simulator.Send(MessageId.ObjectUpdate, 122, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId);
                Task deleting = viaDelete
                    ? client.Objects.DeleteAsync(s_objectId, token)
                    : client.Objects.DeRezAsync([s_objectId], ObjectDeRezDestination.Trash, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 123, ObjectPropertiesBody(s_objectId, Guid.Empty, "Group object", group: group, ownerMask: 0));
                if (hasPower == true)
                {
                    var packet = await grid.Simulator.ExpectAsync(MessageId.DeRezObject, token);
                    Assert.Equal((byte)ObjectDeRezDestination.Trash, packet.Body[48]);
                    if (viaDelete)
                    {
                        grid.Simulator.Send(MessageId.KillObject, 124, [1, 43, 0, 0, 0], PacketFlags.None);
                    }

                    await deleting;
                }
                else
                {
                    Assert.Equal("ObjectNotOwned", (await Assert.ThrowsAsync<ObjectException>(() => deleting)).Code);
                }
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void DeRezBuilderPacksPacketCountsIdsAndDestinations()
        {
            var first = Guid.Parse("11111111-1111-1111-1111-111111111111");
            var second = Guid.Parse("22222222-2222-2222-2222-222222222222");
            var destination = Guid.Parse("33333333-3333-3333-3333-333333333333");
            var transaction = Guid.Parse("44444444-4444-4444-4444-444444444444");
            var body = SimMessages.DeRezObject(GridFixture.Agent, GridFixture.Session, Guid.Empty, 2, destination, transaction, 2, 1, [45u, 46u, 47u]);
            Assert.Equal(32 + 48 + 3 + 1 + 12, body.Length);
            Assert.Equal(GridFixture.Agent, new Guid(body.AsSpan(0, 16), bigEndian: true));
            Assert.Equal((byte)2, body[48]);
            Assert.Equal(destination, new Guid(body.AsSpan(49, 16), bigEndian: true));
            Assert.Equal(transaction, new Guid(body.AsSpan(65, 16), bigEndian: true));
            Assert.Equal((byte)2, body[81]);
            Assert.Equal((byte)1, body[82]);
            Assert.Equal((byte)3, body[83]);
            Assert.Equal(45u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(84)));
            Assert.Equal(47u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(92)));
        }
    }
}
