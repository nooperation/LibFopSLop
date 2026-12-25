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
        public async Task CancellingEndsTheWaitOfTheCallThatStartedTheTeleport()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var teleporting = client.Teleport.ToLandmarkAsync(Guid.NewGuid(), token);
                await grid.Simulator.ExpectAsync(MessageId.TeleportLandmarkRequest, token);
                Assert.False(client.Teleport.IsForced);

                var cancel = client.Teleport.CancelAsync(token);
                await grid.Simulator.ExpectAsync(MessageId.TeleportCancel, token);
                await cancel;
                var error = await Assert.ThrowsAsync<RemoteTeleportException>(() => teleporting);
                Assert.Equal(RemoteTeleportException.Cancelled, error.Code);

                // One a script forces stays: RLV answers for the user
                client.Rlv.Enabled = true;
                var forced = client.Rlv.RunAsForceCommandAsync(() => client.Teleport.ToLandmarkAsync(Guid.NewGuid(), token));
                await grid.Simulator.ExpectAsync(MessageId.TeleportLandmarkRequest, token);
                Assert.True(client.Teleport.IsForced);
                await Assert.ThrowsAsync<RlvRestrictedException>(() => client.Teleport.CancelAsync(token));

                grid.Simulator.Send(MessageId.TeleportFailed, 111, TeleportFailedBody(GridFixture.Agent, "done"), PacketFlags.Reliable);
                await Assert.ThrowsAsync<RemoteTeleportException>(() => forced);
                Assert.False(client.Teleport.IsForced);
                client.Rlv.Enabled = false;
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
                // LLAgent's login spiral is sent once the first region is ready (llstartup.cpp:1916).
                var loginEffectPacket = await grid.Simulator.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(loginEffectPacket.Body, 8, out var loginEffects));
                Assert.Equal(SimMessages.ViewerEffectPoint, Assert.Single(loginEffects).Type);

                var teleporting = client.Teleport.ToRegionAsync(NeighborHandle, new Vector3(1, 2, 3), Vector3.Zero, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.TeleportLocationRequest, token);
                Assert.Equal(NeighborHandle, BitConverter.ToUInt64(request.Body, 32));

                var startBody = new byte[4];
                BitConverter.TryWriteBytes(startBody, 0x20u);
                grid.Simulator.Send(MessageId.TeleportStart, 106, startBody, PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.TeleportFinish, 107, TeleportFinishBody(GridFixture.Seed.AbsoluteUri, NeighborHandle), PacketFlags.Reliable);

                // The departure spiral must be broadcast through the origin simulator before promotion.
                var departurePacket = await grid.Simulator.TryExpectAsync(MessageId.ViewerEffect, TimeSpan.FromSeconds(2), token);
                Assert.NotNull(departurePacket);
                Assert.True(SimMessages.TryReadViewerEffects(departurePacket.Body, 8, out var departureEffects));
                var departureEffect = Assert.Single(departureEffects);
                Assert.Equal(SimMessages.ViewerEffectPoint, departureEffect.Type);
                // LLHUDEffect's default 1 s and the skin's White EffectColor (llhudeffect.cpp:42, llagent.cpp:500).
                Assert.Equal(1f, departureEffect.Duration);
                Assert.Equal(Vector4.One, departureEffect.Color);
                Assert.Equal((double)(GridFixture.RegionHandle >> 32), departureEffect.GlobalX, 1);

                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Finish Isle", 0));
                var reply = await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent, NeighborHandle));
                grid.Neighbor.Ack(103, reply.Sequence);
                var entered = await teleporting;
                Assert.Equal(NeighborHandle, entered.RegionHandle);
                Assert.Equal("Finish Isle", entered.Name);

                // process_teleport_finish's "TeleportEnd": once the new region's movement is confirmed,
                // the POINT spiral is broadcast through the destination simulator at the arrival position.
                var effectPacket = await grid.Neighbor.ExpectAsync(MessageId.ViewerEffect, token);
                Assert.True(SimMessages.TryReadViewerEffects(effectPacket.Body, 8, out var effects));
                var effect = Assert.Single(effects);
                Assert.Equal(SimMessages.ViewerEffectPoint, effect.Type);
                Assert.True(effect.HasGlobalPosition);
                Assert.Equal((double)(NeighborHandle >> 32), effect.GlobalX, 1);
                Assert.Equal((double)(NeighborHandle & 0xFFFF_FFFF), effect.GlobalY, 1);
                Assert.Equal(0.0, effect.GlobalZ, 1);
                Assert.Equal(1f, effect.Duration);
                Assert.Equal(Vector4.One, effect.Color);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }
    }
}
