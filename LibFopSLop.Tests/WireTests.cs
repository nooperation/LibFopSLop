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

            Assert.Equal(Convert.FromHexString(
                "400102030400FFFF000312345678FFEEDDCCBBAA9988776655443322110000112233445566778899AABBCCDDEEFF"), datagram);
        }

        [Fact]
        public void ZeroCodingDoesNotCompressAppendedAcks()
        {
            // ID FF FF 00 95, four zeros in the body, then an uncompressed network-order ACK.
            var fixture = Convert.FromHexString("D00102030400FFFF00019500040002000301");

            var encoded = PacketCodec.Encode(MessageId.RegionHandshakeReply, 0x01020304, new byte[4],
                PacketFlags.Reliable, zeroCode: true, acks: [0x00020003]);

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

            circuit.Tick(TimeSpan.FromMilliseconds(4999));
            Assert.False(circuit.TryDequeue(out _));
            circuit.Tick(TimeSpan.FromSeconds(5));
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

        private static byte[] Dequeue(ReliableCircuit circuit)
        {
            Assert.True(circuit.TryDequeue(out var datagram));
            return datagram;
        }
    }
}