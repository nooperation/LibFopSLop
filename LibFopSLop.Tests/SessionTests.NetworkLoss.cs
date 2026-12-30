using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ALineThatIsNeverConfirmedIsNamedAndOthersAreNot()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var lost = client.Subscribe<ChatDeliveryUnconfirmedEvent>();
            await using var reader = lost.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var friend = Guid.NewGuid();
                await client.Chat.SendNearbyAsync("heard", token);
                var heard = await grid.Simulator.ExpectAsync(MessageId.ChatFromViewer, token);
                grid.Simulator.Ack(200, heard.Sequence);
                await client.Chat.SendNearbyAsync("lost", NearbyChatKind.Whisper, 7, token);
                await client.Chat.SendDirectAsync(friend, "lost too", token);
                var next = reader.MoveNextAsync().AsTask();
                while (next.IsCompleted == false)
                {
                    grid.Clock.Advance(TimeSpan.FromMilliseconds(500));
                    await Task.Delay(5, token);
                }

                Assert.True(await next);
                Assert.Equal(new ChatDeliveryUnconfirmedEvent("lost", NearbyChatKind.Whisper, Guid.Empty, false, 7), reader.Current);
                Assert.True(await reader.MoveNextAsync());
                Assert.Equal(new ChatDeliveryUnconfirmedEvent("lost too", NearbyChatKind.Normal, friend), reader.Current);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ARegionThatAnswersLateIsStillEntered()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var entered = client.Subscribe<RegionEnteredEvent>();
                await using var reader = entered.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.TeleportFinish, 113, TeleportFinishBody(GridFixture.Seed.AbsoluteUri, FarRegionHandle), PacketFlags.Reliable);
                await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                for (var second = 0; second < 40; second++)
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.Delay(5, token);
                }

                await EnterPromotedRegionAsync(grid.Neighbor, reader, FarRegionHandle, token);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ANeighbourIsStillSpokenToAfterManyLostPackets()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var ready = client.Subscribe<NeighborRegionReadyEvent>();
            await using var readyReader = ready.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await ExpectEventAsync<NeighborRegionReadyEvent>(readyReader, item => item.RegionHandle == NeighborHandle);

                for (var round = 0; round < 6; round++)
                {
                    for (var i = 0; i < 50; i++)
                    {
                        await client.Agent.PauseAsync(token);
                    }

                    for (var second = 0; second < 6; second++)
                    {
                        grid.Clock.Advance(TimeSpan.FromSeconds(1));
                        await Task.Delay(20, token);
                    }
                }

                await client.Agent.ResumeAsync(token);
                await grid.Neighbor.ExpectAsync(MessageId.AgentResume, token);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AShortLossOfTheNetworkEndsNeitherTheSessionNorItsNeighbours()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var ready = client.Subscribe<NeighborRegionReadyEvent>();
            await using var readyReader = ready.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await ExpectEventAsync<NeighborRegionReadyEvent>(readyReader, item => item.RegionHandle == NeighborHandle);

                grid.Simulator.RefusesPackets = true;
                grid.Neighbor.RefusesPackets = true;
                for (var second = 0; second < 30; second++)
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.Delay(5, token);
                }

                await WaitForAsync(() => client.Diagnostics.GetCircuitHealth() is { RefusedSends: > 0, Silence.TotalSeconds: >= 25 }, token);
                grid.Simulator.RefusesPackets = false;
                grid.Neighbor.RefusesPackets = false;
                var pings = Task.WhenAll(
                    grid.Simulator.ExpectAsync(MessageId.StartPingCheck, token),
                    grid.Neighbor.ExpectAsync(MessageId.StartPingCheck, token));
                while (pings.IsCompleted == false)
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.Delay(5, token);
                }

                await pings;
                Assert.True(client.Diagnostics.GetSessionState().Connected);
                Assert.Equal([NeighborHandle], client.Regions.Neighbors);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        /// <summary>The region is still heard at the old address, but hears nothing any more.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ARegionThatTalksButDoesNotAnswerEndsTheSessionAfterAChangeOfAddress(bool answersPings)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var failures = client.Subscribe<ConnectionFailureEvent>();
            using var reading = CancellationTokenSource.CreateLinkedTokenSource(token);
            await using var reader = failures.ReadAllAsync(reading.Token).GetAsyncEnumerator(reading.Token);
            try
            {
                await grid.ConnectAsync(client, token);
                var failure = reader.MoveNextAsync().AsTask();
                client.Diagnostics.ChangeAddress(reopen: false, look: true);
                uint sequence = 200;
                for (var second = 0; second < 20 && failure.IsCompleted == false; second++)
                {
                    grid.Simulator.Send(MessageId.CoarseLocationUpdate, sequence++, CoarseLocationsBody([(1, 2, 3)], [GridFixture.Agent], you: 0, preyIndex: -1), PacketFlags.None);
                    if (answersPings)
                    {
                        for (var ping = 0; ping < 12; ping++)
                        {
                            grid.Simulator.Send(MessageId.CompletePingCheck, sequence++, [(byte)ping], PacketFlags.None);
                        }
                    }

                    await Task.Delay(20, token);
                    grid.Clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.Delay(20, token);
                }

                if (answersPings)
                {
                    Assert.False(failure.IsCompleted);
                    Assert.True(client.Diagnostics.GetSessionState().Connected);
                    await reading.CancelAsync();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => failure);
                }
                else
                {
                    Assert.True(await failure.WaitAsync(token));
                    Assert.Equal("NetworkAddressChanged", reader.Current.Code);
                }
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        /// <summary>Silence alone may pass; a region that has let go of the agent has no seed for it any more.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ASilentRegionWithoutTheAgentsSeedEndsTheSessionAtOnce(bool isSeedGone)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var failures = client.Subscribe<ConnectionFailureEvent>();
            using var reading = CancellationTokenSource.CreateLinkedTokenSource(token);
            await using var reader = failures.ReadAllAsync(reading.Token).GetAsyncEnumerator(reading.Token);
            try
            {
                await grid.ConnectAsync(client, token);
                var failure = reader.MoveNextAsync().AsTask();
                var before = grid.SeedRequests;
                grid.IsSeedGone = isSeedGone;
                for (var second = 0; second < 30 && failure.IsCompleted == false; second++)
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.Delay(20, token);
                }

                Assert.True(grid.SeedRequests > before);
                if (isSeedGone)
                {
                    Assert.True(await failure.WaitAsync(token));
                    Assert.Equal("AgentForgottenByRegion", reader.Current.Code);
                }
                else
                {
                    Assert.False(failure.IsCompleted);
                    Assert.True(client.Diagnostics.GetSessionState().Connected);
                    await reading.CancelAsync();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => failure);
                }
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        /// <summary>After a change of network a region answers the circuit's announcement, and pings, but has nothing more to say.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ARegionThatOnlyAnswersPingsHasLostTheAgent(bool knowsTheAgent)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var failures = client.Subscribe<ConnectionFailureEvent>();
            using var reading = CancellationTokenSource.CreateLinkedTokenSource(token);
            await using var reader = failures.ReadAllAsync(reading.Token).GetAsyncEnumerator(reading.Token);
            try
            {
                await grid.ConnectAsync(client, token);
                var failure = reader.MoveNextAsync().AsTask();
                var announced = grid.Simulator.ExpectAsync(MessageId.UseCircuitCode, token);
                for (var second = 0; second < 8; second++)
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.Delay(20, token);
                }

                Assert.False(announced.IsCompleted);
                for (var second = 0; second < 5; second++)
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.Delay(20, token);
                }

                uint sequence = 200;
                grid.Simulator.Ack(sequence++, (await announced).Sequence);
                if (knowsTheAgent)
                {
                    grid.Simulator.Send(MessageId.CoarseLocationUpdate, sequence++, CoarseLocationsBody([(1, 2, 3)], [GridFixture.Agent], you: 0, preyIndex: -1), PacketFlags.None);
                }

                for (var second = 0; second < 14 && failure.IsCompleted == false; second++)
                {
                    // The ids of the pings go up by one
                    for (var ping = 0; ping < 12; ping++)
                    {
                        grid.Simulator.Send(MessageId.CompletePingCheck, sequence++, [(byte)ping], PacketFlags.None);
                    }

                    await Task.Delay(20, token);
                    grid.Clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.Delay(20, token);
                }

                if (knowsTheAgent)
                {
                    Assert.False(failure.IsCompleted);
                    Assert.True(client.Diagnostics.GetSessionState().Connected);
                    await reading.CancelAsync();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => failure);
                }
                else
                {
                    Assert.True(await failure.WaitAsync(token));
                    Assert.Equal("NetworkAddressChanged", reader.Current.Code);
                }
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
