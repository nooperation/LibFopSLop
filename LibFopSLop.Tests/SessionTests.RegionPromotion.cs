using System.Net;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task CrossedRegionPromotesToTheNewSimulator()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.Equal(1, grid.SeedRequests);
                var firstPoll = await grid.Polls.Reader.ReadAsync(token);
                Assert.Equal("undef", firstPoll.Ack.Name);
                using var transitions = client.Subscribe<RegionTransitionStartedEvent>();
                using var cleared = client.Subscribe<SceneClearedEvent>();
                using var entered = client.Subscribe<RegionEnteredEvent>();
                using var animations = client.Subscribe<AvatarAnimationStateEvent>();
                using var sceneAvatars = client.Subscribe<AvatarChangedEvent>();
                await using var transitionReader = transitions.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var clearedReader = cleared.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var enteredReader = entered.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var animationReader = animations.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var sceneAvatarReader = sceneAvatars.ReadAllAsync(token).GetAsyncEnumerator(token);

                // The old circuit's animation must not suppress the new circuit's update; every update is applied.
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 103, CompressedNonPrimitive(70, GridFixture.Session, 47, Vector3.Zero));
                await ExpectEventAsync<AvatarChangedEvent>(sceneAvatarReader, item => item.Entity.Id == GridFixture.Session && item.Entity.RegionHandle == GridFixture.RegionHandle);
                grid.Simulator.Send(MessageId.AvatarAnimation, 500, AnimationStateBody(GridFixture.Session, s_objectId, true), PacketFlags.Reliable);
                await ExpectEventAsync<AvatarAnimationStateEvent>(animationReader, item => item.State.AvatarId == GridFixture.Session && item.State.PacketSequence == 500);

                grid.Simulator.Send(MessageId.CrossedRegion, 105, CrossedRegionBody(GridFixture.Seed.AbsoluteUri, NeighborHandle, new Vector3(10, 20, 30)), PacketFlags.Reliable);
                var transition = await ExpectEventAsync<RegionTransitionStartedEvent>(transitionReader, item => item.Kind == "CrossedRegion");
                Assert.Equal(NeighborHandle, transition.RegionHandle);
                Assert.Equal(new Vector3(10, 20, 30), transition.Position);

                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                Assert.Equal(GridFixture.CircuitCode, BitConverter.ToUInt32(useCircuit.Body, 0));
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                var reply = await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent, NeighborHandle));
                grid.Neighbor.Ack(103, reply.Sequence);
                var clearedEvent = await ExpectEventAsync<SceneClearedEvent>(clearedReader, item => item.RegionHandle == NeighborHandle);
                Assert.Equal(NeighborHandle, clearedEvent.RegionHandle);
                var enteredEvent = await ExpectEventAsync<RegionEnteredEvent>(enteredReader, item => item.RegionHandle == NeighborHandle);
                Assert.Equal("Neighbor Isle", enteredEvent.Name);
                Assert.Equal(NeighborHandle, enteredEvent.RegionHandle);

                grid.Neighbor.Send(MessageId.ObjectUpdateCompressed, 103, CompressedNonPrimitive(70, GridFixture.Session, 47, Vector3.Zero, NeighborHandle), PacketFlags.Reliable);
                await ExpectEventAsync<AvatarChangedEvent>(sceneAvatarReader, item => item.Entity.Id == GridFixture.Session && item.Entity.RegionHandle == NeighborHandle);
                grid.Neighbor.Send(MessageId.AvatarAnimation, 104, AnimationStateBody(GridFixture.Session, s_objectId, true), PacketFlags.Reliable);
                var afterPromotion = await ExpectEventAsync<AvatarAnimationStateEvent>(animationReader, item => item.State.AvatarId == GridFixture.Session && item.State.PacketSequence == 104);
                Assert.Single(afterPromotion.State.Animations);

                // The new region re-requests its seed and starts a fresh event queue, as the viewer does.
                var secondPoll = await grid.Polls.Reader.ReadAsync(token);
                Assert.Equal("undef", secondPoll.Ack.Name);
                Assert.Equal(2, grid.SeedRequests);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CrossedRegionRetriesAFailedSeedRequest()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            // The second seed request is the destination region's.
            grid.FailSeedRequestNumber = 2;
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.Equal(1, grid.SeedRequests);
                await grid.Polls.Reader.ReadAsync(token);
                using var failures = client.Subscribe<CapabilityRefreshFailedEvent>();
                using var entered = client.Subscribe<RegionEnteredEvent>();
                await using var failureReader = failures.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var enteredReader = entered.ReadAllAsync(token).GetAsyncEnumerator(token);

                grid.Simulator.Send(MessageId.CrossedRegion, 105, CrossedRegionBody(GridFixture.Seed.AbsoluteUri, NeighborHandle, new Vector3(10, 20, 30)), PacketFlags.Reliable);
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                var reply = await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent, NeighborHandle));
                grid.Neighbor.Ack(103, reply.Sequence);
                await ExpectEventAsync<RegionEnteredEvent>(enteredReader, item => item.RegionHandle == NeighborHandle);

                // One failed request must not leave the region without capabilities (no event queue, so no
                // neighbours and no way back): the viewer asks again, up to MAX_CAP_REQUEST_ATTEMPTS
                // (llviewerregion.cpp:99,297-371).
                var failure = await ExpectEventAsync<CapabilityRefreshFailedEvent>(failureReader, item => item.Code == "HttpFailure");
                Assert.Equal(500, failure.HttpStatus);
                Assert.Equal(2, grid.SeedRequests);
                for (var step = 0; step < 100 && grid.SeedRequests < 3; step++)
                {
                    grid.Clock.Advance(TimeSpan.FromMilliseconds(250));
                    await Task.Delay(20, token);
                }

                Assert.Equal(3, grid.SeedRequests);
                var poll = await grid.Polls.Reader.ReadAsync(token);
                Assert.Equal("undef", poll.Ack.Name);
                Assert.Contains("FutureCapability", client.Capabilities.GetGranted());
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ARegionThatLeavesOutTheInventoryServiceIsAskedAgain()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.InventoryHandler = (_, _) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError));
            grid.SeedRequestWithoutInventory = 2;
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.Contains("InventoryAPIv3", client.Capabilities.GetGranted());
                await grid.Polls.Reader.ReadAsync(token);
                using var refreshed = client.Subscribe<CapabilitiesRefreshedEvent>();
                await using var refreshedReader = refreshed.ReadAllAsync(token).GetAsyncEnumerator(token);

                grid.Simulator.Send(MessageId.CrossedRegion, 105, CrossedRegionBody(GridFixture.Seed.AbsoluteUri, NeighborHandle, new Vector3(10, 20, 30)), PacketFlags.Reliable);
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                var reply = await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent, NeighborHandle));
                grid.Neighbor.Ack(103, reply.Sequence);
                await grid.Polls.Reader.ReadAsync(token);
                Assert.Equal(2, grid.SeedRequests);
                Assert.DoesNotContain("InventoryAPIv3", client.Capabilities.GetGranted());

                for (var step = 0; step < 100 && grid.SeedRequests < 3; step++)
                {
                    grid.Clock.Advance(TimeSpan.FromMilliseconds(250));
                    await Task.Delay(20, token);
                }

                var complete = await ExpectEventAsync<CapabilitiesRefreshedEvent>(refreshedReader, _ => true);
                Assert.Contains("InventoryAPIv3", complete.Names);
                Assert.Contains("InventoryAPIv3", client.Capabilities.GetGranted());
                Assert.Equal(3, grid.SeedRequests);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TeleportCompletedByACrossedRegionResumesMovement()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);

                // A cross-region teleport to an adjacent region can be handed off as CrossedRegion
                // rather than TeleportFinish. TeleportStart sets the movement gate; the handoff must
                // clear it, or every AgentUpdate after the teleport stays suppressed.
                var pending = client.Teleport.ToRegionAsync(NeighborHandle, new Vector3(10, 20, 30), Vector3.UnitY, token);
                await grid.Simulator.ExpectAsync(MessageId.TeleportLocationRequest, token);
                var startBody = new byte[4];
                BitConverter.TryWriteBytes(startBody, 0x10u);
                grid.Simulator.Send(MessageId.TeleportStart, 105, startBody, PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.CrossedRegion, 106, CrossedRegionBody(GridFixture.Seed.AbsoluteUri, NeighborHandle, new Vector3(10, 20, 30)), PacketFlags.Reliable);

                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                var reply = await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent, NeighborHandle));
                grid.Neighbor.Ack(103, reply.Sequence);

                var entered = await pending.WaitAsync(token);
                Assert.Equal(NeighborHandle, entered.RegionHandle);

                var before = client.Movement.Diagnostics;
                await client.Movement.SetInputAsync(MovementControls.Forward, token);
                var after = client.Movement.Diagnostics;
                Assert.True(
                    after.AgentUpdatesSent > before.AgentUpdatesSent,
                    $"AgentUpdates {before.AgentUpdatesSent}->{after.AgentUpdatesSent}, "
                    + $"held={after.HeldControls}, suppressed={after.TeleportSuppressedUpdates}");
                Assert.Equal(MovementControls.Forward, after.HeldControls);
                await client.Movement.StopAsync(token);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CrossedRegionForAnotherAgentOrBadSeedIsIgnored()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var failures = client.Subscribe<RegionTransitionFailedEvent>();
                await using var failureReader = failures.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.CrossedRegion, 105, CrossedRegionBody(GridFixture.Seed.AbsoluteUri, NeighborHandle, Vector3.Zero, agent: Guid.NewGuid()), PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.CrossedRegion, 106, CrossedRegionBody("http://example.invalid/seed", NeighborHandle, Vector3.Zero), PacketFlags.Reliable);
                var failure = await ExpectEventAsync<RegionTransitionFailedEvent>(failureReader, item => item.Code == "RegionTransitionSeedInvalid");
                Assert.Equal("CrossedRegion", failure.Kind);
                grid.Simulator.Send(MessageId.StartPingCheck, 107, [1, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TeleportStartIsReportedAndTeleportFinishPromotesTheRegion()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var started = client.Subscribe<RemoteTeleportStartedEvent>();
                using var entered = client.Subscribe<RegionEnteredEvent>();
                await using var startedReader = started.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var enteredReader = entered.ReadAllAsync(token).GetAsyncEnumerator(token);

                var startBody = new byte[4];
                BitConverter.TryWriteBytes(startBody, 0x0000_0010u);
                grid.Simulator.Send(MessageId.TeleportStart, 105, startBody, PacketFlags.Reliable);
                var start = await ExpectEventAsync<RemoteTeleportStartedEvent>(startedReader, _ => true);
                Assert.Equal(0x10u, start.TeleportFlags);

                grid.Simulator.Send(MessageId.TeleportFinish, 106, TeleportFinishBody(GridFixture.Seed.AbsoluteUri, NeighborHandle), PacketFlags.Reliable);
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Finish Isle", 0));
                var reply = await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent, NeighborHandle));
                grid.Neighbor.Ack(103, reply.Sequence);
                var enteredEvent = await ExpectEventAsync<RegionEnteredEvent>(enteredReader, item => item.RegionHandle == NeighborHandle);
                Assert.Equal("Finish Isle", enteredEvent.Name);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CrossingKeepsTheDepartingRegionQueueAsAChildPoll()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));
                Assert.Equal("1", (await grid.Polls.Reader.ReadAsync(token)).Ack.Value);
                using var entered = client.Subscribe<RegionEnteredEvent>();
                await using var enteredReader = entered.ReadAllAsync(token).GetAsyncEnumerator(token);

                // One region east (handles are global metres); the fixture's NeighborHandle is not a grid neighbour.
                const ulong adjacentHandle = 0x0000050000000800UL;
                grid.Simulator.Send(MessageId.CrossedRegion, 105, CrossedRegionBody(GridFixture.Seed.AbsoluteUri, adjacentHandle, new Vector3(10, 20, 30)), PacketFlags.Reliable);
                await EnterPromotedRegionAsync(grid, enteredReader, adjacentHandle, token);

                // The region left stays a child, as the viewer's LLEventPoll survives the change: its kept grant is
                // polled again from the last ack, beside the new region's fresh queue, and is never ended with done.
                var childResumed = false;
                var freshMain = false;
                while (childResumed == false || freshMain == false)
                {
                    var poll = await grid.Polls.Reader.ReadAsync(token);
                    childResumed |= poll.Ack.Name.LocalName == "integer" && poll.Ack.Value == "1";
                    freshMain |= poll.Ack.Name.LocalName == "undef";
                }

                Assert.Equal(0, grid.TerminatingPolls);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task FarTeleportAcknowledgesTheDepartingQueueWithoutEndingIt()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));
                Assert.Equal("1", (await grid.Polls.Reader.ReadAsync(token)).Ack.Value);
                using var entered = client.Subscribe<RegionEnteredEvent>();
                await using var enteredReader = entered.ReadAllAsync(token).GetAsyncEnumerator(token);

                const ulong farHandle = 0x0000080000000800UL;
                grid.Simulator.Send(MessageId.TeleportFinish, 106, TeleportFinishBody(GridFixture.Seed.AbsoluteUri, farHandle), PacketFlags.Reliable);
                await EnterPromotedRegionAsync(grid, enteredReader, farHandle, token);

                // A region that will not stay a child is abandoned, so the transition batch is acknowledged with one last
                // request; otherwise the simulator redelivers it on the next visit. That request must not say done: the
                // simulator would never serve this agent's queue in that region again.
                var acknowledged = false;
                var freshMain = false;
                while (acknowledged == false || freshMain == false)
                {
                    var poll = await grid.Polls.Reader.ReadAsync(token);
                    acknowledged |= poll.Ack.Name.LocalName == "integer" && poll.Ack.Value == "1";
                    freshMain |= poll.Ack.Name.LocalName == "undef";
                }

                Assert.Equal(0, grid.TerminatingPolls);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        private static Task EnterPromotedRegionAsync(NameGrid grid, IAsyncEnumerator<RegionEnteredEvent> enteredReader, ulong handle, CancellationToken token)
        {
            return EnterPromotedRegionAsync(grid.Neighbor, enteredReader, handle, token);
        }

        private static async Task EnterPromotedRegionAsync(SimulatorFixture simulator, IAsyncEnumerator<RegionEnteredEvent> enteredReader, ulong handle, CancellationToken token)
        {
            var useCircuit = await simulator.ExpectAsync(MessageId.UseCircuitCode, token);
            simulator.Ack(100, useCircuit.Sequence);
            simulator.Send(MessageId.RegionHandshake, 101, HandshakeBody("Promoted Isle", 0));
            var reply = await simulator.ExpectAsync(MessageId.RegionHandshakeReply, token);
            simulator.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent, handle));
            simulator.Ack(103, reply.Sequence);
            await ExpectEventAsync<RegionEnteredEvent>(enteredReader, item => item.RegionHandle == handle);
        }

        private static byte[] CrossedRegionBody(string seed, ulong handle, Vector3 position, Guid? agent = null)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            writer.Write((agent ?? GridFixture.Agent).ToByteArray(bigEndian: true));
            writer.Write(GridFixture.Session.ToByteArray(bigEndian: true));
            writer.Write(IPAddress.Loopback.GetAddressBytes());
            var port = new byte[2];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(port, 9100);
            stream.Write(port);
            writer.Write(handle);
            var seedBytes = System.Text.Encoding.UTF8.GetBytes(seed);
            writer.Write(checked((ushort)(seedBytes.Length + 1)));
            writer.Write(seedBytes);
            writer.Write((byte)0);
            writer.Write(position.X);
            writer.Write(position.Y);
            writer.Write(position.Z);
            writer.Write(0f);
            writer.Write(1f);
            writer.Write(0f);
            return stream.ToArray();
        }

        private static byte[] TeleportFinishBody(string seed, ulong handle)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(7u);
            writer.Write(IPAddress.Loopback.GetAddressBytes());
            var port = new byte[2];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(port, 9100);
            stream.Write(port);
            writer.Write(handle);
            var seedBytes = System.Text.Encoding.UTF8.GetBytes(seed);
            writer.Write(checked((ushort)(seedBytes.Length + 1)));
            writer.Write(seedBytes);
            writer.Write((byte)0);
            writer.Write((byte)13);
            writer.Write(0u);
            return stream.ToArray();
        }
    }
}
