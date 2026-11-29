using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task SimulatorErrorPublishesCodeTokenSystemAndMessage()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var errors = client.Subscribe<SimulatorErrorEvent>();
            await using var reader = errors.ReadAllAsync(token).GetAsyncEnumerator(token);
            var id = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.Error, 104, ErrorBody(id, 503, "token", "message/handler", "Fixture failure"), PacketFlags.Reliable);
                var error = await ExpectEventAsync<SimulatorErrorEvent>(reader, _ => true);
                Assert.Equal(503, error.Code);
                Assert.Equal("token", error.Token);
                Assert.Equal(id, error.Id);
                Assert.Equal("message/handler", error.System);
                Assert.Equal("Fixture failure", error.Message);
                Assert.Empty(error.Data);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AssetUploadCompletePublishesTheLegacyResult()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var uploads = client.Subscribe<AssetUploadCompletedEvent>();
            await using var reader = uploads.ReadAllAsync(token).GetAsyncEnumerator(token);
            var asset = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var body = new byte[18];
                asset.TryWriteBytes(body, bigEndian: true, out _);
                body[16] = 10;
                body[17] = 1;
                grid.Simulator.Send(MessageId.AssetUploadComplete, 104, body, PacketFlags.Reliable);
                var result = await ExpectEventAsync<AssetUploadCompletedEvent>(reader, _ => true);
                Assert.Equal(asset, result.AssetId);
                Assert.Equal(10, result.AssetType);
                Assert.True(result.Success);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] ErrorBody(Guid id, int code, string token, string system, string message)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(code);
            WriteErrorString8(writer, token);
            writer.Write(id.ToByteArray(bigEndian: true));
            WriteErrorString8(writer, system);
            WriteErrorString16(writer, message);
            writer.Write((ushort)0);
            return stream.ToArray();
        }

        private static void WriteErrorString8(BinaryWriter writer, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            writer.Write(checked((byte)(bytes.Length + 1)));
            writer.Write(bytes);
            writer.Write((byte)0);
        }

        private static void WriteErrorString16(BinaryWriter writer, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            writer.Write(checked((ushort)(bytes.Length + 1)));
            writer.Write(bytes);
            writer.Write((byte)0);
        }
    }
}
