using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    /// <summary>
    /// A simulator the agent teleported out of counts it as present for about 50 s and does not describe cached objects
    /// again to one that returns within that time.
    /// </summary>
    public sealed partial class SessionTests
    {
        private const ulong FarRegionHandle = 0x0000080000000800UL;
        private const ulong AdjacentRegionHandle = 0x0000050000000800UL;

        [Fact]
        public async Task ReturningBeforeTheGoodbyeBringsBackTheRegionWithWhatChanged()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false, objectCache: StoreWithOneObject(GridFixture.RegionHandle));
            var returned = new SimulatorFixture();
            Guid still = Guid.NewGuid(), moved = Guid.NewGuid(), removed = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                using var entered = client.Subscribe<RegionEnteredEvent>();
                await using var enteredReader = entered.ReadAllAsync(token).GetAsyncEnumerator(token);
                using var departures = client.Subscribe<DepartedRegionClosedEvent>();
                await using var departureReader = departures.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 110, ObjectFull(43, still, new Vector3(10), ObjectFlags.None, crc: 1));
                grid.Simulator.Send(MessageId.ObjectUpdate, 111, ObjectFull(44, moved, new Vector3(20), ObjectFlags.None, crc: 2));
                grid.Simulator.Send(MessageId.ObjectUpdate, 112, ObjectFull(45, removed, new Vector3(30), ObjectFlags.None, crc: 3));
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == removed);

                grid.Simulator.Send(MessageId.TeleportFinish, 113, TeleportFinishBody(GridFixture.Seed.AbsoluteUri, FarRegionHandle), PacketFlags.Reliable);
                await EnterPromotedRegionAsync(grid, enteredReader, FarRegionHandle, token);
                Assert.Empty(client.Objects.GetObserved());

                // The old circuit still answers: only the row that differs is asked for.
                grid.Simulator.Send(MessageId.KillObject, 114, KilledObjectBody(45), PacketFlags.None);
                grid.Simulator.Send(MessageId.ObjectUpdateCached, 115, CachedObjects(GridFixture.RegionHandle, (43u, 1u, 0u), (44u, 9u, 0u)), PacketFlags.None);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal((byte)1, request.Body[32]);
                Assert.Equal(44u, BitConverter.ToUInt32(request.Body, 34));
                grid.Simulator.Send(MessageId.ObjectUpdate, 116, ObjectFull(44, moved, new Vector3(25), ObjectFlags.None, crc: 9));
                grid.Simulator.Send(MessageId.ObjectUpdateCached, 117, CachedObjects(GridFixture.RegionHandle, (60u, 1u, 0u)), PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Empty(client.Objects.GetObserved());

                grid.NextSimulators.Enqueue(returned);
                grid.Neighbor.Send(MessageId.TeleportFinish, 120, TeleportFinishBody(GridFixture.Seed.AbsoluteUri, GridFixture.RegionHandle), PacketFlags.Reliable);
                await EnterPromotedRegionAsync(returned, enteredReader, GridFixture.RegionHandle, token);

                var closed = await ExpectEventAsync<DepartedRegionClosedEvent>(departureReader, static _ => true);
                Assert.Equal((GridFixture.RegionHandle, "Returned", 3), (closed.RegionHandle, closed.Code, closed.ObjectsRestored));
                var observed = client.Objects.GetObserved().ToDictionary(item => item.Id, item => item.Position);
                Assert.Equal(2, observed.Count);
                Assert.Equal(new Vector3(10), observed[still]);
                Assert.Equal(new Vector3(25), observed[moved]);
            }
            finally
            {
                returned.ClosePeer();
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ASimulatorThatSaidGoodbyeDescribesItsObjectsItself()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false, objectCache: StoreWithOneObject(GridFixture.RegionHandle));
            var returned = new SimulatorFixture();
            try
            {
                await grid.ConnectAsync(client, token);
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                using var entered = client.Subscribe<RegionEnteredEvent>();
                await using var enteredReader = entered.ReadAllAsync(token).GetAsyncEnumerator(token);
                using var departures = client.Subscribe<DepartedRegionClosedEvent>();
                await using var departureReader = departures.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 110, ObjectFull(43, s_objectId, new Vector3(10), ObjectFlags.None, crc: 1));
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId);
                grid.Simulator.Send(MessageId.TeleportFinish, 113, TeleportFinishBody(GridFixture.Seed.AbsoluteUri, FarRegionHandle), PacketFlags.Reliable);
                await EnterPromotedRegionAsync(grid, enteredReader, FarRegionHandle, token);

                grid.Simulator.Send(MessageId.DisableSimulator, 114, [], PacketFlags.None);
                var closed = await ExpectEventAsync<DepartedRegionClosedEvent>(departureReader, static _ => true);
                Assert.Equal((GridFixture.RegionHandle, "DisableSimulator", 0), (closed.RegionHandle, closed.Code, closed.ObjectsRestored));

                grid.NextSimulators.Enqueue(returned);
                grid.Neighbor.Send(MessageId.TeleportFinish, 120, TeleportFinishBody(GridFixture.Seed.AbsoluteUri, GridFixture.RegionHandle), PacketFlags.Reliable);
                await EnterPromotedRegionAsync(returned, enteredReader, GridFixture.RegionHandle, token);
                Assert.Empty(client.Objects.GetObserved());
            }
            finally
            {
                returned.ClosePeer();
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ANeighbourSetAsideByATeleportComesBackOnTheSameCircuit()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false, objectCache: StoreWithOneObject(AdjacentRegionHandle));
            SimulatorFixture far = new(), returned = new();
            try
            {
                await grid.ConnectAsync(client, token);
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                using var entered = client.Subscribe<RegionEnteredEvent>();
                await using var enteredReader = entered.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.EnableSimulator, 140, EnableSimulatorBody(AdjacentRegionHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 141, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.ObjectUpdate, 142, ObjectFull(9, s_objectId, new Vector3(20), ObjectFlags.None, regionHandle: AdjacentRegionHandle), PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId);

                grid.NextSimulators.Enqueue(far);
                grid.Simulator.Send(MessageId.TeleportFinish, 143, TeleportFinishBody(GridFixture.Seed.AbsoluteUri, FarRegionHandle), PacketFlags.Reliable);
                await EnterPromotedRegionAsync(far, enteredReader, FarRegionHandle, token);
                Assert.Empty(client.Objects.GetObserved());
                Assert.Empty(client.Regions.Neighbors);

                grid.NextSimulators.Enqueue(returned);
                far.Send(MessageId.TeleportFinish, 120, TeleportFinishBody(GridFixture.Seed.AbsoluteUri, GridFixture.RegionHandle), PacketFlags.Reliable);
                await EnterPromotedRegionAsync(returned, enteredReader, GridFixture.RegionHandle, token);
                Assert.Equal(AdjacentRegionHandle, Assert.Single(client.Objects.GetObserved()).RegionHandle);

                // The circuit is in use again, not merely remembered.
                grid.Neighbor.Send(MessageId.ImprovedTerseObjectUpdate, 144, ObjectTerse(9, new Vector3(30), Quaternion.Identity, regionHandle: AdjacentRegionHandle), PacketFlags.None);
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Position == new Vector3(30));
            }
            finally
            {
                returned.ClosePeer();
                far.ClosePeer();
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ARegionLeftWithoutNeighboursComesBackWithItsObjectsWhenTheyAreWantedAgain()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false, maximumNeighborRegions: 0, objectCache: StoreWithOneObject(GridFixture.RegionHandle));
            var asNeighbor = new SimulatorFixture();
            try
            {
                await grid.ConnectAsync(client, token);
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                using var entered = client.Subscribe<RegionEnteredEvent>();
                await using var enteredReader = entered.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 110, ObjectFull(43, s_objectId, new Vector3(10), ObjectFlags.None, crc: 1));
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId);

                // Text only on the phone, and a teleport to the region next door
                grid.Simulator.Send(MessageId.TeleportFinish, 113, TeleportFinishBody(GridFixture.Seed.AbsoluteUri, AdjacentRegionHandle), PacketFlags.Reliable);
                await EnterPromotedRegionAsync(grid.Neighbor, enteredReader, AdjacentRegionHandle, token);
                Assert.Empty(client.Objects.GetObserved());

                // The 3D world is opened. The simulator left counts the agent as present and does not describe the object again.
                grid.NextSimulators.Enqueue(asNeighbor);
                client.MaximumNeighborRegions = 8;
                var useCircuit = await asNeighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                Assert.Equal(GridFixture.RegionHandle, Assert.Single(client.Objects.GetObserved()).RegionHandle);

                // The new circuit counts from the start
                asNeighbor.Ack(1, useCircuit.Sequence);
                asNeighbor.Send(MessageId.ImprovedTerseObjectUpdate, 2, ObjectTerse(43, new Vector3(30), Quaternion.Identity), PacketFlags.None);
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Position == new Vector3(30));
            }
            finally
            {
                asNeighbor.ClosePeer();
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        /// <summary>One stored row is what makes the client offer its cache in the handshake.</summary>
        private static MemoryObjectCacheStore StoreWithOneObject(ulong regionHandle)
        {
            var store = new MemoryObjectCacheStore();
            store.Store(regionHandle, 77, crc: 9001, new WorldObjectSnapshot(Guid.NewGuid(), regionHandle, 77, 0, Vector3.Zero,
                Quaternion.Identity, Vector3.One, ObjectFlags.None, null));
            return store;
        }
    }
}
