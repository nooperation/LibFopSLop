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

                grid.Neighbor.Send(MessageId.ObjectUpdate, 108,
                    ObjectFull(50, s_objectId, new Vector3(10, 20, 30), ObjectFlags.None, regionHandle: NeighborHandle), PacketFlags.Reliable);
                var update = await ExpectEventAsync<ObjectChangedEvent>(objectReader, item => item.Object.Id == s_objectId);
                Assert.Equal(NeighborHandle, update.Object.RegionHandle);

                var price = client.Objects.GetPayPriceAsync(s_objectId, token);
                var request = await grid.Neighbor.ExpectAsync(MessageId.RequestPayPrice, token);
                Assert.Equal(s_objectId, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                grid.Neighbor.Send(MessageId.PayPriceReply, 109, PayPriceBody(s_objectId, 25, [5, 10]), PacketFlags.Reliable);
                var quoted = await price;
                Assert.Equal(25, quoted.DefaultPayPrice);
                Assert.Equal(new[] { 5, 10 }, quoted.PayButtons);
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
