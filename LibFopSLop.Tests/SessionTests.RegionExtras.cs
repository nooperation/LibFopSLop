using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task EconomyDataIsCachedAndPublished()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<RegionEconomyEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);

                grid.Simulator.Send(MessageId.EconomyData, 106, EconomyBody(), PacketFlags.Reliable);
                var observed = await ExpectEventAsync<RegionEconomyEvent>(reader, item => item.Economy.PriceUpload == 10);
                Assert.Equal(15000, observed.Economy.ObjectCapacity);
                Assert.Equal(15000, observed.Economy.ObjectCount);
                Assert.Equal(10, observed.Economy.PriceUpload);
                Assert.Equal(100, observed.Economy.PriceGroupCreate);
                Assert.Equal(2.5f, observed.Economy.TeleportPriceExponent, 5);
                Assert.Equal(observed.Economy, client.Regions.Economy);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TelehubInfoPublishesTheHubAndSpawnPointsAndClearsOnNullHub()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<RegionTelehubEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);

                grid.Simulator.Send(MessageId.TelehubInfo, 106, TelehubBody(s_objectId, "Hub", new Vector3(128, 128, 25), [Vector3.Zero, new Vector3(1, 0, 0)]), PacketFlags.Reliable);
                var observed = await ExpectEventAsync<RegionTelehubEvent>(reader, item => item.Telehub.ObjectId == s_objectId);
                Assert.Equal("Hub", observed.Telehub.Name);
                Assert.Equal(new Vector3(128, 128, 25), observed.Telehub.Position);
                Assert.Equal(2, observed.Telehub.SpawnPoints.Count);
                Assert.Equal(new Vector3(1, 0, 0), observed.Telehub.SpawnPoints[1]);
                Assert.Equal(s_objectId, client.Regions.Telehub!.ObjectId);

                grid.Simulator.Send(MessageId.TelehubInfo, 107, TelehubBody(Guid.Empty, string.Empty, Vector3.Zero, []), PacketFlags.Reliable);
                var clearedDeadline = DateTime.UtcNow.AddSeconds(10);
                while (client.Regions.Telehub is not null && DateTime.UtcNow < clearedDeadline)
                {
                    await Task.Delay(5, token);
                }

                Assert.Null(client.Regions.Telehub);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task FeatureDisabledIsPublishedOnlyForThisAgent()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<FeatureDisabledEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var transaction = new Guid("12345678-1234-1234-1234-1234567890ab");

                grid.Simulator.Send(MessageId.FeatureDisabled, 106, FeatureDisabledBody("no economy", Guid.NewGuid(), transaction), PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.FeatureDisabled, 107, FeatureDisabledBody("upload disabled", GridFixture.Agent, transaction), PacketFlags.Reliable);
                var observed = await ExpectEventAsync<FeatureDisabledEvent>(reader, item => item.ErrorMessage == "upload disabled");
                Assert.Equal(GridFixture.Agent, observed.AgentId);
                Assert.Equal(transaction, observed.TransactionId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] EconomyBody()
        {
            var values = new (int Integer, float Single)[]
            {
                (15000, 0), (15000, 0), (0, 0), (0, 0), (0, 0), (0, 0), (0, 0), (0, 1.5f), (10, 0),
                (0, 0), (0, 0), (0, 2.5f), (0, 1f), (0, 0.5f), (0, 1f), (0, 0), (100, 0),
            };
            var body = new byte[values.Length * 4];
            for (var index = 0; index < values.Length; index++)
            {
                if (index == 7 || index == 11 || index == 12 || index == 13 || index == 14)
                {
                    BitConverter.TryWriteBytes(body.AsSpan(index * 4), values[index].Single);
                }
                else
                {
                    BitConverter.TryWriteBytes(body.AsSpan(index * 4), values[index].Integer);
                }
            }

            return body;
        }

        private static byte[] TelehubBody(Guid objectId, string name, Vector3 position, Vector3[] spawnPoints)
        {
            var nameBytes = System.Text.Encoding.UTF8.GetBytes(name);
            var nameSize = name.Length == 0 ? 1 : nameBytes.Length + 1;
            var body = new byte[16 + 1 + nameSize + 12 + 12 + 1 + spawnPoints.Length * 12];
            objectId.ToByteArray(bigEndian: true).CopyTo(body, 0);
            var offset = 16;
            body[offset++] = checked((byte)nameSize);
            nameBytes.CopyTo(body, offset);
            offset += nameBytes.Length;
            body[offset++] = 0;

            BitConverter.TryWriteBytes(body.AsSpan(offset), position.X);
            BitConverter.TryWriteBytes(body.AsSpan(offset + 4), position.Y);
            BitConverter.TryWriteBytes(body.AsSpan(offset + 8), position.Z);
            offset += 12;
            // TelehubRot is an LLQuaternion on the wire, which this codec reads as a normalized three-float vector.
            BitConverter.TryWriteBytes(body.AsSpan(offset), 0.6f);
            BitConverter.TryWriteBytes(body.AsSpan(offset + 4), 0f);
            BitConverter.TryWriteBytes(body.AsSpan(offset + 8), 0.8f);
            offset += 12;
            body[offset++] = checked((byte)spawnPoints.Length);
            foreach (var spawn in spawnPoints)
            {
                BitConverter.TryWriteBytes(body.AsSpan(offset), spawn.X);
                BitConverter.TryWriteBytes(body.AsSpan(offset + 4), spawn.Y);
                BitConverter.TryWriteBytes(body.AsSpan(offset + 8), spawn.Z);
                offset += 12;
            }

            return body;
        }

        private static byte[] FeatureDisabledBody(string message, Guid agent, Guid transaction)
        {
            var messageBytes = System.Text.Encoding.UTF8.GetBytes(message);
            var body = new byte[1 + messageBytes.Length + 1 + 16 + 16];
            body[0] = checked((byte)(messageBytes.Length + 1));
            messageBytes.CopyTo(body, 1);
            body[1 + messageBytes.Length] = 0;
            agent.ToByteArray(bigEndian: true).CopyTo(body, 2 + messageBytes.Length);
            transaction.ToByteArray(bigEndian: true).CopyTo(body, 18 + messageBytes.Length);
            return body;
        }
    }
}