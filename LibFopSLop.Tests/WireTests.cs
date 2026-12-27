using LibFopSLop.Protocol.Udp;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class WireTests
    {
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void NearbyChatWritesKindOnChannelZero(byte kind)
        {
            var body = SimMessages.Chat(GridFixture.Agent, GridFixture.Session, "hi", kind);

            Assert.Equal(new byte[] { 3, 0, (byte)'h', (byte)'i', 0, kind, 0, 0, 0, 0 }, body[32..]);
        }

        [Fact]
        public void GroupInviteUsesOneRolePairAndReadsTheNetworkOrderFee()
        {
            var group = Guid.Parse("11111111-2222-3333-4444-555555555555");
            var invitee = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
            var body = SimMessages.InviteGroup(GridFixture.Agent, GridFixture.Session, group, invitee, Guid.Empty);

            Assert.Equal(Convert.FromHexString("1111111122223333444455555555555501AAAAAAAABBBBCCCCDDDDEEEEEEEEEEEE00000000000000000000000000000000"), body[32..]);
            var bucket = Convert.FromHexString("0000012C11111111222233334444555555555555");
            Assert.True(SimMessages.TryReadGroupInvitation(bucket, out var fee, out var role));
            Assert.Equal(300, fee);
            Assert.Equal(group, role);
            Assert.False(SimMessages.TryReadGroupInvitation(bucket.AsSpan(0, 19), out _, out _));
        }

        [Fact]
        public void GroupEjectEncodesOneEjectDataRow()
        {
            var group = Guid.Parse("11111111-2222-3333-4444-555555555555");
            var member = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
            var expected = Convert.FromHexString("11111111222233334444555555555555" + "01" + "AAAAAAAABBBBCCCCDDDDEEEEEEEEEEEE");

            var body = SimMessages.EjectGroupMember(GridFixture.Agent, GridFixture.Session, group, member);

            Assert.Equal(expected, body[32..]);
        }

        [Theory]
        [InlineData(true, "00000000")]
        [InlineData(false, "01000000")]
        public void GroupRoleMembershipEncodesOneRoleChangeRow(bool add, string change)
        {
            var group = Guid.Parse("11111111-2222-3333-4444-555555555555");
            var role = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");
            var member = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
            var expected = Convert.FromHexString("11111111222233334444555555555555" + "01" + "112233445566778899AABBCCDDEEFF00"
                + "AAAAAAAABBBBCCCCDDDDEEEEEEEEEEEE" + change);

            var body = SimMessages.GroupRoleMembership(GridFixture.Agent, GridFixture.Session, group, role, member, add);

            Assert.Equal(expected, body[32..]);
        }

        [Fact]
        public void GroupNoticePageReadsRowsAndRejectsMalformedBodies()
        {
            var header = new string('0', 64); // AgentID and GroupID are not used by the page decoder.
            const string row = "112233445566778899AABBCCDDEEFF00" + "04030201" + "0400426F7400" + "0300486900" + "0106";
            var body = Convert.FromHexString(header + "01" + row);

            Assert.True(SimMessages.TryReadGroupNoticePage(body, out var notices));
            var notice = Assert.Single(notices);
            Assert.Equal(new GroupNoticeSummary(Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00"), DateTimeOffset.FromUnixTimeSeconds(0x01020304), "Bot", "Hi", true, 6), notice);
            Assert.False(SimMessages.TryReadGroupNoticePage(body.AsSpan()[..^1], out _));
            Assert.False(SimMessages.TryReadGroupNoticePage(Convert.FromHexString(header + "02" + row), out _));
            Assert.False(SimMessages.TryReadGroupNoticePage(Convert.FromHexString(header + "01" + row + "FF"), out var trailing));
            Assert.Empty(trailing);
            Assert.False(SimMessages.TryReadGroupNoticePage(Convert.FromHexString(header + "01" + row[..^4] + "0206"), out _));

            var sentinel = Convert.FromHexString(header + "01" + new string('0', 52));
            Assert.True(SimMessages.TryReadGroupNoticePage(sentinel, out var empty));
            Assert.Empty(empty);
        }

        [Fact]
        public void DirectInstantMessageUsesCanonicalIdsAndBoundedStringFields()
        {
            var peer = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");
            var conversation = SimMessages.DirectConversation(GridFixture.Agent, peer);
            Assert.Equal(Guid.Parse("11331177-1133-11ff-1133-1177113311ff"), conversation);

            var message = new SimInstantMessage(GridFixture.Agent, peer, conversation, InstantDialog.Direct, "Bot", "hi", false);
            var body = SimMessages.InstantMessage(GridFixture.Agent, GridFixture.Session, message);

            Assert.Equal(Convert.FromHexString("112233445566778899AABBCCDDEEFF00"), body[33..49]);
            Assert.Equal(0, body[82]);
            Assert.Equal(Convert.FromHexString("04426F740003006869000100000000000000"), body[103..]);
            Assert.True(SimMessages.TryReadInstantMessage(body, out var parsed));
            Assert.Equal(message, parsed);
            Assert.False(SimMessages.TryReadInstantMessage(body.AsSpan(0, 112), out _));
        }

        [Fact]
        public void CircuitOpenerUsesNetworkSequenceAndCanonicalUuids()
        {
            var body = SimMessages.UseCircuit(GridFixture.CircuitCode, GridFixture.Agent, GridFixture.Session);

            var datagram = PacketCodec.Encode(MessageId.UseCircuitCode, 0x01020304, body, PacketFlags.Reliable);

            Assert.Equal(Convert.FromHexString("400102030400FFFF000312345678FFEEDDCCBBAA9988776655443322110000112233445566778899AABBCCDDEEFF"), datagram);
        }

        [Fact]
        public void ZeroCodingDoesNotCompressAppendedAcks()
        {
            // ID FF FF 00 95, four zeros in the body, then an uncompressed network-order ACK.
            var fixture = Convert.FromHexString("D00102030400FFFF00019500040002000301");

            var encoded = PacketCodec.Encode(MessageId.RegionHandshakeReply, 0x01020304, new byte[4], PacketFlags.Reliable, zeroCode: true, acks: [0x00020003]);

            // Isolated zeros in the ID cost one byte, but the four-byte run saves two.
            Assert.Equal(fixture, encoded);
            Assert.True(PacketCodec.TryDecode(fixture, out var decoded));
            Assert.Equal(MessageId.RegionHandshakeReply, decoded.Message);
            Assert.Equal(new byte[4], decoded.Body);
            Assert.Equal(new uint[] { 0x00020003 }, decoded.Acks);
        }

        [Fact]
        public void MediumFrequencyIdPrecedesOffsetPadding()
        {
            var fixture = Convert.FromHexString("000102030402FF06FACE7B");

            Assert.True(PacketCodec.TryDecode(fixture, out var decoded));

            Assert.Equal(0xFF06u, (uint)decoded.Message);
            Assert.Equal(0x01020304u, decoded.Sequence);
            Assert.Equal("{"u8.ToArray(), decoded.Body);
        }

        [Theory]
        [InlineData("000000000100FFFF00")]
        [InlineData("8000000001000100")]
        [InlineData("1000000001000102")]
        [InlineData("0000000001020142")]
        public void MalformedFrameIsRejected(string hex)
        {
            Assert.False(PacketCodec.TryDecode(Convert.FromHexString(hex), out _));
        }

        [Fact]
        public void StartupRetryUsesOriginalSequenceAndStopsOnStandaloneAck()
        {
            var circuit = new ReliableCircuit();
            var sequence = circuit.Send(MessageId.UseCircuitCode, new byte[36], true, false, TimeSpan.Zero);
            var initial = Dequeue(circuit);

            circuit.Tick(TimeSpan.FromMilliseconds(1999));
            Assert.False(circuit.TryDequeue(out _));
            circuit.Tick(TimeSpan.FromSeconds(2));
            var retry = Dequeue(circuit);

            Assert.Equal(0x60, retry[0]);
            Assert.Equal(initial[1..], retry[1..]);
            Assert.True(circuit.Receive(Convert.FromHexString("000000000900FFFFFFFB0101000000"), out _));
            Assert.False(circuit.IsPending(sequence));
            circuit.Tick(TimeSpan.FromMinutes(1));
            Assert.False(circuit.TryDequeue(out _));
            Assert.False(circuit.TryGetExpired(out _));
        }

        [Fact]
        public void AStartupPacketIsTriedForTwentySeconds()
        {
            var circuit = new ReliableCircuit();
            var sequence = circuit.Send(MessageId.UseCircuitCode, new byte[36], true, false, TimeSpan.Zero);
            var sent = 0;
            for (var second = 0; second < 20; second++)
            {
                circuit.Tick(TimeSpan.FromSeconds(second));
                while (circuit.TryDequeue(out _))
                {
                    sent++;
                }
            }

            Assert.Equal(10, sent);
            Assert.True(circuit.IsPending(sequence));
            circuit.Tick(TimeSpan.FromSeconds(20));
            Assert.True(circuit.TryGetExpired(out _));
        }

        [Fact]
        public void ASlowConnectionWaitsLongerBeforeItRepeats()
        {
            var circuit = new ReliableCircuit();
            circuit.Ping(1, TimeSpan.FromSeconds(1));
            Dequeue(circuit);
            circuit.CompletePing(1, TimeSpan.FromMilliseconds(1600));
            circuit.Send(MessageId.MoneyBalanceRequest, new byte[32], true, false, TimeSpan.FromSeconds(2));
            Dequeue(circuit);

            circuit.Tick(TimeSpan.FromMilliseconds(4900));
            Assert.False(circuit.TryDequeue(out _));
            circuit.Tick(TimeSpan.FromMilliseconds(5000));
            Dequeue(circuit);
        }

        [Fact]
        public void CustomRetryBudgetControlsRetransmitAndExpiration()
        {
            var circuit = new ReliableCircuit();
            var sequence = circuit.Send(MessageId.MoneyBalanceRequest, new byte[32], true, false, TimeSpan.Zero, maxRetries: 1);
            Dequeue(circuit);

            circuit.Tick(TimeSpan.FromSeconds(1));
            var retry = Dequeue(circuit);
            Assert.True((retry[0] & (byte)PacketFlags.Resent) != 0);
            Assert.True((retry[0] & (byte)PacketFlags.Reliable) != 0);
            Assert.True(circuit.IsPending(sequence));

            // One retry is the whole budget, so the next interval expires the send.
            circuit.Tick(TimeSpan.FromSeconds(2));
            Assert.False(circuit.IsPending(sequence));
            Assert.True(circuit.TryGetExpired(out var expired));
            Assert.Equal(sequence, expired);
        }

        [Fact]
        public void DuplicateReliablePayloadIsReackedAndCanAcknowledgeAnOutboundSend()
        {
            var circuit = new ReliableCircuit();
            var incoming = Convert.FromHexString("400102030400014200000000");
            Assert.True(circuit.Receive(incoming, out _));
            Assert.Equal(Convert.FromHexString("10000000010002420102030401"), Dequeue(circuit));
            var sent = circuit.Send(MessageId.LogoutRequest, new byte[32], true, false, TimeSpan.Zero);
            Dequeue(circuit);

            Assert.False(circuit.Receive(Convert.FromHexString("7001020304000142000000000000000201"), out _));
            Assert.False(circuit.IsPending(sent));
            circuit.FlushAcks();

            Assert.Equal(Convert.FromHexString("000000000300FFFFFFFB0104030201"), Dequeue(circuit));
            Assert.False(circuit.TryDequeue(out _));
        }

        [Fact]
        public void GestureBatchesKeepRowsWithinOnePacketUntilTheViewerMtuIsCrossed()
        {
            var gestures = Enumerable.Range(0, 40).Select(_ => (Guid.NewGuid(), (Guid?)Guid.NewGuid())).ToArray();
            var packets = SimMessages.GestureStateBatches(GridFixture.Agent, GridFixture.Session, gestures);

            Assert.Equal(2, packets.Count);
            var firstCount = packets[0][36];
            var secondCount = packets[1][36];
            Assert.Equal(40, firstCount + secondCount);
            Assert.True(firstCount >= 33);
            Assert.Equal(37 + firstCount * 36, packets[0].Length);
            Assert.Equal(gestures[0].Item1, new Guid(packets[0].AsSpan(37, 16), bigEndian: true));
            Assert.Equal(gestures[^1].Item1, new Guid(packets[1].AsSpan(37 + (secondCount - 1) * 36, 16), bigEndian: true));
        }

        [Fact]
        public void AttachmentBatchesShareOneCompoundAndKeepTheFullHeaderTotal()
        {
            var items = Enumerable.Range(0, 5).Select(index => new InventoryAttachment(Guid.NewGuid(), GridFixture.Agent, 0, 0, 0, 0, $"Name {index}", $"Description {index}")).ToArray();
            var compound = Guid.NewGuid();
            var packets = SimMessages.AttachInventoryObjects(GridFixture.Agent, GridFixture.Session, compound, items);

            Assert.Equal(2, packets.Count);
            foreach (var packet in packets)
            {
                Assert.Equal(compound, new Guid(packet.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(5, packet[48]);
            }

            Assert.Equal(4, packets[0][50]);
            Assert.Equal(1, packets[1][50]);
        }

        [Fact]
        public void AgentUpdateCarriesStateAndFlagsAtTheTemplateOffsets()
        {
            var body = SimMessages.Update(GridFixture.Agent, GridFixture.Session, System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitY, controls: 0, state: 2, flags: 1);
            Assert.Equal(2, body[56]);
            Assert.Equal(1, body[113]);
        }

        [Fact]
        public void StartPingCheckOldestUnackedClearsOldDuplicateSuppression()
        {
            var circuit = new ReliableCircuit();
            var old = PacketCodec.Encode(MessageId.ChatFromViewer, 4, [1, 2, 3], PacketFlags.Reliable);
            Assert.True(circuit.Receive(old, out _));
            Assert.False(circuit.Receive(old, out _));
            Assert.True(circuit.Receive(PacketCodec.Encode(MessageId.ChatFromViewer, 10, [4], PacketFlags.Reliable), out _));

            var ping = new byte[5];
            ping[0] = 1;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ping.AsSpan(1), 5);
            Assert.True(circuit.Receive(PacketCodec.Encode(MessageId.StartPingCheck, 11, ping), out _));
            Assert.True(circuit.Receive(old, out _));
        }

        [Fact]
        public void CircuitUsesTheTemplateEncodingNotTheCallerPreference()
        {
            var circuit = new ReliableCircuit();
            circuit.Send(MessageId.LogoutRequest, new byte[64], true, zeroCode: true, TimeSpan.Zero);
            var unencoded = Dequeue(circuit);
            Assert.True(PacketCodec.TryDecode(unencoded, out var logout));
            Assert.Equal(PacketFlags.None, logout.Flags & PacketFlags.ZeroCoded);

            circuit.Send(MessageId.AgentUpdate, new byte[64], true, zeroCode: false, TimeSpan.Zero);
            var encoded = Dequeue(circuit);
            Assert.True(PacketCodec.TryDecode(encoded, out var update));
            Assert.Equal(PacketFlags.ZeroCoded, update.Flags & PacketFlags.ZeroCoded);
        }

        private static byte[] Dequeue(ReliableCircuit circuit)
        {
            Assert.True(circuit.TryDequeue(out var datagram));
            return datagram;
        }
    }
}
