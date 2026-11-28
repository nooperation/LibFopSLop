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

        [Fact]
        public async Task ParcelInfoRequestResolvesTheTypedCurrentParcelLookup()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<ParcelInfoReceivedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var parcelId = new Guid("aaaa5555-6666-7777-8888-9999aaaabbbb");
                var requesting = client.Parcels.RequestParcelInfoAsync(parcelId, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ParcelInfoRequest, token);
                Assert.Equal(48, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(parcelId, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));

                grid.Simulator.Send(MessageId.ParcelInfoReply, 106, ParcelInfoBody(parcelId));
                var info = await requesting;
                Assert.Equal(parcelId, info.ParcelId);
                Assert.Equal(GridFixture.Session, info.OwnerId);
                Assert.Equal("Sandbox Island", info.SimName);
                Assert.Equal("Fixture parcel", info.Name);
                Assert.Equal("Fixture description", info.Description);
                Assert.Equal(1024, info.ActualArea);
                Assert.Equal(512, info.BillableArea);
                Assert.Equal((byte)3, info.Flags);
                Assert.Equal(1000f, info.GlobalPosition.X, 0.01f);
                Assert.Equal(2000f, info.GlobalPosition.Y, 0.01f);
                Assert.Equal(25.5f, info.GlobalPosition.Z, 0.01f);
                Assert.Equal(12.5f, info.Dwell, 0.01f);
                Assert.Equal(5000, info.SalePrice);
                Assert.Equal(7, info.AuctionId);
                var observed = await ExpectEventAsync<ParcelInfoReceivedEvent>(reader, item => item.Parcel.ParcelId == parcelId);
                Assert.Equal("Fixture parcel", observed.Parcel.Name);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] ParcelInfoBody(Guid parcelId)
        {
            var buffer = new List<byte>();
            buffer.AddRange(GridFixture.Agent.ToByteArray(bigEndian: true));
            buffer.AddRange(parcelId.ToByteArray(bigEndian: true));
            buffer.AddRange(GridFixture.Session.ToByteArray(bigEndian: true));
            AddString8ForParcelInfo(buffer, "Fixture parcel");
            AddString8ForParcelInfo(buffer, "Fixture description");
            AddInt32(buffer, 1024);
            AddInt32(buffer, 512);
            buffer.Add(3);
            AddSingle(buffer, 1000f);
            AddSingle(buffer, 2000f);
            AddSingle(buffer, 25.5f);
            AddString8ForParcelInfo(buffer, "Sandbox Island");
            buffer.AddRange(new Guid("bbbb5555-6666-7777-8888-9999aaaabbbb").ToByteArray(bigEndian: true));
            AddSingle(buffer, 12.5f);
            AddInt32(buffer, 5000);
            AddInt32(buffer, 7);
            return buffer.ToArray();
        }

        private static void AddString8ForParcelInfo(List<byte> buffer, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            buffer.Add((byte)(bytes.Length + 1));
            buffer.AddRange(bytes);
            buffer.Add(0);
        }

        private static void AddInt32(List<byte> buffer, int value)
        {
            var bytes = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
            buffer.AddRange(bytes);
        }

        private static void AddSingle(List<byte> buffer, float value)
        {
            var bytes = new byte[sizeof(float)];
            BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
            buffer.AddRange(bytes);
        }
    }
}
