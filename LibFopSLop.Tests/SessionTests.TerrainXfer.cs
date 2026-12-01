using System.Buffers.Binary;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task RawTerrainUploadRegistersTheFileAndSendsTheEstateCommand()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token, estateManager: true, simOwner: GridFixture.Session);
                var content = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
                var uploading = client.Regions.UploadRawTerrainAsync("terrain.raw", content, token);

                var command = await grid.Simulator.ExpectAsync(MessageId.EstateOwnerMessage, token);
                Assert.True(SimMessages.TryReadEstateOwnerMessage(command.Body, out var estate));
                Assert.Equal("terrain", estate.Method);
                Assert.NotEqual(Guid.Empty, estate.Invoice);
                Assert.Equal(["upload filename", "terrain.raw"], estate.Parameters);

                // The registration must already exist when the simulator asks, exactly like expectFileForTransfer.
                var id = 0x0102_0304_0506_0708UL;
                grid.Simulator.Send(MessageId.RequestXfer, 500,
                    RequestXferBody(id, "terrain.raw", XferPath.None, useBigPackets: false));
                var sent = await grid.Simulator.ExpectAsync(MessageId.SendXferPacket, token);
                var (sentId, packet, data) = ReadSendXfer(sent);
                Assert.Equal(id, sentId);
                Assert.Equal(0u, SimMessages.XferPacketNumber(packet));
                Assert.True(SimMessages.IsLastXferPacket(packet) == true);
                Assert.Equal(content.Length, BinaryPrimitives.ReadInt32LittleEndian(data));
                Assert.Equal(content, data.AsSpan(sizeof(int)).ToArray());

                grid.Simulator.Send(MessageId.ConfirmXferPacket, 501, SimMessages.ConfirmXferPacket(id, 0));
                await uploading.WaitAsync(token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RawTerrainDownloadFollowsInitiateDownloadWithANonePathRequest()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token, estateManager: true, simOwner: GridFixture.Session);
                var downloading = client.Regions.DownloadRawTerrainAsync("/fixture/terrain.raw", token);

                var command = await grid.Simulator.ExpectAsync(MessageId.EstateOwnerMessage, token);
                Assert.True(SimMessages.TryReadEstateOwnerMessage(command.Body, out var estate));
                Assert.Equal("terrain", estate.Method);
                Assert.Equal(["download filename", "/fixture/terrain.raw"], estate.Parameters);

                var initiate = new List<byte>();
                initiate.AddRange(GridFixture.Agent.ToByteArray(bigEndian: true));
                AddString8(initiate, "sim-terrain.raw");
                AddString8(initiate, "/fixture/terrain.raw");
                grid.Simulator.Send(MessageId.InitiateDownload, 502, initiate.ToArray(), PacketFlags.None);

                var request = await grid.Simulator.ExpectAsync(MessageId.RequestXfer, token);
                var id = BinaryPrimitives.ReadUInt64LittleEndian(request.Body);
                var nameLength = request.Body[sizeof(ulong)];
                Assert.Equal("sim-terrain.raw",
                    Encoding.UTF8.GetString(request.Body, sizeof(ulong) + 1, nameLength - 1));
                var pathOffset = sizeof(ulong) + 1 + nameLength;
                Assert.Equal((byte)XferPath.None, request.Body[pathOffset]);

                var payload = new byte[4096];
                for (var index = 0; index < payload.Length; index++)
                {
                    payload[index] = (byte)(index * 11);
                }

                SendXfer(grid, id, packet: 0, last: true, payload.Length, payload);
                Assert.Equal(payload, await downloading);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RawTerrainTransfersRequireEstateRightsAndCleanUpTheRegistration()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var denied = await Assert.ThrowsAsync<EstateException>(() =>
                    client.Regions.UploadRawTerrainAsync("terrain.raw", new byte[8], token));
                Assert.Equal("EstatePermissionRequired", denied.Code);
                var deniedDownload = await Assert.ThrowsAsync<EstateException>(() =>
                    client.Regions.DownloadRawTerrainAsync("/fixture/terrain.raw", token));
                Assert.Equal("EstatePermissionRequired", deniedDownload.Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.EstateOwnerMessage,
                    TimeSpan.FromMilliseconds(200), token));

                // The abandoned upload registration must not answer a later one-shot RequestXfer.
                grid.Simulator.Send(MessageId.RequestXfer, 503,
                    RequestXferBody(0x1111_2222_3333_4444UL, "terrain.raw", XferPath.None, useBigPackets: false));
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.SendXferPacket,
                    TimeSpan.FromMilliseconds(200), token));
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.AbortXfer,
                    TimeSpan.FromMilliseconds(200), token));

                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Regions.UploadRawTerrainAsync("terrain.raw", ReadOnlyMemory<byte>.Empty, token));
                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Regions.UploadRawTerrainAsync("bad\0name", new byte[8], token));
                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Regions.DownloadRawTerrainAsync("", token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
