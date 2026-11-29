using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task RemoteTeleportRequestsTheDestinationAndCancelsOnTimeout()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var cancelled = client.Subscribe<RemoteTeleportCancelledEvent>();
                await using var cancelledReader = cancelled.ReadAllAsync(token).GetAsyncEnumerator(token);
                var teleporting = client.Teleport.ToRegionAsync(NeighborHandle, new Vector3(12, 34, 56), new Vector3(0, 1, 0), token);
                var request = await grid.Simulator.ExpectAsync(MessageId.TeleportLocationRequest, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(NeighborHandle, BitConverter.ToUInt64(request.Body, 32));
                Assert.Equal(12f, BitConverter.ToSingle(request.Body, 40));
                Assert.Equal(56f, BitConverter.ToSingle(request.Body, 48));

                await AdvanceDelayAsync(grid, token, TimeSpan.FromSeconds(45));
                await Assert.ThrowsAsync<TimeoutException>(() => teleporting);
                var cancel = await grid.Simulator.ExpectAsync(MessageId.TeleportCancel, token);
                Assert.Equal(32, cancel.Body.Length);
                var cancelledEvent = await ExpectEventAsync<RemoteTeleportCancelledEvent>(cancelledReader, item => item.DestinationHandle == NeighborHandle);
                Assert.Equal("TeleportTimeout", cancelledEvent.Code);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SimulatorInitiatedTeleportCanBeCancelled()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var started = client.Subscribe<RemoteTeleportStartedEvent>();
            using var cancelled = client.Subscribe<RemoteTeleportCancelledEvent>();
            await using var startedReader = started.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var cancelledReader = cancelled.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Teleport.CancelAsync(token));

                var startBody = new byte[4];
                BitConverter.TryWriteBytes(startBody, 0x20u);
                grid.Simulator.Send(MessageId.TeleportStart, 105, startBody, PacketFlags.Reliable);
                await ExpectEventAsync<RemoteTeleportStartedEvent>(startedReader, _ => true);

                var cancel = client.Teleport.CancelAsync(token);
                var request = await grid.Simulator.ExpectAsync(MessageId.TeleportCancel, token);
                Assert.Equal(32, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                await cancel;
                var cancelledEvent = await ExpectEventAsync<RemoteTeleportCancelledEvent>(cancelledReader, _ => true);
                Assert.Equal("TeleportCancelledByCaller", cancelledEvent.Code);
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Teleport.CancelAsync(token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RemoteTeleportFinishesByPromotingTheDestinationSimulator()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var teleporting = client.Teleport.ToRegionAsync(NeighborHandle, new Vector3(1, 2, 3), Vector3.Zero, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.TeleportLocationRequest, token);
                Assert.Equal(NeighborHandle, BitConverter.ToUInt64(request.Body, 32));

                var startBody = new byte[4];
                BitConverter.TryWriteBytes(startBody, 0x20u);
                grid.Simulator.Send(MessageId.TeleportStart, 106, startBody, PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.TeleportFinish, 107,
                    TeleportFinishBody(GridFixture.Seed.AbsoluteUri, NeighborHandle), PacketFlags.Reliable);

                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Finish Isle", 0));
                var reply = await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent, NeighborHandle));
                grid.Neighbor.Ack(103, reply.Sequence);
                var entered = await teleporting;
                Assert.Equal(NeighborHandle, entered.RegionHandle);
                Assert.Equal("Finish Isle", entered.Name);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }
    }
}
