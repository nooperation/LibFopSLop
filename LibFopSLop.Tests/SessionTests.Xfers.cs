using System.Buffers.Binary;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task XferDownloadsFilePacketsAndConfirmsEachOne()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var downloading = client.Chat.DownloadServerMutesAsync("mute-list.txt", token);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestXfer, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                var id = BinaryPrimitives.ReadUInt64LittleEndian(request.Body);
                Assert.NotEqual(0UL, id);
                var pathOffset = sizeof(ulong);
                var nameLength = request.Body[pathOffset];
                var fileName = Encoding.UTF8.GetString(request.Body, pathOffset + 1, nameLength - 1);
                Assert.Equal("mute-list.txt", fileName);
                var filePathOffset = pathOffset + 1 + nameLength;
                Assert.Equal((byte)XferPath.Cache, request.Body[filePathOffset]);
                Assert.Equal(0, request.Body[filePathOffset + 1]);
                Assert.Equal(0, request.Body[filePathOffset + 2]);
                Assert.Equal(Guid.Empty, new Guid(request.Body.AsSpan(filePathOffset + 3, 16), bigEndian: true));
                Assert.Equal((ushort)0xFFFF, BinaryPrimitives.ReadUInt16LittleEndian(request.Body.AsSpan(filePathOffset + 19)));

                var payload = Encoding.UTF8.GetBytes("1 11111111-2222-3333-4444-555555555555 Muted Resident|15\n2 22222222-2222-3333-4444-555555555555 Object Name|0\n");
                SendXfer(grid, id, packet: 0, last: false, payload.Length, payload[..40]);
                var confirmOne = await grid.Simulator.ExpectAsync(MessageId.ConfirmXferPacket, token);
                Assert.Equal(id, BinaryPrimitives.ReadUInt64LittleEndian(confirmOne.Body));
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(confirmOne.Body.AsSpan(sizeof(ulong))));

                SendXfer(grid, id, packet: 1, last: true, payload.Length, payload[40..]);
                var confirmTwo = await grid.Simulator.ExpectAsync(MessageId.ConfirmXferPacket, token);
                Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(confirmTwo.Body.AsSpan(sizeof(ulong))));

                var entries = await downloading;
                Assert.Equal(2, entries.Count);
                Assert.Equal(Guid.Parse("11111111-2222-3333-4444-555555555555"), entries[0].Id);
                Assert.Equal("Muted Resident", entries[0].Name);
                Assert.Equal(ObjectMuteType.Agent, entries[0].Type);
                Assert.Equal(15u, entries[0].Flags);
                Assert.Equal(ObjectMuteType.Object, entries[1].Type);
                Assert.Equal(entries, client.Chat.ServerMutes);

                using var chats = client.Subscribe<NearbyChatEvent>();
                await using var chatReader = chats.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ChatFromSimulator, 300,
                    NearbyObjectChat(entries[0].Id, Guid.NewGuid(), "muted"), PacketFlags.None);
                var allowed = Guid.NewGuid();
                grid.Simulator.Send(MessageId.ChatFromSimulator, 301, NearbyObjectChat(allowed, allowed, "allowed"), PacketFlags.None);
                Assert.Equal("allowed", (await ExpectEventAsync<NearbyChatEvent>(chatReader, _ => true)).Text);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task XferIgnoresOutOfOrderPacketsAndAbortsOnCancel()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var downloading = client.Chat.DownloadServerMutesAsync("abort.txt", cancellation.Token);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestXfer, token);
                var id = BinaryPrimitives.ReadUInt64LittleEndian(request.Body);

                // A packet beyond the expected sequence is dropped without a confirmation.
                SendXfer(grid, id, packet: 2, last: false, 4, Encoding.UTF8.GetBytes("late"));
                grid.Simulator.Send(MessageId.StartPingCheck, 109, [1, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);

                await cancellation.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => downloading);
                var abort = await grid.Simulator.ExpectAsync(MessageId.AbortXfer, token);
                Assert.Equal(id, BinaryPrimitives.ReadUInt64LittleEndian(abort.Body));
                Assert.Equal(-1, BinaryPrimitives.ReadInt32LittleEndian(abort.Body.AsSpan(sizeof(ulong))));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task XferRejectsAnIncompleteFile()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var downloading = client.Chat.DownloadServerMutesAsync("short.txt", token);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestXfer, token);
                var id = BinaryPrimitives.ReadUInt64LittleEndian(request.Body);
                SendXfer(grid, id, packet: 0, last: true, 10, Encoding.UTF8.GetBytes("abc"));
                var error = await Assert.ThrowsAsync<XferException>(() => downloading);
                Assert.Equal("XferIncomplete", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task XferAbortFailsTheDownloadWithTheSimulatorResult()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var downloading = client.Chat.DownloadServerMutesAsync("revoked.txt", token);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestXfer, token);
                var id = BinaryPrimitives.ReadUInt64LittleEndian(request.Body);

                grid.Simulator.Send(MessageId.AbortXfer, 109, SimMessages.AbortXfer(id, 7), PacketFlags.Reliable);
                var error = await Assert.ThrowsAsync<XferException>(() => downloading);
                Assert.Equal("XferAborted", error.Code);
                Assert.Equal(7, error.Result);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task XferIgnoresPacketsLargerThanTheViewerLimit()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var downloading = client.Chat.DownloadServerMutesAsync("large.txt", token);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestXfer, token);
                var id = BinaryPrimitives.ReadUInt64LittleEndian(request.Body);

                var oversized = new byte[SimMessages.XferLargePayload + sizeof(int) + 1];
                BinaryPrimitives.WriteInt32LittleEndian(oversized, oversized.Length - sizeof(int));
                SendXferBody(grid, id, sequence: 200, packet: 0, last: true, oversized);

                // The oversized packet is dropped without a confirmation; a ping still round-trips.
                grid.Simulator.Send(MessageId.StartPingCheck, 110, [1, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);

                var payload = Encoding.UTF8.GetBytes("1 11111111-2222-3333-4444-555555555555 Name|1\n");
                var valid = new byte[sizeof(int) + payload.Length];
                BinaryPrimitives.WriteInt32LittleEndian(valid, payload.Length);
                payload.CopyTo(valid, sizeof(int));
                SendXferBody(grid, id, sequence: 201, packet: 0, last: true, valid);
                await grid.Simulator.ExpectAsync(MessageId.ConfirmXferPacket, token);
                var entries = await downloading;
                Assert.Single(entries);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static void SendXferBody(NameGrid grid, ulong id, uint sequence, uint packet, bool last, byte[] data)
        {
            var body = new byte[sizeof(ulong) + sizeof(uint) + sizeof(ushort) + data.Length];
            BinaryPrimitives.WriteUInt64LittleEndian(body, id);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(sizeof(ulong)), last ? packet | 0x8000_0000u : packet);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(sizeof(ulong) + sizeof(uint)), checked((ushort)data.Length));
            data.CopyTo(body, sizeof(ulong) + sizeof(uint) + sizeof(ushort));
            grid.Simulator.Send(MessageId.SendXferPacket, sequence, body, PacketFlags.Reliable);
        }

        [Fact]
        public void MuteListParserSkipsMalformedLines()
        {
            var bytes = Encoding.UTF8.GetBytes("# comment\n1 11111111-2222-3333-4444-555555555555 Name|1\r\nbroken line\r\n3 not-a-uuid Group|0\n");
            var entries = ClientSession.ParseMuteList(bytes);
            var entry = Assert.Single(entries);
            Assert.Equal("Name", entry.Name);
            Assert.Equal(ObjectMuteType.Agent, entry.Type);
            Assert.Equal(1u, entry.Flags);
        }

        private static void SendXfer(NameGrid grid, ulong id, uint packet, bool last, int declaredSize, byte[] payload)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(id);
            writer.Write(last ? packet | 0x8000_0000u : packet);
            if (packet == 0)
            {
                // The first packet starts with the declared total size, matching LLXfer::sendPacket.
                writer.Write(declaredSize);
            }

            writer.Write(payload);
            // The template writes Data as a Variable 2 field; the length includes the payload only.
            var body = stream.ToArray();
            var dataOffset = sizeof(ulong) + sizeof(uint);
            var dataLength = body.Length - dataOffset;
            var framed = new byte[dataOffset + sizeof(ushort) + dataLength];
            body.AsSpan(0, dataOffset).CopyTo(framed);
            BinaryPrimitives.WriteUInt16LittleEndian(framed.AsSpan(dataOffset), checked((ushort)dataLength));
            body.AsSpan(dataOffset).CopyTo(framed.AsSpan(dataOffset + sizeof(ushort)));
            grid.Simulator.Send(MessageId.SendXferPacket, (uint)(200 + packet), framed, PacketFlags.Reliable);
        }
    }
}
