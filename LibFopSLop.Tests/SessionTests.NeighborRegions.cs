using System.Buffers.Binary;
using System.Net;
using System.Numerics;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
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

                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000, 17.5f));
                var reply = await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                Assert.True((reply.Flags & PacketFlags.Reliable) != 0);
                var readyEvent = await ExpectEventAsync<NeighborRegionReadyEvent>(readyReader, item => item.RegionHandle == NeighborHandle);
                Assert.Equal("Neighbor Isle", readyEvent.RegionName);
                Assert.Equal(0x1000UL, readyEvent.RegionFlags);
                Assert.Equal(17.5f, readyEvent.WaterHeight);
                var neighbourHandshake = client.Regions.GetHandshake(NeighborHandle);
                Assert.NotNull(neighbourHandshake);
                Assert.Equal("Neighbor Isle", neighbourHandshake.SimName);
                Assert.Equal(17.5f, neighbourHandshake.WaterHeight);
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
        public async Task AnAnnouncementOfTheAgentsOwnRegionOpensNoSecondCircuit()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var here = client.Regions.Current!.Handle;
                using var announced = client.Subscribe<NeighborRegionAnnouncedEvent>();
                await using var announcedReader = announced.ReadAllAsync(token).GetAsyncEnumerator(token);

                // Another endpoint, so a circuit opened by mistake would be seen
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(here, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 9001)));
                grid.Simulator.Send(MessageId.EnableSimulator, 106, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var first = await ExpectEventAsync<NeighborRegionAnnouncedEvent>(announcedReader, _ => true);
                Assert.Equal(NeighborHandle, first.RegionHandle);
                await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                Assert.Equal([NeighborHandle], client.Regions.Neighbors);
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
        public async Task NeighbourEventQueueDispatchesParcelPropertiesWithTheNeighbourHandle()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var parcels = client.Subscribe<ParcelPropertiesReceivedEvent>();
            await using var parcelReader = parcels.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                // EstablishAgentCommunication arrives on the active region's queue and names the child seed.
                var rootPoll = await grid.Polls.Reader.ReadAsync(token);
                rootPoll.Batch.SetResult(Batch(2, $$"""
                    <map><key>message</key><string>EstablishAgentCommunication</string><key>body</key><map>
                    <key>agent-id</key><uuid>{{GridFixture.Agent:D}}</uuid>
                    <key>seed-capability</key><string>https://example.invalid/neighbor-seed</string>
                    <key>sim-ip-and-port</key><string>127.0.0.1:9100</string>
                    </map></map>
                    """));
                var neighborPoll = await grid.NeighborPolls.Reader.ReadAsync(token);

                // Region-scoped child events now go through the same LLSD adapters as the active queue; a
                // parcel from the neighbour must carry that region's handle, not be dropped or mislabelled.
                neighborPoll.Batch.SetResult(Batch(11, """
                    <map><key>message</key><string>ParcelProperties</string><key>body</key><map>
                    <key>ParcelData</key><array><map>
                    <key>LocalID</key><integer>4242</integer>
                    <key>Name</key><string>Neighbour plot</string>
                    <key>SequenceID</key><integer>0</integer>
                    <key>RequestResult</key><integer>0</integer>
                    </map></array></map></map>
                    """));
                var properties = await ExpectEventAsync<ParcelPropertiesReceivedEvent>(
                    parcelReader,
                    item => item.RegionHandle == NeighborHandle);
                Assert.Equal(4242, properties.Parcel.LocalId);
                Assert.Equal("Neighbour plot", properties.Parcel.Name);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectMediaForANeighbourObjectUsesTheNeighbourCapabilityGrants()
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

                // Seed the child region: EstablishAgentCommunication arrives on the active queue and names
                // a seed that grants EventQueueGet plus ObjectMedia for this region only.
                var rootPoll = await grid.Polls.Reader.ReadAsync(token);
                rootPoll.Batch.SetResult(Batch(2, $$"""
                    <map><key>message</key><string>EstablishAgentCommunication</string><key>body</key><map>
                    <key>agent-id</key><uuid>{{GridFixture.Agent:D}}</uuid>
                    <key>seed-capability</key><string>https://example.invalid/neighbor-seed</string>
                    <key>sim-ip-and-port</key><string>127.0.0.1:9100</string>
                    </map></map>
                    """));
                await grid.NeighborPolls.Reader.ReadAsync(token);

                grid.Neighbor.Send(MessageId.ObjectUpdate, 108, ObjectFull(50, s_objectId, new Vector3(10, 20, 30), ObjectFlags.None, regionHandle: NeighborHandle), PacketFlags.Reliable);
                var update = await ExpectEventAsync<ObjectChangedEvent>(objectReader, item => item.Object.Id == s_objectId);
                Assert.Equal(NeighborHandle, update.Object.RegionHandle);

                // The viewer resolves ObjectMedia from the object's own region; the active seed has no
                // ObjectMedia grant, so success proves the child region's capability URL was used.
                var media = await client.Objects.GetMediaAsync(s_objectId, token);
                Assert.Equal(s_objectId, media.ObjectId);
                Assert.Equal("https://example.invalid/neighbour", Assert.Single(media.Faces).HomeUrl);
                Assert.Equal(1, grid.NeighborMediaRequests);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task NeighbourEventQueueDispatchesScriptRunningReplies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var states = client.Subscribe<ObjectScriptStateEvent>();
            await using var stateReader = states.ReadAllAsync(token).GetAsyncEnumerator(token);
            var itemId = new Guid("12340000-0000-0000-0000-000000000001");
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                var rootPoll = await grid.Polls.Reader.ReadAsync(token);
                rootPoll.Batch.SetResult(Batch(2, $$"""
                    <map><key>message</key><string>EstablishAgentCommunication</string><key>body</key><map>
                    <key>agent-id</key><uuid>{{GridFixture.Agent:D}}</uuid>
                    <key>seed-capability</key><string>https://example.invalid/neighbor-seed</string>
                    <key>sim-ip-and-port</key><string>127.0.0.1:9100</string>
                    </map></map>
                    """));
                var neighborPoll = await grid.NeighborPolls.Reader.ReadAsync(token);

                // A script in a neighbouring region answers GetScriptRunning on that region's queue; the
                // object-scoped observer must see it there rather than only on the active queue.
                neighborPoll.Batch.SetResult(Batch(11, ScriptStateReplyXml(itemId, "<boolean>true</boolean>")));
                var state = await ExpectEventAsync<ObjectScriptStateEvent>(stateReader, item => item.State.ItemId == itemId);
                Assert.Equal(s_objectId, state.State.ObjectId);
                Assert.True(state.State.Running);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task NeighbourSimulatorFeaturesAreFetchedFromTheChildSeed()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var features = client.Subscribe<NeighborSimulatorFeaturesReceivedEvent>();
            await using var featureReader = features.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                var rootPoll = await grid.Polls.Reader.ReadAsync(token);
                rootPoll.Batch.SetResult(Batch(2, $$"""
                    <map><key>message</key><string>EstablishAgentCommunication</string><key>body</key><map>
                    <key>agent-id</key><uuid>{{GridFixture.Agent:D}}</uuid>
                    <key>seed-capability</key><string>https://example.invalid/neighbor-seed</string>
                    <key>sim-ip-and-port</key><string>127.0.0.1:9100</string>
                    </map></map>
                    """));
                await grid.NeighborPolls.Reader.ReadAsync(token);

                // The viewer requests every region's SimulatorFeatures once its capabilities arrive, not only
                // the agent region's; the child document is kept for per-object feature decisions.
                var received = await ExpectEventAsync<NeighborSimulatorFeaturesReceivedEvent>(
                    featureReader,
                    item => item.RegionHandle == NeighborHandle);
                Assert.True(received.Features.AvatarHoverHeightEnabled);
                Assert.True(received.Features.PhysicsShapeTypesReported);
                Assert.Contains("Convex", received.Features.PhysicsShapeTypes);
                Assert.Equal(37, received.Features.MaxMaterialsPerTransaction);
                Assert.Equal(received.Features, client.Regions.GetSimulatorFeatures(NeighborHandle));
                Assert.True(grid.NeighborFeatureRequests >= 1);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task NeighbourEnvironmentIsFetchedFromTheChildSeed()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var environments = client.Subscribe<NeighborEnvironmentReceivedEvent>();
            await using var environmentReader = environments.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                var rootPoll = await grid.Polls.Reader.ReadAsync(token);
                rootPoll.Batch.SetResult(Batch(2, $$"""
                    <map><key>message</key><string>EstablishAgentCommunication</string><key>body</key><map>
                    <key>agent-id</key><uuid>{{GridFixture.Agent:D}}</uuid>
                    <key>seed-capability</key><string>https://example.invalid/neighbor-seed</string>
                    <key>sim-ip-and-port</key><string>127.0.0.1:9100</string>
                    </map></map>
                    """));
                await grid.NeighborPolls.Reader.ReadAsync(token);

                // The viewer loads each region's environment from its own ExtEnvironment grant; the child
                // document is kept so border sky/water settings can be told apart.
                var received = await ExpectEventAsync<NeighborEnvironmentReceivedEvent>(
                    environmentReader,
                    item => item.RegionHandle == NeighborHandle);
                Assert.Equal("Neighbour Environment", received.Settings.Name);
                Assert.False(received.Settings.IsDefault);
                Assert.Equal(received.Settings, client.Regions.GetEnvironment(NeighborHandle));
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TerrainMaterialOverridesForANeighbourRegionUseItsOwnCapability()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                var rootPoll = await grid.Polls.Reader.ReadAsync(token);
                rootPoll.Batch.SetResult(Batch(2, $$"""
                    <map><key>message</key><string>EstablishAgentCommunication</string><key>body</key><map>
                    <key>agent-id</key><uuid>{{GridFixture.Agent:D}}</uuid>
                    <key>seed-capability</key><string>https://example.invalid/neighbor-seed</string>
                    <key>sim-ip-and-port</key><string>127.0.0.1:9100</string>
                    </map></map>
                    """));
                await grid.NeighborPolls.Reader.ReadAsync(token);

                // ModifyRegion is granted by each region; a neighbour's terrain PBR overrides must come from
                // that region's capability rather than the agent region's.
                var overrides = await client.Objects.GetTerrainMaterialOverridesForRegionAsync(NeighborHandle, token);
                Assert.Equal(4, overrides.Count);
                Assert.Equal(1, grid.NeighborModifyRegionRequests);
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
        public void SceneTrackerRetainRegionsKeepsOnlyTheRegionsStillInRange()
        {
            var events = new List<ClientEvent>();
            var tracker = new SceneTracker(() => GridFixture.Agent, events.Add);
            var keptId = Guid.Parse("12345678-1234-5678-1234-123456789ad1");
            var droppedId = Guid.Parse("12345678-1234-5678-1234-123456789ad2");
            tracker.Observe(new Packet(MessageId.ObjectUpdate, 1, ObjectFull(9, keptId, new Vector3(10, 10, 10), ObjectFlags.None), PacketFlags.None, []), GridFixture.RegionHandle);
            tracker.Observe(new Packet(MessageId.ObjectUpdate, 2, ObjectFull(9, droppedId, new Vector3(20, 20, 20), ObjectFlags.None, regionHandle: NeighborHandle), PacketFlags.None, []),
                NeighborHandle);

            // A walking crossing keeps the region still next to the destination; the simulator never resends it.
            tracker.RetainRegions(GridFixture.RegionHandle, handle => handle == GridFixture.RegionHandle);
            Assert.Contains(events, item => item is SceneClearedEvent { RegionHandle: GridFixture.RegionHandle });
            events.Clear();

            tracker.Observe(new Packet(MessageId.ImprovedTerseObjectUpdate, 3, ObjectTerse(9, new Vector3(11, 11, 11), Quaternion.Identity), PacketFlags.None, []),
                GridFixture.RegionHandle);
            tracker.Observe(new Packet(MessageId.ImprovedTerseObjectUpdate, 4,
                ObjectTerse(9, new Vector3(21, 21, 21), Quaternion.Identity, regionHandle: NeighborHandle), PacketFlags.None, []), NeighborHandle);
            Assert.Contains(events, item => item is WorldObjectChangedEvent { Change: SceneChange.Moved, Entity.Id: var id } && id == keptId);
            Assert.DoesNotContain(events, item => item is WorldObjectChangedEvent { Entity.Id: var id } && id == droppedId);
        }

        [Fact]
        public void ObjectsOfRegionsOutOfRangeAreForgottenAndWhatIsWornStays()
        {
            const uint AvatarLocalId = 7;
            var login = new LibFopSLop.Protocol.Http.LoginData(GridFixture.Agent, Guid.NewGuid(), 1, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 1), GridFixture.RegionHandle, new Uri("http://127.0.0.1/"));
            var controller = new ObjectController(() => login, () => Guid.Empty, CancellationToken.None, TimeProvider.System,
                (message, body, token) => Task.CompletedTask, (region, message, body, reliable, token) => Task.CompletedTask, _ => { });
            var (kept, avatar, worn, left, part) = (Guid.NewGuid(), GridFixture.Agent, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            Observe(9, kept, 0, GridFixture.RegionHandle);
            Observe(AvatarLocalId, avatar, 0, NeighborHandle);
            Observe(8, worn, AvatarLocalId, NeighborHandle);
            Observe(9, left, 0, NeighborHandle);
            Observe(10, part, 9, NeighborHandle);
            Move(5000, 20);

            controller.RetainRegions(handle => handle == GridFixture.RegionHandle);

            Assert.Equal(new[] { kept, avatar, worn }.Order(), controller.GetObserved().Select(static state => state.Id).Order());

            // Coming back, the region is told anew
            Observe(9, left, 0, NeighborHandle);
            Assert.True(controller.TryGetObserved(left, out var back));
            Assert.Equal(new Vector3(10, 10, 10), back.Position);
            // The new circuit counts its packets from the start
            Move(11, 30);
            Assert.True(controller.TryGetObserved(left, out back));
            Assert.Equal(new Vector3(30, 30, 30), back.Position);

            void Move(uint sequence, float to) =>
                controller.Observe(new Packet(MessageId.ImprovedTerseObjectUpdate, sequence, ObjectTerse(9, new Vector3(to, to, to), Quaternion.Identity, regionHandle: NeighborHandle), PacketFlags.None, []), NeighborHandle);

            void Observe(uint localId, Guid id, uint parent, ulong region) =>
                controller.Observe(new Packet(MessageId.ObjectUpdate, localId, ObjectFull((byte)localId, id, new Vector3(10, 10, 10), ObjectFlags.None, regionHandle: region, parentLocalId: parent), PacketFlags.None, []), region);
        }

        [Fact]
        public async Task TaskScriptTransferForANeighbourObjectUsesTheNeighbourCircuit()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = TransferFixture.Parameters.ItemId;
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

                // This child region has no EstablishAgentCommunication seed, so the viewer's
                // RequestTaskInventory capability gate is empty and the inventory is read with the
                // UDP request on the object's own circuit.
                var inventoryRequest = await grid.Neighbor.ExpectAsync(MessageId.RequestTaskInventory, token);
                Assert.Equal(50u, BinaryPrimitives.ReadUInt32LittleEndian(inventoryRequest.Body.AsSpan(32)));
                grid.Neighbor.Send(MessageId.ReplyTaskInventory, 104, ReplyTaskInventoryBody(s_objectId, 2, "neighbour_scripts.tmp"), PacketFlags.Reliable);
                var inventoryXfer = await grid.Neighbor.ExpectAsync(MessageId.RequestXfer, token);
                SendNeighborXfer(grid, BinaryPrimitives.ReadUInt64LittleEndian(inventoryXfer.Body), Encoding.UTF8.GetBytes(
                    LegacyTaskInventoryFile("Neighbour Script", itemId, TransferFixture.Parameters.AssetId)));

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
                grid.Neighbor.Send(MessageId.TransferPacket, 151, TransferFixture.Data(transferId, 0, 1, "neighbour source").Body, PacketFlags.Reliable);
                Assert.False(reading.IsCompleted);
                grid.Neighbor.Send(MessageId.TransferInfo, 152, TransferFixture.Info(transferId, Encoding.UTF8.GetByteCount("neighbour source"), resolved).Body, PacketFlags.Reliable);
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
        public async Task TaskNotecardSaveForANeighbourObjectUsesItsRegionsCapabilities()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            var oldAsset = Guid.NewGuid();
            var newAsset = Guid.NewGuid();
            var previous = Encoding.UTF8.GetBytes(NotecardCodecTests.EmbeddedNotecard("old"));
            grid.NeighborTaskAsset = oldAsset;
            grid.NeighborNewAsset = newAsset;
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                // Seed the child region so its RequestTaskInventory and UpdateNotecardTaskInventory
                // grants are available; the active region's seed grants neither endpoint.
                var rootPoll = await grid.Polls.Reader.ReadAsync(token);
                rootPoll.Batch.SetResult(Batch(2, $$"""
                    <map><key>message</key><string>EstablishAgentCommunication</string><key>body</key><map>
                    <key>agent-id</key><uuid>{{GridFixture.Agent:D}}</uuid>
                    <key>seed-capability</key><string>https://example.invalid/neighbor-seed</string>
                    <key>sim-ip-and-port</key><string>127.0.0.1:9100</string>
                    </map></map>
                    """));
                await grid.NeighborPolls.Reader.ReadAsync(token);

                grid.Neighbor.Send(MessageId.ObjectUpdate, 108, ObjectFull(50, s_objectId, new Vector3(10, 20, 30), ObjectFlags.OwnedByYou, regionHandle: NeighborHandle), PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, item => item.Object.Id == s_objectId);

                // A task notecard is read and uploaded through the owning region's capability
                // (llviewerobject.cpp:3071,3135; llscripteditorws.cpp:1862). The task inventory GET
                // returns the old embedded notecard; the save downloads it, uploads the replacement and
                // reads the new asset back through the same neighbour endpoints.
                var saving = client.Objects.SaveNotecardAsync(s_objectId, s_notecardTask, "replacement", token);
                await grid.Neighbor.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Neighbor.Send(MessageId.ObjectProperties, 109, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", ownerMask: 0x7fffffff));

                var transfer = await grid.Neighbor.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(transfer.Body.AsSpan(30), out var parameters));
                Assert.Equal((s_objectId, oldAsset), (parameters.ObjectId, parameters.AssetId));
                var transferId = new Guid(transfer.Body.AsSpan(0, 16), bigEndian: true);
                grid.Neighbor.Send(MessageId.TransferInfo, 110, TransferFixture.Info(transferId, previous.Length, parameters).Body, PacketFlags.Reliable);
                grid.Neighbor.Send(MessageId.TransferPacket, 111, TransferFixture.Data(transferId, 0, 1, Encoding.UTF8.GetString(previous)).Body, PacketFlags.Reliable);

                var saved = await saving.WaitAsync(token);
                Assert.Equal((newAsset, "replacement"), (saved.AssetId, saved.Text));
                Assert.Equal(1, grid.NeighborNotecardUploadRequests);
                Assert.Equal(2, grid.NeighborTaskInventoryRequests);
                Assert.NotNull(grid.NeighborUploadedBytes);
                var uploaded = NotecardCodec.DecodeContents(grid.NeighborUploadedBytes);
                Assert.Equal("replacement", uploaded.Text);
                Assert.Equal("Embedded", Assert.Single(uploaded.Items).Name);

                // So is a script's experience (llpreviewscript.cpp:2329-2335)
                Assert.Equal(GridFixture.Session, await client.Objects.GetScriptExperienceAsync(s_objectId, Guid.NewGuid(), token));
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

        [Fact]
        public async Task ANeighborClosedByTheLimitLosesItsObjectsAndIsOpenedAgainWhenTheLimitIsRaised()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false, maximumNeighborRegions: 1);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            using var closed = client.Subscribe<NeighborRegionClosedEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var closedReader = closed.ReadAllAsync(token).GetAsyncEnumerator(token);
            var ownRegionObject = Guid.NewGuid();
            var reopened = new SimulatorFixture();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.ObjectUpdate, 108, ObjectFull(50, s_objectId, new Vector3(10, 20, 30), ObjectFlags.None, regionHandle: NeighborHandle), PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, item => item.Object.Id == s_objectId);
                grid.Simulator.Send(MessageId.ObjectUpdate, 109, ObjectFull(51, ownRegionObject, new Vector3(1, 2, 3), ObjectFlags.None), PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, item => item.Object.Id == ownRegionObject);

                // Text only on the phone: no neighbours, and nothing kept of them
                client.MaximumNeighborRegions = 0;
                await ExpectEventAsync<NeighborRegionClosedEvent>(closedReader, item => item.RegionHandle == NeighborHandle);
                while (client.Objects.FindObserved(s_objectId) is not null)
                {
                    await Task.Delay(20, token);
                }

                Assert.NotNull(client.Objects.FindObserved(ownRegionObject));

                // The 3D world is opened: the simulator does not announce the region a second time
                grid.NextSimulators.Enqueue(reopened);
                client.MaximumNeighborRegions = 1;
                useCircuit = await reopened.ExpectAsync(MessageId.UseCircuitCode, token);
                Assert.Equal([NeighborHandle], client.Regions.Neighbors);

                // The simulator still counts the agent as present: neither its handshake nor the object comes by itself
                using var ready = client.Subscribe<NeighborRegionReadyEvent>();
                await using var readyReader = ready.ReadAllAsync(token).GetAsyncEnumerator(token);
                reopened.Ack(1, useCircuit.Sequence);
                var asked = reopened.ExpectAsync(MessageId.RequestMultipleObjects, token);
                while (asked.IsCompleted == false)
                {
                    grid.Clock.Advance(TimeSpan.FromMilliseconds(250));
                    await Task.Delay(10, token);
                }

                var request = await asked;
                Assert.Equal("Neighbor Isle", (await ExpectEventAsync<NeighborRegionReadyEvent>(readyReader, item => item.RegionHandle == NeighborHandle)).RegionName);
                Assert.Equal(1, request.Body[32]);
                Assert.Equal(50u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(34)));
                reopened.Send(MessageId.ObjectUpdate, 3, ObjectFull(50, s_objectId, new Vector3(10, 20, 30), ObjectFlags.None, regionHandle: NeighborHandle), PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, item => item.Object.Id == s_objectId);
            }
            finally
            {
                reopened.ClosePeer();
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

        private static byte[] HandshakeBody(string regionName, ulong flags, float waterHeight = 0f)
        {
            var name = Encoding.UTF8.GetBytes(regionName);
            var body = new byte[207 + name.Length + 1];
            BinaryPrimitives.WriteUInt32LittleEndian(body, unchecked((uint)flags));
            body[4] = 13;
            body[5] = checked((byte)(name.Length + 1));
            name.CopyTo(body, 6);
            // The String8 field is its length byte plus name.Length+1 bytes (the trailing NUL), then the
            // SimOwner UUID and IsEstateManager byte precede WaterHeight in RegionHandshake.
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(6 + name.Length + 1 + 16 + 1), waterHeight);
            return body;
        }
    }
}
