using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task TelehubInfoRequestSendsTheGodlikeCommandAndResolvesTheReply()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token, estateManager: true, simOwner: GridFixture.Session);
                var requesting = client.Regions.RequestTelehubInfoAsync(cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.EstateOwnerMessage, token);
                Assert.True(SimMessages.TryReadEstateOwnerMessage(request.Body, out var command));
                Assert.Equal("telehub", command.Method);
                Assert.Equal(Guid.Empty, command.Invoice);
                Assert.Equal(["info ui"], command.Parameters);

                var objectId = Guid.NewGuid();
                var position = new Vector3(10, 20, 30);
                var rotation = new Quaternion(0, 0, 0.3826834f, 0.9238795f);
                var firstSpawn = new Vector3(1, 2, 3);
                var secondSpawn = new Vector3(-1, -2, -3);
                var body = TelehubBody(objectId, "Hub", position, rotation, firstSpawn, secondSpawn);
                Assert.True(SimMessages.TryReadTelehubInfo(body, out var parsed));
                Assert.Equal(objectId, parsed.ObjectId);
                grid.Simulator.Send(MessageId.TelehubInfo, 240, body, PacketFlags.Reliable);
                var telehub = await requesting;
                Assert.NotNull(telehub);
                Assert.Equal(objectId, telehub!.ObjectId);
                Assert.Equal("Hub", telehub.Name);
                Assert.Equal(position, telehub.Position);
                Assert.Equal(rotation, telehub.Rotation);
                Assert.Equal([firstSpawn, secondSpawn], telehub.SpawnPoints);
                Assert.Equal(telehub, client.Regions.Telehub);

                // A null object id means the region has no telehub; the request resolves null and clears the cache.
                var clearing = client.Regions.RequestTelehubInfoAsync(cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.EstateOwnerMessage, token);
                grid.Simulator.Send(MessageId.TelehubInfo, 241,
                    TelehubBody(Guid.Empty, "", Vector3.Zero, Quaternion.Identity), PacketFlags.Reliable);
                Assert.Null(await clearing);
                Assert.Null(client.Regions.Telehub);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TelehubEditingCommandsSendTheViewerParameters()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;

            using (var grid = new NameGrid(GridFixture.Agent, "fixturebot"))
            {
                await using var client = grid.CreateClient(enableDisplayNames: false);
                try
                {
                    await grid.ConnectAsync(client, token, estateManager: true, simOwner: GridFixture.Session);
                    await AssertTelehubCommandAsync(grid, token, () => client.Regions.ConnectTelehubAsync(99,
                        cancellationToken: token), "connect", "99");
                    await AssertTelehubCommandAsync(grid, token, () => client.Regions.DisconnectTelehubAsync(
                        cancellationToken: token), "delete");
                    await AssertTelehubCommandAsync(grid, token, () => client.Regions.AddTelehubSpawnPointAsync(42,
                        cancellationToken: token), "spawnpoint add", "42");
                    await AssertTelehubCommandAsync(grid, token, () => client.Regions.RemoveTelehubSpawnPointAsync(3,
                        cancellationToken: token), "spawnpoint remove", "3");
                    await AssertTelehubCommandAsync(grid, token, () => client.Regions.ConnectTelehubAsync(
                        cancellationToken: token), "connect");

                    await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                        client.Regions.ConnectTelehubAsync(0, cancellationToken: token));
                    await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                        client.Regions.RemoveTelehubSpawnPointAsync(-1, cancellationToken: token));
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }

            using (var grid = new NameGrid(GridFixture.Agent, "fixturebot"))
            {
                await using var client = grid.CreateClient(enableDisplayNames: false);
                try
                {
                    // Without estate rights none of the telehub commands can be sent.
                    await grid.ConnectAsync(client, token);
                    var denied = await Assert.ThrowsAsync<EstateException>(() =>
                        client.Regions.ConnectTelehubAsync(99, cancellationToken: token));
                    Assert.Equal("EstatePermissionRequired", denied.Code);
                    Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.EstateOwnerMessage,
                        TimeSpan.FromMilliseconds(200), token));
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }
        }

        private static async Task AssertTelehubCommandAsync(NameGrid grid, CancellationToken token, Func<Task> send,
            params string[] parameters)
        {
            await send();
            var packet = await grid.Simulator.ExpectAsync(MessageId.EstateOwnerMessage, token);
            Assert.True(SimMessages.TryReadEstateOwnerMessage(packet.Body, out var command));
            Assert.Equal("telehub", command.Method);
            Assert.Equal(Guid.Empty, command.Invoice);
            Assert.Equal(parameters, command.Parameters);
        }

        private static byte[] TelehubBody(Guid objectId, string name, Vector3 position, Quaternion rotation,
            params Vector3[] spawnPoints)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(objectId.ToByteArray(bigEndian: true));
            var nameBytes = Encoding.UTF8.GetBytes(name);
            writer.Write(checked((byte)(nameBytes.Length + 1)));
            writer.Write(nameBytes);
            writer.Write((byte)0);
            writer.Write(position.X);
            writer.Write(position.Y);
            writer.Write(position.Z);
            writer.Write(rotation.X);
            writer.Write(rotation.Y);
            writer.Write(rotation.Z);
            writer.Write(rotation.W);
            writer.Write(checked((byte)spawnPoints.Length));
            foreach (var spawn in spawnPoints)
            {
                writer.Write(spawn.X);
                writer.Write(spawn.Y);
                writer.Write(spawn.Z);
            }

            return stream.ToArray();
        }
    }
}
