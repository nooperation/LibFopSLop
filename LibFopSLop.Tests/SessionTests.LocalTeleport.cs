using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData("success")]
        [InlineData("failure")]
        [InlineData("timeout")]
        [InlineData("canceled")]
        public async Task LocalTeleportRequiresOwnPeerReplyAndUpdatesMovement(string outcome)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var updates = client.Subscribe<LocalTeleportCompletedEvent>();
            await using var reader = updates.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                await client.Movement.SetInputAsync(MovementControls.Forward, token);
                Assert.Equal(1025u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));
                var target = new Vector3(130, 132, 25);
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var pending = client.Movement.TeleportWithinRegionAsync(target, Vector3.UnitY, cancellation.Token);
                var stop = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.Equal(1u << 14, Controls(stop));
                var request = await grid.Simulator.ExpectAsync(MessageId.TeleportLocationRequest, token);
                Assert.Equal(64, request.Body.Length);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.False((request.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(GridFixture.RegionHandle, BinaryPrimitives.ReadUInt64LittleEndian(request.Body.AsSpan(32)));
                Assert.Equal(130f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(40)));
                grid.Simulator.Ack(105, request.Sequence);
                grid.Simulator.Send(MessageId.TeleportLocal, 106, LocalTeleportBody(GridFixture.Session, target));
                grid.Simulator.Send(MessageId.TeleportLocal, 107, LocalTeleportBody(GridFixture.Agent, target)[..^1]);
                grid.Simulator.Send(MessageId.StartPingCheck, 108, [42, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(pending.IsCompleted);
                Assert.Equal("LocalTeleportInProgress", (await Assert.ThrowsAsync<LocalTeleportException>(() => client.Movement.SetInputAsync(MovementControls.Forward, token))).Code);
                if (outcome == "failure")
                {
                    var body = new byte[18];
                    GridFixture.Agent.TryWriteBytes(body, bigEndian: true, out _);
                    body[16] = 1;
                    grid.Simulator.Send(MessageId.TeleportFailed, 109, body);
                    Assert.Equal("LocalTeleportRejected", (await Assert.ThrowsAsync<LocalTeleportException>(() => pending)).Code);
                }
                else if (outcome == "timeout")
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(31));
                    Assert.Equal("LocalTeleportConfirmationTimeout", (await Assert.ThrowsAsync<LocalTeleportException>(() => pending)).Code);
                }
                else if (outcome == "canceled")
                {
                    await cancellation.CancelAsync();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
                }
                else
                {
                    grid.Simulator.Send(MessageId.TeleportLocal, 109, LocalTeleportBody(GridFixture.Agent, target));
                    var result = await pending.WaitAsync(token);
                    Assert.Equal(target, result.Position);
                    Assert.Equal(GridFixture.RegionHandle, result.RegionHandle);
                    Assert.Same(result, (await ExpectEventAsync<LocalTeleportCompletedEvent>(reader, _ => true)).Teleport);
                    var refreshed = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                    Assert.Equal(1u << 13, Controls(refreshed));
                    Assert.Equal(130f, BinaryPrimitives.ReadSingleLittleEndian(refreshed.Body.AsSpan(57)));
                }
                await client.Movement.StopAsync(token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ALocalTeleportThatNeverArrivesDoesNotHoldTheAgent(bool refusedByQueue)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));
                var queue = await grid.Polls.Reader.ReadAsync(token);
                using var started = client.Subscribe<RemoteTeleportStartedEvent>();
                await using var startedReader = started.ReadAllAsync(token).GetAsyncEnumerator(token);
                using var caller = CancellationTokenSource.CreateLinkedTokenSource(token);
                var pending = client.Movement.TeleportWithinRegionAsync(new Vector3(130, 132, 25), Vector3.UnitY, caller.Token);
                var request = await grid.Simulator.ExpectAsync(MessageId.TeleportLocationRequest, token);
                grid.Simulator.Ack(205, request.Sequence);
                grid.Simulator.Send(MessageId.TeleportStart, 206, new byte[4], PacketFlags.Reliable);
                await ExpectEventAsync<RemoteTeleportStartedEvent>(startedReader, _ => true);

                if (refusedByQueue == true)
                {
                    queue.Batch.SetResult(Batch(2, $"""
                        <map><key>message</key><string>TeleportFailed</string><key>body</key><map><key>Info</key><array><map>
                        <key>AgentID</key><uuid>{GridFixture.Agent:D}</uuid><key>Reason</key><string>no</string>
                        </map></array></map></map>
                        """));
                    var refused = await Assert.ThrowsAsync<LocalTeleportException>(() => pending.WaitAsync(token));
                    Assert.Equal("LocalTeleportRejected", refused.Code);
                }
                else
                {
                    await caller.CancelAsync();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
                }

                // The gate TeleportStart closed is open again: a teleport elsewhere is sent instead of refused.
                var next = client.Teleport.ToRegionAsync(NeighborHandle, new Vector3(10, 10, 30), Vector3.UnitX, token);
                await grid.Simulator.ExpectAsync(MessageId.TeleportLocationRequest, token);
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Teleport.ToRegionAsync(NeighborHandle, new Vector3(10, 10, 30), Vector3.UnitX, token));
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Teleport.ToRegionAsync(NeighborHandle, new Vector3(10, 10, 30), Vector3.UnitX, token));
                Assert.False(next.IsCompleted);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ALocationInTheCurrentRegionTeleportsLocally()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var here = client.Regions.Current!.Handle;
                var target = new Vector3(130, 132, 25);

                // @tploc is about other places; one this close is up to @tplocal
                client.Rlv.Enabled = true;
                Assert.True(await client.Rlv.ProcessCommandAsync("@tploc=n", Guid.NewGuid(), "Collar", token));
                Assert.Throws<RlvRestrictedException>(() => { _ = client.Teleport.ToRegionAsync(NeighborHandle, target, Vector3.UnitY, token); });
                var pending = client.Teleport.ToRegionAsync(here, target, Vector3.UnitY, token);
                await grid.Simulator.ExpectAsync(MessageId.TeleportLocationRequest, token);
                grid.Simulator.Send(MessageId.TeleportLocal, 207, LocalTeleportBody(GridFixture.Agent, target));
                var entered = await pending;
                Assert.Equal(here, entered.RegionHandle);
                Assert.Equal(target, client.Avatar.Location!.Position);
                client.Rlv.Enabled = false;
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LocalTeleportAfterTeleportStartKeepsMovementUpdatesFlowing()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                var target = new Vector3(130, 132, 25);
                var pending = client.Movement.TeleportWithinRegionAsync(target, Vector3.UnitY, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.TeleportLocationRequest, token);
                grid.Simulator.Ack(205, request.Sequence);
                var startBody = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(startBody, 0x10);
                grid.Simulator.Send(MessageId.TeleportStart, 206, startBody, PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.TeleportLocal, 207, LocalTeleportBody(GridFixture.Agent, target));
                var result = await pending.WaitAsync(token);
                Assert.Equal(target, result.Position);

                var beforeDiagnostics = client.Movement.Diagnostics;
                await client.Movement.SetInputAsync(MovementControls.Forward, token);
                var afterDiagnostics = client.Movement.Diagnostics;
                Assert.True(
                    afterDiagnostics.AgentUpdatesSent > beforeDiagnostics.AgentUpdatesSent,
                    $"AgentUpdates {beforeDiagnostics.AgentUpdatesSent}->{afterDiagnostics.AgentUpdatesSent}, "
                    + $"held={afterDiagnostics.HeldControls}, suppressed={afterDiagnostics.TeleportSuppressedUpdates}");
                Assert.Equal(MovementControls.Forward, afterDiagnostics.HeldControls);
                var forwardControl = (uint)MovementControls.Forward;
                var update = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                while ((Controls(update) & forwardControl) == 0)
                {
                    update = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                }

                Assert.NotEqual(0u, Controls(update) & forwardControl);
                await client.Movement.StopAsync(token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LocalTeleportRejectsOutsideRegionAndInvalidDirectionBeforeConnecting()
        {
            await using var client = new SecondLifeClient();
            var token = TestContext.Current.CancellationToken;
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Movement.TeleportWithinRegionAsync(new Vector3(256, 128, 25), cancellationToken: token));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Movement.TeleportWithinRegionAsync(new Vector3(128, 128, 25), Vector3.Zero, token));
        }

        private static byte[] LocalTeleportBody(Guid agent, Vector3 position)
        {
            var body = new byte[48];
            agent.TryWriteBytes(body, bigEndian: true, out _);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(20), position.X);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(24), position.Y);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(28), position.Z);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(36), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(44), 1u << 13);
            return body;
        }
    }
}
