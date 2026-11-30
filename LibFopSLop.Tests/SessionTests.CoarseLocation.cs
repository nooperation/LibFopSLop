using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task CoarseLocationsPublishTheWholePictureIncludingTrackedPrey()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var first = Guid.Parse("11111111-2222-3333-4444-666666666666");
            var second = Guid.Parse("11111111-2222-3333-4444-777777777777");
            var prey = Guid.Parse("11111111-2222-3333-4444-888888888888");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<CoarseLocationsUpdatedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var body = CoarseLocationsBody([(10, 20, 5), (30, 40, 6), (50, 60, 7), (70, 80, 8)],
                    [GridFixture.Agent, first, prey, second], you: 0, preyIndex: 2);
                grid.Simulator.Send(MessageId.CoarseLocationUpdate, 105, body, PacketFlags.None);
                var update = await ExpectEventAsync<CoarseLocationsUpdatedEvent>(reader, item => item.Locations.Avatars.Count == 3);
                Assert.Equal(0, update.Locations.YouIndex);
                Assert.Equal(2, update.Locations.PreyIndex);
                Assert.Equal(new CoarseAvatarLocation(first, 30, 40, 6), update.Locations.Avatars[0]);
                Assert.Equal(new CoarseAvatarLocation(prey, 50, 60, 7), update.Locations.Avatars[1]);
                Assert.Equal(new CoarseAvatarLocation(second, 70, 80, 8), update.Locations.Avatars[2]);
                Assert.Equal(new CoarseAvatarLocation(prey, 50, 60, 7), update.Locations.Prey);
                Assert.Equal(3, client.Map.CoarseLocations.Avatars.Count);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CoarseLocationsReplaceThePreviousPictureAndIgnoreMalformedBodies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var other = Guid.Parse("11111111-2222-3333-4444-999999999999");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<CoarseLocationsUpdatedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.CoarseLocationUpdate, 105,
                    CoarseLocationsBody([(1, 2, 3), (4, 5, 6)], [GridFixture.Agent, other], you: 0, preyIndex: -1), PacketFlags.None);
                await ExpectEventAsync<CoarseLocationsUpdatedEvent>(reader, item => item.Locations.Avatars.Count == 1);
                grid.Simulator.Send(MessageId.CoarseLocationUpdate, 106,
                    CoarseLocationsBody([(9, 9, 9)], [other], you: -1, preyIndex: -1), PacketFlags.None);
                var replaced = await ExpectEventAsync<CoarseLocationsUpdatedEvent>(reader, item => item.Locations.Avatars.Count == 1 && item.Locations.Avatars[0].X == 9);
                Assert.Equal(-1, replaced.Locations.YouIndex);

                // A count/agent mismatch never replaces the last good picture.
                grid.Simulator.Send(MessageId.CoarseLocationUpdate, 107,
                    CoarseLocationsBody([(1, 1, 1), (2, 2, 2)], [other], you: -1, preyIndex: -1), PacketFlags.None);

                // The legacy AgentData-less form is accepted and has no ids.
                grid.Simulator.Send(MessageId.CoarseLocationUpdate, 108,
                    CoarseLocationsBody([(3, 3, 3)], [], you: -1, preyIndex: 0), PacketFlags.None);
                var legacy = await ExpectEventAsync<CoarseLocationsUpdatedEvent>(reader, item => item.Locations.Avatars.Count == 1 && item.Locations.Avatars[0].X == 3);
                Assert.Equal(Guid.Empty, legacy.Locations.Avatars[0].AgentId);
                Assert.Equal(new CoarseAvatarLocation(Guid.Empty, 3, 3, 3), legacy.Locations.Prey);
                Assert.Equal(1, client.Map.CoarseLocations.Avatars.Count);
                Assert.Equal(3, client.Map.CoarseLocations.Avatars[0].X);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void CoarseLocationParserRejectsOversizedAndTruncatedBodies()
        {
            var body = CoarseLocationsBody([(1, 2, 3), (4, 5, 6)], [GridFixture.Agent, GridFixture.Session], you: 0, preyIndex: -1);
            Assert.True(SimMessages.TryReadCoarseLocations(body, 512, out var parsed));
            Assert.Single(parsed.Avatars);
            Assert.False(SimMessages.TryReadCoarseLocations(body, 1, out _));
            Assert.False(SimMessages.TryReadCoarseLocations(body[..^3], 512, out _));
            Assert.False(SimMessages.TryReadCoarseLocations(new byte[] { 0 }, 512, out _));
        }

        [Fact]
        public async Task EmptyCoarseLocationUpdateClearsTheActivePicture()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var other = Guid.Parse("11111111-2222-3333-4444-aaaaaaaaaaaa");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<CoarseLocationsUpdatedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.CoarseLocationUpdate, 105,
                    CoarseLocationsBody([(4, 5, 6)], [other], you: -1, preyIndex: -1), PacketFlags.None);
                await ExpectEventAsync<CoarseLocationsUpdatedEvent>(reader, item => item.Locations.Avatars.Count == 1);

                grid.Simulator.Send(MessageId.CoarseLocationUpdate, 106,
                    CoarseLocationsBody([], [], you: -1, preyIndex: -1), PacketFlags.None);
                var cleared = await ExpectEventAsync<CoarseLocationsUpdatedEvent>(reader,
                    item => item.Locations.Avatars.Count == 0 && item.Locations.RegionHandle == GridFixture.RegionHandle);
                Assert.True(cleared.Locations.IsEmpty);
                Assert.True(client.Map.CoarseLocations.IsEmpty);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task NeighbourCoarseUpdatePublishesItsOwnRegionWithoutReplacingTheActivePicture()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var activeAvatar = Guid.Parse("11111111-2222-3333-4444-bbbbbbbbbbbb");
            var neighbourAvatar = Guid.Parse("11111111-2222-3333-4444-cccccccccccc");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<CoarseLocationsUpdatedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.CoarseLocationUpdate, 105,
                    CoarseLocationsBody([(1, 2, 3)], [activeAvatar], you: -1, preyIndex: -1), PacketFlags.None);
                await ExpectEventAsync<CoarseLocationsUpdatedEvent>(reader, item => item.Locations.Avatars.Count == 1
                    && item.Locations.RegionHandle == GridFixture.RegionHandle);

                grid.Simulator.Send(MessageId.EnableSimulator, 106, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                grid.Neighbor.Send(MessageId.CoarseLocationUpdate, 102,
                    CoarseLocationsBody([(7, 8, 9)], [neighbourAvatar], you: -1, preyIndex: -1), PacketFlags.None);
                var neighbour = await ExpectEventAsync<CoarseLocationsUpdatedEvent>(reader,
                    item => item.Locations.RegionHandle == NeighborHandle);
                Assert.Equal(new CoarseAvatarLocation(neighbourAvatar, 7, 8, 9), Assert.Single(neighbour.Locations.Avatars));
                Assert.Equal(activeAvatar, Assert.Single(client.Map.CoarseLocations.Avatars).AgentId);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EventQueueCoarseUpdateExcludesYouAndPreyAndPublishesTheTrackedGlobalPosition()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var you = GridFixture.Agent;
            var prey = Guid.Parse("11111111-2222-3333-4444-dddddddddddd");
            var other = Guid.Parse("11111111-2222-3333-4444-eeeeeeeeeeee");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var updates = client.Subscribe<CoarseLocationsUpdatedEvent>();
            using var tracked = client.Subscribe<FriendCoarseLocationEvent>();
            try
            {
                await grid.ConnectAsync(client, token);
                await using var updateReader = updates.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var trackedReader = tracked.ReadAllAsync(token).GetAsyncEnumerator(token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));
                var poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(2, $$"""
                    <map><key>message</key><string>CoarseLocationUpdate</string><key>body</key><map>
                    <key>Location</key><array>
                    <map><key>X</key><integer>10</integer><key>Y</key><integer>20</integer><key>Z</key><integer>5</integer></map>
                    <map><key>X</key><integer>30</integer><key>Y</key><integer>40</integer><key>Z</key><integer>6</integer></map>
                    <map><key>X</key><integer>50</integer><key>Y</key><integer>60</integer><key>Z</key><integer>7</integer></map>
                    </array>
                    <key>Index</key><array><map><key>You</key><integer>0</integer><key>Prey</key><integer>2</integer></map></array>
                    <key>AgentData</key><array>
                    <map><key>AgentID</key><uuid>{{you:D}}</uuid></map>
                    <map><key>AgentID</key><uuid>{{other:D}}</uuid></map>
                    <map><key>AgentID</key><uuid>{{prey:D}}</uuid></map>
                    </array></map></map>
                    """));
                var update = await ExpectEventAsync<CoarseLocationsUpdatedEvent>(updateReader,
                    item => item.Locations.RegionHandle == GridFixture.RegionHandle && item.Locations.Avatars.Count == 1);
                Assert.Equal(other, Assert.Single(update.Locations.Avatars).AgentId);
                Assert.Equal(new CoarseAvatarLocation(prey, 50, 60, 7), update.Locations.Prey);
                var global = update.Locations.PreyGlobalPosition!.Value;
                var gridX = GridFixture.RegionHandle >> 32;
                var gridY = GridFixture.RegionHandle & 0xFFFFFFFFUL;
                Assert.Equal((gridX * 256.0 + 50, gridY * 256.0 + 60, 28.0), global);
                var friend = await ExpectEventAsync<FriendCoarseLocationEvent>(trackedReader, item => item.PreyId == prey);
                Assert.Equal((GridFixture.RegionHandle, global.X, global.Y, global.Z),
                    (friend.RegionHandle, friend.GlobalX, friend.GlobalY, friend.GlobalZ));
                await grid.Polls.Reader.ReadAsync(token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] CoarseLocationsBody((byte X, byte Y, byte Z)[] locations, Guid[] agentIds, int you, int preyIndex)
        {
            var hasAgentData = agentIds.Length > 0;
            var body = new byte[1 + locations.Length * 3 + 4 + (hasAgentData ? 1 + agentIds.Length * 16 : 0)];
            body[0] = checked((byte)locations.Length);
            for (var index = 0; index < locations.Length; index++)
            {
                var offset = 1 + index * 3;
                body[offset] = locations[index].X;
                body[offset + 1] = locations[index].Y;
                body[offset + 2] = locations[index].Z;
            }

            var indexOffset = 1 + locations.Length * 3;
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(indexOffset), (short)you);
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(indexOffset + 2), (short)preyIndex);
            if (hasAgentData == true)
            {
                body[indexOffset + 4] = checked((byte)agentIds.Length);
                for (var index = 0; index < agentIds.Length; index++)
                {
                    agentIds[index].TryWriteBytes(body.AsSpan(indexOffset + 5 + index * 16), bigEndian: true, out _);
                }
            }

            return body;
        }
    }
}
