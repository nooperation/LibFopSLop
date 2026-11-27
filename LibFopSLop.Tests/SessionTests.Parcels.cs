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
        public async Task ParcelRequestUsesSelectedSequenceAndConfirmsMatchingReply()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<ParcelPropertiesReceivedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var requesting = client.Parcels.GetParcelAtAsync(new Vector3(101.5f, 63.25f, 25), token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                Assert.Equal(32 + sizeof(int) + 4 * sizeof(float) + sizeof(byte), request.Body.Length);
                Assert.Equal(-10000, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(32)));
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(36)));
                Assert.Equal(60f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(40)));
                Assert.Equal(104f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(44)));
                Assert.Equal(64f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(48)));
                Assert.Equal((byte)1, request.Body[52]);
                grid.Simulator.Send(MessageId.ParcelProperties, 105, ParcelPropertiesBody(sequenceId: -10000));
                var parcel = await requesting;
                Assert.Equal("Sandbox Island plot", parcel.Name);
                Assert.Equal(128, parcel.Area);
                Assert.True(parcel.AllowsFly);
                Assert.True(parcel.AllowsCreateObjects);
                Assert.False(parcel.UsesBanList);
                Assert.Equal(GridFixture.Session, parcel.OwnerId);
                Assert.Equal("music.example/stream", parcel.MusicUrl);
                Assert.Equal(parcel.Name, (await ExpectEventAsync<ParcelPropertiesReceivedEvent>(reader, item => item.Parcel.Name == "Sandbox Island plot")).Parcel.Name);
                Assert.Equal(parcel.Name, client.Parcels.Current!.Name);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelDwellRoundTripsAndParcelRejectsConcurrentOrOutOfRegionRequests()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var dwells = client.Subscribe<ParcelDwellReceivedEvent>();
                await using var reader = dwells.ReadAllAsync(token).GetAsyncEnumerator(token);
                var requesting = client.Parcels.GetDwellAsync(1234, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ParcelDwellRequest, token);
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(32)));
                grid.Simulator.Send(MessageId.ParcelDwellReply, 105, ParcelDwellBody(1234, 2.5f));
                var dwell = await requesting;
                Assert.Equal(2.5f, dwell.Dwell);
                Assert.Equal(2.5f, (await ExpectEventAsync<ParcelDwellReceivedEvent>(reader, item => item.Dwell.LocalId == 1234)).Dwell.Dwell);

                await Assert.ThrowsAnyAsync<ArgumentException>(() => client.Parcels.GetParcelAtAsync(new Vector3(300, 10, 0), token));
                var first = client.Parcels.GetParcelAtAsync(new Vector3(10, 10, 0), token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                var busy = await Assert.ThrowsAsync<ParcelException>(() => client.Parcels.GetParcelAtAsync(new Vector3(20, 20, 0), token));
                Assert.Equal("ParcelRequestInProgress", busy.Code);
                grid.Simulator.Send(MessageId.ParcelProperties, 106, ParcelPropertiesBody(sequenceId: -10000));
                Assert.Equal("Sandbox Island plot", (await first).Name);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] ParcelPropertiesBody(int sequenceId)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(1);
            writer.Write(sequenceId);
            writer.Write((byte)0);
            writer.Write(0);
            writer.Write(1);
            writer.Write(0);
            writer.Write(1234);
            writer.Write(GridFixture.Session.ToByteArray(bigEndian: true));
            writer.Write((byte)0);
            writer.Write(0u);
            writer.Write(1600000000);
            writer.Write(100);
            writer.Write(50);
            writer.Write(0f);
            writer.Write(0f);
            writer.Write(0f);
            writer.Write(128f);
            writer.Write(128f);
            writer.Write(0f);
            writer.Write(checked((ushort)8));
            writer.Write(new byte[8]);
            writer.Write(128);
            writer.Write((byte)1);
            writer.Write(15000);
            writer.Write(9000);
            writer.Write(64);
            writer.Write(40);
            writer.Write(30);
            writer.Write(10);
            writer.Write(20);
            writer.Write(5);
            writer.Write(1f);
            writer.Write(3600);
            writer.Write((1u << 0) | (1u << 6) | (1u << 25));
            writer.Write(0);
            foreach (var text in new[] { "Sandbox Island plot", "A fixture parcel", "music.example/stream", "http://media.example" })
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                writer.Write(checked((byte)bytes.Length));
                writer.Write(bytes);
            }

            writer.Write(Guid.Empty.ToByteArray(bigEndian: true));
            writer.Write((byte)0);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(0);
            writer.Write(0f);
            writer.Write((byte)0);
            writer.Write(Guid.Empty.ToByteArray(bigEndian: true));
            writer.Write(Guid.Empty.ToByteArray(bigEndian: true));
            writer.Write(new byte[24]);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            return stream.ToArray();
        }

        private static byte[] ParcelDwellBody(int localId, float dwell)
        {
            var body = new byte[16 + 4 + 16 + 4];
            GridFixture.Agent.TryWriteBytes(body.AsSpan(0), bigEndian: true, out _);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(16), localId);
            GridFixture.Session.TryWriteBytes(body.AsSpan(20), bigEndian: true, out _);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(36), dwell);
            return body;
        }
    }
}
