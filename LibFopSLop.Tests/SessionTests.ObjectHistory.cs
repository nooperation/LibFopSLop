using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task UndoAndRedoGroupRootsByRegionAndEditLinkedPartsSendsChildrenFirst()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            using var requested = client.Subscribe<ObjectHistoryRequestedEvent>();
            await using var changeReader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var requestedReader = requested.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var root = Guid.Parse("11110000-0000-0000-0000-000000000001");
                var child = Guid.Parse("11110000-0000-0000-0000-000000000002");
                var otherRoot = Guid.Parse("11110000-0000-0000-0000-000000000003");
                grid.Simulator.Send(MessageId.ObjectUpdate, 120,
                    ObjectFull(10, root, new Vector3(10, 10, 10), ObjectFlags.None));
                grid.Simulator.Send(MessageId.ObjectUpdate, 121,
                    ObjectFull(11, child, new Vector3(10, 10, 10), ObjectFlags.None, parentLocalId: 10));
                grid.Simulator.Send(MessageId.ObjectUpdate, 122,
                    ObjectFull(12, otherRoot, new Vector3(20, 20, 20), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(changeReader, item => item.Object.Id == otherRoot);

                await client.Objects.UndoAsync([root, child, otherRoot], editLinkedParts: false, cancellationToken: token);
                var undo = await grid.Simulator.ExpectAsync(MessageId.Undo, token);
                Assert.Equal(81, undo.Body.Length);
                Assert.Equal(Guid.Empty, new Guid(undo.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal((byte)2, undo.Body[48]);
                Assert.Equal(root, new Guid(undo.Body.AsSpan(49, 16), bigEndian: true));
                Assert.Equal(otherRoot, new Guid(undo.Body.AsSpan(65, 16), bigEndian: true));
                var undoEvent = await ExpectEventAsync<ObjectHistoryRequestedEvent>(requestedReader, _ => true);
                Assert.False(undoEvent.Redo);
                Assert.Equal(new[] { root, child, otherRoot }, undoEvent.ObjectIds);

                await client.Objects.UndoAsync([root, child, otherRoot], editLinkedParts: true, cancellationToken: token);
                var childrenFirst = await grid.Simulator.ExpectAsync(MessageId.Undo, token);
                Assert.Equal((byte)3, childrenFirst.Body[48]);
                Assert.Equal(child, new Guid(childrenFirst.Body.AsSpan(49, 16), bigEndian: true));
                Assert.Equal(root, new Guid(childrenFirst.Body.AsSpan(65, 16), bigEndian: true));
                Assert.Equal(otherRoot, new Guid(childrenFirst.Body.AsSpan(81, 16), bigEndian: true));

                await client.Objects.RedoAsync([otherRoot], cancellationToken: token);
                var redo = await grid.Simulator.ExpectAsync(MessageId.Redo, token);
                Assert.Equal((byte)1, redo.Body[48]);
                Assert.Equal(otherRoot, new Guid(redo.Body.AsSpan(49, 16), bigEndian: true));
                Assert.True((await ExpectEventAsync<ObjectHistoryRequestedEvent>(requestedReader, item => item.Redo)).Redo);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task UndoRoutesEachObjectToItsRegionAndRejectsUnobservedIds()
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
                var active = Guid.Parse("22220000-0000-0000-0000-000000000001");
                var neighbor = Guid.Parse("22220000-0000-0000-0000-000000000002");
                grid.Simulator.Send(MessageId.ObjectUpdate, 120,
                    ObjectFull(10, active, new Vector3(10, 10, 10), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == active);
                grid.Simulator.Send(MessageId.EnableSimulator, 121, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.ObjectUpdate, 122,
                    ObjectFull(10, neighbor, new Vector3(20, 20, 20), ObjectFlags.None, regionHandle: NeighborHandle), PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == neighbor);

                await client.Objects.UndoAsync([active, neighbor], cancellationToken: token);
                var activePacket = await grid.Simulator.ExpectAsync(MessageId.Undo, token);
                Assert.Equal(active, new Guid(activePacket.Body.AsSpan(49, 16), bigEndian: true));
                var neighborPacket = await grid.Neighbor.ExpectAsync(MessageId.Undo, token);
                Assert.Equal(neighbor, new Guid(neighborPacket.Body.AsSpan(49, 16), bigEndian: true));

                var unknown = Guid.Parse("22220000-0000-0000-0000-000000000003");
                var error = await Assert.ThrowsAsync<ObjectException>(() => client.Objects.UndoAsync([unknown], cancellationToken: token));
                Assert.Equal("ObjectNotObserved", error.Code);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }
    }
}
