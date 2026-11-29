using System.Buffers.Binary;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task EstateCovenantRequestIsSentAndTheReplyIsReturned()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var requesting = client.Parcels.GetCovenantAsync(token);
                var request = await grid.Simulator.ExpectAsync(MessageId.EstateCovenantRequest, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(32, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));

                var covenantId = new Guid("c0c0c0c0-1111-2222-3333-444444444444");
                var owner = new Guid("0000aaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                grid.Simulator.Send(MessageId.EstateCovenantReply, 106,
                    CovenantBody(covenantId, 1700000000, "Sandbox Island", owner), PacketFlags.Reliable);
                var covenant = await requesting;
                Assert.Equal(covenantId, covenant.CovenantId);
                Assert.Equal(1700000000u, covenant.CovenantTimestamp);
                Assert.Equal("Sandbox Island", covenant.EstateName);
                Assert.Equal(owner, covenant.EstateOwnerId);
                Assert.True(covenant.HasCovenant);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EstateCovenantWithoutACovenantAssetReportsNoCovenant()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<EstateCovenantEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.EstateCovenantReply, 106,
                    CovenantBody(Guid.Empty, 0, "No Covenant Estate", Guid.Empty), PacketFlags.Reliable);
                var observed = await ExpectEventAsync<EstateCovenantEvent>(reader, item => item.Covenant.EstateName == "No Covenant Estate");
                Assert.False(observed.Covenant.HasCovenant);
                Assert.Equal(Guid.Empty, observed.Covenant.CovenantId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EstateCovenantReplyStartsAndCachesTheAutomaticTransfer()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var covenantId = new Guid("c0c0c0c0-1111-2222-3333-444444444444");
            var text = "Automatic covenant text";
            try
            {
                await grid.ConnectAsync(client, token);
                using var texts = client.Subscribe<EstateCovenantTextEvent>();
                await using var reader = texts.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.EstateCovenantReply, 106,
                    CovenantBody(covenantId, 1700000000, "Sandbox Island", Guid.NewGuid()), PacketFlags.Reliable);
                var transfer = await grid.Simulator.ExpectAsync(MessageId.TransferRequest, token);
                var transferId = new Guid(transfer.Body.AsSpan(0, 16), bigEndian: true);
                var asset = NotecardCodec.Encode(text);
                grid.Simulator.Send(MessageId.TransferInfo, 107, TransferInfoBody(transferId, 2, 0, asset.Length, []),
                    PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.TransferPacket, 108, TransferPacketBody(transferId, 0, 1, asset),
                    PacketFlags.Reliable);
                var automatic = await ExpectEventAsync<EstateCovenantTextEvent>(reader, item => item.CovenantId == covenantId);
                Assert.Equal(text, automatic.Text);

                var reading = client.Parcels.GetCovenantTextAsync(token);
                await grid.Simulator.ExpectAsync(MessageId.EstateCovenantRequest, token);
                grid.Simulator.Send(MessageId.EstateCovenantReply, 109,
                    CovenantBody(covenantId, 1700000000, "Sandbox Island", Guid.NewGuid()), PacketFlags.Reliable);
                Assert.Equal(text, await reading);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.TransferRequest, TimeSpan.FromMilliseconds(200), token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EstateCovenantTextDownloadsThroughTheEstateTransferSource()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var covenantId = new Guid("c0c0c0c0-1111-2222-3333-444444444444");
            var text = "Covenant line one\nCovenant line two";
            try
            {
                await grid.ConnectAsync(client, token);
                var reading = client.Parcels.GetCovenantTextAsync(token);
                await grid.Simulator.ExpectAsync(MessageId.EstateCovenantRequest, token);
                grid.Simulator.Send(MessageId.EstateCovenantReply, 106,
                    CovenantBody(covenantId, 1700000000, "Sandbox Island", Guid.NewGuid()), PacketFlags.Reliable);

                var transfer = await grid.Simulator.ExpectAsync(MessageId.TransferRequest, token);
                Assert.Equal(66, transfer.Body.Length);
                var transferId = new Guid(transfer.Body.AsSpan(0, 16), bigEndian: true);
                Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(transfer.Body.AsSpan(16)));
                Assert.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(transfer.Body.AsSpan(20)));
                Assert.Equal(101f, BinaryPrimitives.ReadSingleLittleEndian(transfer.Body.AsSpan(24)));
                Assert.Equal(36, BinaryPrimitives.ReadUInt16LittleEndian(transfer.Body.AsSpan(28)));
                Assert.Equal(GridFixture.Agent, new Guid(transfer.Body.AsSpan(30, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(transfer.Body.AsSpan(46, 16), bigEndian: true));
                Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(transfer.Body.AsSpan(62)));

                var asset = NotecardCodec.Encode(text);
                grid.Simulator.Send(MessageId.TransferInfo, 107, TransferInfoBody(transferId, 2, 0, asset.Length, []),
                    PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.TransferPacket, 108, TransferPacketBody(transferId, 0, 1, asset),
                    PacketFlags.Reliable);
                Assert.Equal(text, await reading);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] TransferInfoBody(Guid id, int targetType, int status, int size, byte[] parameters)
        {
            var body = new byte[16 + 4 * sizeof(int) + sizeof(ushort) + parameters.Length];
            id.ToByteArray(bigEndian: true).CopyTo(body, 0);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(16), 2);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(20), targetType);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(24), status);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(28), size);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(32), checked((ushort)parameters.Length));
            parameters.CopyTo(body, 34);
            return body;
        }

        private static byte[] TransferPacketBody(Guid id, int packetNumber, int status, byte[] data)
        {
            var body = new byte[16 + 3 * sizeof(int) + sizeof(ushort) + data.Length];
            id.ToByteArray(bigEndian: true).CopyTo(body, 0);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(16), 2);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(20), packetNumber);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(24), status);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(28), checked((ushort)data.Length));
            data.CopyTo(body, 30);
            return body;
        }

        private static byte[] CovenantBody(Guid covenantId, uint timestamp, string estateName, Guid ownerId)
        {
            var nameBytes = System.Text.Encoding.UTF8.GetBytes(estateName);
            var body = new byte[16 + 4 + 1 + nameBytes.Length + 1 + 16];
            covenantId.ToByteArray(bigEndian: true).CopyTo(body, 0);
            BitConverter.TryWriteBytes(body.AsSpan(16), timestamp);
            body[20] = checked((byte)(nameBytes.Length + 1));
            nameBytes.CopyTo(body, 21);
            body[21 + nameBytes.Length] = 0;
            ownerId.ToByteArray(bigEndian: true).CopyTo(body, 22 + nameBytes.Length);
            return body;
        }
    }
}
