using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task PublicApiGatesChatOnPeerConfirmationsAndMaintainsTheIdleCircuit()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var seedRequested = NewSignal();
            var grantSeed = NewSignal();
            using var http = new GridHttp(new StubHttpHandler(async (request, cancellation) =>
            {
                if (request.RequestUri == GridFixture.Seed)
                {
                    seedRequested.SetResult();
                    await grantSeed.Task.WaitAsync(cancellation);
                    return GridFixture.Ok("<llsd><map /></llsd>");
                }

                return GridFixture.Ok(GridFixture.LoginResponse());
            }));
            var simulator = new SimulatorFixture();
            var clock = new ManualClock();
            await using var client = new SecondLifeClient(new SessionServices(http.LoginAsync, http.GrantSeedAsync, _ => simulator, clock));
            await using var events = client.ReadEventsAsync(token).GetAsyncEnumerator();
            using var regions = client.Subscribe<RegionEnteredEvent>();
            await using var regionEvents = regions.ReadAllAsync(token).GetAsyncEnumerator(TestContext.Current.CancellationToken);
            var regionReceived = regionEvents.MoveNextAsync().AsTask();

            try
            {
                var connect = client.ConnectAsync("Example", "abc", cancellationToken: token);
                await ExpectEventAsync<ConnectionEvent>(events, update => update.Stage == ConnectionStage.LoginAccepted);
                await seedRequested.Task.WaitAsync(token);
                Assert.False(connect.IsCompleted);
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Chat.SendNearbyAsync("premature", token));

                grantSeed.SetResult();
                var opener = await simulator.ExpectAsync(MessageId.UseCircuitCode, token);
                simulator.Inject(Convert.FromHexString("80000000050000"));
                simulator.Inject(Convert.FromHexString("000000000600FF7F"));
                simulator.Ack(100, opener.Sequence);
                await simulator.ExpectAsync(MessageId.CompleteAgentMovement, token);
                Assert.False(connect.IsCompleted);

                const string RegionName = "Sandbox - Weapons testing (no damag";
                var nameBytes = Encoding.UTF8.GetBytes(RegionName + '\0');
                var regionHandshake = new byte[207 + nameBytes.Length];
                regionHandshake[5] = (byte)nameBytes.Length;
                nameBytes.CopyTo(regionHandshake, 6);
                simulator.Send(MessageId.RegionHandshake, 101, regionHandshake);
                var handshake = await simulator.ExpectAsync(MessageId.RegionHandshakeReply, token);
                simulator.Send(MessageId.AgentMovementComplete, 102, MovementBody(Guid.Empty));
                simulator.Send(MessageId.StartPingCheck, 103, [42, 0, 0, 0, 0], PacketFlags.None);
                Assert.Equal("*"u8.ToArray(), (await simulator.ExpectAsync(MessageId.CompletePingCheck, token)).Body);
                Assert.False(connect.IsCompleted);

                simulator.Send(MessageId.AgentMovementComplete, 105, MovementBody(GridFixture.Agent));
                await ExpectEventAsync<ConnectionEvent>(events, update => update.Stage == ConnectionStage.MovementConfirmed);
                // Viewers enter the world on AgentMovementComplete, without waiting for the handshake-reply ACK.
                await connect.WaitAsync(token);
                Assert.True(await regionReceived.WaitAsync(token));

                var inboundChat = Convert.FromHexString("045061740000112233445566778899AABBCCDDEEFFFFEEDDCCBBAA998877665544332211000101010000000000000000000000000300486900");
                simulator.Send(MessageId.ChatFromSimulator, 106, inboundChat);
                simulator.Send(MessageId.ChatFromSimulator, 106, inboundChat, PacketFlags.Reliable | PacketFlags.Resent);
                simulator.Ack(104, handshake.Sequence);
                await connect.WaitAsync(token);
                await ExpectEventAsync<ConnectionEvent>(events, update => update.Stage == ConnectionStage.RegionEntered);
                Assert.True(await regionReceived.WaitAsync(token));
                Assert.Equal(new RegionEnteredEvent(RegionName, GridFixture.RegionHandle), regionEvents.Current);
                await simulator.ExpectAsync(MessageId.AgentUpdate, token);

                var chat = await ExpectEventAsync<NearbyChatEvent>(events, _ => true);
                Assert.Equal(new NearbyChatEvent("Pat", GridFixture.Agent, GridFixture.Session, ChatSource.Agent, NearbyChatKind.Normal, ChatAudibility.Fully, "Hi", Vector3.Zero), chat);

                await client.Chat.SendNearbyAsync("Hello", token);
                var outbound = await simulator.ExpectAsync(MessageId.ChatFromViewer, token);
                Assert.True(outbound.Flags.HasFlag(PacketFlags.Reliable));
                Assert.Equal(Convert.FromHexString("060048656C6C6F000100000000"), outbound.Body[32..]);
                simulator.Ack(107, outbound.Sequence);
                Assert.Equal(1, (await ExpectEventAsync<ChatAcknowledgedEvent>(events, _ => true)).Count);

                clock.Advance(TimeSpan.FromSeconds(5));
                var idlePing = await simulator.ExpectAsync(MessageId.StartPingCheck, token);
                simulator.Send(MessageId.CompletePingCheck, 108, [idlePing.Body[0]], PacketFlags.None);
                await simulator.ExpectAsync(MessageId.AgentUpdate, token);
                simulator.Send(MessageId.StartPingCheck, 109, [77, 0, 0, 0, 0], PacketFlags.None);
                Assert.Equal("M"u8.ToArray(), (await simulator.ExpectAsync(MessageId.CompletePingCheck, token)).Body);

                var laterChat = (byte[])inboundChat.Clone();
                laterChat[^3] = (byte)'B';
                laterChat[^2] = (byte)'y';
                simulator.Send(MessageId.ChatFromSimulator, 113, laterChat);
                Assert.Equal("By", (await ExpectEventAsync<NearbyChatEvent>(events, _ => true)).Text);

                await client.Chat.SendNearbyAsync("caf\u00e9", token);
                var laterOutbound = await simulator.ExpectAsync(MessageId.ChatFromViewer, token);
                Assert.Equal(Convert.FromHexString("0600636166C3A9000100000000"), laterOutbound.Body[32..]);
                simulator.Ack(114, laterOutbound.Sequence);
                Assert.Equal(1, (await ExpectEventAsync<ChatAcknowledgedEvent>(events, _ => true)).Count);

                await client.Chat.SendNearbyAsync("Hi", NearbyChatKind.Normal, channel: 5, token);
                var channelOutbound = await simulator.ExpectAsync(MessageId.ChatFromViewer, token);
                Assert.Equal(Convert.FromHexString("03004869000105000000"), channelOutbound.Body[32..]);
                simulator.Ack(115, channelOutbound.Sequence);

                // The viewer's chat bar sends negative-channel chat as ScriptDialogReply addressed to the agent.
                await client.Chat.SendNearbyAsync("Neg", NearbyChatKind.Normal, channel: -9, token);
                var scriptChat = await simulator.ExpectAsync(MessageId.ScriptDialogReply, token);
                Assert.True((scriptChat.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(GridFixture.Agent, new Guid(scriptChat.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(scriptChat.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(GridFixture.Agent, new Guid(scriptChat.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(-9, BinaryPrimitives.ReadInt32LittleEndian(scriptChat.Body.AsSpan(48)));
                Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(scriptChat.Body.AsSpan(52)));
                Assert.Equal(4, scriptChat.Body[56]);
                Assert.Equal("Neg", Encoding.UTF8.GetString(scriptChat.Body, 57, 3));
                Assert.Equal(0, scriptChat.Body[60]);
                simulator.Ack(116, scriptChat.Sequence);

                // ButtonLabel is a Variable 1 field; the viewer clamps to 255 bytes including the terminator.
                await client.Chat.SendNearbyAsync(new string('x', 300), NearbyChatKind.Normal, channel: -10, token);
                var clampedChat = await simulator.ExpectAsync(MessageId.ScriptDialogReply, token);
                Assert.Equal(255, clampedChat.Body[56]);
                Assert.Equal(312, clampedChat.Body.Length);
                Assert.Equal(Enumerable.Repeat((byte)'x', 254), clampedChat.Body.AsSpan(57, 254).ToArray());
                Assert.Equal(0, clampedChat.Body[^1]);
                simulator.Ack(117, clampedChat.Sequence);

                var logout = client.DisconnectAsync(token);
                var request = await simulator.ExpectAsync(MessageId.LogoutRequest, token);
                simulator.Ack(110, request.Sequence);
                simulator.Send(MessageId.StartPingCheck, 111, [78, 0, 0, 0, 0], PacketFlags.None);
                await simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(logout.IsCompleted);

                simulator.Send(MessageId.LogoutReply, 112, LogoutBody());
                Assert.Equal(LogoutOutcome.PeerConfirmed, await logout);
                var logoutAck = await simulator.ExpectAsync(MessageId.PacketAck, token);
                Assert.Equal(Convert.FromHexString("0170000000"), logoutAck.Body);
                var report = await ExpectEventAsync<LogoutEvent>(events, _ => true);
                Assert.Equal(new CircuitObservations(21, true, true, true, false, true, 0, 0, 1, 0)
                {
                    MalformedDatagrams = 1,
                    DuplicateDatagrams = 1,
                    ExplicitAckDatagrams = 8,
                    PingDatagrams = 4,
                    OtherDatagrams = 3,
                }, report.Circuit);
            }
            finally
            {
                simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task StartupCancellationIsolatesASeedCompletionFromTheNextConnection()
        {
            using var deadline = Watchdog();
            using var firstCancellation = new CancellationTokenSource();
            using var secondCancellation = new CancellationTokenSource();
            var token = deadline.Token;
            var firstSeedStarted = NewSignal();
            var secondSeedStarted = NewSignal();
            var oldSeed = new TaskCompletionSource();
            var currentSeed = NewSignal();
            var cancelledSimulator = new SimulatorFixture();
            var simulator = new SimulatorFixture();
            var grants = 0;
            var openings = 0;
            var services = new SessionServices(
                (_, _, _, _) => Task.FromResult(GridFixture.Login()),
                (_, _) =>
                {
                    if (Interlocked.Increment(ref grants) == 1)
                    {
                        firstSeedStarted.SetResult();
                        return oldSeed.Task;
                    }

                    secondSeedStarted.SetResult();
                    return currentSeed.Task;
                },
                _ =>
                {
                    return Interlocked.Increment(ref openings) == 1 ? cancelledSimulator : simulator;
                },
                TimeProvider.System);
            await using var client = new SecondLifeClient(services);
            await using var events = client.ReadEventsAsync(token).GetAsyncEnumerator();

            try
            {
                var first = client.ConnectAsync("Example", "abc", cancellationToken: firstCancellation.Token);
                await firstSeedStarted.Task.WaitAsync(token);
                firstCancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(token));
                // The grid had made a session already, so it is told
                await cancelledSimulator.ExpectAsync(MessageId.UseCircuitCode, token);
                await cancelledSimulator.ExpectAsync(MessageId.LogoutRequest, token);
                cancelledSimulator.Send(MessageId.LogoutReply, 100, LogoutBody());
                Assert.Equal(LogoutOutcome.PeerConfirmed, await client.DisconnectAsync(token));
                await ExpectEventAsync<LogoutEvent>(events, _ => true);

                var second = client.ConnectAsync("Example", "abc", cancellationToken: secondCancellation.Token);
                await secondSeedStarted.Task.WaitAsync(token);
                // Complete the ignored HTTP operation only after the next session has started its own seed request.
                await Task.Run(() => oldSeed.SetResult(), token);
                Assert.Equal(1, Volatile.Read(ref openings));
                Assert.False(second.IsCompleted);

                currentSeed.SetResult();
                await simulator.ExpectAsync(MessageId.UseCircuitCode, token);
                Assert.Equal(2, Volatile.Read(ref openings));
                // The first events of a region are read before the session counts as connected
                Assert.False(second.IsCompleted);
                Assert.Empty(client.Objects.GetObserved());
                Assert.Equal(GridFixture.Agent, client.Avatar.Id);
                secondCancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(token));
                await simulator.ExpectAsync(MessageId.LogoutRequest, token);
                simulator.Send(MessageId.LogoutReply, 100, LogoutBody());
                Assert.Equal(LogoutOutcome.PeerConfirmed, await client.DisconnectAsync(token));
            }
            finally
            {
                oldSeed.TrySetResult();
                currentSeed.TrySetResult();
                simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LogoutReplyAcceptsBogusCredentialsAndPublishesItemIds()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var replies = client.Subscribe<LogoutReplyReceivedEvent>();
            await using var reader = replies.ReadAllAsync(token).GetAsyncEnumerator(token);
            var item = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var disconnect = client.DisconnectAsync(token);
                await grid.Simulator.ExpectAsync(MessageId.LogoutRequest, token);
                var body = new byte[49];
                Guid.NewGuid().TryWriteBytes(body, bigEndian: true, out _);
                Guid.NewGuid().TryWriteBytes(body.AsSpan(16), bigEndian: true, out _);
                body[32] = 1;
                item.TryWriteBytes(body.AsSpan(33), bigEndian: true, out _);
                grid.Simulator.Send(MessageId.LogoutReply, 104, body);
                var reply = await ExpectEventAsync<LogoutReplyReceivedEvent>(reader, _ => true);
                Assert.False(reply.CredentialsMatched);
                Assert.Equal(item, Assert.Single(reply.ItemIds));
                Assert.Equal(LogoutOutcome.PeerConfirmed, await disconnect);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MissingLogoutReplyTimesOutUnderSimulatedTime()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var clock = new ManualClock();
            var simulator = new SimulatorFixture();
            await using var client = new SecondLifeClient(new SessionServices((_, _, _, _) => Task.FromResult(GridFixture.Login()), (_, _) => Task.CompletedTask, _ => simulator, clock));

            try
            {
                var connect = client.ConnectAsync("Example", "abc", cancellationToken: token);
                await simulator.ExpectAsync(MessageId.UseCircuitCode, token);
                var logout = client.DisconnectAsync(token);
                await simulator.ExpectAsync(MessageId.LogoutRequest, token);
                var failure = await Assert.ThrowsAsync<ConnectionException>(() => connect.WaitAsync(token));
                Assert.Equal("DisconnectedDuringStartup", failure.Code);

                clock.Advance(TimeSpan.FromSeconds(6));

                Assert.Equal(LogoutOutcome.TimedOut, await logout);
            }
            finally
            {
                simulator.ClosePeer();
            }
        }

        private static TaskCompletionSource NewSignal()
        {
            return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private static CancellationTokenSource Watchdog()
        {
            var watchdog = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            watchdog.CancelAfter(TimeSpan.FromSeconds(30));
            return watchdog;
        }

        /// <summary>Waits for an ObjectChangedEvent for every id, in any order (updates from different circuits race).</summary>
        private static async Task ExpectObjectChangesAsync(IAsyncEnumerator<ClientEvent> events, params Guid[] objectIds)
        {
            var pending = new HashSet<Guid>(objectIds);
            while (pending.Count > 0)
            {
                var update = await ExpectEventAsync<ObjectChangedEvent>(events, item => pending.Contains(item.Object.Id));
                pending.Remove(update.Object.Id);
            }
        }

        private static async Task<T> ExpectEventAsync<T>(IAsyncEnumerator<ClientEvent> events, Predicate<T> match) where T : ClientEvent
        {
            while (await events.MoveNextAsync())
            {
                if (events.Current is T update && match(update))
                {
                    return update;
                }
            }

            throw new Xunit.Sdk.XunitException($"The event stream closed before the expected {typeof(T).Name}.");
        }

        private static byte[] MovementBody(Guid agent)
        {
            return MovementBody(agent, GridFixture.RegionHandle);
        }

        private static byte[] MovementBody(Guid agent, ulong regionHandle)
        {
            var body = new byte[70];
            agent.TryWriteBytes(body, bigEndian: true, out _);
            GridFixture.Session.TryWriteBytes(body.AsSpan(16), bigEndian: true, out _);
            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(56), regionHandle);
            return body;
        }

        private static byte[] LogoutBody()
        {
            var body = new byte[49];
            GridFixture.Agent.TryWriteBytes(body, bigEndian: true, out _);
            GridFixture.Session.TryWriteBytes(body.AsSpan(16), bigEndian: true, out _);
            body[32] = 1;
            return body;
        }
    }
}
