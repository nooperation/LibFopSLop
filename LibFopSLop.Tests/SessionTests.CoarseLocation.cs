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
