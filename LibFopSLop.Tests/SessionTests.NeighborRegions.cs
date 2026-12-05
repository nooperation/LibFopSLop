using System.Buffers.Binary;
using System.Net;
using System.Numerics;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private const ulong NeighborHandle = 0x0000040100000800UL;

        [Fact]
        public async Task EnableSimulatorOpensANeighbourCircuitAndHandshakes()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var announced = client.Subscribe<NeighborRegionAnnouncedEvent>();
                using var ready = client.Subscribe<NeighborRegionReadyEvent>();
                await using var announcedReader = announced.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var readyReader = ready.ReadAllAsync(token).GetAsyncEnumerator(token);

                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var announcement = await ExpectEventAsync<NeighborRegionAnnouncedEvent>(announcedReader, item => item.RegionHandle == NeighborHandle);
                Assert.Equal(grid.NeighborEndPoint, announcement.Simulator);

                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                Assert.True((useCircuit.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(GridFixture.CircuitCode, BinaryPrimitives.ReadUInt32LittleEndian(useCircuit.Body));
                Assert.Equal(GridFixture.Session, new Guid(useCircuit.Body.AsSpan(4, 16), bigEndian: true));
                Assert.Equal(GridFixture.Agent, new Guid(useCircuit.Body.AsSpan(20, 16), bigEndian: true));
                grid.Neighbor.Ack(100, useCircuit.Sequence);

                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                var reply = await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                Assert.True((reply.Flags & PacketFlags.Reliable) != 0);
                var readyEvent = await ExpectEventAsync<NeighborRegionReadyEvent>(readyReader, item => item.RegionHandle == NeighborHandle);
                Assert.Equal("Neighbor Isle", readyEvent.RegionName);
                Assert.Equal(0x1000UL, readyEvent.RegionFlags);
                Assert.Equal([NeighborHandle], client.Regions.Neighbors);

                grid.Neighbor.Send(MessageId.StartPingCheck, 102, [7, 0, 0, 0, 0], PacketFlags.None);
                var ping = await grid.Neighbor.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.Equal(7, ping.Body[0]);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ConfirmEnableSimulatorAndDisableSimulatorCloseTheLink()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var confirmed = client.Subscribe<NeighborRegionConfirmedEvent>();
                using var closed = client.Subscribe<NeighborRegionClosedEvent>();
                await using var confirmedReader = confirmed.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var closedReader = closed.ReadAllAsync(token).GetAsyncEnumerator(token);

                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);

                // A confirmation for another agent or session is ignored; the neighbour sends it on its own circuit.
                grid.Simulator.Send(MessageId.EnableSimulator, 107, [1, 2, 3]);
                grid.Neighbor.Send(MessageId.ConfirmEnableSimulator, 106, AgentBody(Guid.NewGuid(), GridFixture.Session), PacketFlags.None);
                grid.Neighbor.Send(MessageId.ConfirmEnableSimulator, 107, AgentBody(GridFixture.Agent, GridFixture.Session), PacketFlags.None);
                var confirmation = await ExpectEventAsync<NeighborRegionConfirmedEvent>(confirmedReader, item => item.RegionHandle == NeighborHandle);
                Assert.Equal(NeighborHandle, confirmation.RegionHandle);

                grid.Neighbor.Send(MessageId.DisableSimulator, 109, [], PacketFlags.None);
                var close = await ExpectEventAsync<NeighborRegionClosedEvent>(closedReader, item => item.RegionHandle == NeighborHandle);
                Assert.Equal("NeighborDisabledBySimulator", close.Code);
                Assert.Empty(client.Regions.Neighbors);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task NeighbourObjectUpdatesAreTrackedAndPayPriceRoutesToThatRegion()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                grid.Neighbor.Send(MessageId.ObjectUpdate, 108, ObjectFull(50, s_objectId, new Vector3(10, 20, 30), ObjectFlags.None, regionHandle: NeighborHandle), PacketFlags.Reliable);
                var update = await ExpectEventAsync<ObjectChangedEvent>(objectReader, item => item.Object.Id == s_objectId);
                Assert.Equal(NeighborHandle, update.Object.RegionHandle);

                var price = client.Objects.GetPayPriceAsync(s_objectId, token);
                var request = await grid.Neighbor.ExpectAsync(MessageId.RequestPayPrice, token);
                Assert.Equal(s_objectId, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                grid.Neighbor.Send(MessageId.PayPriceReply, 109, PayPriceBody(s_objectId, 25, [5, 10]), PacketFlags.Reliable);
                var quoted = await price;
                Assert.Equal(25, quoted.DefaultPayPrice);
                Assert.Equal(new[] { 5, 10 }, quoted.PayButtons);

                grid.Neighbor.Send(MessageId.ObjectUpdateCached, 110, CachedUpdate(NeighborHandle, 77), PacketFlags.Reliable);
                var cacheMiss = await grid.Neighbor.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal(77u, BinaryPrimitives.ReadUInt32LittleEndian(cacheMiss.Body.AsSpan(34)));
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ActiveDisableSimulatorForceDisconnectsTheAgent()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var failures = client.Subscribe<ConnectionFailureEvent>();
            using var logouts = client.Subscribe<LogoutEvent>();
            await using var failureReader = failures.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var logoutReader = logouts.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);

                grid.Simulator.Send(MessageId.DisableSimulator, 110, [], PacketFlags.None);
                var failure = await ExpectEventAsync<ConnectionFailureEvent>(failureReader, item => item.Code == "SimulatorDisabled");
                Assert.Equal("SimulatorDisabled", failure.Code);
                Assert.Single(client.Regions.Neighbors);

                var request = await grid.Simulator.ExpectAsync(MessageId.LogoutRequest, token);
                grid.Simulator.Ack(111, request.Sequence);
                grid.Simulator.Send(MessageId.LogoutReply, 112, LogoutBody());
                var logout = await ExpectEventAsync<LogoutEvent>(logoutReader, _ => true);
                Assert.Equal(LogoutOutcome.PeerConfirmed, logout.Outcome);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DuplicateEnableSimulatorKeepsOneLinkAndNeighbourCloseIsReported()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var closed = client.Subscribe<NeighborRegionClosedEvent>();
                await using var closedReader = closed.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 106, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                grid.Simulator.Send(MessageId.StartPingCheck, 107, [1, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.Single(client.Regions.Neighbors);

                grid.Neighbor.Send(MessageId.CloseCircuit, 101, [], PacketFlags.None);
                var close = await ExpectEventAsync<NeighborRegionClosedEvent>(closedReader, item => item.RegionHandle == NeighborHandle);
                Assert.Equal("NeighborClosedBySimulator", close.Code);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObservedNeighbourObjectsAddressTheirOwnRegion()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.EnableSimulator, 130, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 131, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                var neighborObject = Guid.Parse("12345678-1234-5678-1234-123456789abe");
                grid.Neighbor.Send(MessageId.ObjectUpdate, 132, ObjectFull(9, neighborObject, new Vector3(4, 5, 6), ObjectFlags.None, regionHandle: NeighborHandle), PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == neighborObject);

                var stateRequest = client.Objects.GetStateAsync(neighborObject, token);
                var request = await grid.Neighbor.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal(9u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(34)));
                grid.Neighbor.Send(MessageId.ObjectUpdate, 133, ObjectFull(9, neighborObject, new Vector3(7, 8, 9), ObjectFlags.None, regionHandle: NeighborHandle), PacketFlags.Reliable);
                var state = await stateRequest;
                Assert.Equal(new Vector3(7, 8, 9), state.Position);

                var familyRequest = client.Objects.GetPropertiesFamilyAsync(neighborObject, token);
                var familyAsk = await grid.Neighbor.ExpectAsync(MessageId.RequestObjectPropertiesFamily, token);
                Assert.Equal(neighborObject, new Guid(familyAsk.Body.AsSpan(36, 16), bigEndian: true));
                grid.Neighbor.Send(MessageId.ObjectPropertiesFamily, 134, PropertiesFamilyBody(neighborObject, Guid.NewGuid(), "Neighbour", ""));
                Assert.Equal("Neighbour", (await familyRequest).Name);

                var setting = client.Objects.SetNameAsync(neighborObject, "Renamed", token);
                var select = await grid.Neighbor.ExpectAsync(MessageId.ObjectSelect, token);
                Assert.Equal(9u, BinaryPrimitives.ReadUInt32LittleEndian(select.Body.AsSpan(33)));
                grid.Neighbor.Send(MessageId.ObjectProperties, 135, ObjectPropertiesBody(neighborObject, GridFixture.Agent, "Before"));
                await grid.Neighbor.ExpectAsync(MessageId.ObjectDeselect, token);
                await grid.Neighbor.ExpectAsync(MessageId.ObjectName, token);
                await grid.Neighbor.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Neighbor.Send(MessageId.ObjectProperties, 136, ObjectPropertiesBody(neighborObject, GridFixture.Agent, "Renamed"));
                await grid.Neighbor.ExpectAsync(MessageId.ObjectDeselect, token);
                Assert.Equal("Renamed", (await setting).Name);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EqualLocalIdsInTwoRegionsStayDistinct()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.EnableSimulator, 140, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 141, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                var activeObject = Guid.Parse("12345678-1234-5678-1234-123456789abf");
                var neighborObject = Guid.Parse("12345678-1234-5678-1234-123456789ac0");
                grid.Simulator.Send(MessageId.ObjectUpdate, 142, ObjectFull(9, activeObject, new Vector3(10, 10, 10), ObjectFlags.None), PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == activeObject);
                grid.Neighbor.Send(MessageId.ObjectUpdate, 143, ObjectFull(9, neighborObject, new Vector3(20, 20, 20), ObjectFlags.None, regionHandle: NeighborHandle), PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == neighborObject);
                Assert.Equal(2, client.Objects.GetObserved().Count(item => item.LocalId == 9));

                grid.Neighbor.Send(MessageId.ImprovedTerseObjectUpdate, 144, ObjectTerse(9, new Vector3(30, 30, 30), Quaternion.Identity, regionHandle: NeighborHandle), PacketFlags.None);
                var moved = await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == neighborObject
                    && item.Object.Position == new Vector3(30, 30, 30));
                Assert.Equal(NeighborHandle, moved.Object.RegionHandle);
                var active = client.Objects.GetObserved().Single(item => item.Id == activeObject);
                Assert.Equal(new Vector3(10, 10, 10), active.Position);

                grid.Neighbor.Send(MessageId.KillObject, 145, [1, 9, 0, 0, 0], PacketFlags.None);
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == neighborObject && item.Change == SceneChange.Removed);
                Assert.Single(client.Objects.GetObserved(), item => item.Id == activeObject);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task VelocityInterpolationIsNotBroadcastToNeighbours()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 150, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 151, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                await client.Agent.SetVelocityInterpolationAsync(true, token);
                await grid.Simulator.ExpectAsync(MessageId.VelocityInterpolateOn, token);
                Assert.Null(await grid.Neighbor.TryExpectAsync(MessageId.VelocityInterpolateOn, TimeSpan.FromMilliseconds(250), token));
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void SceneTrackerKeepsEqualLocalIdsFromTwoRegionsDistinct()
        {
            var events = new List<ClientEvent>();
            var tracker = new SceneTracker(() => GridFixture.Agent, events.Add);
            var activeId = Guid.Parse("12345678-1234-5678-1234-123456789ac1");
            var neighborId = Guid.Parse("12345678-1234-5678-1234-123456789ac2");
            tracker.Observe(new Packet(MessageId.ObjectUpdate, 1, ObjectFull(9, activeId, new Vector3(10, 10, 10), ObjectFlags.None), PacketFlags.None, []), GridFixture.RegionHandle);
            tracker.Observe(new Packet(MessageId.ObjectUpdate, 2, ObjectFull(9, neighborId, new Vector3(20, 20, 20), ObjectFlags.None, regionHandle: NeighborHandle), PacketFlags.None, []),
                NeighborHandle);
            Assert.Contains(events, item => item is WorldObjectChangedEvent { Change: SceneChange.Added, Entity.Id: var id } && id == activeId);
            Assert.Contains(events, item => item is WorldObjectChangedEvent { Change: SceneChange.Added, Entity.Id: var id } && id == neighborId);

            tracker.Observe(new Packet(MessageId.ImprovedTerseObjectUpdate, 3,
                ObjectTerse(9, new Vector3(30, 30, 30), Quaternion.Identity, regionHandle: NeighborHandle), PacketFlags.None, []), NeighborHandle);
            Assert.Contains(events, item => item is WorldObjectChangedEvent { Change: SceneChange.Moved, Entity.Id: var id } && id == neighborId);
            Assert.DoesNotContain(events, item => item is WorldObjectChangedEvent { Entity.Id: var id } && id == activeId
                && item is not WorldObjectChangedEvent { Change: SceneChange.Added });

            tracker.Observe(new Packet(MessageId.KillObject, 4, [1, 9, 0, 0, 0], PacketFlags.None, []), NeighborHandle);
            Assert.Contains(events, item => item is WorldObjectChangedEvent { Change: SceneChange.Removed, Entity.Id: var id } && id == neighborId);
            Assert.DoesNotContain(events, item => item is WorldObjectChangedEvent { Change: SceneChange.Removed, Entity.Id: var id } && id == activeId);
        }

        [Fact]
        public async Task TaskScriptTransferForANeighbourObjectUsesTheNeighbourCircuit()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = TransferFixture.Parameters.ItemId;
            grid.TaskInventoryHandler = (_, _) => Task.FromResult(GridFixture.Ok(
                $"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{TaskInventoryItemXml(s_objectId, "lsltext")}</array></map></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                grid.Neighbor.Send(MessageId.ObjectUpdate, 103, ObjectFull(50, s_objectId, new Vector3(10, 20, 30), ObjectFlags.CanModify, regionHandle: NeighborHandle), PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, item => item.Object.Id == s_objectId);

                var reading = client.Objects.GetScriptSourceAsync(s_objectId, itemId, token);
                var request = await grid.Neighbor.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(request.Body.AsSpan(30), out var parameters));
                Assert.Equal(GridFixture.Agent, parameters.AgentId);
                Assert.Equal(GridFixture.Session, parameters.SessionId);
                Assert.Equal(GridFixture.Agent, parameters.OwnerId);
                Assert.Equal(s_objectId, parameters.ObjectId);
                Assert.Equal(itemId, parameters.ItemId);
                Assert.Equal(10, parameters.AssetType);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.TransferRequest, TimeSpan.FromMilliseconds(250), token));

                var transferId = new Guid(request.Body.AsSpan(0, 16), bigEndian: true);
                var resolved = parameters with { AssetId = TransferFixture.Parameters.AssetId };
                grid.Neighbor.Send(MessageId.TransferPacket, 104, TransferFixture.Data(transferId, 0, 1, "neighbour source").Body, PacketFlags.Reliable);
                Assert.False(reading.IsCompleted);
                grid.Neighbor.Send(MessageId.TransferInfo, 105, TransferFixture.Info(transferId, Encoding.UTF8.GetByteCount("neighbour source"), resolved).Body, PacketFlags.Reliable);
                var source = await reading;
                Assert.Equal("neighbour source", source.Source);
                Assert.Equal(resolved.AssetId, source.AssetId);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ZeroNeighborLimitDefersCircuitsUntilTheLimitIsRaised()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false, maximumNeighborRegions: 0);
            using var closed = client.Subscribe<NeighborRegionClosedEvent>();
            using var ready = client.Subscribe<NeighborRegionReadyEvent>();
            await using var closedReader = closed.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var readyReader = ready.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));

                var limit = await ExpectEventAsync<NeighborRegionClosedEvent>(closedReader, item => item.RegionHandle == NeighborHandle);
                Assert.Equal("NeighborLimitReached", limit.Code);
                Assert.Empty(client.Regions.Neighbors);
                Assert.Null(await grid.Neighbor.TryExpectAsync(MessageId.UseCircuitCode, TimeSpan.FromMilliseconds(250), token));

                client.MaximumNeighborRegions = 1;
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                var readyEvent = await ExpectEventAsync<NeighborRegionReadyEvent>(readyReader, item => item.RegionHandle == NeighborHandle);
                Assert.Equal("Neighbor Isle", readyEvent.RegionName);
                Assert.Equal([NeighborHandle], client.Regions.Neighbors);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LoweringTheNeighborLimitClosesTheFarthestCircuits()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false, maximumNeighborRegions: 1);
            using var closed = client.Subscribe<NeighborRegionClosedEvent>();
            await using var closedReader = closed.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                Assert.Equal([NeighborHandle], client.Regions.Neighbors);

                client.MaximumNeighborRegions = 0;
                var close = await ExpectEventAsync<NeighborRegionClosedEvent>(closedReader, item => item.RegionHandle == NeighborHandle);
                Assert.Equal("NeighborLimitChanged", close.Code);
                Assert.Empty(client.Regions.Neighbors);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] EnableSimulatorBody(ulong handle, IPEndPoint endpoint)
        {
            var body = new byte[14];
            BinaryPrimitives.WriteUInt64LittleEndian(body, handle);
            endpoint.Address.GetAddressBytes().CopyTo(body, 8);
            BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(12), checked((ushort)endpoint.Port));
            return body;
        }

        private static byte[] AgentBody(Guid agent, Guid session)
        {
            var body = new byte[32];
            agent.ToByteArray(bigEndian: true).CopyTo(body, 0);
            session.ToByteArray(bigEndian: true).CopyTo(body, 16);
            return body;
        }

        private static byte[] HandshakeBody(string regionName, ulong flags)
        {
            var name = Encoding.UTF8.GetBytes(regionName);
            var body = new byte[207 + name.Length + 1];
            BinaryPrimitives.WriteUInt32LittleEndian(body, unchecked((uint)flags));
            body[4] = 13;
            body[5] = checked((byte)(name.Length + 1));
            name.CopyTo(body, 6);
            return body;
        }
    }
}
