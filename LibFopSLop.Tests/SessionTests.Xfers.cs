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
                Assert.Equal(1, request.Body[filePathOffset + 1]); // DeleteOnCompletion: the offered mute file is temporary
                Assert.Equal(0, request.Body[filePathOffset + 2]);
                Assert.Equal(Guid.Empty, new Guid(request.Body.AsSpan(filePathOffset + 3, 16), bigEndian: true));
                Assert.Equal((ushort)0xFFFF, BinaryPrimitives.ReadUInt16LittleEndian(request.Body.AsSpan(filePathOffset + 19)));

                var payload = Encoding.UTF8.GetBytes("1 11111111-2222-3333-4444-555555555555 Muted Resident|8\n2 22222222-2222-3333-4444-555555555555 Object Name|0\n");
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
                Assert.Equal(8u, entries[0].Flags);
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

        [Fact]
        public async Task DownloadFileAllowsNonePathForAnInitiateDownloadFollowUp()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var downloading = client.Xfers.DownloadFileAsync("terrain.raw", XferPath.None, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestXfer, token);
                var id = BinaryPrimitives.ReadUInt64LittleEndian(request.Body);
                var nameLength = request.Body[sizeof(ulong)];
                var pathOffset = sizeof(ulong) + 1 + nameLength;
                Assert.Equal((byte)XferPath.None, request.Body[pathOffset]);
                Assert.Equal(0, request.Body[pathOffset + 1]);
                Assert.Equal(0, request.Body[pathOffset + 2]);

                var payload = Encoding.UTF8.GetBytes("RAW terrain placeholder");
                SendXfer(grid, id, packet: 0, last: true, payload.Length, payload);
                Assert.Equal(payload, await downloading);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ServedFileIsChunkedConfirmedAndReported()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var content = new byte[2500];
                for (var index = 0; index < content.Length; index++)
                {
                    content[index] = (byte)(index * 7);
                }

                using var served = client.Subscribe<XferServedEvent>();
                await using var servedReader = served.ReadAllAsync(token).GetAsyncEnumerator(token);
                var serving = client.Xfers.ServeFileAsync("terrain.raw", content, token);
                var id = 0x1122_3344_5566_7788UL;
                grid.Simulator.Send(MessageId.RequestXfer, 400, RequestXferBody(id, "terrain.raw", XferPath.None, useBigPackets: false));

                var first = await grid.Simulator.ExpectAsync(MessageId.SendXferPacket, token);
                Assert.False(first.Flags.HasFlag(PacketFlags.Reliable));
                var (firstId, firstPacket, firstData) = ReadSendXfer(first);
                Assert.Equal((id, 0u), (firstId, firstPacket));
                Assert.Equal(content.Length, BinaryPrimitives.ReadInt32LittleEndian(firstData));
                Assert.Equal(content.AsSpan(0, 1000).ToArray(), firstData.AsSpan(sizeof(int)).ToArray());

                grid.Simulator.Send(MessageId.ConfirmXferPacket, 401, SimMessages.ConfirmXferPacket(id, 0));
                var second = await grid.Simulator.ExpectAsync(MessageId.SendXferPacket, token);
                var (_, secondPacket, secondData) = ReadSendXfer(second);
                Assert.Equal(1u, secondPacket);
                Assert.Equal(content.AsSpan(1000, 1000).ToArray(), secondData);

                grid.Simulator.Send(MessageId.ConfirmXferPacket, 402, SimMessages.ConfirmXferPacket(id, 1));
                var third = await grid.Simulator.ExpectAsync(MessageId.SendXferPacket, token);
                var (_, thirdPacket, thirdData) = ReadSendXfer(third);
                Assert.Equal(2u, thirdPacket & 0x0FFF_FFFFu);
                Assert.True((thirdPacket & 0x8000_0000u) != 0);
                Assert.Equal(content.AsSpan(2000, 500).ToArray(), thirdData);

                grid.Simulator.Send(MessageId.ConfirmXferPacket, 403, SimMessages.ConfirmXferPacket(id, 2));
                await serving.WaitAsync(token);
                var completed = await ExpectEventAsync<XferServedEvent>(servedReader, item => item.XferId == id);
                Assert.Equal(("terrain.raw", content.Length), (completed.FileName, completed.BytesSent));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ServedFileHonorsTheBigPacketRequest()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var content = new byte[SimMessages.XferLargePayload + 320];
                var serving = client.Xfers.ServeFileAsync("big.raw", content, token);
                var id = 0xABCD_EF01_2345_6789UL;
                grid.Simulator.Send(MessageId.RequestXfer, 410, RequestXferBody(id, "big.raw", XferPath.None, useBigPackets: true));

                var first = await grid.Simulator.ExpectAsync(MessageId.SendXferPacket, token);
                var (_, packet, data) = ReadSendXfer(first);
                Assert.Equal(0u, packet);
                Assert.Equal(SimMessages.XferLargePayload + sizeof(int), data.Length);
                grid.Simulator.Send(MessageId.ConfirmXferPacket, 411, SimMessages.ConfirmXferPacket(id, 0));

                var second = await grid.Simulator.ExpectAsync(MessageId.SendXferPacket, token);
                var (_, secondPacket, secondData) = ReadSendXfer(second);
                Assert.True((secondPacket & 0x8000_0000u) != 0);
                Assert.Equal(320, secondData.Length);
                grid.Simulator.Send(MessageId.ConfirmXferPacket, 412, SimMessages.ConfirmXferPacket(id, 1));
                await serving.WaitAsync(token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ServedFileRetransmitsUnconfirmedPacketsThenAborts()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var serving = client.Xfers.ServeFileAsync("retry.raw", new byte[64], token);
                var id = 0x0F0E_0D0C_0B0A_0908UL;
                grid.Simulator.Send(MessageId.RequestXfer, 420, RequestXferBody(id, "retry.raw", XferPath.None, useBigPackets: false));
                await grid.Simulator.ExpectAsync(MessageId.SendXferPacket, token);

                // LL_PACKET_TIMEOUT is 3 s; the viewer resends the unconfirmed packet and aborts after more than
                // ten retries with LL_ERR_TCP_TIMEOUT.
                for (var retry = 0; retry < 11; retry++)
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(3));
                    var resent = await grid.Simulator.ExpectAsync(MessageId.SendXferPacket, token);
                    Assert.Equal(0u, SimMessages.XferPacketNumber(ReadSendXfer(resent).Packet));
                }

                grid.Clock.Advance(TimeSpan.FromSeconds(3));
                var abort = await grid.Simulator.ExpectAsync(MessageId.AbortXfer, token);
                Assert.Equal(id, BinaryPrimitives.ReadUInt64LittleEndian(abort.Body));
                Assert.Equal(SimMessages.XferTcpTimeout, BinaryPrimitives.ReadInt32LittleEndian(abort.Body.AsSpan(sizeof(ulong))));
                var error = await Assert.ThrowsAsync<XferException>(() => serving);
                Assert.Equal("XferTcpTimeout", error.Code);
                Assert.Equal(SimMessages.XferTcpTimeout, error.Result);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task UnregisteredOrCachedAssetRequestsAreRefusedLikeTheViewer()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var cachedId = 0x1111_2222_3333_4444UL;
                grid.Simulator.Send(MessageId.RequestXfer, 430, RequestXferBody(cachedId, "asset.bin", XferPath.Cache,
                    useBigPackets: false, vFileId: Guid.NewGuid()));
                var abort = await grid.Simulator.ExpectAsync(MessageId.AbortXfer, token);
                Assert.Equal(cachedId, BinaryPrimitives.ReadUInt64LittleEndian(abort.Body));
                Assert.Equal(SimMessages.XferFileNotFound, BinaryPrimitives.ReadInt32LittleEndian(abort.Body.AsSpan(sizeof(ulong))));

                // An unapproved LL_PATH_NONE file name is ignored without a reply (validateFileForTransfer).
                grid.Simulator.Send(MessageId.RequestXfer, 431, RequestXferBody(0x5555_6666_7777_8888UL, "other.raw", XferPath.None, useBigPackets: false));
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.AbortXfer, TimeSpan.FromMilliseconds(200), token));
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.SendXferPacket, TimeSpan.FromMilliseconds(200), token));

                // A cache-path name that fails verify_cache_filename is also ignored.
                grid.Simulator.Send(MessageId.RequestXfer, 432, RequestXferBody(0x9999_AAAA_BBBB_CCCCUL, "../escape.tmp", XferPath.Cache, useBigPackets: false));
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.AbortXfer, TimeSpan.FromMilliseconds(200), token));
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.SendXferPacket, TimeSpan.FromMilliseconds(200), token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] RequestXferBody(ulong id, string fileName, XferPath path, bool useBigPackets, Guid? vFileId = null,
            short vFileType = -1)
        {
            var name = Encoding.UTF8.GetBytes(fileName);
            var body = new byte[sizeof(ulong) + sizeof(byte) + name.Length + 1 + sizeof(byte) * 3 + 16 + sizeof(short)];
            var offset = 0;
            BinaryPrimitives.WriteUInt64LittleEndian(body, id);
            offset += sizeof(ulong);
            body[offset++] = checked((byte)(name.Length + 1));
            name.CopyTo(body.AsSpan(offset));
            offset += name.Length;
            body[offset++] = 0;
            body[offset++] = (byte)path;
            body[offset++] = 0; // DeleteOnCompletion
            body[offset++] = (byte)(useBigPackets ? 1 : 0);
            (vFileId ?? Guid.Empty).TryWriteBytes(body.AsSpan(offset), bigEndian: true, out _);
            offset += 16;
            BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(offset), vFileType);
            return body;
        }

        private static (ulong Id, uint Packet, byte[] Data) ReadSendXfer(Packet packet)
        {
            var id = BinaryPrimitives.ReadUInt64LittleEndian(packet.Body);
            var number = BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(sizeof(ulong)));
            var length = BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(sizeof(ulong) + sizeof(uint)));
            var data = packet.Body.AsSpan(sizeof(ulong) + sizeof(uint) + sizeof(ushort), length).ToArray();
            return (id, number, data);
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

        private static void SendXfer(NameGrid grid, ulong id, uint packet, bool last, int declaredSize, byte[] payload, uint sequence = 200)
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
            grid.Simulator.Send(MessageId.SendXferPacket, sequence + packet, framed, PacketFlags.Reliable);
        }
    }
}
